using System.Text.Json;
using DxWorkbench.App.Views.Dialogs;

namespace DxWorkbench.App.ViewModels;

public partial class MarketPageViewModel
{
    /// <summary>安装 AI 应用前，用向导里填写的 Key（或本机已有的 Key）拉取可选模型。</summary>
    private async Task<PluginAiModels> LoadAiSetupModelsAsync(string? key)
    {
        var res = await Rpc.RunJobAsync("plugin.aiModels", new { key = (key ?? "").Trim() },
            null, null, 120000);

        var text = Names("text");
        var image = Names("image");
        var video = Names("video");
        if (text.Count == 0 || image.Count == 0 || video.Count == 0)
            throw new InvalidOperationException("没有获取到完整的模型列表（文本、图片、视频），请检查 API Key 或稍后重试。");

        var defaults = res.TryGetProperty("defaults", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        var warning = res.TryGetProperty("warning", out var w) && w.ValueKind == JsonValueKind.String
            ? w.GetString() ?? ""
            : "";
        var source = res.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String
            ? s.GetString() ?? ""
            : "";
        if (source == "cache" && string.IsNullOrWhiteSpace(warning))
            warning = "当前使用本机缓存的模型列表。";

        return new PluginAiModels(text, image, video,
            Def(defaults, "text"), Def(defaults, "image"), Def(defaults, "video"),
            string.IsNullOrWhiteSpace(warning) ? null : warning);

        List<string> Names(string prop)
        {
            var list = new List<string>();
            if (!res.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
            }
            return list;
        }

        static string Def(JsonElement defaults, string prop)
            => defaults.ValueKind == JsonValueKind.Object &&
               defaults.TryGetProperty(prop, out var value) &&
               value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
    }
}