using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>「所属菜单」下拉选项：空 id 表示一级菜单。</summary>
public sealed record MenuParentChoice(string Id, string Label);

/// <summary>菜单设置列表的一行：页面或二级菜单分组。</summary>
public sealed partial class MenuSettingRow : ObservableObject
{
    public string RowId { get; init; } = "";
    public bool IsGroup { get; init; }
    public string PageKey { get; init; } = "";
    public string GroupId { get; init; } = "";
    public string DefaultTitle { get; init; } = "";
    public string IconPath { get; init; } = "";
    public int ChildCount { get; init; }
    public IReadOnlyList<MenuParentChoice> ParentChoices { get; init; } = Array.Empty<MenuParentChoice>();

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _parentId = "";
    [ObservableProperty] private bool _visible = true;

    internal Action<MenuSettingRow>? ParentChanged;

    public bool IsPage => !IsGroup;
    public bool CanHide => !IsGroup && !MenuSettingsService.Fixed(PageKey);
    public bool IsFixedSettings => !IsGroup && MenuSettingsService.Fixed(PageKey);
    public bool IsChild => !IsGroup && ParentId.Length > 0;
    public Thickness RowMargin => IsGroup || !IsChild ? new Thickness(0) : new Thickness(26, 0, 0, 0);
    public string Watermark => IsGroup ? "二级菜单名称" : DefaultTitle;
    public string KindText => IsGroup ? "二级菜单" : IsChild ? "二级页面" : "一级页面";
    public string ChildCountText => IsGroup ? (ChildCount == 0 ? "空分组" : $"{ChildCount} 个页面") : "";
    public Geometry RowIcon => StreamGeometry.Parse(IsGroup ? Icons.Folder : IconPath);

    partial void OnParentIdChanged(string value)
    {
        var normalized = value ?? "";
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            ParentId = normalized;
            return;
        }
        OnPropertyChanged(nameof(IsChild));
        OnPropertyChanged(nameof(RowMargin));
        OnPropertyChanged(nameof(KindText));
        ParentChanged?.Invoke(this);
    }
}

public partial class AboutPageViewModel
{
    public ObservableCollection<MenuSettingRow> MenuRows { get; } = new();

    [ObservableProperty] private IReadOnlyList<MenuParentChoice> _menuParentChoices = Array.Empty<MenuParentChoice>();
    [ObservableProperty] private MenuSettingRow? _selectedMenuRow;
    [ObservableProperty] private string _menuSummaryText = "";
    [ObservableProperty] private string _menuSettingsStatus = "";
    [ObservableProperty] private bool _menuSettingsError;

    private MenuLayoutData _menuLayout = new();
    private bool _buildingMenuRows;
    private MenuSettingRow? _pendingMovedRow;
    private bool _parentChangeQueued;

    /// <summary>载入当前保存的菜单布局（About 页面加载/刷新时调用）。</summary>
    internal void LoadMenuSettings()
    {
        BindMenuLayout(MenuSettingsService.Load());
        MenuSettingsError = false;
        MenuSettingsStatus = "修改后点击「保存菜单设置」立即生效；页面名称留空则使用默认名称";
    }

    private void BindMenuLayout(MenuLayoutData layout)
    {
        _menuLayout = new MenuLayoutData
        {
            Version = 1,
            Groups = layout.Groups.Select(g => new MenuGroupData { Id = g.Id, Title = g.Title, Order = g.Order }).ToList(),
            Items = layout.Items.Select(i => new MenuPageData
            {
                Key = i.Key, Title = i.Title, Parent = i.Parent, Hidden = i.Hidden, Order = i.Order
            }).ToList()
        };
        RebuildMenuRows();
    }

    private void RebuildMenuRows(string? keepRowId = null)
    {
        _buildingMenuRows = true;
        try
        {
            MenuRows.Clear();
            var descriptors = PageCatalog.TopMenuPages;
            var byKey = descriptors.ToDictionary(d => d.Key, StringComparer.Ordinal);

            // 每次重建都换一份新列表，避免旧 ComboBox 仍在布局时被原地清空导致面板错位。
            var choices = new List<MenuParentChoice> { new("", "一级菜单") };
            foreach (var group in _menuLayout.Groups.OrderBy(g => g.Order))
                choices.Add(new MenuParentChoice(group.Id, "二级菜单 · " + MenuSettingsService.EffectiveGroupTitle(group)));
            MenuParentChoices = choices;

            var top = new List<(int Order, int Kind, int Tie, MenuGroupData? Group, MenuPageData? Page)>();
            for (var i = 0; i < _menuLayout.Groups.Count; i++)
            {
                var group = _menuLayout.Groups[i];
                top.Add((group.Order, 1, i, group, null));
            }
            foreach (var item in _menuLayout.Items.Where(i => i.Parent.Length == 0))
                top.Add((item.Order, 0, byKey.TryGetValue(item.Key, out var d) ? d.Order : 0, null, item));

            foreach (var entry in top.OrderBy(t => t.Order).ThenBy(t => t.Kind).ThenBy(t => t.Tie))
            {
                if (entry.Group is { } group)
                {
                    var children = _menuLayout.Items
                        .Where(i => i.Parent == group.Id)
                        .OrderBy(i => i.Order)
                        .ThenBy(i => byKey.TryGetValue(i.Key, out var d) ? d.Order : 0)
                        .ThenBy(i => i.Key, StringComparer.Ordinal)
                        .ToList();
                    var groupRow = new MenuSettingRow
                    {
                        RowId = "group:" + group.Id,
                        IsGroup = true,
                        GroupId = group.Id,
                        Title = group.Title,
                        ChildCount = children.Count,
                        ParentChoices = MenuParentChoices
                    };
                    MenuRows.Add(groupRow);
                    foreach (var child in children)
                        AddPageRow(child, group.Id, byKey);
                }
                else if (entry.Page is { } page)
                {
                    AddPageRow(page, "", byKey);
                }
            }

            UpdateMenuSummary();
            SelectedMenuRow = keepRowId is null
                ? null
                : MenuRows.FirstOrDefault(r => r.RowId == keepRowId);
        }
        finally
        {
            _buildingMenuRows = false;
        }
    }

    private void AddPageRow(MenuPageData page, string parentId, Dictionary<string, PageDescriptor> byKey)
    {
        if (!byKey.TryGetValue(page.Key, out var descriptor)) return;
        var row = new MenuSettingRow
        {
            RowId = "page:" + page.Key,
            IsGroup = false,
            PageKey = page.Key,
            DefaultTitle = descriptor.Title,
            IconPath = descriptor.IconPath,
            Title = page.Title,
            ParentId = parentId,
            Visible = page.Key == MenuSettingsService.SettingsPageKey || !page.Hidden,
            ParentChoices = MenuParentChoices
        };
        row.ParentChanged = OnMenuRowParentChanged;
        MenuRows.Add(row);
    }

    private void UpdateMenuSummary()
    {
        var visible = _menuLayout.Items.Count(i => i.Key == MenuSettingsService.SettingsPageKey || !i.Hidden);
        var hidden = _menuLayout.Items.Count - visible;
        var groupIds = _menuLayout.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var activeGroups = _menuLayout.Items
            .Where(i => i.Parent.Length > 0 && groupIds.Contains(i.Parent) && (i.Key == MenuSettingsService.SettingsPageKey || !i.Hidden))
            .Select(i => i.Parent)
            .Distinct()
            .Count();
        MenuSummaryText = $"{visible} 个显示页面 · {activeGroups} 个二级菜单 · {hidden} 个隐藏页面";
    }

    private void OnMenuRowParentChanged(MenuSettingRow row)
    {
        if (_buildingMenuRows || row.IsGroup) return;
        _pendingMovedRow ??= row;
        if (_parentChangeQueued) return;
        _parentChangeQueued = true;
        // 下拉框绑定初始化和布局过程中也可能回写 ParentId；延后到布局结束再重建列表，
        // 避免在 ItemsControl/StackPanel 量测时清空集合导致越界。
        Dispatcher.UIThread.Post(ApplyPendingMenuParentChange, DispatcherPriority.Background);
    }

    private void ApplyPendingMenuParentChange()
    {
        _parentChangeQueued = false;
        var moved = _pendingMovedRow;
        _pendingMovedRow = null;
        if (_buildingMenuRows || moved is null) return;
        var changed = MenuRows.Any(r => !r.IsGroup && !string.Equals(
            _menuLayout.Items.FirstOrDefault(i => i.Key == r.PageKey)?.Parent ?? "",
            r.ParentId ?? "", StringComparison.Ordinal));
        if (!changed) return;
        var layout = CaptureMenuLayout(moved, moved.ParentId ?? "");
        _menuLayout = layout;
        RebuildMenuRows(moved.RowId);
        MenuSettingsError = false;
        MenuSettingsStatus = "已调整所属菜单，保存后生效";
    }

    /// <summary>
    /// 把列表当前编辑内容收集成布局数据。movedRow 不为空时用 movedParent 覆盖它的归属，
    /// 并把它放到目标分组的末尾或一级菜单末尾（拖入/移出时顺序规则统一）。
    /// </summary>
    private MenuLayoutData CaptureMenuLayout(MenuSettingRow? movedRow = null, string? movedParent = null)
    {
        var layout = new MenuLayoutData { Version = 1 };
        var descriptors = PageCatalog.TopMenuPages.ToDictionary(d => d.Key, StringComparer.Ordinal);
        var rows = MenuRows.ToList();
        var groupIds = rows.Where(r => r.IsGroup).Select(r => r.GroupId).ToHashSet(StringComparer.Ordinal);

        string EffectiveParent(MenuSettingRow row)
        {
            if (row.IsGroup) return "";
            var parent = ReferenceEquals(row, movedRow) ? movedParent ?? "" : row.ParentId;
            return parent.Length > 0 && groupIds.Contains(parent) ? parent : "";
        }

        MenuPageData ToPage(MenuSettingRow row, string parent, int order) => new()
        {
            Key = row.PageKey,
            Title = row.Title.Trim(),
            Parent = parent,
            Hidden = row.CanHide && !row.Visible,
            Order = order
        };

        var topOrder = 10;
        foreach (var row in rows)
        {
            if (row.IsGroup)
            {
                layout.Groups.Add(new MenuGroupData
                {
                    Id = row.GroupId,
                    Title = row.Title.Trim(),
                    Order = topOrder
                });
                topOrder += 10;
            }
            else if (EffectiveParent(row).Length == 0)
            {
                layout.Items.Add(ToPage(row, "", topOrder));
                topOrder += 10;
            }
        }

        foreach (var group in layout.Groups)
        {
            var children = rows
                .Where(r => !r.IsGroup && EffectiveParent(r) == group.Id)
                .OrderBy(r => ReferenceEquals(r, movedRow) ? 1 : 0) // 新移入的页面排到该组末尾
                .ToList();
            var childOrder = 10;
            foreach (var child in children)
            {
                layout.Items.Add(ToPage(child, group.Id, childOrder));
                childOrder += 10;
            }
        }

        // 理论上所有页面行都在上面出现一次；兜底补回未登记的页面，避免任何页面意外消失。
        foreach (var row in rows.Where(r => !r.IsGroup))
            if (layout.Items.All(i => i.Key != row.PageKey))
                layout.Items.Add(ToPage(row, "", topOrder++));

        return layout;
    }

    private string? ValidateMenuLayout(MenuLayoutData layout)
    {
        var titles = PageCatalog.TopMenuPages.ToDictionary(
            d => d.Key,
            d => MenuSettingsService.EffectivePageTitle(layout.Items.FirstOrDefault(i => i.Key == d.Key), d),
            StringComparer.Ordinal);

        // 分组名称与一级页面名称
        var topNames = new List<(string Name, string What)>();
        foreach (var group in layout.Groups)
        {
            if (group.Title.Length == 0) return $"请填写二级菜单名称（第 {layout.Groups.IndexOf(group) + 1} 个分组）";
            if (group.Title.Length > MenuSettingsService.MaxTitleLength)
                return $"二级菜单名称最多 {MenuSettingsService.MaxTitleLength} 个字：{group.Title}";
            topNames.Add((group.Title, "二级菜单"));
        }
        if (layout.Groups.Count > MenuSettingsService.MaxGroups)
            return $"二级菜单最多 {MenuSettingsService.MaxGroups} 个";

        foreach (var item in layout.Items)
        {
            var title = titles[item.Key];
            if (title.Length > MenuSettingsService.MaxTitleLength)
                return $"菜单名称最多 {MenuSettingsService.MaxTitleLength} 个字：{title}";
            if (item.Parent.Length == 0)
                topNames.Add((title, "一级页面"));
        }
        var duplicateTop = topNames
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateTop is not null)
            return $"同一级菜单名称不能重复：{duplicateTop.Key}";

        foreach (var group in layout.Groups)
        {
            var siblings = layout.Items.Where(i => i.Parent == group.Id).Select(i => titles[i.Key]).ToList();
            var duplicate = siblings
                .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
                return $"二级菜单「{group.Title}」内名称不能重复：{duplicate.Key}";
        }
        return null;
    }

    private void SetMenuStatus(string message, bool error = false)
    {
        MenuSettingsStatus = message;
        MenuSettingsError = error;
    }

    [RelayCommand]
    private void AddMenuGroup()
    {
        if (_menuLayout.Groups.Count >= MenuSettingsService.MaxGroups)
        {
            SetMenuStatus($"二级菜单最多 {MenuSettingsService.MaxGroups} 个", error: true);
            return;
        }
        var layout = CaptureMenuLayout();
        var usedTitles = layout.Groups.Select(g => g.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var title = "新分组";
        for (var n = 2; usedTitles.Contains(title); n++) title = $"新分组 {n}";
        var topMaxOrder = layout.Groups.Select(g => g.Order)
            .Concat(layout.Items.Where(i => i.Parent.Length == 0).Select(i => i.Order))
            .DefaultIfEmpty(0).Max();
        var id = "group-" + Guid.NewGuid().ToString("N")[..8];
        layout.Groups.Add(new MenuGroupData { Id = id, Title = title, Order = topMaxOrder + 10 });
        _menuLayout = layout;
        RebuildMenuRows("group:" + id);
        SetMenuStatus($"已新建二级菜单「{title}」，把页面「所属菜单」改为它即可归入；保存后生效");
    }

    [RelayCommand]
    private void DeleteMenuGroup(MenuSettingRow? row)
    {
        if (row is null || !row.IsGroup) return;
        var layout = CaptureMenuLayout();
        var target = layout.Groups.FirstOrDefault(g => g.Id == row.GroupId);
        if (target is null) return;
        var topMaxOrder = layout.Groups.Select(g => g.Order)
            .Concat(layout.Items.Where(i => i.Parent.Length == 0).Select(i => i.Order))
            .DefaultIfEmpty(0).Max();
        layout.Groups.Remove(target);
        foreach (var item in layout.Items.Where(i => i.Parent == target.Id).OrderBy(i => i.Order))
        {
            item.Parent = "";
            topMaxOrder += 10;
            item.Order = topMaxOrder;
        }
        _menuLayout = layout;
        RebuildMenuRows();
        SetMenuStatus($"已删除二级菜单「{target.Title}」，组内页面已移回一级菜单；保存后生效");
    }

    [RelayCommand]
    private void MoveMenuRowUp(MenuSettingRow? row) => MoveMenuRow(row, -1);

    [RelayCommand]
    private void MoveMenuRowDown(MenuSettingRow? row) => MoveMenuRow(row, 1);

    private void MoveMenuRow(MenuSettingRow? row, int delta)
    {
        if (row is null) return;
        var layout = CaptureMenuLayout();
        var descriptors = PageCatalog.TopMenuPages.ToDictionary(d => d.Key, StringComparer.Ordinal);

        if (row.IsGroup)
        {
            // 一级节点包含分组和未分组页面，必须在同一列表里判断“上移/下移”是否到边界。
            if (!MoveTopLevel(layout, delta, row.GroupId, null))
            {
                SetMenuStatus(delta < 0 ? "已经在顶部菜单的最前面" : "已经在顶部菜单的最后面");
                return;
            }
        }
        else if (row.ParentId.Length == 0)
        {
            if (!MoveTopLevel(layout, delta, null, row.PageKey))
            {
                SetMenuStatus(delta < 0 ? "已经在顶部菜单的最前面" : "已经在顶部菜单的最后面");
                return;
            }
        }
        else
        {
            var siblings = layout.Items
                .Where(i => i.Parent == row.ParentId)
                .OrderBy(i => i.Order)
                .ThenBy(i => descriptors.TryGetValue(i.Key, out var d) ? d.Order : 0)
                .ToList();
            var index = siblings.FindIndex(i => i.Key == row.PageKey);
            var other = index + delta;
            if (index < 0 || other < 0 || other >= siblings.Count)
            {
                SetMenuStatus(delta < 0 ? "已经在当前二级菜单的最前面" : "已经在当前二级菜单的最后面");
                return;
            }
            (siblings[index].Order, siblings[other].Order) = (siblings[other].Order, siblings[index].Order);
        }

        _menuLayout = layout;
        RebuildMenuRows(row.RowId);
        SetMenuStatus("已调整顺序，保存后生效");
    }

    private static bool MoveTopLevel(MenuLayoutData layout, int delta, string? groupId, string? pageKey)
    {
        var nodes = new List<(int Order, int Kind, int Tie, Action<int> SetOrder, Func<bool> IsTarget)>();
        for (var i = 0; i < layout.Groups.Count; i++)
        {
            var group = layout.Groups[i];
            var captured = group;
            nodes.Add((group.Order, 1, i, order => captured.Order = order, () => captured.Id == groupId));
        }
        foreach (var item in layout.Items.Where(i => i.Parent.Length == 0))
        {
            var captured = item;
            var tie = PageCatalog.Find(captured.Key)?.Order ?? 0;
            nodes.Add((item.Order, 0, tie, order => captured.Order = order, () => captured.Key == pageKey));
        }
        var ordered = nodes.OrderBy(n => n.Order).ThenBy(n => n.Kind).ThenBy(n => n.Tie).ToList();
        var index = ordered.FindIndex(n => n.IsTarget());
        var other = index + delta;
        if (index < 0 || other < 0 || other >= ordered.Count) return false;
        var (a, b) = (ordered[index], ordered[other]);
        a.SetOrder(b.Order);
        b.SetOrder(a.Order);
        return true;
    }

    [RelayCommand]
    private void ResetMenuRowTitle(MenuSettingRow? row)
    {
        if (row is null) return;
        row.Title = row.IsGroup ? "新分组" : "";
        SetMenuStatus(row.IsGroup ? "已恢复默认分组名称，保存后生效" : $"已恢复默认名称「{row.DefaultTitle}」，保存后生效");
    }

    [RelayCommand]
    private void ResetMenuDefaults()
    {
        _menuLayout = MenuSettingsService.DefaultEditable();
        RebuildMenuRows();
        SetMenuStatus("已填入默认菜单（一级平铺、默认名称、全部显示），点击「保存菜单设置」后生效");
    }

    [RelayCommand]
    private void ReloadMenuSettings()
    {
        BindMenuLayout(MenuSettingsService.LoadSaved());
        SetMenuStatus("已撤销未保存的修改");
    }

    [RelayCommand]
    private void SaveMenuSettings()
    {
        var layout = CaptureMenuLayout();
        var error = ValidateMenuLayout(layout);
        if (error is not null)
        {
            SetMenuStatus(error, error: true);
            return;
        }
        try
        {
            var saved = MenuSettingsService.Save(layout);
            BindMenuLayout(saved);
            SetMenuStatus("菜单设置已保存并立即生效");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetMenuStatus("保存失败：" + e.Message, error: true);
        }
    }
}