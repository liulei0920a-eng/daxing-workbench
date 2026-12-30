using System.Text.Json.Nodes;
using DxCore.Modules;

namespace DxCore.Gallery;

/// <summary>
/// gallery 配置节的读写。只碰配置本身：
///   * roots —— 被管理的文件夹（只登记路径，不接管文件）；
///   * notes —— 图片路径 → 备注，重命名 / 删除时要跟着挪或清；
///   * ui    —— 缩略图边长这类界面偏好；
///   * ai    —— 修图用的模型与输出尺寸。
///
/// 磁盘扫描在 <see cref="GalleryScan"/>，单文件操作在 <see cref="GalleryFileOps"/>；
/// 这里只管「读出来、改内存、落盘」。
/// </summary>
internal sealed class GalleryConfig
{
    private readonly IConfigStore _store;

    public GalleryConfig(IConfigStore store) => _store = store;

    /// <summary>gallery.get 的视图。image_models 取自 AI 的模型缓存，只留可出图的。</summary>
    public JsonObject View()
    {
        var cfg = _store.Load();
        var gal = Gal(cfg);

        var roots = new JsonArray();
        foreach (var r in RootsOf(gal))
        {
            var p = r;
            roots.Add(new JsonObject
            {
                ["path"] = p,
                ["name"] = GalleryScan.DirName(p),
                ["exists"] = Directory.Exists(p),
            });
        }

        var ai = gal["ai"] as JsonObject ?? new JsonObject();
        return new JsonObject
        {
            ["roots"] = roots,
            ["notes_count"] = (gal["notes"] as JsonObject)?.Count ?? 0,
            ["ai"] = new JsonObject
            {
                ["model"] = ai["model"]?.GetValue<string>() ?? "",
                ["size"] = ai["size"]?.GetValue<string>() ?? "800x800",
            },
            ["ui"] = MergeUi(gal["ui"] as JsonObject),
            ["image_models"] = ImageModels(cfg),
            ["ai_key_set"] = !string.IsNullOrEmpty((cfg["ai"] as JsonObject)?["key"]?.GetValue<string>()),
        };
    }

    public Dictionary<string, string> Notes() => NotesOf(_store.Load());

    /// <summary>写备注。text 为空等于清空这条。</summary>
    public JsonObject SetNote(string path, string text)
    {
        var notes = Notes();
        if (text.Length > 0) notes[path] = text;
        else notes.Remove(path);

        SaveNotes(notes);
        Store.Log($"[产品图] 备注：{Path.GetFileName(path)} → {(text.Length > 0 ? text : "（清空）")}");
        return new JsonObject { ["ok"] = true, ["note"] = text, ["notes_count"] = notes.Count };
    }

    /// <summary>文件改名后把备注挪到新键上；没有备注就什么都不做。</summary>
    public void MoveNote(string from, string to)
    {
        var notes = Notes();
        if (!notes.TryGetValue(from, out var old)) return;
        notes.Remove(from);
        notes[to] = old;
        SaveNotes(notes);
    }

    /// <summary>文件被删掉后清掉对应备注。一条都没命中就不写盘。</summary>
    public void DropNotes(IEnumerable<string> paths)
    {
        var notes = Notes();
        var changed = false;
        foreach (var p in paths)
            if (notes.Remove(p)) changed = true;
        if (changed) SaveNotes(notes);
    }

    /// <summary>界面偏好：thumb 为 null 表示不改，落盘前 clamp 到 80~360。</summary>
    public JsonObject SetThumb(double? thumb)
    {
        var ui = MergeUi(Gal(_store.Load())["ui"] as JsonObject);
        if (thumb is { } raw) ui["thumb"] = Math.Clamp((int)raw, 80, 360);

        Save(new JsonObject { ["ui"] = ui });
        // ui 已经挂到 patch 上，回给前端要另给一份（JsonNode 不能有两个父节点）
        return new JsonObject { ["ui"] = ui.DeepClone() };
    }

    /// <summary>AI 修图设置。model / size 传 null 表示这次不改；size 传空串回落 800x800。</summary>
    public JsonObject SetAi(string? model, string? size)
    {
        var gal = Gal(_store.Load());
        // 必须克隆：gal 里的节点已有父节点，不能再挂到 patch 上
        var ai = (gal["ai"] as JsonObject)?.DeepClone().AsObject() ?? new JsonObject();
        if (model is not null) ai["model"] = model;
        if (size is not null) ai["size"] = size.Length > 0 ? size : "800x800";

        Save(new JsonObject { ["ai"] = ai });
        var name = ai["model"]?.GetValue<string>() ?? "";
        Store.Log($"[产品图] AI 修图设置：模型 {(name.Length > 0 ? name : "（未设置）")}，尺寸 {ai["size"]}");
        return new JsonObject { ["ai"] = ai.DeepClone() };
    }

    // ------------------------------------------------------------ 内部

    private static JsonObject Gal(JsonObject cfg) => cfg["gallery"] as JsonObject ?? new JsonObject();

    private static List<string> RootsOf(JsonObject gal)
    {
        var list = new List<string>();
        if (gal["roots"] is JsonArray arr)
            foreach (var x in arr)
            {
                var s = x?.GetValue<string>() ?? "";
                if (s.Length > 0) list.Add(s);
            }
        return list;
    }

    private static Dictionary<string, string> NotesOf(JsonObject cfg)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Gal(cfg)["notes"] is JsonObject notes)
            foreach (var kv in notes)
            {
                var v = kv.Value?.GetValue<string>() ?? "";
                if (v.Length > 0) map[kv.Key] = v;
            }
        return map;
    }

    private static JsonObject MergeUi(JsonObject? ui)
    {
        var def = new JsonObject { ["thumb"] = 128 };
        if (ui is null) return def;
        foreach (var kv in ui) def[kv.Key] = kv.Value?.DeepClone();
        return def;
    }

    /// <summary>可出图的模型名：kind=image 且不是纯对话模型，去重保序。</summary>
    private static JsonArray ImageModels(JsonObject cfg)
    {
        var outArr = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if ((cfg["ai"] as JsonObject)?["models_cache"] is not JsonArray cache) return outArr;
        foreach (var m in cache)
        {
            if (m is not JsonObject mo) continue;
            var name = mo["name"]?.GetValue<string>();
            var kind = mo["kind"]?.GetValue<string>() ?? "";
            var chatOnly = mo["chat_only"]?.GetValue<bool>() ?? false;
            if (string.IsNullOrEmpty(name) || kind != "image" || chatOnly) continue;
            if (seen.Add(name)) outArr.Add(name);
        }
        return outArr;
    }

    private void SaveNotes(Dictionary<string, string> notes)
    {
        var obj = new JsonObject();
        foreach (var kv in notes) obj[kv.Key] = kv.Value;
        Save(new JsonObject { ["notes"] = obj });
    }

    private void Save(JsonObject patch)
    {
        _store.Update(cfg =>
        {
            cfg["gallery"] = Store.Merge(Gal(cfg), patch);
        });
    }
}
