using System.Text.Json.Nodes;
using DxCore.Capabilities;
using DxCore.Modules;

namespace DxCore.Market;

/// <summary>
/// plugin.aiModels：安装 AI 应用前用填写/已保存的 API Key 预览模型列表。
/// AI 模块尚未激活时该方法也必须可用，所以放在始终注册的插件市场模块里；
/// 只拉取模型清单并更新本机缓存，不保存 API Key。
/// </summary>
public sealed record AiSetupModelsRequest(string? Key);

internal static class AiSetupCatalog
{
    public static JsonObject Run(AiSetupModelsRequest req, Job job, IConfigStore config)
    {
        job.Check();
        var key = (req.Key ?? "").Trim();
        var before = ReadState(config);

        List<JsonObject>? models = null;
        var source = "live";
        var warning = "";
        AiError? failure = null;

        if (key.Length > 0 || Caps.Ai.HasKey)
        {
            try
            {
                var client = key.Length > 0 ? new AiClient(AiApp.DefaultBase, key) : Caps.Ai.CreateClient();
                job.Status("正在拉取可用模型…");
                models = client.ModelsAsync("", CancellationToken.None).GetAwaiter().GetResult();
                job.Check();
                if (models.Count > 0) StoreModels(config, models);
            }
            catch (AiError e) when (e.Kind == "network")
            {
                failure = e;
            }
        }
        else
        {
            failure = new AiError("还没有填写 API Key", "config");
        }

        if (models is null || models.Count == 0)
        {
            if (before.Models.Count > 0)
            {
                models = before.Models;
                source = "cache";
                warning = failure is not null
                    ? $"在线拉取失败（{failure.Message}），已使用本机缓存的模型列表。"
                    : "已使用本机缓存的模型列表。";
            }
            else if (failure is not null)
            {
                throw failure;
            }
            else
            {
                throw new AiError("没有拉取到可用模型，请检查 API Key 或稍后重试。", "api");
            }
        }

        var text = Names(models, "text");
        var image = Names(models, "image");
        var video = Names(models, "video");

        // 在线接口偶尔会缺某一类媒体模型，能用旧缓存补就补上。
        if (text.Count == 0) Fill(text, Names(before.Models, "text"));
        if (image.Count == 0) Fill(image, Names(before.Models, "image"));
        if (video.Count == 0) Fill(video, Names(before.Models, "video"));

        var after = ReadState(config);
        return new JsonObject
        {
            ["text"] = ToArray(text),
            ["image"] = ToArray(image),
            ["video"] = ToArray(video),
            ["defaults"] = new JsonObject
            {
                ["text"] = after.ChatModel,
                ["image"] = after.ImageModel,
                ["video"] = after.VideoModel,
            },
            ["source"] = source,
            ["warning"] = warning,
            ["total"] = models.Count,
        };
    }

    private sealed record CachedState(List<JsonObject> Models, string ChatModel, string ImageModel, string VideoModel);

    private static CachedState ReadState(IConfigStore config)
    {
        var cfg = config.Load();
        var ai = cfg["ai"] as JsonObject ?? new JsonObject();
        var models = new List<JsonObject>();
        if (ai["models_cache"] is JsonArray cache)
        {
            foreach (var node in cache)
            {
                if (node is not JsonObject mo) continue;
                var name = AiApp.Str(mo["name"]);
                if (name.Length == 0) continue;
                var kind = AiApp.Str(mo["kind"]);
                models.Add(new JsonObject
                {
                    ["name"] = name,
                    ["kind"] = kind.Length > 0 ? kind : "other",
                    ["desc"] = AiApp.Str(mo["desc"]),
                });
            }
        }
        return new CachedState(
            models,
            AiApp.Str(ai["chat_model"]),
            AiApp.Str(ai["image_model"]),
            AiApp.Str(ai["video_model"]));
    }

    private static void StoreModels(IConfigStore config, List<JsonObject> models)
    {
        config.Update(cfg =>
        {
            var ai = cfg["ai"] as JsonObject ?? new JsonObject();
            var cache = new JsonArray();
            foreach (var m in models)
            {
                var kind = AiApp.Str(m["kind"]);
                cache.Add(new JsonObject
                {
                    ["name"] = AiApp.Str(m["name"]),
                    ["kind"] = kind.Length > 0 ? kind : "other",
                    ["desc"] = AiApp.Str(m["desc"]),
                });
            }
            ai["models_cache"] = cache;
            cfg["ai"] = ai;
        });
    }

    private static List<string> Names(List<JsonObject> models, string group)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in models)
        {
            var name = AiApp.Str(m["name"]);
            if (name.Length == 0) continue;
            var kind = AiApp.Str(m["kind"]);
            var match = group == "text"
                ? kind is "chat" or "text" or "other" || kind.Length == 0
                : kind == group;
            if (!match || !seen.Add(name)) continue;
            result.Add(name);
        }
        return result;
    }

    private static void Fill(List<string> target, List<string> fallback)
    {
        foreach (var name in fallback)
            if (!target.Contains(name, StringComparer.Ordinal)) target.Add(name);
    }

    private static JsonArray ToArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (var value in values) arr.Add(value);
        return arr;
    }
}