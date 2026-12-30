using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DxCore.Checkin;
using DailyCheckin.Shared;
namespace DxCore;

public static class ConfigTransfer
{
    public static JsonObject Preview(string path)
    {
        var export = Store.ReadExport(path);
        var cfg = export["config"]!.AsObject();
        var copy = cfg.DeepClone().AsObject();
        var warnings = AdaptPaths(copy);
        var accounts = cfg["accounts"] as JsonArray ?? new JsonArray();
        return new JsonObject
        {
            ["file"] = Path.GetFileName(path),
            ["format"] = export["_format"]?.DeepClone() ?? 1,
            ["exported_at"] = export["_exported_at"]?.DeepClone() ?? "",
            ["includes_secrets"] = export["_includes_secrets"]?.DeepClone() ?? false,
            ["accounts"] = accounts.Count,
            ["missing_passwords"] = accounts.Count(a => string.IsNullOrEmpty(JsonHelp.Str(a, "password"))),
            ["keywords"] = (cfg["shop"]?["keywords"] as JsonArray)?.Count ?? 0,
            ["ai_configured"] = !string.IsNullOrEmpty(JsonHelp.Str(cfg["ai"], "base")),
            ["warnings"] = warnings,
        };
    }

    // Fix paths belonging to another Windows profile or an unavailable drive.
    // New paths on an existing drive remain valid user choices.
    public static JsonArray AdaptPaths(JsonObject cfg, bool create = false)
    {
        var changes = new JsonArray();
        var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Adapt(string original, string section)
        {
            if (string.IsNullOrWhiteSpace(original)) return original;
            var value = OperatingSystem.IsWindows()
                ? Regex.Replace(original.Replace('/', '\\'), @"(?<!^)\\{2,}", "\\")
                : original;
            if (mappings.TryGetValue(value, out var mapped)) return mapped;
            var foreign = Regex.Match(value, @"^[A-Za-z]:\\+Users\\+([^\\]+)\\", RegexOptions.IgnoreCase);
            var macUser = Regex.Match(value, @"^/Users/([^/]+)/");
            var otherUser = (foreign.Success &&
                !foreign.Groups[1].Value.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase))
                || (macUser.Success && !macUser.Groups[1].Value.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase));
            bool bad;
            try { bad = !Path.IsPathFullyQualified(value) || !Directory.Exists(Path.GetPathRoot(value)); }
            catch { bad = true; }
            if (!(bad || otherUser && !Directory.Exists(value))) return Path.GetFullPath(value);
            var replacement = Path.Combine(StoragePaths.DataDir(), "outputs", section);
            if (create) Directory.CreateDirectory(replacement);
            mappings[value] = replacement;
            changes.Add($"原电脑的路径将调整为本机目录：{replacement}");
            return replacement;
        }
        foreach (var (section, label) in new[] { ("shop", "商品图"), ("ai", "AI") })
            if (cfg[section] is JsonObject settings && settings["output_dir"] is JsonValue value &&
                value.TryGetValue<string>(out var output))
                settings["output_dir"] = Adapt(output, label);
        JsonArray AdaptGalleryPaths(JsonArray paths)
        {
            var adjusted = new JsonArray();
            foreach (var path in paths)
                if (path is JsonValue node && node.TryGetValue<string>(out var value))
                    adjusted.Add(Adapt(value, "商品图"));
            return adjusted;
        }
        if (cfg["gallery"] is JsonObject gallery)
        {
            if (gallery["roots"] is JsonArray roots) gallery["roots"] = AdaptGalleryPaths(roots);
            if (gallery["workspaces"] is JsonArray workspaces)
                foreach (var workspace in workspaces.OfType<JsonObject>())
                    if (workspace["paths"] is JsonArray paths) workspace["paths"] = AdaptGalleryPaths(paths);
        }
        return changes;
    }
}
