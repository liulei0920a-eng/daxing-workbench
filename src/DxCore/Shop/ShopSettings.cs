using System.Text.Json.Nodes;
using DxCore.Modules;

namespace DxCore.Shop;

/// <summary>
/// 商品下载设置（`shop` 节）的读写。
///   * <see cref="View"/>  —— 前端视图（密码只回 password_set，密文不出内核）；
///   * <see cref="Apply"/> —— 界面传的设置合并进配置（只改内存）。
///
/// 落盘由 <see cref="ShopModule"/> 编排；跑任务、诊断在 <see cref="ShopJobs"/>。
/// </summary>
internal sealed class ShopSettings
{
    private readonly IConfigStore _store;

    public ShopSettings(IConfigStore store) => _store = store;

    public JsonObject View()
    {
        var sc = Section(_store.Load());

        var kws = new JsonArray();
        if (sc["keywords"] is JsonArray arr)
            foreach (var k in arr) kws.Add(AiApp.Str(k));

        int IntOr(string key, int def)
        {
            if (sc[key] is JsonValue v && v.TryGetValue<int>(out var i)) return i;
            return def;
        }
        bool BoolOr(string key, bool def)
        {
            if (sc[key] is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
            return def;
        }

        var outDir = AiApp.Str(sc["output_dir"]);
        return new JsonObject
        {
            ["username"] = AiApp.Str(sc["username"]),
            ["password_set"] = AiApp.Str(sc["password"]).Length > 0,
            ["keywords"] = kws,
            ["output_dir"] = outDir.Length > 0 ? outDir : DefaultOut(),
            ["batch_size"] = IntOr("batch_size", 3),
            ["batch_gap"] = IntOr("batch_gap", 3),
            ["click_image"] = BoolOr("click_image", true),
            ["headless"] = BoolOr("headless", true),
            ["debug_dir"] = ShopScraper.DebugDir(),
        };
    }

    /// <summary>
    /// 合并设置。空密码视为「没改」，保留本机原有密文；
    /// 关键词去掉空白项，全空时存空数组（下次 run 会拦下来提示先填）。
    /// </summary>
    public JsonObject Save(ShopSaveRequest req)
    {
        _store.Update(cfg =>
        {
            var sc = Section(cfg);

            if (req.Username is not null) sc["username"] = req.Username.Trim();
            if (req.Password is not null && req.Password.Length > 0)
                sc["password"] = Store.Encrypt(req.Password);

            if (req.Keywords is not null)
            {
                var kws = new JsonArray();
                foreach (var k in req.Keywords)
                {
                    var s = (k ?? "").Trim();
                    if (s.Length > 0) kws.Add(s);
                }
                sc["keywords"] = kws;
            }

            if (req.OutputDir is not null) sc["output_dir"] = req.OutputDir.Trim();

            // 脏数据只跳过这一个字段，其余照存（老接口的容错语义）
            if (IntOf(req.BatchSize) is { } bs) sc["batch_size"] = bs;
            if (IntOf(req.BatchGap) is { } bg) sc["batch_gap"] = bg;
            if (BoolOf(req.ClickImage) is { } ci) sc["click_image"] = ci;
            if (BoolOf(req.Headless) is { } hl) sc["headless"] = hl;

            cfg["shop"] = sc;
        });
        Store.Log("商品下载设置已保存（来自 Avalonia 界面）");
        return View();
    }

    /// <summary>
    /// 跑任务用的配置快照。原样返回，不补默认值 ——
    /// 「没选输出目录」要在 run 里报错提示，补了默认就静默写到图片目录去了。
    /// </summary>
    public JsonObject Current() => Section(_store.Load()).DeepClone().AsObject();

    /// <summary>默认输出目录：图片\商战商品图。</summary>
    public static string DefaultOut()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "商战商品图");

    private static JsonObject Section(JsonObject cfg) => cfg["shop"] as JsonObject ?? new JsonObject();

    /// <summary>能解析成 int 才返回；字符串 "abc"、null、对象一律当作「没改」。</summary>
    private static int? IntOf(JsonNode? node)
        => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool? BoolOf(JsonNode? node)
        => node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
