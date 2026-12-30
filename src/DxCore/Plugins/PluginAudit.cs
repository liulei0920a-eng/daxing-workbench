using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore.Plugins;

/// <summary>
/// 原生插件敏感操作审计：导入、能力调用、权限拒绝、任务启动等写入数据目录 plugin-audit.jsonl。
/// 仅本地记录，不联网；写失败不能影响业务操作。
/// </summary>
public static class PluginAudit
{
    private static readonly object Gate = new();

    public static string AuditPath => Path.Combine(Store.AppDir(), "plugin-audit.jsonl");

    public static void Write(string plugin, string action, string result, string detail = "")
    {
        try
        {
            var line = new JsonObject
            {
                ["time"] = DateTimeOffset.UtcNow.ToString("O"),
                ["plugin"] = plugin ?? "",
                ["action"] = action ?? "",
                ["result"] = result ?? "",
                ["detail"] = detail.Length > 500 ? detail[..500] + "…" : detail,
            }.ToJsonString(new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            lock (Gate)
            {
                var dir = Path.GetDirectoryName(AuditPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(AuditPath, line + "\n", new UTF8Encoding(false));
            }
        }
        catch
        {
            // 审计失败不能影响主流程
        }
    }

    public static JsonArray Read(int limit = 100)
    {
        var items = new JsonArray();
        try
        {
            if (!File.Exists(AuditPath)) return items;
            var lines = File.ReadLines(AuditPath).Where(l => !string.IsNullOrWhiteSpace(l)).Reverse().Take(Math.Clamp(limit, 1, 500));
            foreach (var line in lines)
            {
                try
                {
                    if (JsonNode.Parse(line) is JsonNode node) items.Add(node);
                }
                catch (JsonException) { /* 坏行跳过 */ }
            }
        }
        catch
        {
            // 读失败返回已读部分
        }
        return items;
    }
}