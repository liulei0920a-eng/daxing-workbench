using System.Text.Json;
using DailyCheckin.Shared;

namespace DxWorkbench.App.Services;

// Local presentation preferences only. The installed snapshot remains the authority for access.
internal sealed record ToolLayout(string[] Cards, string[] Pins, string? DefaultOpen = null)
{
    internal static string FilePath => Path.Combine(StoragePaths.DataDir(), "ui_tools.json");

    public static ToolLayout Load()
    {
        try
        {
            if (File.Exists(FilePath) &&
                JsonSerializer.Deserialize<ToolLayout>(File.ReadAllText(FilePath)) is { Cards: not null, Pins: not null } data)
                return new(Clean(data.Cards), Clean(data.Pins), CleanDefault(data.DefaultOpen));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new([], []);
    }

    private static string[] Clean(string[] ids) =>
        ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();

    private static string? CleanDefault(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : id.Trim();

    public void Save()
    {
        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }

    public ToolLayout Toggle(string id) => this with
    {
        Pins = Pins.Contains(id) ? Pins.Where(p => p != id).ToArray() : [.. Pins, id]
    };

    public ToolLayout WithDefaultOpen(string? id) => this with { DefaultOpen = CleanDefault(id) };

    public ToolLayout Move(string from, string to, bool sidebar, IEnumerable<string> visible)
    {
        var items = visible.ToList();
        if (from == to || !items.Contains(from) || !items.Contains(to)) return this;
        var index = items.IndexOf(to);
        items.Remove(from);
        items.Insert(index, from);
        // Leave disabled tools in their original slots, including across a safe-mode start.
        var remaining = new Queue<string>(items);
        var active = items.ToHashSet(StringComparer.Ordinal);
        var order = (sidebar ? Pins : Cards).Select(id => active.Contains(id) ? remaining.Dequeue() : id).ToList();
        order.AddRange(remaining);
        return sidebar ? this with { Pins = order.ToArray() } : this with { Cards = order.ToArray() };
    }
}
