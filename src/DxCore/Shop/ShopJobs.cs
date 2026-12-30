using System.Text.Json.Nodes;

namespace DxCore.Shop;

/// <summary>
/// 商品图下载的三个长任务：跑一遍、诊断探测、手动登录。
///
/// 都靠 <see cref="Shop"/> 里的 Playwright 会话干活，这里只负责
/// 「清停止标记 → 起任务 → 把结果包成协议字段」。
/// </summary>
internal static class ShopJobs
{
    /// <summary>按配置里的关键词批量下载。outDir 已由调用方校验过非空。</summary>
    public static JsonObject Run(JsonObject cfg, Job job)
    {
        job.Check();
        ShopScraper.ClearStop();
        Store.Log("=== 商品图下载任务启动 ===");
        job.Status("正在启动浏览器…");

        var r = ShopScraper.RunAsync(cfg, () => job.Stopping).GetAwaiter().GetResult();
        Store.Log($"=== 商品图下载完成：{r.Keywords} 个关键词 / {r.Products} 个商品 / {r.Images} 张图片 ===");

        var errors = new JsonArray();
        foreach (var e in r.Errors) errors.Add(e);
        var dirs = new JsonArray();
        foreach (var d in r.Dirs) dirs.Add(d);

        return new JsonObject
        {
            ["keywords"] = r.Keywords,
            ["products"] = r.Products,
            ["images"] = r.Images,
            ["errors"] = errors,
            ["dirs"] = dirs,
            ["output_dir"] = AiApp.Str(cfg["output_dir"]),
        };
    }

    /// <summary>
    /// 诊断：能不能登录、某个关键词能搜到几个商品。
    /// 关键词为空时回落配置里的第一个，再不行用 aippt（保证总有个能跑的例子）。
    /// </summary>
    public static JsonObject Probe(string keyword, JsonObject cfg, Job job)
    {
        job.Check();
        var kw = AiApp.Str(keyword);
        if (kw.Length == 0 && cfg["keywords"] is JsonArray kws && kws.Count > 0) kw = AiApp.Str(kws[0]);
        if (kw.Length == 0) kw = "aippt";

        ShopScraper.ClearStop();
        job.Status($"正在诊断（关键词：{kw}）…");
        var r = ShopScraper.ProbeAsync(cfg, kw).GetAwaiter().GetResult();

        var msg = r.Login
            ? $"登录成功；搜索「{kw}」命中 {r.Products} 个商品"
            : (r.Message.Length > 0 ? r.Message : "未登录");

        return new JsonObject
        {
            ["login"] = r.Login,
            ["products"] = r.Products,
            ["keyword"] = kw,
            ["message"] = msg,
        };
    }

    /// <summary>弹一个浏览器让用户自己登录，登录态留在 profile 里（最多等 5 分钟）。</summary>
    public static JsonObject ManualLogin(Job job)
    {
        job.Check();
        ShopScraper.ClearStop();
        job.Status("浏览器已打开，请在窗口里登录（最多等 5 分钟）…");
        var ok = ShopScraper.ManualLoginAsync(() => job.Stopping).GetAwaiter().GetResult();
        return new JsonObject
        {
            ["ok"] = ok,
            ["message"] = ok ? "登录成功，登录态已保存在本机" : "未检测到登录（超时或窗口被关闭）",
        };
    }
}
