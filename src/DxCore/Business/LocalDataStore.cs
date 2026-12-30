using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Config;
using DxCore.Modules;

namespace DxCore.Business;

public sealed record BusinessLocalDatasetInfo(
    string Key, string Title, string Category, string CountText, long Bytes,
    bool Exists, bool Saved, bool UpToDate, string SavedAt, string Error,
    bool Sensitive = false, string Preview = "");

public sealed record BusinessLocalDataList(
    IReadOnlyList<BusinessLocalDatasetInfo> Items, int Total, int Saved, int Pending, string Summary);

public sealed record BusinessLocalDataSaveRequest(string? Key = null, bool? AllowSensitive = null);

public sealed record BusinessLocalDataSaveResult(
    int Saved, int Skipped, int Failed, int Pending, string Message, int SkippedSensitive = 0);

/// <summary>
/// 把工作台本地的各类数据文件整理成稳定的数据集，保存到业务数据库的 dxb_local_data 表。
/// 每个数据集一行（code 为稳定键，payload 为 JSON 文本），走现有业务同步即可上传到远程 MySQL。
/// 凭据字段保持配置里原有的加密形式，不解密、不落明文。
/// </summary>
internal static class LocalDataStore
{
    internal const int MaxPayloadBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions PayloadJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] KnownKeys =
    [
        "config", "state", "theme", "menu", "tools", "prompts", "plugin_state",
        "personal_plugins", "plugin_records", "plugin_trust", "library", "workflows", "tasks"
    ];
    // 含凭据、运行态、插件源码/信任清单的数据集不随「保存全部」默认上传，必须逐项确认并脱敏。
    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.Ordinal)
    {
        "config", "state", "plugin_state", "personal_plugins", "plugin_records", "plugin_trust"
    };
    private static readonly System.Text.RegularExpressions.Regex SecretKeyRe = new(
        @"(password|passwd|^pwd$|token|secret|api[_-]?key|access[_-]?key|private[_-]?key|credential|cookie|session|authorization)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static bool IsSensitiveKey(string key) => SensitiveKeys.Contains(key);
    internal const string SensitivePreview = "敏感数据：需单独确认，保存时自动脱敏";

    private sealed record Snapshot(string Key, string Title, string Category, string CountText, string? Payload, string? Error);

    private static BusinessTable Table => BusinessDatabase.Tables.Single(t => t.Name == "dxb_local_data");

    internal static BusinessLocalDataList List(IConfigStore config, DbConnection local)
    {
        using var tx = local.BeginTransaction();
        var rows = BusinessDatabase.ReadRows(local, tx, Table);
        var saved = rows.Values
            .Where(r => r.Values[0] is string)
            .ToDictionary(r => (string)r.Values[0]!, StringComparer.Ordinal);
        var pending = Pending(local, tx);
        var items = new List<BusinessLocalDatasetInfo>();
        foreach (var snapshot in Capture(config, null))
        {
            saved.TryGetValue(snapshot.Key, out var row);
            var payload = snapshot.Payload;
            var checksum = payload is null ? null : Checksum(payload);
            var upToDate = row is not null && checksum is not null && string.Equals(row.Values[4] as string, checksum, StringComparison.Ordinal);
            var sensitive = IsSensitiveKey(snapshot.Key);
            items.Add(new(snapshot.Key, snapshot.Title, snapshot.Category, snapshot.CountText,
                payload is null ? 0 : Encoding.UTF8.GetByteCount(payload),
                payload is not null && snapshot.Error is null, row is not null, upToDate,
                row?.Values[3] as string ?? "", snapshot.Error ?? "",
                sensitive, sensitive ? SensitivePreview : ""));
        }
        tx.Commit();
        var savedCount = items.Count(i => i.Saved);
        var available = items.Count(i => i.Exists);
        var sensitiveCount = items.Count(i => i.Sensitive);
        return new(items, items.Count, savedCount, pending,
            $"已收录 {available} 项本地数据结构 · 已保存 {savedCount} 项 · 敏感 {sensitiveCount} 项（默认不批量保存） · 待同步 {pending} 条");
    }

    internal static BusinessLocalDataSaveResult Save(IConfigStore config, DbConnection local, string? key, bool allowSensitive = false)
    {
        var target = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        if (target is not null && !KnownKeys.Contains(target, StringComparer.Ordinal))
            throw new ArgumentException("本地数据结构不存在");
        if (target is not null && IsSensitiveKey(target) && !allowSensitive)
            throw new ArgumentException("该数据结构包含凭据、运行态或插件信任信息，属于敏感数据，请确认后再单独保存");
        // 保存全部时只收默认安全数据集；敏感项必须逐项确认。显式指定单个敏感项时脱敏后再保存。
        var snapshots = Capture(config, target)
            .Where(s => target is not null || !IsSensitiveKey(s.Key))
            .ToList();
        var skippedSensitive = target is null ? Capture(config, null).Count(s => IsSensitiveKey(s.Key) && s.Payload is not null) : 0;
        if (target is not null && IsSensitiveKey(target))
            snapshots = snapshots.Select(s => s with { Payload = s.Payload is null ? null : RedactPayload(target, s.Payload) }).ToList();
        using var tx = local.BeginTransaction();
        var rows = BusinessDatabase.ReadRows(local, tx, Table);
        var existing = rows.Values
            .Where(r => r.Values[0] is string)
            .ToDictionary(r => (string)r.Values[0]!, StringComparer.Ordinal);
        var saved = 0;
        var unchanged = 0;
        var empty = 0;
        var failed = 0;
        var errors = new List<string>();
        foreach (var snapshot in snapshots)
        {
            if (snapshot.Payload is null)
            {
                if (snapshot.Error is { Length: > 0 })
                {
                    failed++;
                    errors.Add($"{snapshot.Title}：{snapshot.Error}");
                }
                else empty++;
                continue;
            }
            var checksum = Checksum(snapshot.Payload);
            var updatedAt = DateTimeOffset.UtcNow.ToString("O");
            if (existing.TryGetValue(snapshot.Key, out var row))
            {
                if (string.Equals(row.Values[4] as string, checksum, StringComparison.Ordinal))
                {
                    unchanged++;
                    continue;
                }
                BusinessDatabase.Replace(local, tx, Table, new BusinessRow(row.Id, Guid.NewGuid().ToString(),
                    [snapshot.Key, snapshot.Title, snapshot.Payload, updatedAt, checksum]), row.Token);
            }
            else
            {
                BusinessDatabase.Insert(local, tx, Table, new BusinessRow(DatasetId(snapshot.Key), Guid.NewGuid().ToString(),
                    [snapshot.Key, snapshot.Title, snapshot.Payload, updatedAt, checksum]));
            }
            saved++;
        }
        tx.Commit();
        var pending = Pending(local, null);
        string message;
        if (saved == 0 && failed == 0)
            message = target is null ? "本地数据结构没有变化" : "该数据暂无内容或没有变化";
        else
        {
            var skipped = empty + unchanged;
            message = (saved == 0 ? "未保存" : $"已保存 {saved} 项到业务数据库")
                + (target is not null && IsSensitiveKey(target) && saved > 0 ? "（敏感字段已脱敏）" : "")
                + (skipped > 0 ? $"，跳过 {skipped} 项（暂无数据或未变化）" : "")
                + (skippedSensitive > 0 ? $"，已跳过 {skippedSensitive} 项敏感数据（需逐项确认保存）" : "")
                + (failed > 0 ? $"，{failed} 项读取失败：{string.Join("；", errors.Take(2))}" : "")
                + $"；待同步 {pending} 条";
        }
        return new(saved, empty + unchanged, failed, pending, message, skippedSensitive);
    }

    private static string RedactPayload(string key, string payload)
    {
        if (key == "config")
        {
            try
            {
                var publicCfg = Store.PublicConfig(JsonNode.Parse(payload)?.AsObject() ?? new JsonObject());
                return (RedactNode(publicCfg) ?? JsonValue.Create("{}")).ToJsonString(PayloadJson);
            }
            catch { return "{}"; }
        }
        try
        {
            var node = JsonNode.Parse(payload);
            return (RedactNode(node) ?? JsonValue.Create("")).ToJsonString(PayloadJson);
        }
        catch { return payload; }
    }

    private static JsonNode? RedactNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var item in obj)
                {
                    if (SecretKeyRe.IsMatch(item.Key) && !item.Key.EndsWith("_set", StringComparison.OrdinalIgnoreCase))
                        copy[item.Key] = "***";
                    else
                        copy[item.Key] = RedactNode(item.Value);
                }
                return copy;
            case JsonArray arr:
                var list = new JsonArray();
                foreach (var item in arr) list.Add(RedactNode(item));
                return list;
            default:
                return node?.DeepClone();
        }
    }

    private static List<Snapshot> Capture(IConfigStore config, string? only)
    {
        if (only is not null && !KnownKeys.Contains(only, StringComparer.Ordinal))
            throw new ArgumentException("本地数据结构不存在");
        var dir = config.AppDir;
        var list = new List<Snapshot>();
        void Add(string key, string title, string category, Func<(string? Payload, string CountText, string? Error)> capture)
        {
            if (only is not null && !string.Equals(only, key, StringComparison.Ordinal)) return;
            try
            {
                var (payload, countText, error) = capture();
                if (payload is not null && error is null && Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes)
                {
                    payload = null;
                    error = "超过 8 MB 上限";
                }
                list.Add(new(key, title, category, countText, payload, error));
            }
            catch (Exception e)
            {
                list.Add(new(key, title, category, "读取失败", null, e.Message));
            }
        }

        Add("config", "工作台配置", "基础配置", () =>
        {
            var cfg = config.Load();
            return (cfg.ToJsonString(PayloadJson), $"{cfg.Count} 个配置分区", null);
        });
        Add("state", "运行状态", "基础配置", () => ReadJsonFile(Path.Combine(dir, "state.json"),
            node => node is JsonObject o ? $"{o.Count} 个状态字段" : JsonSummary(node)));
        Add("theme", "界面主题", "基础配置", () =>
        {
            var path = Path.Combine(dir, "ui_theme.txt");
            if (!File.Exists(path)) return (JsonSerializer.Serialize("system", PayloadJson), "默认主题 system", null);
            var text = ReadText(path);
            if (text is null) return (null, "超过 8 MB 上限", "超过 8 MB 上限");
            var theme = text.Trim();
            if (theme.Length == 0) theme = "system";
            return (JsonSerializer.Serialize(theme), $"主题 {theme}", null);
        });
        Add("menu", "顶部菜单布局", "界面布局", () => ReadJsonFile(Path.Combine(dir, "ui_menu.json"),
            node => node is JsonObject o && o["items"] is JsonArray items ? $"{items.Count} 项菜单" : JsonSummary(node)));
        Add("tools", "工具与固定入口", "界面布局", () => ReadJsonFile(Path.Combine(dir, "ui_tools.json"),
            node => node is JsonObject o
                ? $"{ArrayCount(o["pins"])} 个固定入口 · {ArrayCount(o["order"])} 项排序"
                : JsonSummary(node)));
        Add("prompts", "提示词模板", "内容数据", () => ReadJsonDirectory(Path.Combine(dir, "prompts"), "个模板"));
        Add("plugin_state", "插件安装状态", "插件数据", () =>
        {
            var path = Path.Combine(dir, "extensions", "state.v2.json");
            if (!File.Exists(path)) path = Path.Combine(dir, "extensions", "state.json");
            return ReadJsonFile(path, node =>
                node is JsonObject o && o["installed"] is JsonObject installed
                    ? $"{installed.Count} 个已安装插件" : JsonSummary(node));
        });
        Add("personal_plugins", "个人插件清单", "插件数据", () =>
            ReadJsonDirectory(Path.Combine(dir, "extensions", "personal"), "个个人插件"));
        Add("plugin_records", "插件计算记录", "插件数据", () =>
            ReadJsonDirectory(Path.Combine(dir, "plugin-data"), "个记录文件"));
        Add("plugin_trust", "原生插件信任清单", "插件数据", () => ReadJsonFile(Path.Combine(dir, "plugins", "trusted.json"),
            node => node is JsonObject o ? $"{o.Count} 个原生插件" : JsonSummary(node)));
        Add("library", "本地资料库索引", "内容数据", () => ReadJsonFile(Path.Combine(dir, "library", "library.json"),
            node => node is JsonObject o && o["files"] is JsonArray files ? $"{files.Count} 个文件条目" : JsonSummary(node)));
        Add("workflows", "自动化工作流", "任务数据", () =>
            ReadJsonDirectory(Path.Combine(dir, "workflows"), "个工作流"));
        Add("tasks", "任务历史", "任务数据", () => ReadJsonLines(Path.Combine(dir, "tasks.jsonl")));
        return list;
    }

    private static (string? Payload, string CountText, string? Error) ReadJsonFile(string path, Func<JsonNode?, string> describe)
    {
        if (!File.Exists(path)) return (null, "尚未生成", null);
        var text = ReadText(path);
        if (text is null) return (null, "超过 8 MB 上限", "超过 8 MB 上限");
        if (string.IsNullOrWhiteSpace(text)) return (null, "内容为空", null);
        var node = JsonNode.Parse(text);
        var payload = node?.ToJsonString(PayloadJson) ?? "null";
        return (payload, describe(node), null);
    }

    private static (string? Payload, string CountText, string? Error) ReadJsonDirectory(string path, string unit)
    {
        if (!Directory.Exists(path)) return (null, "尚未生成", null);
        var files = Directory.GetFiles(path, "*.json")
            .Where(f => !Path.GetFileName(f).Contains(".bak", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0) return (null, $"0 {unit}", null);
        var root = new JsonObject();
        foreach (var file in files)
        {
            var text = ReadText(file);
            if (text is null) return (null, "超过 8 MB 上限", $"文件 {Path.GetFileName(file)} 超过 8 MB 上限");
            try { root[Path.GetFileName(file)] = JsonNode.Parse(text) ?? JsonValue.Create(""); }
            catch (JsonException) { root[Path.GetFileName(file)] = JsonValue.Create(text); }
        }
        return (root.ToJsonString(PayloadJson), $"{files.Count} {unit}", null);
    }

    private static (string? Payload, string CountText, string? Error) ReadJsonLines(string path)
    {
        if (!File.Exists(path)) return (null, "尚未生成", null);
        var text = ReadText(path);
        if (text is null) return (null, "超过 8 MB 上限", "超过 8 MB 上限");
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return (null, "0 条任务历史", null);
        var array = new JsonArray();
        foreach (var line in lines)
        {
            try { array.Add(JsonNode.Parse(line) ?? JsonValue.Create(line)); }
            catch (JsonException) { array.Add(JsonValue.Create(line)); }
        }
        return (array.ToJsonString(PayloadJson), $"{lines.Length} 条任务历史", null);
    }

    private static string? ReadText(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxPayloadBytes) return null;
        return File.ReadAllText(path, Encoding.UTF8);
    }

    private static string JsonSummary(JsonNode? node) => node switch
    {
        JsonArray array => $"{array.Count} 条记录",
        JsonObject obj => $"{obj.Count} 个字段",
        _ => "1 条数据"
    };

    private static int ArrayCount(JsonNode? node) => node is JsonArray array ? array.Count : 0;

    private static string Checksum(string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

    private static string DatasetId(string key) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("dxb-local:" + key)).AsSpan(0, 16)).ToString();

    private static int Pending(DbConnection local, DbTransaction? tx)
    {
        using var command = BusinessDatabase.Command(local, tx, """
            SELECT COUNT(*) FROM dxb_local_data t
            LEFT JOIN dxb_sync_state s ON s.entity=@p0 AND s.record_id=t.id
            WHERE s.base_token IS NULL OR s.base_token<>t.change_token
            """, Table.Name);
        return Convert.ToInt32(command.ExecuteScalar());
    }
}