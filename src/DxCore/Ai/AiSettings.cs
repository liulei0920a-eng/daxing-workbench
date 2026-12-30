using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Ai;

/// <summary>
/// AI 设置的读写。只碰配置的 `ai` 节：
///   * <see cref="View"/>       —— 前端拿到的视图（密钥只回 key_set，密文不出内核）；
///   * <see cref="Apply"/>      —— 把界面传的设置合并进配置（只改内存，不落盘）；
///   * <see cref="StoreModels"/>—— 拉到的模型清单写进缓存，顺手补四个下拉框的默认值。
///
/// 落盘与建客户端由 <see cref="AiModule"/> / <see cref="AiJobs"/> 编排。
/// </summary>
internal sealed class AiSettings
{
    private readonly IConfigStore _store;

    public AiSettings(IConfigStore store) => _store = store;

    /// <summary>ai.get 的视图。模型清单按 kind 归到 galleries，界面据此填下拉框。</summary>
    public AiGetResponse View()
    {
        var ac = Section(_store.Load());

        var models = new List<AiModelInfoDto>();
        if (ac["models_cache"] is JsonArray cache)
        {
            foreach (var m in cache)
            {
                if (m is not JsonObject mo) continue;
                var name = AiApp.Str(mo["name"]);
                if (name.Length == 0) continue;
                var kind = AiApp.Str(mo["kind"]);
                models.Add(new AiModelInfoDto(
                    name,
                    kind.Length > 0 ? kind : "other",
                    AiApp.Str(mo["desc"])));
            }
        }

        var outDir = AiApp.Str(ac["output_dir"]);
        var defaultOut = AiApp.DefaultOutputDir();
        List<string> Names(string kind) => models
            .Where(m => m.Kind == kind)
            .Select(m => m.Name ?? "")
            .ToList();

        var galleries = new AiGalleryNamesDto(
            Image: Names("image"),
            Video: Names("video"),
            Audio: Names("audio"),
            Chat: models.Where(m => m.Kind is "chat" or "text" or "other")
                .Select(m => m.Name ?? "")
                .ToList());

        var temp = 0.7;
        if (ac["temperature"] is JsonValue tv && tv.TryGetValue<double>(out var t)) temp = t;

        var baseUrl = AiApp.Str(ac["base"]);
        return new AiGetResponse(
            Base: baseUrl.Length > 0 ? baseUrl : AiApp.DefaultBase,
            KeySet: AiApp.Str(ac["key"]).Length > 0,
            OutputDir: outDir.Length > 0 ? outDir : defaultOut,
            SystemPrompt: AiApp.Str(ac["system_prompt"]),
            Temperature: temp,
            ChatModel: AiApp.Str(ac["chat_model"]),
            ImageModel: AiApp.Str(ac["image_model"]),
            VideoModel: AiApp.Str(ac["video_model"]),
            AudioModel: AiApp.Str(ac["audio_model"]),
            Models: models,
            BalanceText: AiApp.Str(ac["balance_text"]),
            DefaultOut: defaultOut,
            Galleries: galleries);
    }

    /// <summary>
    /// 把界面设置合并进配置并落盘。
    /// 空 base 回落默认地址；空 key 视为「没改」，保留本机原有密文；温度 clamp 到 0~2。
    /// </summary>
    public AiGetResponse Save(AiSaveRequest req)
    {
        _store.Update(cfg =>
        {
            var ac = Section(cfg);

            if (req.Base is not null)
            {
                var b = req.Base.Trim();
                ac["base"] = b.Length > 0 ? b : AiApp.DefaultBase;
            }
            if (req.Key is not null)
            {
                var newKey = req.Key.Trim();
                if (newKey.Length > 0) ac["key"] = Store.Encrypt(newKey);
            }
            if (req.OutputDir is not null) ac["output_dir"] = req.OutputDir.Trim();
            if (req.SystemPrompt is not null) ac["system_prompt"] = req.SystemPrompt;
            if (req.Temperature is { } t) ac["temperature"] = Math.Clamp(t, 0.0, 2.0);

            Set(ac, "chat_model", req.ChatModel);
            Set(ac, "image_model", req.ImageModel);
            Set(ac, "video_model", req.VideoModel);
            Set(ac, "audio_model", req.AudioModel);

            cfg["ai"] = ac;
        });
        Store.Log("AI 设置已保存（来自 Avalonia 界面）");
        return View();
    }

    /// <summary>
    /// 模型清单入缓存。首次拉到模型时顺手补四个下拉框的默认值，省得用户一个个选。
    /// </summary>
    public void StoreModels(List<JsonObject> models)
    {
        _store.Update(cfg =>
        {
            var ac = Section(cfg);

            var cache = new JsonArray();
            foreach (var m in models)
            {
                cache.Add(new JsonObject
                {
                    ["name"] = AiApp.Str(m["name"]),
                    ["kind"] = AiApp.Str(m["kind"]).Length > 0 ? AiApp.Str(m["kind"]) : "other",
                    ["desc"] = AiApp.Str(m["desc"]),
                });
            }
            ac["models_cache"] = cache;

            string First(string kind) => models.FirstOrDefault(m => AiApp.Str(m["kind"]) == kind) is { } hit
                ? AiApp.Str(hit["name"])
                : "";

            if (AiApp.Str(ac["chat_model"]).Length == 0)
            {
                var c = First("chat");
                if (c.Length == 0) c = First("text");
                ac["chat_model"] = c;
            }
            foreach (var kind in new[] { "image", "video", "audio" })
                if (AiApp.Str(ac[$"{kind}_model"]).Length == 0)
                    ac[$"{kind}_model"] = First(kind);

            cfg["ai"] = ac;
        });
    }

    /// <summary>余额文本单独落盘，界面重开时能立刻显示上次查到的数。</summary>
    public void StoreBalance(string text)
    {
        _store.Update(cfg =>
        {
            var ac = Section(cfg);
            ac["balance_text"] = text;
            cfg["ai"] = ac;
        });
    }

    // ------------------------------------------------------------ 内部

    private static JsonObject Section(JsonObject cfg) => cfg["ai"] as JsonObject ?? new JsonObject();

    /// <summary>null 表示这次不改（与老接口「键存在才改」等价）。</summary>
    private static void Set(JsonObject ac, string key, string? value)
    {
        if (value is not null) ac[key] = value;
    }
}
