using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class MainWindowViewModel
{
    private ToolLayout _toolLayout = ToolLayout.Load();
    private MarketPageViewModel Workspace => (MarketPageViewModel)_pages["workspace"];

    [ObservableProperty] private ToolCard[] _pinnedTools = [];
    [ObservableProperty] private ToolCard? _activeTool;
    public bool HasPins => PinnedTools.Length != 0;
    public bool ShowShelf => CurrentPage is not null && !PageCatalog.IsTopMenu(PageKeyOf(CurrentPage) ?? "");
    public bool CanPinCurrent => ActiveTool != null;

    private string? PageKeyOf(PageViewModel? page) =>
        page is null ? null : _pages.FirstOrDefault(pair => ReferenceEquals(pair.Value, page)).Key;

    partial void OnCurrentPageChanged(PageViewModel? value) => RefreshShelf();

    private void RefreshShelf()
    {
        var activeId = CurrentPage switch
        {
            ToolPageViewModel tool => tool.Card.Id,
            AboutPageViewModel settings => settings.SettingsIndex switch
            {
                4 => "daxing.business",
                5 => "daxing.release",
                _ => null
            },
            _ => PageKeyOf(CurrentPage) is { Length: > 0 } key ? "daxing." + key : null
        };
        var cards = Workspace.Cards.ToDictionary(c => c.Id);
        ActiveTool = activeId != null ? cards.GetValueOrDefault(activeId) : null;
        PinnedTools = _toolLayout.Pins.Where(cards.ContainsKey)
            .Select(id => cards[id] with { Active = id == activeId }).ToArray();
        OnPropertyChanged(nameof(HasPins));
        OnPropertyChanged(nameof(CanPinCurrent));
        OnPropertyChanged(nameof(ShowShelf));
    }

    private void SaveTools(ToolLayout layout)
    {
        if (ReferenceEquals(layout, _toolLayout)) return;
        try { layout.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = "无法保存插件菜单，请检查数据目录的写入权限。";
            SetStatusBrush("DangerBrush");
            return;
        }
        _toolLayout = layout;
        foreach (var vm in _pages.Values.OfType<MarketPageViewModel>()) vm.SetLayout(layout);
        RefreshShelf();
    }

    internal void TogglePin(string id)
    {
        if (Workspace.Cards.Any(c => c.Id == id)) SaveTools(_toolLayout.Toggle(id));
    }

    internal void SetDefaultOpen(string id)
    {
        var card = Workspace.Cards.FirstOrDefault(c => c.Id == id);
        if (card == null || _toolLayout.DefaultOpen == id) return;
        var before = _toolLayout;
        SaveTools(before.WithDefaultOpen(id));
        if (ReferenceEquals(_toolLayout, before)) return;
        StatusText = $"已设为默认启动页：{card.Name}，下次启动工作台自动打开。";
        SetStatusBrush("SuccessBrush");
    }

    private bool _defaultOpenApplied;

    internal bool OpenDefaultToolOnStartup()
    {
        if (_defaultOpenApplied) return false;
        _defaultOpenApplied = true;
        var id = _toolLayout.DefaultOpen;
        if (string.IsNullOrWhiteSpace(id) || !Workspace.Cards.Any(c => c.Id == id)) return false;
        OpenTool(id);
        return true;
    }

    internal void MoveTool(string from, string to, bool sidebar) =>
        SaveTools(_toolLayout.Move(from, to, sidebar, (sidebar ? PinnedTools : Workspace.Cards).Select(c => c.Id)));

    [RelayCommand]
    private void ToggleCurrentPin()
    {
        if (ActiveTool != null) TogglePin(ActiveTool.Id);
    }

    [RelayCommand]
    private void ReturnToWorkspace() => NavigateToPageKey("workspace");

    [RelayCommand]
    internal void OpenTool(string id)
    {
        // Resolve from the enabled snapshot on every click, never from a persisted menu item.
        var card = Workspace.Cards.FirstOrDefault(c => c.Id == id);
        if (card == null || ActiveTool?.Id == id) return;
        if (card.NativeKey is "release" or "business")
        {
            NavigateToPageKey("update");
            _about.SettingsIndex = card.NativeKey == "business" ? 4 : 5;
            return;
        }
        if (card.NativeKey.Length != 0 && NavigateToPageKey(card.NativeKey)) return;
        if (!_pages.TryGetValue(id, out var page)) _pages[id] = page = new ToolPageViewModel(_rpc, card);
        SetSelectedNavSilently(null);
        OpenLeaf(new NavItem(id, page.Title, page.Subtitle, page, Icons.Toolbox));
    }
}
