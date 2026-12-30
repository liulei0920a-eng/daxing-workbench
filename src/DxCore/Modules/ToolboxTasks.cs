using System.Text.Json.Nodes;
using DxCore.Capabilities;

namespace DxCore.Modules;

/// <summary>
/// 全能助手的业务任务实现：只依赖 <see cref="IBrowserSession"/> / <see cref="IBrowserPage"/>
/// 的通用原语，不认识 Playwright，也不出现在能力接口上。
///
/// 新增浏览器任务时在这里加方法 + 在模块里注册 RPC 即可，能力接口不用动。
/// 每个方法都在一次 <see cref="IBrowserSession.RunAsync{T}"/> 里跑完，保留原来
/// 「整批操作串行」的语义（逐条查询 / 轮询快照不会被别的浏览器任务插队）。
/// </summary>
public sealed class ToolboxTasks
{
    private readonly IBrowserSession _session;

    public ToolboxTasks(IBrowserSession session) => _session = session;

    /// <summary>检查当前页面的元素探针是否就绪。</summary>
    public Task<JsonNode?> TestElementsAsync(string kind)
    {
        var want = kind == "banfang" ? "banfang" : (kind == "xianyu" ? "xianyu" : null);
        return _session.RunAsync(async page =>
        {
            var json = await page.EvalAsync<string>("() => JSON.stringify(window.__U.test())")
                .ConfigureAwait(false);
            return ParseJson(json);
        }, want, inject: true);
    }

    /// <summary>
    /// 逐条查询兑换码，阻塞到结束；progress(done,total,text) 用于上报进度。
    /// 返回 [(status, note)]，status 与插件一致：未使用/已兑换/已作废/空码/查询失败…
    /// </summary>
    public Task<List<(string Status, string Note)>> QueryManyAsync(
        IReadOnlyList<string> codes, int delayMs, Action<int, int, string> onProgress,
        Func<bool> stop, string? wantSite = null)
        => _session.RunAsync(async page =>
        {
            var site = await page.EvalAsync<string>("() => window.__U.site()").ConfigureAwait(false);
            if (site is "xianyu" or "banfang")
                throw new ToolboxError($"当前页面是{Toolbox.SiteName(site)}，请在浏览器里打开兑换码查询页");

            var total = codes.Count;
            var outp = new List<(string, string)>();
            for (var i = 0; i < total; i++)
            {
                if (stop()) break;
                var code = (codes[i] ?? "").Trim();
                if (code.Length == 0)
                {
                    outp.Add(("空码", ""));
                    onProgress(i + 1, total, "空码");
                    continue;
                }
                try
                {
                    var status = await page.EvalAsync<string>("(c) => window.__U.query(c)", code,
                        timeoutMs: 60000).ConfigureAwait(false);
                    outp.Add((status ?? "", ""));
                }
                catch (TimeoutException)
                {
                    outp.Add(("查询超时", "60 秒没有结果"));
                }
                catch (Exception e)
                {
                    var msg = e.Message ?? "";
                    var first = msg.Split('\n')[0];
                    var note = msg.Contains("找不到")
                        ? "页面上找不到查询框/按钮，请确认已打开兑换码查询页"
                        : first[..Math.Min(120, first.Length)];
                    outp.Add(("查询失败", note));
                }
                onProgress(i + 1, total, outp[^1].Item1);
                if (i < total - 1 && !stop())
                    await Task.Delay(Math.Max(0, delayMs)).ConfigureAwait(false);
            }
            return outp;
        }, wantSite, inject: true);

    /// <summary>扫描闲鱼「我买到的」订单，自动翻页。</summary>
    public Task<JsonObject> ScanXianyuAsync()
        => _session.RunAsync(async page =>
        {
            var site = await page.EvalAsync<string>("() => window.__U.site()").ConfigureAwait(false);
            if (site != "xianyu")
                throw new ToolboxError("请先在浏览器里打开闲鱼「我买到的」订单页面");
            var json = await page.EvalAsync<string>(
                    "async () => JSON.stringify(await window.__U.xianyu.scan())",
                    timeoutMs: 600000).ConfigureAwait(false);
            return ParseJson(json) as JsonObject ?? new JsonObject();
        }, "xianyu", inject: true);

    /// <summary>启动半方数卡扫描。</summary>
    public Task<JsonObject> BfStartAsync(int pageSize)
        => _session.RunAsync(async page =>
        {
            var site = await page.EvalAsync<string>("() => window.__U.site()").ConfigureAwait(false);
            if (site != "banfang")
                throw new ToolboxError("请先在浏览器里打开半方「数卡订单管理」页面");
            var json = await page.EvalAsync<string>(
                    "(n) => JSON.stringify(window.__U.bf.start(n))", Math.Max(1, pageSize))
                .ConfigureAwait(false);
            return ParseJson(json) as JsonObject ?? new JsonObject();
        }, "banfang", inject: true);

    /// <summary>取扫描快照；页面刷新导致探针丢失时也返回结构化的错误，不抛给上层。</summary>
    public async Task<JsonObject> BfSnapshotAsync()
    {
        try
        {
            return await _session.RunAsync(async page =>
            {
                var has = await page.EvalAsync<bool>("() => !!(window.__U && window.__U.bf)")
                    .ConfigureAwait(false);
                if (!has)
                    return new JsonObject
                    {
                        ["running"] = false, ["done"] = true,
                        ["error"] = "页面已刷新，请重新开始", ["pages"] = 0, ["count"] = 0,
                    };
                var json = await page.EvalAsync<string>(
                    "() => {const s = window.__U.bf.snapshot();"
                    + " return JSON.stringify({running: s.running, done: s.done, error: s.error,"
                    + " pages: s.pages, count: s.count});}").ConfigureAwait(false);
                return ParseJson(json) as JsonObject ?? new JsonObject();
            }, "banfang").ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // 浏览器没开 / 页面已刷新等情况照旧返回结构化错误，不让作业直接失败
            return new JsonObject
            {
                ["running"] = false, ["done"] = true,
                ["error"] = e.Message, ["pages"] = 0, ["count"] = 0,
            };
        }
    }

    /// <summary>取扫描结果数据。</summary>
    public Task<JsonObject> BfDataAsync()
        => _session.RunAsync(async page =>
        {
            var json = await page.EvalAsync<string>(
                "() => {const s = window.__U.bf.snapshot(); return JSON.stringify(s.data);}")
                .ConfigureAwait(false);
            return ParseJson(json) as JsonObject ?? new JsonObject();
        }, "banfang");

    /// <summary>请求页面停止扫描。</summary>
    public async Task BfStopAsync()
    {
        await _session.RunAsync(async page =>
        {
            await page.EvalAsync<string>("() => JSON.stringify(window.__U.bf.stop())")
                .ConfigureAwait(false);
            return true;
        }, "banfang").ConfigureAwait(false);
    }

    private static JsonNode? ParseJson(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try { return JsonNode.Parse(s); } catch { return null; }
    }
}
