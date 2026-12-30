using System.Text.Json.Nodes;
using DxCore.Modules;

namespace DxCore.Capabilities;

/// <summary>
/// AI 能力：对话（流式）、文生图 / 视频 / 音频、模型与余额。
///
/// 把「怎么调接口」从 RPC 处理函数里剥出来，二开者编排一条链路只需要几行：
/// <code>
/// var ai = Caps.Ai;
/// var (text, _) = await ai.ChatAsync(messages, ai.Model("chat"), 0.7);
/// var files = await ai.GenerateAsync("image", ai.Model("image"), prms, outDir, status: s => ...);
/// </code>
/// 进度上报和取消通过回调交给调用方，能力层不依赖 Job、也不依赖 RPC。
/// </summary>
public interface IAiCapability
{
    /// <summary>是否已配置 API Key。</summary>
    bool HasKey { get; }

    /// <summary>默认输出目录（用户没指定时用）。</summary>
    string DefaultOutputDir { get; }

    /// <summary>取一个配置好的客户端（需要 Key；没有会抛 AiError）。</summary>
    AiClient CreateClient();

    Task<List<JsonObject>> ModelsAsync(string kind = "", CancellationToken ct = default);
    Task<string> BalanceTextAsync(CancellationToken ct = default);

    /// <summary>
    /// 流式对话。onDelta 每收到一段文本回调一次（由调用方决定转成事件还是打印）；
    /// stop 为 true 时中断（取消语义与老的 job.Stopping 一致）。
    /// </summary>
    Task<(string Content, JsonNode? Usage)> ChatAsync(
        JsonArray messages, string model, double? temperature = null,
        Action<string>? onDelta = null, Func<bool>? stop = null, CancellationToken ct = default);

    /// <summary>
    /// 生成媒体并下载到 outputDir，返回本地文件路径。
    /// status 用于上报「提交 / 等待 / 下载」；checkpoint 在关键节点被调用（通常传 job.Check，用于响应取消）。
    /// </summary>
    Task<List<string>> GenerateAsync(
        string kind, string model, JsonObject parameters, string outputDir,
        Action<string>? status = null, Func<bool>? stop = null, Action? checkpoint = null,
        Action<string>? onBalance = null, CancellationToken ct = default);
}

internal sealed class AiCapability : IAiCapability
{
    private readonly IConfigStore _config;

    public AiCapability(IConfigStore config) => _config = config;

    private JsonObject Section() => _config.Load()["ai"] as JsonObject ?? new JsonObject();

    public bool HasKey => AiApp.Str(Section()["key"]).Length > 0;

    public string DefaultOutputDir => AiApp.DefaultOutputDir();

    public AiClient CreateClient()
    {
        var ac = Section();
        var raw = AiApp.Str(ac["key"]);
        var key = "";
        if (raw.Length > 0)
        {
            try { key = Store.Decrypt(raw); } catch { key = ""; }
        }
        if (key.Length == 0) throw new AiError("还没有填写 API Key", "config");

        var baseUrl = AiApp.Str(ac["base"]);
        return new AiClient(baseUrl.Length > 0 ? baseUrl : AiApp.DefaultBase, key);
    }

    public Task<List<JsonObject>> ModelsAsync(string kind = "", CancellationToken ct = default)
        => CreateClient().ModelsAsync(kind, ct);

    public async Task<string> BalanceTextAsync(CancellationToken ct = default)
        => AiApp.BalanceText(await CreateClient().BalanceAsync(ct).ConfigureAwait(false));

    public async Task<(string Content, JsonNode? Usage)> ChatAsync(
        JsonArray messages, string model, double? temperature = null,
        Action<string>? onDelta = null, Func<bool>? stop = null, CancellationToken ct = default)
    {
        var client = CreateClient();
        var text = new List<string>();
        JsonNode? usage = null;

        await foreach (var (kind, data) in client
            .ChatStreamAsync(messages, model, temperature, stop: stop, ct: ct)
            .ConfigureAwait(false))
        {
            if (kind == "delta")
            {
                var piece = (string)data;
                text.Add(piece);
                onDelta?.Invoke(piece);
            }
            else if (data is AiClient.ChatDone done)
            {
                usage = done.Usage;
                // 有的模型不走流式，只给一段完整内容：补发一次，界面才看得到
                if (text.Count == 0 && done.Content.Length > 0)
                {
                    text.Add(done.Content);
                    onDelta?.Invoke(done.Content);
                }
            }
        }
        return (string.Concat(text), usage);
    }

    public async Task<List<string>> GenerateAsync(
        string kind, string model, JsonObject parameters, string outputDir,
        Action<string>? status = null, Func<bool>? stop = null, Action? checkpoint = null,
        Action<string>? onBalance = null, CancellationToken ct = default)
    {
        var client = CreateClient();
        try { Directory.CreateDirectory(outputDir); }
        catch (Exception e) { throw new InvalidOperationException($"目录不可用：{outputDir}（{e.Message}）"); }

        if (onBalance is not null)
        {
            try { onBalance(AiApp.BalanceText(await client.BalanceAsync(ct).ConfigureAwait(false))); }
            catch (AiError) { /* 查不到余额不影响生成 */ }
        }

        if (kind == "image")
        {
            try
            {
                var detail = await client.ModelDetailAsync(model, ct).ConfigureAwait(false);
                var refUrls = new List<string>();
                // 单图传字符串（ai.generate），多图传数组（gallery.aiEdit 的原图+标记图）；
                // 两种写法都认，参数适配层会按模型声明选数组字段或退回最后一张。
                if (parameters["image"] is JsonArray multi)
                {
                    foreach (var item in multi)
                    {
                        var url = AiApp.Str(item);
                        if (url.Length > 0) refUrls.Add(url);
                    }
                }
                else
                {
                    var one = AiApp.Str(parameters["image"]);
                    if (one.Length > 0) refUrls.Add(one);
                }
                var (adapted, notes) = AiApp.ImageParams(
                    detail,
                    AiApp.Str(parameters["prompt"]), refUrls, AiApp.Str(parameters["size"]),
                    parameters["n"] is JsonValue nv && nv.TryGetValue<int>(out var n) ? n : 0,
                    AiApp.Str(parameters["negative_prompt"]));
                parameters = adapted;
                if (notes.Count > 0) Store.Log("[AI] 参数适配：" + string.Join("；", notes));
            }
            catch (AiError e)
            {
                Store.Log($"[AI] 读模型参数失败（{e.Kind}），按通用参数提交");
            }
        }

        checkpoint?.Invoke();
        status?.Invoke("提交生成任务…");
        var res = await client.MediaGenerateAsync(kind, model, parameters, ct).ConfigureAwait(false);
        var urls = AiApp.MediaUrls(res, kind);

        if (urls.Count == 0)
        {
            var tid = AiApp.TaskId(res);
            if (tid.Length == 0)
            {
                var dump = res?.ToJsonString(Protocol.Compact) ?? "";
                throw new AiError("接口既没返回任务号，也没返回文件地址：" +
                                  dump[..Math.Min(300, dump.Length)], "api");
            }
            status?.Invoke($"已提交（任务 {tid}），等待生成…");
            res = await client.WaitTaskAsync(tid, kind,
                stop: stop,
                onTick: (_, state, progress) =>
                {
                    var label = state.Length > 0 ? state : "处理中";
                    if (progress is > 0) label += $" {progress.Value:F0}%";
                    status?.Invoke($"生成中：{label}");
                    checkpoint?.Invoke();
                },
                ct: ct).ConfigureAwait(false);
            urls = AiApp.MediaUrls(res, kind);
        }
        if (urls.Count == 0) throw new AiError("任务完成但返回里找不到文件地址", "api");

        var files = new List<string>();
        var total = Math.Min(4, urls.Count);
        for (var i = 0; i < total; i++)
        {
            status?.Invoke($"下载结果 {i + 1}/{total}…");
            files.Add(await client.DownloadAsync(urls[i], outputDir, kind, ct: ct).ConfigureAwait(false));
        }
        return files;
    }
}
