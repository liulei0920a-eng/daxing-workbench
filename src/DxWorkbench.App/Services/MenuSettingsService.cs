using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DailyCheckin.Shared;

namespace DxWorkbench.App.Services;

/// <summary>菜单设置持久化结构（ui_menu.json）。</summary>
public sealed class MenuLayoutData
{
    public int Version { get; set; } = 1;
    public List<MenuGroupData> Groups { get; set; } = new();
    public List<MenuPageData> Items { get; set; } = new();
}

public sealed class MenuGroupData
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public int Order { get; set; }
}

public sealed class MenuPageData
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Parent { get; set; } = "";
    public bool Hidden { get; set; }
    public int Order { get; set; }
}

/// <summary>
/// 顶部菜单布局的本机持久化：仅管理四个基础入口，支持重命名、二级菜单分组、自定义顺序。
/// 文件保存在数据目录 ui_menu.json；读取时始终与 <see cref="PageCatalog.TopMenuPages"/> 合并，
/// 旧版保存的插件页面入口自动忽略，不会把用户锁在坏布局里。
/// </summary>
public static class MenuSettingsService
{
    public const int MaxTitleLength = 16;
    public const int MaxGroups = 12;
    public const string SettingsPageKey = "update";
    public static bool Fixed(string key)=>PageCatalog.IsTopMenu(key);
    public const string LayoutFileName = "ui_menu.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private static readonly object Sync = new();

    /// <summary>保存或恢复默认后触发；主窗口收到后原位刷新顶部菜单。</summary>
    public static event Action? Changed;

    public static string LayoutPath => Path.Combine(StoragePaths.DataDir(), LayoutFileName);

    public static MenuLayoutData DefaultLayout()
    {
        var data = new MenuLayoutData();
        var order = 10;
        foreach (var descriptor in PageCatalog.TopMenuPages)
        {
            data.Items.Add(new MenuPageData { Key = descriptor.Key, Order = order });
            order += 10;
        }
        return data;
    }

    /// <summary>读取并规范化当前布局；首次运行或文件损坏时回退默认布局。</summary>
    public static MenuLayoutData Load()
    {
        lock (Sync)
        {
            return Normalize(ReadRaw());
        }
    }

    /// <summary>读取上次保存的布局；未保存过返回默认布局（供设置页「撤销修改」）。</summary>
    public static MenuLayoutData LoadSaved() => Load();

    /// <summary>填入默认菜单（不落盘），供设置页「恢复默认」后预览再保存。</summary>
    public static MenuLayoutData DefaultEditable() => Normalize(DefaultLayout());

    /// <summary>规范化并写入 ui_menu.json，随后通知主窗口实时刷新。</summary>
    public static MenuLayoutData Save(MenuLayoutData? data)
    {
        var normalized = Normalize(data);
        lock (Sync)
        {
            var dir = StoragePaths.DataDir();
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, LayoutFileName);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(normalized, JsonOptions), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        Changed?.Invoke();
        return normalized;
    }

    /// <summary>删除自定义布局并通知刷新（恢复默认）。</summary>
    public static void Reset()
    {
        lock (Sync)
        {
            var path = LayoutPath;
            if (File.Exists(path)) File.Delete(path);
        }
        Changed?.Invoke();
    }

    public static string EffectivePageTitle(MenuPageData? setting, PageDescriptor descriptor)
    {
        var custom = CleanTitle(setting?.Title);
        return custom.Length > 0 ? custom : descriptor.Title;
    }

    public static string EffectiveGroupTitle(MenuGroupData group)
    {
        var title = CleanTitle(group.Title);
        return title.Length > 0 ? title : "新分组";
    }

    public static string CleanTitle(string? value)
    {
        var text = (value ?? "").Trim();
        return text.Length > MaxTitleLength ? text[..MaxTitleLength] : text;
    }

    /// <summary>
    /// 将任意草稿与当前页面登记表合并：丢弃未知页面/分组、修正非法归属、
    /// 保留空分组（设置页可见，顶部导航不显示）、强制保留「设置与更新」入口，
    /// 并把一级与各组内顺序统一重排为 10/20/…，避免顺序号冲突。
    /// </summary>
    public static MenuLayoutData Normalize(MenuLayoutData? raw)
    {
        var descriptors = PageCatalog.TopMenuPages;
        var byKey = descriptors.ToDictionary(d => d.Key, StringComparer.Ordinal);
        var result = new MenuLayoutData { Version = 1 };

        var rawGroups = raw?.Groups ?? new List<MenuGroupData>();
        var seenGroups = new HashSet<string>(StringComparer.Ordinal);
        var groupIndex = 0;
        int? maxOrder = null;
        foreach (var rawGroup in rawGroups)
        {
            if (rawGroup is null || result.Groups.Count >= MaxGroups) continue;
            var id = (rawGroup.Id ?? "").Trim();
            if (id.Length == 0 || !seenGroups.Add(id)) continue;
            var title = CleanTitle(rawGroup.Title);
            result.Groups.Add(new MenuGroupData
            {
                Id = id,
                Title = title.Length > 0 ? title : "新分组",
                Order = rawGroup.Order
            });
            maxOrder = Math.Max(maxOrder ?? 0, Math.Max(rawGroup.Order, groupIndex * 10));
            groupIndex++;
        }
        var groupIds = result.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);

        var rawByKey = new Dictionary<string, MenuPageData>(StringComparer.Ordinal);
        foreach (var rawItem in raw?.Items ?? new List<MenuPageData>())
        {
            if (rawItem is null) continue;
            var key = (rawItem.Key ?? "").Trim();
            if (key.Length == 0 || rawByKey.ContainsKey(key)) continue;
            rawByKey[key] = rawItem;
            maxOrder = Math.Max(maxOrder ?? 0, rawItem.Order);
        }

        var itemsByKey = new Dictionary<string, MenuPageData>(StringComparer.Ordinal);
        var newKeys = new List<string>();
        foreach (var descriptor in descriptors)
        {
            if (rawByKey.TryGetValue(descriptor.Key, out var saved))
            {
                var parent = (saved.Parent ?? "").Trim();
                if (!groupIds.Contains(parent)) parent = "";
                itemsByKey[descriptor.Key] = new MenuPageData
                {
                    Key = descriptor.Key,
                    Title = CleanTitle(saved.Title),
                    Parent = parent,
                    Hidden = !Fixed(descriptor.Key) && saved.Hidden,
                    Order = saved.Order
                };
            }
            else
            {
                itemsByKey[descriptor.Key] = new MenuPageData
                {
                    Key = descriptor.Key,
                    Title = "",
                    Parent = "",
                    Hidden = false,
                    Order = 0
                };
                newKeys.Add(descriptor.Key);
            }
        }

        // 新页面（保存后插件新增、或首次使用默认布局）追加到一级菜单末尾。
        var nextOrder = (maxOrder ?? 0) + 10;
        foreach (var key in newKeys)
        {
            if (raw is null || raw.Items.Count == 0)
                itemsByKey[key].Order = byKey[key].Order;
            else
            {
                itemsByKey[key].Order = nextOrder;
                nextOrder += 10;
            }
        }

        // 一级节点：未分组页面 + 分组，统一排序后重排 10/20/…
        var topEntries = new List<(int Order, int Tie, int DefaultOrder, string Key)>();
        foreach (var group in result.Groups)
        {
            var tie = rawGroups.FindIndex(g => g is not null && string.Equals((g.Id ?? "").Trim(), group.Id, StringComparison.Ordinal));
            topEntries.Add((group.Order, 1, tie < 0 ? 0 : tie, "group:" + group.Id));
        }
        foreach (var descriptor in descriptors)
        {
            var item = itemsByKey[descriptor.Key];
            if (item.Parent.Length == 0)
                topEntries.Add((item.Order, 0, descriptor.Order, descriptor.Key));
        }
        var order = 10;
        foreach (var entry in topEntries.OrderBy(e => e.Order).ThenBy(e => e.Tie).ThenBy(e => e.DefaultOrder).ThenBy(e => e.Key, StringComparer.Ordinal))
        {
            if (entry.Key.StartsWith("group:", StringComparison.Ordinal))
                result.Groups.First(g => "group:" + g.Id == entry.Key).Order = order;
            else
                itemsByKey[entry.Key].Order = order;
            order += 10;
        }

        // 分组内页面按保存顺序重排 10/20/…
        foreach (var group in result.Groups)
        {
            var children = descriptors
                .Select(d => itemsByKey[d.Key])
                .Where(i => i.Parent == group.Id)
                .OrderBy(i => i.Order)
                .ThenBy(i => byKey[i.Key].Order)
                .ThenBy(i => i.Key, StringComparer.Ordinal)
                .ToList();
            var childOrder = 10;
            foreach (var child in children)
            {
                child.Order = childOrder;
                childOrder += 10;
            }
        }

        result.Items = descriptors.Select(d => itemsByKey[d.Key]).ToList();
        return result;
    }

    private static MenuLayoutData? ReadRaw()
    {
        var path = LayoutPath;
        if (!File.Exists(path)) return null;
        try
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonSerializer.Deserialize<MenuLayoutData>(text, JsonOptions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }
}