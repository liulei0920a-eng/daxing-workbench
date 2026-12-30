using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Gallery;

public sealed record GalleryWorkspace(string Id, string Name, IReadOnlyList<string> Paths);
public sealed record GalleryWorkspaceList(IReadOnlyList<GalleryWorkspace> Workspaces);
public sealed record GalleryWorkspaceSaveRequest(string Name, string[] Paths, string? WorkspaceId = null);
public sealed record GalleryWorkspaceMoveRequest(string WorkspaceId, int Direction);
public sealed record GalleryWorkspaceRequest(string WorkspaceId);
public sealed record GalleryTreeRequest(string? WorkspaceId = null);

internal sealed class GalleryWorkspaces(IConfigStore store)
{
    private const string LegacyId = "default";
    private const string LegacyName = "默认工作区";
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public GalleryWorkspaceList List() => new(Read(store.Load()["gallery"] as JsonObject));

    public List<string> Paths(string? id)
    {
        var items = List().Workspaces;
        if (string.IsNullOrEmpty(id))
            return items.FirstOrDefault(item => item.Id == LegacyId)?.Paths.ToList() ?? [];
        return items[Find(items, id)].Paths.ToList();
    }

    public GalleryWorkspace Save(GalleryWorkspaceSaveRequest request)
    {
        var name = request.Name.Trim();
        if (name.Length == 0 || name.Length > 80)
            throw RpcException.Invalid("请输入 1–80 个字符的工作区名称");
        var paths = request.Paths.Select(NormalizePath).Distinct(PathComparer).ToArray();
        var item = new GalleryWorkspace(request.WorkspaceId ?? Guid.NewGuid().ToString("N"), name, paths);
        Update(items =>
        {
            if (request.WorkspaceId is null) items.Add(item);
            else items[Find(items, item.Id)] = item;
        });
        return item;
    }

    public GalleryWorkspaceList Delete(string id) => Update(items => items.RemoveAt(Find(items, id)));

    public GalleryWorkspaceList Move(string id, int direction)
    {
        if (direction is not (-1 or 1)) throw RpcException.Invalid("排序方向应为 -1 或 1");
        return Update(items =>
        {
            var from = Find(items, id);
            var to = from + direction;
            if (to >= 0 && to < items.Count) (items[from], items[to]) = (items[to], items[from]);
        });
    }

    public bool AddPath(string? id, string path)
    {
        path = NormalizePath(path);
        if (!Directory.Exists(path)) throw RpcException.Invalid($"不是文件夹：{path}");
        var added = false;
        Update(items =>
        {
            if (string.IsNullOrEmpty(id) && items.All(item => item.Id != LegacyId))
                items.Insert(0, new(LegacyId, LegacyName, []));
            var index = Find(items, string.IsNullOrEmpty(id) ? LegacyId : id);
            var item = items[index];
            if (item.Paths.Contains(path, PathComparer)) return;
            items[index] = item with { Paths = [.. item.Paths, path] };
            added = true;
        });
        return added;
    }

    public IReadOnlyList<string> RemovePath(string? id, string path)
    {
        IReadOnlyList<string> remaining = [];
        Update(items =>
        {
            if (string.IsNullOrEmpty(id) && items.All(item => item.Id != LegacyId)) return;
            var index = Find(items, string.IsNullOrEmpty(id) ? LegacyId : id);
            var item = items[index];
            remaining = item.Paths.Where(value => !PathComparer.Equals(value, path)).ToArray();
            items[index] = item with { Paths = remaining };
        });
        return remaining;
    }

    private GalleryWorkspaceList Update(Action<List<GalleryWorkspace>> change)
    {
        List<GalleryWorkspace> items = [];
        store.Update(cfg =>
        {
            if (cfg["gallery"] is not JsonObject gallery) cfg["gallery"] = gallery = new JsonObject();
            items = Read(gallery);
            change(items);
            gallery["workspaces"] = JsonSerializer.SerializeToNode(items, RpcMap.Out);
            // Keep the old roots field and unscoped RPC calls compatible with older clients.
            gallery["roots"] = JsonSerializer.SerializeToNode(
                items.FirstOrDefault(item => item.Id == LegacyId)?.Paths ?? []);
        });
        return new(items);
    }

    private static List<GalleryWorkspace> Read(JsonObject? gallery)
    {
        var items = new List<GalleryWorkspace>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (gallery?["workspaces"] is JsonArray saved)
            foreach (var entry in saved.OfType<JsonObject>())
            {
                var id = ReadString(entry["id"]);
                var name = ReadString(entry["name"]);
                if (id.Length > 0 && name.Length > 0 && ids.Add(id))
                    items.Add(new(id, name, ReadPaths(entry["paths"])));
            }
        var legacy = ReadPaths(gallery?["roots"]);
        var legacyIndex = items.FindIndex(item => item.Id == LegacyId);
        if (legacyIndex >= 0 && gallery?["roots"] is JsonArray)
            items[legacyIndex] = items[legacyIndex] with { Paths = legacy };
        else if (legacyIndex < 0 && legacy.Count > 0)
            items.Insert(0, new(LegacyId, LegacyName, legacy));
        return items;
    }

    private static int Find(IReadOnlyList<GalleryWorkspace> items, string id)
    {
        for (var i = 0; i < items.Count; i++)
            if (items[i].Id == id) return i;
        throw RpcException.NotFound("工作区");
    }

    private static string ReadString(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private static List<string> ReadPaths(JsonNode? node)
        => node is JsonArray paths
            ? paths.Select(ReadString).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(PathComparer).ToList()
            : [];

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path.Trim()))
            throw RpcException.Invalid("请输入完整的文件夹路径");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
    }
}
