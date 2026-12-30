using Avalonia.Controls;
using Avalonia.Media;

namespace DxWorkbench.App.ViewModels;

/// <summary>导航菜单的一项，图标使用矢量 Path。一级项可以直接是页面，也可以是带二级菜单的分组。</summary>
public sealed class NavItem
{
    public NavItem(string key, string title, string subtitle, PageViewModel page, string iconPath,
        string defaultTitle = "", bool isGroup = false, string groupId = "",
        IReadOnlyList<NavItem>? children = null, MenuFlyout? flyout = null)
    {
        Key = key;
        Title = title;
        Subtitle = subtitle;
        Page = page;
        Icon = StreamGeometry.Parse(iconPath);
        DefaultTitle = defaultTitle.Length > 0 ? defaultTitle : title;
        IsGroup = isGroup;
        GroupId = groupId;
        Children = children ?? Array.Empty<NavItem>();
        Flyout = flyout;
    }

    public string Key { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public PageViewModel Page { get; }
    public Geometry Icon { get; }
    public string DefaultTitle { get; }
    public bool IsGroup { get; }
    public bool HasChildren => Children.Count > 0;
    public string GroupId { get; }
    public IReadOnlyList<NavItem> Children { get; }
    /// <summary>二级菜单弹出层（仅分组有）。</summary>
    public MenuFlyout? Flyout { get; }
}

public sealed class LogEntry
{
    public LogEntry(string text)
    {
        Text = text;
        IsError = LooksLike(text, "错误", "失败", "异常", "Traceback", "Error");
        IsWarn = !IsError && LooksLike(text, "警告", "跳过", "未就绪");
        IsHead = !IsError && !IsWarn && text.StartsWith("===");
    }

    public string Text { get; }

    /// <summary>分级只在这里判断，具体颜色交给主题样式，切换明暗时历史日志也能跟着变。</summary>
    public bool IsError { get; }
    public bool IsWarn { get; }
    public bool IsHead { get; }

    private static bool LooksLike(string text, params string[] words)
    {
        foreach (var w in words)
            if (text.Contains(w, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}