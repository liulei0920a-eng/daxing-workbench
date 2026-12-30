using System.Text.Json.Nodes;
using DxCore.Capabilities;

namespace DxCore.Ai;

/// <summary>
/// 与平台打交道的几个短任务：连通性测试、拉模型、查余额、拉能力说明、提交反馈。
///
/// 都走 `Jobs.Start` 起的后台线程（HTTP 可能几十秒），进度写在 job 上，
/// 界面只看事件不轮询。客户端统一从能力层取：密钥解密、默认 base、缺 Key 报错都在那里。
/// </summary>
internal static class AiJobs
{
    private static AiClient Client() => Caps.Ai.CreateClient();

    /// <summary>连通性测试：拉模型 → 查余额，顺带把模型清单缓存下来。</summary>
    public static JsonObject Test(Job job, AiSettings settings)
    {
        job.Check();
        var client = Client();
        job.Status("正在连接接口…");
        var models = client.ModelsAsync().GetAwaiter().GetResult();

        job.Status($"拿到 {models.Count} 个模型，正在查余额…");
        string bal;
        try { bal = AiApp.BalanceText(client.BalanceAsync().GetAwaiter().GetResult()); }
        catch (AiError e) { bal = $"余额查询失败：{e.Message}"; }

        settings.StoreModels(models);

        var kinds = new JsonObject();
        foreach (var k in new[] { "image", "video", "audio" })
            kinds[k] = models.Count(m => AiApp.Str(m["kind"]) == k);

        return new JsonObject
        {
            ["models"] = models.Count,
            ["kinds"] = kinds,
            ["balance"] = bal,
        };
    }

    /// <summary>按类型拉模型（kind 为空表示全部），缓存后原样回给界面。</summary>
    public static JsonObject Models(string kind, Job job, AiSettings settings)
    {
        job.Check();
        var client = Client();
        job.Status("正在拉取模型列表…");
        var models = client.ModelsAsync(kind).GetAwaiter().GetResult();
        settings.StoreModels(models);

        var arr = new JsonArray();
        foreach (var m in models) arr.Add(m.DeepClone());
        return new JsonObject { ["models"] = arr, ["total"] = models.Count };
    }

    /// <summary>查余额并把文本落盘，界面重开时能直接显示上次的结果。</summary>
    public static JsonObject Balance(Job job, AiSettings settings)
    {
        job.Check();
        var client = Client();
        job.Status("正在查询余额…");
        var payload = client.BalanceAsync().GetAwaiter().GetResult();
        var text = AiApp.BalanceText(payload);
        settings.StoreBalance(text);
        return new JsonObject { ["text"] = text, ["raw"] = payload?.DeepClone() };
    }

    /// <summary>平台能力说明（Markdown 给界面渲染，raw 截到 20k 字防止报文过大）。</summary>
    public static JsonObject Capabilities(Job job)
    {
        job.Check();
        var client = Client();
        job.Status("正在拉取平台能力…");
        var skills = client.SkillsAsync().GetAwaiter().GetResult();
        var guide = client.GuideAsync().GetAwaiter().GetResult();
        var md = AiApp.CapabilitiesMarkdown(skills, guide, client.Base);

        var raw = skills?.ToJsonString(Protocol.Compact) ?? "";
        if (raw.Length > 20000) raw = raw[..20000];
        return new JsonObject { ["markdown"] = md, ["raw"] = raw };
    }

    /// <summary>提交问题反馈，原样把平台回执带回界面。</summary>
    public static JsonObject Feedback(AiFeedbackRequest req, Job job)
    {
        job.Check();
        var client = Client();
        job.Status("正在提交反馈…");
        var payload = client.FeedbackAsync(
            req.Kind ?? "other", req.Question, req.Endpoint ?? "", req.Context ?? "")
            .GetAwaiter().GetResult();
        return new JsonObject { ["result"] = payload?.DeepClone() };
    }
}
