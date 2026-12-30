using System.Text.Json.Nodes;

namespace DxCore.Checkin;

/// <summary>
/// JSON 取值小工具。打卡链路里到处要「从 JsonObject 安全拿一个值」，
/// 原来 Checkin 与 CheckinDomain 各有一份 ReadInt / Clamp（实现还不完全一样），
/// 现在收口到这里。
/// </summary>
internal static class JsonHelp
{
    /// <summary>
    /// 取对象的字符串字段。
    /// 注意不要再加 (节点, 默认值) 形式的重载：两参数调用会与它歧义，
    /// C# 会选错重载并把整个对象序列化成字符串。
    /// </summary>
    public static string Str(JsonNode? n, string key, string fallback = "")
    {
        if (n is JsonObject o && o.TryGetPropertyValue(key, out var v)) return Text(v, fallback);
        return fallback;
    }

    public static string Text(JsonNode? n, string fallback = "")
    {
        if (n is null) return fallback;
        if (n is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        return n.ToJsonString().Trim('"');
    }

    public static bool Flag(JsonNode? n, string key, bool fallback = false)
        => n is JsonObject o && o.TryGetPropertyValue(key, out var v) ? Flag(v, fallback) : fallback;

    public static bool Flag(JsonNode? n, bool fallback = false)
    {
        if (n is null) return fallback;
        if (n is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        return fallback;
    }

    public static int Int(JsonNode? n, int fallback)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<double>(out var d)) return (int)d;
        }
        return fallback;
    }

    public static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));

    public static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    public static JsonObject Result(string status, string detail) => new()
    {
        ["status"] = status,
        ["detail"] = Truncate(detail, 200),
    };
}
