using System.Text.Json.Nodes;

namespace DxCore.Plugins;

/// <summary>
/// 插件页面声明。既可以写在 plugin.json 的 pages 数组里，也可以由插件在
/// Register 里调 <see cref="IPluginContext.RegisterPage"/> 直接登记。
///
/// 刻意只描述"配置"，不引用任何前端类型：columns / fields / steps 都用
/// JsonArray 承载，前端按约定读字段，后端不需要认识 Avalonia。
/// </summary>
/// <param name="Key">页面短名，全局唯一；前端 id 为 plugin.&lt;插件名&gt;.&lt;Key&gt;。</param>
/// <param name="Title">页面标题。</param>
/// <param name="Kind">table（列定义 + rpc 取数组）/ form（字段 + 提交）/ steps（步骤列表）。</param>
/// <param name="Order">同一插件内多个页面的排序。</param>
/// <param name="Icon">可选的 StreamGeometry 路径，留空用通用图标。</param>
/// <param name="Rpc">取数据的 RPC 方法名。table 取行数组，form 取默认值，steps 取状态。</param>
/// <param name="SubmitRpc">form 专用；留空则回落到 Rpc。</param>
/// <param name="Columns">table 列：[{ title, key, width? }]。</param>
/// <param name="Fields">form 字段：[{ name, label?, value?, placeholder?, type?, required? }]。</param>
/// <param name="Steps">steps 步骤：[{ key, title, rpc?, status?, text? }]。</param>
/// <param name="Config">预留的扩展配置，前端可选读取。</param>
public sealed record PluginPageDescriptor(
    string Key,
    string Title,
    string Kind = "table",
    int Order = 0,
    string Icon = "",
    string? Rpc = null,
    string? SubmitRpc = null,
    JsonArray? Columns = null,
    JsonArray? Fields = null,
    JsonArray? Steps = null,
    JsonObject? Config = null);

/// <summary>给前端的一条页面声明。带 Error 的条目表示声明有问题，界面显示错误但不崩。</summary>
public sealed record PluginPageViewDto(
    string Id,
    string Plugin,
    string Key,
    string Title,
    string Kind,
    int Order,
    string Icon,
    string? Rpc,
    string? SubmitRpc,
    JsonArray? Columns,
    JsonArray? Fields,
    JsonArray? Steps,
    JsonObject? Config,
    string Error);

/// <summary>plugin.pages 的返回值。旧字段一个不动，新方法专门给页面用。</summary>
public sealed record PluginPageListResult(
    IReadOnlyList<PluginPageViewDto> Pages,
    int Count,
    IReadOnlyList<string> Errors);

/// <summary>
/// 插件页面登记表。冲突（key 重复 / 撞内置页面 / kind 不认识）只把那一条页面
/// 标成 Error，绝不抛给插件 —— 页面声明写坏不能连累同一个插件的 RPC。
/// </summary>
public static class PluginPageRegistry
{
    private static readonly List<PluginPageViewDto> Pages = new();
    private static readonly List<string> Errors = new();
    private static readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    /// <summary>前端左侧导航的保留 key，插件不能占用。</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "shop", "gallery", "imagebatch", "toolbox", "ai", "tasks", "docs", "update", "plugin-pages", "native-pages",
    };

    public static PluginPageListResult Snapshot()
    {
        lock (Gate) return new PluginPageListResult(Pages.ToList(), Pages.Count, Errors.ToList());
    }

    /// <summary>每次完整扫描前清空，避免重复 LoadAll 把页面登记两遍。</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            Pages.Clear();
            Errors.Clear();
            Keys.Clear();
        }
    }

    /// <summary>编程式入口：插件在 Register 里调用。</summary>
    internal static void Add(string plugin, PluginPageDescriptor? page)
    {
        if (page is null)
        {
            AddError(plugin, "", "RegisterPage 收到 null 声明");
            return;
        }

        var kind = NormalizeKind(page.Kind);
        string? error = ValidateKey(page.Key);
        if (string.IsNullOrWhiteSpace(page.Title)) error ??= "title 不能为空";
        if (kind.Length == 0) error ??= $"kind 不支持：{page.Kind}（可用 table / form / steps）";

        AddCore(plugin, page.Key ?? "", page.Title ?? "", kind, page.Order, page.Icon ?? "",
            NullIfEmpty(page.Rpc), NullIfEmpty(page.SubmitRpc),
            page.Columns?.DeepClone() as JsonArray,
            page.Fields?.DeepClone() as JsonArray,
            page.Steps?.DeepClone() as JsonArray,
            page.Config?.DeepClone() as JsonObject,
            error);
    }

    /// <summary>声明式入口：从 plugin.json 的 pages 数组读。</summary>
    internal static void AddFromManifest(string plugin, JsonArray? array)
    {
        if (array is null) return;
        foreach (var node in array)
        {
            if (node is not JsonObject o)
            {
                AddError(plugin, "", "pages 的每一项必须是对象");
                continue;
            }
            try
            {
                var kind = NormalizeKind(Str(o, "kind"));
                var error = ValidateKey(Str(o, "key") ?? "");
                if (string.IsNullOrWhiteSpace(Str(o, "title"))) error ??= "title 不能为空";
                if (kind.Length == 0) error ??= $"kind 不支持：{Str(o, "kind")}（可用 table / form / steps）";

                AddCore(plugin, Str(o, "key") ?? "", Str(o, "title") ?? "", kind, Int(o, "order"),
                    Str(o, "icon") ?? "", NullIfEmpty(Str(o, "rpc")), NullIfEmpty(Str(o, "submitRpc")),
                    CloneArray(o["columns"]), CloneArray(o["fields"]), CloneArray(o["steps"]),
                    CloneObject(o["config"]), error);
            }
            catch (Exception e)
            {
                AddError(plugin, Str(o, "key") ?? "", "pages 项解析失败：" + e.Message);
            }
        }
    }

    internal static void AddManifestError(string plugin, string message) => AddError(plugin, "", message);

    private static void AddError(string plugin, string key, string message)
        => AddCore(plugin, key, key, "unknown", 0, "", null, null, null, null, null, null, message);

    private static void AddCore(string plugin, string key, string title, string kind, int order,
        string icon, string? rpc, string? submitRpc, JsonArray? columns, JsonArray? fields,
        JsonArray? steps, JsonObject? config, string? error)
    {
        var safeKey = key.Length > 0 ? key : "invalid-" + (Pages.Count + 1);
        var id = "plugin." + Sanitize(plugin) + "." + Sanitize(safeKey);
        lock (Gate)
        {
            if (error is not null)
            {
                Pages.Add(new PluginPageViewDto(id, plugin, key, title, "unknown", order, icon,
                    rpc, submitRpc, columns, fields, steps, config, error));
                Errors.Add($"{plugin}/{safeKey}: {error}");
                return;
            }
            if (!Keys.Add(key))
            {
                var msg = $"页面 key 重复：{key}";
                Pages.Add(new PluginPageViewDto(id, plugin, key, title, kind, order, icon,
                    rpc, submitRpc, columns, fields, steps, config, msg));
                Errors.Add($"{plugin}/{key}: {msg}");
                return;
            }
            Pages.Add(new PluginPageViewDto(id, plugin, key, title, kind, order, icon,
                rpc, submitRpc, columns, fields, steps, config, ""));
        }
    }

    private static string? ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "key 不能为空";
        if (key.Length > 64) return "key 太长（最多 64 字符）";
        if (!key.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'))
            return "key 只能包含字母、数字、_、-";
        if (Reserved.Contains(key)) return $"key 与内置页面冲突：{key}";
        return null;
    }

    /// <summary>空串按默认 table 处理；未知 kind 返回空串，交给 AddCore 记成错误页。</summary>
    private static string NormalizeKind(string? kind)
    {
        var k = string.IsNullOrWhiteSpace(kind) ? "table" : kind.Trim().ToLowerInvariant();
        return k is "table" or "form" or "steps" ? k : "";
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string Sanitize(string s)
    {
        var chars = s.Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_').ToArray();
        return chars.Length == 0 ? "plugin" : new string(chars);
    }

    private static string? Str(JsonObject o, string name)
        => o.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s)
            ? s : null;

    private static int Int(JsonObject o, string name)
        => o.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue<int>(out var i)
            ? i : 0;

    private static JsonArray? CloneArray(JsonNode? node) => node is JsonArray a ? a.DeepClone() as JsonArray : null;
    private static JsonObject? CloneObject(JsonNode? node) => node is JsonObject o ? o.DeepClone() as JsonObject : null;
}
