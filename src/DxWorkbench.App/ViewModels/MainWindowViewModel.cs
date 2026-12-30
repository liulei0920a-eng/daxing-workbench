using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private const int MaxLogLines = 600;
    private string _statusBrushKey = "TextTertiaryBrush";

    private BackendClient _backend = new();
    private Rpc _rpc;
    private readonly AboutPageViewModel _about;
    private readonly Dictionary<string, PageViewModel> _pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NavItem> _leafByKey = new(StringComparer.Ordinal);
    private readonly List<NavItem> _allLeaves = new();
    private readonly Dictionary<string, MenuItem> _childMenuItems = new(StringComparer.Ordinal);
    private bool _syncingNavSelection;
    private readonly List<string> _liveBuffer = new();
    private bool _historyLoaded;
    private bool _exiting;
    private bool _updating;
    private bool _reconnecting;
    private bool _refreshingConnection;
    private bool _trayHinted;
    private string _dataDirPath = "";
    private string _configPath = "";

    public ObservableCollection<LogEntry> LogLines { get; } = new();
    public ObservableCollection<NavItem> NavItems { get; } = new();

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private PageViewModel? _currentPage;
    [ObservableProperty] private string _pageTitle = "每日打卡";
    [ObservableProperty] private string _pageSubtitle = "";
    [ObservableProperty] private int _navRevision;
    public bool CompactMenu => NavItems.Count>=10;
    public bool IsGalleryPage => CurrentPage is GalleryPageViewModel;
    [ObservableProperty] private string _statusText = "正在连接后端…";
    [ObservableProperty] private IBrush _statusBrush = ThemeService.Brush("TextTertiaryBrush");
    [ObservableProperty] private string _windowTitle = "大星网络工作台";
    [ObservableProperty] private string _versionText = "v—";
    [ObservableProperty] private string _backendVersionText = "v—";
    [ObservableProperty] private bool _logVisible;
    [ObservableProperty] private string _logCountText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private Avalonia.Media.Geometry _themeIcon = null!;
    [ObservableProperty] private string _themeLabel = "";

    private readonly HashSet<string> _enabled = new(StringComparer.Ordinal);
    private PluginUiLoadResult? _pluginUi;
    /// <summary>已创建页面的叶子导航项（含不在顶部菜单展示的插件功能页），供测试与程序跳转使用。</summary>
    internal IReadOnlyList<NavItem> AllPageLeaves => _allLeaves;
    private bool VisiblePage(string key) => PageCatalog.IsTopMenu(key) || key is "native-pages" or "dev-pages"
        || key.StartsWith("pluginui.", StringComparison.Ordinal) || _enabled.Contains(key);

    internal void ApplyMarket(RpcGenerated.MarketListResponse data)
    {
        _enabled.Clear();
        foreach (var item in data.Items.Where(i=>i.Enabled && Str(i.Package,"action")=="native"))
            _enabled.Add(Str(item.Package,"id")[7..]);
        foreach (var descriptor in PageCatalog.All)
        {
            if (VisiblePage(descriptor.Key))
            {
                if (!_pages.ContainsKey(descriptor.Key)) _pages[descriptor.Key]=descriptor.Create(_rpc);
            }
            else if (_pages.Remove(descriptor.Key,out var removed))
            {
                removed.Dispose();
            }
        }
        foreach (var vm in _pages.Values.OfType<MarketPageViewModel>()) vm.Read(data);
        _about.HasBusinessPlugin=_enabled.Contains("business");
        _about.HasReleasePlugin=_enabled.Contains("release");
        _about.HasLibraryPlugin=_enabled.Contains("docs");
        _about.Loaded=false;
        if (_pages.GetValueOrDefault("gallery") is GalleryPageViewModel gallery)
        {
            gallery.HasBatchPlugin=_enabled.Contains("imagebatch");
            gallery.HasLibraryPlugin=_enabled.Contains("docs");
        }
        foreach (var (key, page) in _pages.ToArray())
        {
            if (page is ToolPageViewModel tool && !Workspace.Cards.Any(c => c.Id == key && c.Digest == tool.Card.Digest))
            {
                _pages.Remove(key);
                tool.Dispose();
            }
        }
        BuildNavItems(keepSelection:true);
        RefreshShelf();
        if (CurrentPage==null || !_pages.ContainsValue(CurrentPage)) NavigateToPageKey("workspace");
    }

    public MainWindowViewModel()
    {
        _rpc = new Rpc(_backend);

        // 页面装配走登记表：加页面只改 PageCatalog，不用再动这个构造函数
        if (Environment.GetEnvironmentVariable("DXB_TEST_FULL")=="1" && Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST")=="1")
            foreach (var page in PageCatalog.All) _enabled.Add(page.Key);
        foreach (var descriptor in PageCatalog.All.Where(d=>VisiblePage(d.Key)))
            _pages[descriptor.Key] = descriptor.Create(_rpc);
        foreach (var vm in _pages.Values.OfType<MarketPageViewModel>())
        {
            vm.Shell = this;
            vm.SetLayout(_toolLayout);
            vm.Changed=ApplyMarket;
            vm.BeforeChange=PrepareExitAsync;
        }
        _about = (AboutPageViewModel)_pages["update"];
        _about.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AboutPageViewModel.SettingsIndex)) RefreshShelf();
        };
        _about.HasReleasePlugin=_enabled.Contains("release");
        _about.HasBusinessPlugin=_enabled.Contains("business");
        _about.HasLibraryPlugin=_enabled.Contains("docs");

        MenuSettingsService.Changed += OnMenuSettingsChanged;
        BuildNavItems(keepSelection: false);
        if (NavItems.Count > 0)
        {
            var first = NavItems[0];
            if (first.IsGroup && first.Children.Count > 0)
            {
                SetSelectedNavSilently(first);
                OpenLeaf(first.Children[0]);
            }
            else
            {
                SelectedNav = first;
            }
        }

        // 开发自测用：DXB_START_PAGE=shop 可直接打开指定页
        var startPage = Environment.GetEnvironmentVariable("DXB_START_PAGE");
        if (!string.IsNullOrWhiteSpace(startPage))
            NavigateToPageKey(startPage);

        ApplyTheme();
        ThemeService.Changed += ApplyTheme;

        // 设置页等地方发来的跳转请求（如「开发文档」按钮）
        PageNav.Requested += OnPageNavRequested;

        Wire();
    }

    private void OnMenuSettingsChanged()
    {
        if (_exiting) return;
        if (Dispatcher.UIThread.CheckAccess()) RefreshMenuLayout();
        else Dispatcher.UIThread.Post(RefreshMenuLayout);
    }

    private void RefreshMenuLayout()
    {
        if (_exiting) return;
        BuildNavItems(keepSelection: true);
    }

    /// <summary>
    /// 按 ui_menu.json 重新构建顶部导航。顶部只显示工作区、任务中心、插件市场、设置与更新四个基础入口；
    /// 已启用的插件功能页仍登记在叶子表中，供工作区卡片/插件市场/PageNav 直接打开。
    /// </summary>
    private void BuildNavItems(bool keepSelection)
    {
        var layout = MenuSettingsService.Load();
        var pageSettings = layout.Items.ToDictionary(i => i.Key, StringComparer.Ordinal);
        var descriptors = PageCatalog.All.Where(d=>VisiblePage(d.Key)).ToList();
        var topKeys = PageCatalog.TopMenuKeys.ToHashSet(StringComparer.Ordinal);

        _leafByKey.Clear();
        _allLeaves.Clear();
        _childMenuItems.Clear();
        var leaves = new Dictionary<string, NavItem>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (!_pages.TryGetValue(descriptor.Key, out var page)) continue;
            pageSettings.TryGetValue(descriptor.Key, out var setting);
            var title = MenuSettingsService.EffectivePageTitle(setting, descriptor);
            var leaf = new NavItem(descriptor.Key, title, page.Subtitle, page, descriptor.IconPath, defaultTitle: descriptor.Title);
            leaves[descriptor.Key] = leaf;
            _allLeaves.Add(leaf);
            _leafByKey[descriptor.Key] = leaf;
        }
        var topDescriptors = descriptors.Where(d => topKeys.Contains(d.Key)).ToList();

        var top = new List<(int Order, int Kind, int Tie, NavItem Item)>();
        for (var groupIndex = 0; groupIndex < layout.Groups.Count; groupIndex++)
        {
            var group = layout.Groups[groupIndex];
            var children = layout.Items
                .Where(i => i.Parent == group.Id && !i.Hidden && topKeys.Contains(i.Key) && leaves.ContainsKey(i.Key))
                .OrderBy(i => i.Order)
                .Select(i => leaves[i.Key])
                .ToList();
            if (children.Count == 0) continue; // 空分组或子项全部隐藏时不在顶部占位

            var flyout = new MenuFlyout();
            foreach (var child in children)
            {
                var menuItem = new MenuItem
                {
                    Header = child.Title,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = CurrentPage is not null && ReferenceEquals(child.Page, CurrentPage),
                    Command = new RelayCommand(() => NavigateToPageKey(child.Key))
                };
                ToolTip.SetTip(menuItem, child.Subtitle);
                _childMenuItems[child.Key] = menuItem;
                flyout.Items.Add(menuItem);
            }

            var groupTitle = MenuSettingsService.EffectiveGroupTitle(group);
            var groupNav = new NavItem("group:" + group.Id, groupTitle, $"{children.Count} 个页面", children[0].Page,
                Icons.Folder, defaultTitle: groupTitle, isGroup: true, groupId: group.Id, children: children, flyout: flyout);
            top.Add((group.Order, 1, groupIndex, groupNav));
        }

        foreach (var descriptor in topDescriptors)
        {
            if (!pageSettings.TryGetValue(descriptor.Key, out var setting) || setting.Hidden || setting.Parent.Length > 0)
                continue;
            top.Add((setting.Order, 0, descriptor.Order, leaves[descriptor.Key]));
        }

        _syncingNavSelection = true;
        try
        {
            NavItems.Clear();
            foreach (var entry in top.OrderBy(t => t.Order).ThenBy(t => t.Kind).ThenBy(t => t.Tie).ThenBy(t => t.Item.Key, StringComparer.Ordinal))
                NavItems.Add(entry.Item);
        }
        finally { _syncingNavSelection = false; }
        OnPropertyChanged(nameof(CompactMenu));
        NavRevision++;

        if (!keepSelection) return;
        var currentKey = CurrentPage is null
            ? null
            : _pages.FirstOrDefault(p => ReferenceEquals(p.Value, CurrentPage)).Key;
        if (currentKey is null || !leaves.TryGetValue(currentKey, out var currentLeaf)) return;

        CurrentPage = currentLeaf.Page;
        PageTitle = currentLeaf.Title;
        PageSubtitle = currentLeaf.Subtitle;
        OnPropertyChanged(nameof(IsGalleryPage));
        UpdateChildMenuChecks();
        SetSelectedNavSilently(FindTopOwner(currentLeaf));
    }

    private NavItem? FindTopOwner(NavItem leaf)
    {
        foreach (var top in NavItems)
        {
            if (ReferenceEquals(top, leaf)) return top;
            foreach (var child in top.Children)
                if (ReferenceEquals(child, leaf)) return top;
        }
        return null;
    }

    private void SetSelectedNavSilently(NavItem? value)
    {
        _syncingNavSelection = true;
        try { SelectedNav = value; }
        finally { _syncingNavSelection = false; }
    }

    private void UpdateChildMenuChecks()
    {
        foreach (var (key, item) in _childMenuItems)
            if (_leafByKey.TryGetValue(key, out var leaf))
                item.IsChecked = ReferenceEquals(leaf.Page, CurrentPage);
    }

    /// <summary>按页面 key 打开页面；隐藏页面也可由程序跳转打开，但不会出现在顶部菜单。</summary>
    public bool NavigateToPageKey(string key)
    {
        if (!_leafByKey.TryGetValue(key, out var leaf)) return false;
        SetSelectedNavSilently(FindTopOwner(leaf));
        OpenLeaf(leaf);
        return true;
    }

    /// <summary>打开导航树里的叶子页面（供二级菜单、原生菜单与测试调用）。</summary>
    public void OpenNavItem(NavItem item)
    {
        if (item.IsGroup) { SelectedNav = item; return; }
        NavigateToPageKey(item.Key);
    }

    /// <summary>二级菜单弹层关闭后，把顶部高亮恢复到当前页面所属的一级项。</summary>
    public void RestoreSelectionToCurrentPage()
    {
        if (CurrentPage is null) return;
        var key = _pages.FirstOrDefault(p => ReferenceEquals(p.Value, CurrentPage)).Key;
        if (key is null || !_leafByKey.TryGetValue(key, out var leaf)) return;
        var owner = FindTopOwner(leaf);
        if (!ReferenceEquals(SelectedNav, owner)) SetSelectedNavSilently(owner);
    }

    private void OpenLeaf(NavItem leaf)
    {
        if (leaf.Page is GalleryPageViewModel gallery) gallery.ReturnToWorkspaces();
        if (leaf.Page is ImageBatchPageViewModel batch) batch.ConsumePendingSource();
        CurrentPage = leaf.Page;
        PageTitle = leaf.Title;
        PageSubtitle = leaf.Subtitle;
        OnPropertyChanged(nameof(IsGalleryPage));
        UpdateChildMenuChecks();
        _ = leaf.Page.EnsureLoadedAsync();
    }

    private void OnPageNavRequested(string key)
    {
        var parts = key.Split('#', 2);
        if (!_leafByKey.ContainsKey(parts[0])) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            if (parts[0]=="update") _about.SettingsIndex=parts.Length>1 ? parts[1] switch {"backup"=>2,"business"=>4,"release"=>5,_=>0}:0;
            if (!NavigateToPageKey(parts[0])) return;
            if (parts.Length > 1 && parts[1] == "assets" && _leafByKey[parts[0]].Page is DocsPageViewModel docs)
            {
                await docs.EnsureLoadedAsync();
                await docs.ShowLibraryImagesAsync();
            }
        });
    }

    private void SetStatusBrush(string key)
    {
        _statusBrushKey = key;
        StatusBrush = ThemeService.Brush(key);
    }

    private void ApplyTheme()
    {
        StatusBrush = ThemeService.Brush(_statusBrushKey);
        ThemeIcon = ThemeService.Icon;
        ThemeLabel = ThemeService.Label + "（点击切换）";
    }

    [RelayCommand]
    private void CycleTheme()
    {
        ThemeService.Cycle();
    }

    public Rpc Rpc => _rpc;

    public string LogToggleText => LogVisible ? "隐藏日志" : "显示日志";

    partial void OnLogVisibleChanged(bool value) => OnPropertyChanged(nameof(LogToggleText));

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (_syncingNavSelection || value is null) return;
        // 选中的是二级菜单分组：等弹层里选择子页面，先保持当前页面不动。
        if (value.IsGroup) return;
        OpenLeaf(value);
    }

    [RelayCommand]
    private async Task ReloadPageAsync()
    {
        if (IsBusy || CurrentPage?.Busy == true) return;
        if (!_backend.IsRunning) { await RefreshAsync(); return; }
        if (CurrentPage is not null) await CurrentPage.ReloadAsync();
    }

    [RelayCommand]
    private void ToggleLog() => LogVisible = !LogVisible;

    private void Wire()
    {
        // 注意闭包捕获当前 client：重连后 _backend 会被换掉，旧连接的事件不能
        // 再拿去操作新连接的状态。
        var client = _backend;
        client.LogLine += OnBackendLog;
        client.StateChanged += msg => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(client, _backend)) return;
            if (!client.IsRunning)
            {
                StatusText = msg;
                SetStatusBrush("DangerBrush");
            }
        });
        client.Crashed += _ => Dispatcher.UIThread.Post(() => OnBackendCrashed(client));

        // 在线更新：替换脚本要覆盖本 exe，界面必须先退干净，否则文件被占用
        _rpc.Event += (name, data) =>
        {
            if (!ReferenceEquals(client, _backend)) return;
            if (name is "config.changed" or "storage.changed")
            {
                Dispatcher.UIThread.Post(async () =>
                {
                    if (!ReferenceEquals(client, _backend) || _exiting) return;
                    foreach (var page in _pages.Values) page.Rebind(_rpc);
                    try
                    {
                        await LoadInfoAsync();
                        await LoadPluginUiAsync();
                        if (CurrentPage is not AboutPageViewModel && CurrentPage is not null && _pages.ContainsValue(CurrentPage))
                            await CurrentPage.ReloadAsync();
                    }
                    catch (Exception e) { Push(new LogEntry("刷新配置失败：" + e.Message)); }
                });
                return;
            }
            if (name != "app.restarting") return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(client, _backend) || _exiting) return;
                StatusText = "正在重启以完成更新…";
                SetStatusBrush("TextTertiaryBrush");
                RequestExit();
            });
        };
    }

    /// <summary>
    /// 退出整个应用（更新替换文件前必须走这里）。
    /// 关键：这里绝不能杀后端进程树——在线更新的替换脚本是后端拉起的子进程，
    /// Kill(entireProcessTree) 会把它一起杀掉，导致文件没换、也不重启。
    /// 只断开 stdin 让后端自然退出，替换脚本的 Wait-Release 会等文件释放。
    /// </summary>
    private void RequestExit()
    {
        _updating = true;
        _exiting = true;
        try { _backend.DisposeForUpdate(); } catch { /* ignore */ }
        if (Avalonia.Application.Current?.ApplicationLifetime is
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime life)
        {
            life.Shutdown();
        }
    }

    /// <summary>后端意外退出：先自动重连一次，失败再让用户点「重新连接」。</summary>
    private void OnBackendCrashed(BackendClient client)
    {
        if (!ReferenceEquals(client, _backend)) return;   // 主动重连时旧连接的余波
        if (_exiting) return;
        if (client.IsStarting) return;                    // 启动重试中，让它自己处理
        var tail = client.StderrTail;
        if (!string.IsNullOrWhiteSpace(tail))
        {
            // 把内核最后一屏 stderr 抄进日志，出问题时有据可查
            foreach (var line in tail.Split('\n').TakeLast(8))
                if (line.Trim().Length > 0) Push(new LogEntry("[后端] " + line.TrimEnd()));
        }
        StatusText = "后端已断开，正在自动重连…";
        SetStatusBrush("DangerBrush");
        _ = AutoReconnectAsync();
    }

    private async Task AutoReconnectAsync()
    {
        if (_reconnecting) return;
        _reconnecting = true;
        try
        {
            await Task.Delay(1500);
            if (_exiting) return;
            // 正在连接中就别插队，等它自己出结果
            for (var i = 0; i < 20 && IsBusy; i++) await Task.Delay(500);
            if (_exiting) return;
            await RefreshAsync();
        }
        catch (Exception e)
        {
            Push(new LogEntry($"[自动重连失败] {e.Message}"));
            StatusText = "后端已断开，可点「重新连接」";
            SetStatusBrush("DangerBrush");
        }
        finally
        {
            _reconnecting = false;
        }
    }

    private void OnBackendLog(string line)
    {
        Dispatcher.UIThread.Post(() => AppendLog(line));
    }

    private void AppendLog(string line)
    {
        if (!_historyLoaded)
        {
            _liveBuffer.Add(line);
            return;
        }
        Push(new LogEntry(line));
    }

    private void Push(LogEntry entry)
    {
        LogLines.Add(entry);
        while (LogLines.Count > MaxLogLines) LogLines.RemoveAt(0);
        LogCountText = $"{LogLines.Count} 行";
    }

    public async Task InitializeAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            StatusText = "正在启动后端（首次启动要加载验证码组件，可能要几十秒）…";
            SetStatusBrush("TextTertiaryBrush");
            // 刚升级完第一次启动：整包被杀毒软件扫一遍，后端加载会明显变慢，
            // 20 秒的超时会让界面误判成「后端已断开」。
            await _backend.StartAsync(120000);
            await LoadInfoAsync();
            await LoadPluginUiAsync();
            var start = Environment.GetEnvironmentVariable("DXB_START_PAGE");
            if (!string.IsNullOrWhiteSpace(start)) NavigateToPageKey(start);
            else OpenDefaultToolOnStartup();
            await LoadHistoryAsync();
            StatusText = "已连接";
            SetStatusBrush("SuccessBrush");
            if (CurrentPage is not null) await CurrentPage.ReloadAsync();
            _ = AutoCheckUpdateAsync();      // 勾了「启动时自动检查更新」就在后台查一次
        }
        catch (Exception e)
        {
            StatusText = $"后端未连接：{e.Message}";
            SetStatusBrush("DangerBrush");
            _historyLoaded = true;
            Push(new LogEntry($"[连接失败] {e.Message}"));
            var tail = _backend.StderrTail;
            if (!string.IsNullOrWhiteSpace(tail)) Push(new LogEntry(tail));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task AutoCheckUpdateAsync()
    {
        try
        {
            var newer = await _about.SilentCheckAsync();
            if (newer.Length == 0) return;
            StatusText = $"发现新版本 v{newer}，可在「关于与更新」里下载";
            SetStatusBrush("TextTertiaryBrush");
            Push(new LogEntry($"[更新] 发现新版本 v{newer}"));
        }
        catch
        {
            // 自动检查只是锦上添花，失败不打扰
        }
    }

    private async Task LoadInfoAsync()
    {
        ApplyMarket(await _rpc.MarketListAsync());
        var ver = await _backend.RequestAsync("sys.version");
        var paths = await _backend.RequestAsync("sys.paths");

        var version = Str(ver, "version", "?");
        // 内核迁移到 .NET 后返回 runtime；老 Python 内核只有 python 字段。
        var runtime = Str(ver, "runtime", "");
        if (runtime.Length == 0) runtime = $"Python {Str(ver, "python", "?")}";

        VersionText = $"v{version}";
        BackendVersionText = $"v{version} · {runtime}";
        WindowTitle = $"大星网络工作台 v{version}";

        _configPath = Str(paths, "config");
        _dataDirPath = Str(paths, "app_dir");
    }

    /// <summary>加载已通过内核信任校验的原生 UI 插件，把插件页面动态登记到导航。</summary>
    private async Task LoadPluginUiAsync()
    {
        var currentKey = CurrentPage is null
            ? null
            : _pages.FirstOrDefault(p => ReferenceEquals(p.Value, CurrentPage)).Key;
        ClearPluginUiPages();
        PluginUiLoadResult result;
        try
        {
            result = await PluginUiLoader.LoadAsync(() => _rpc);
        }
        catch (Exception e)
        {
            Push(new LogEntry("[插件界面] 加载失败：" + e.Message));
            result = new PluginUiLoadResult();
        }
        _pluginUi = result;
        foreach (var error in result.Errors) Push(new LogEntry("[插件界面] " + error));
        foreach (var log in result.Logs) Push(new LogEntry(log));
        foreach (var registration in result.Pages)
        {
            var vm = new PluginUiPageViewModel(_rpc, registration);
            try
            {
                _pages[registration.FullKey] = vm;
                PageCatalog.Register(new PageDescriptor(
                    registration.FullKey, registration.Title, registration.IconPath, registration.Order,
                    _ => vm) { Subtitle = registration.Subtitle });
            }
            catch (Exception e)
            {
                _pages.Remove(registration.FullKey);
                vm.Dispose();
                Push(new LogEntry($"[插件界面] 页面 {registration.FullKey} 注册失败：{e.Message}"));
            }
        }
        BuildNavItems(keepSelection: true);
        if (currentKey is not null && _pages.TryGetValue(currentKey, out var existing))
        {
            if (!ReferenceEquals(CurrentPage, existing)) NavigateToPageKey(currentKey);
        }
        else if (CurrentPage is null || !_pages.ContainsValue(CurrentPage))
        {
            NavigateToPageKey("workspace");
        }
    }

    private void ClearPluginUiPages()
    {
        var oldKeys = PageCatalog.UnregisterPrefix("pluginui.");
        var pageKeys = oldKeys.Concat(_pages.Keys.Where(k => k.StartsWith("pluginui.", StringComparison.Ordinal)).ToArray())
            .Distinct(StringComparer.Ordinal).ToList();
        foreach (var key in pageKeys)
        {
            if (_pages.Remove(key, out var vm)) vm.Dispose();
        }
        _pluginUi?.Dispose();
        _pluginUi = null;
    }

    private async Task LoadHistoryAsync()
    {
        var history = new List<string>();
        try
        {
            var res = await _backend.RequestAsync("log.tail", new { lines = 120 });
            if (res.ValueKind == JsonValueKind.Object && res.TryGetProperty("lines", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var line = item.GetString();
                    if (!string.IsNullOrEmpty(line)) history.Add(line);
                }
            }
        }
        catch (Exception e)
        {
            Push(new LogEntry($"[读取历史日志失败] {e.Message}"));
        }
        finally
        {
            foreach (var line in history) Push(new LogEntry(line));
            var live = _liveBuffer.ToList();
            var skip = Overlap(history, live);
            foreach (var line in live.Skip(skip)) Push(new LogEntry(line));
            _liveBuffer.Clear();
            _historyLoaded = true;
        }
    }

    private static int Overlap(List<string> history, List<string> live)
    {
        for (var len = Math.Min(history.Count, live.Count); len > 0; len--)
        {
            var match = true;
            for (var i = 0; i < len; i++)
            {
                if (history[history.Count - len + i] != live[i]) { match = false; break; }
            }
            if (match) return len;
        }
        return 0;
    }

    private static string Str(JsonElement obj, string name, string fallback = "—")
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.String)
            return v.GetString() ?? fallback;
        return fallback;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_refreshingConnection || IsBusy || _exiting) return;
        _refreshingConnection = true;
        try
        {
            StatusText = "正在重新连接…";
            SetStatusBrush("TextTertiaryBrush");
            try { await _backend.DisposeAsync(); } catch { /* 已断开 */ }
            _rpc.Dispose();

            _backend = new BackendClient();
            _rpc = new Rpc(_backend);
            foreach (var page in _pages.Values) page.Rebind(_rpc);
            Wire();
            _historyLoaded = false;
            LogLines.Clear();
            await InitializeAsync();
        }
        finally { _refreshingConnection = false; }
    }

    [RelayCommand]
    private async Task OpenDataDirAsync()
    {
        if (string.IsNullOrEmpty(_dataDirPath)) return;
        try { await _backend.RequestAsync("sys.openPath", new { path = _dataDirPath }); }
        catch (Exception e) { Push(new LogEntry($"[打开目录失败] {e.Message}")); }
    }

    [RelayCommand]
    private async Task OpenConfigAsync()
    {
        if (string.IsNullOrEmpty(_configPath)) return;
        try { await _backend.RequestAsync("sys.openPath", new { path = _configPath }); }
        catch (Exception e) { Push(new LogEntry($"[打开配置失败] {e.Message}")); }
    }

    [RelayCommand]
    private async Task ClearLogAsync()
    {
        try
        {
            await _backend.RequestAsync("log.clear");
            LogLines.Clear();
            LogCountText = "0 行";
        }
        catch (Exception e)
        {
            Push(new LogEntry($"[清空日志失败] {e.Message}"));
        }
    }

    /// <summary>
    /// 已经在退出流程里。窗口关闭时据此决定「真退出」还是「藏到托盘」：
    /// 托盘退出、在线更新、系统注销都会把它置 true，此时不能拦截。
    /// </summary>
    public bool IsExiting => _exiting;

    /// <summary>第一次藏到托盘时给一句提示，省得用户以为程序被关掉了。</summary>
    public void NoteHiddenToTray()
    {
        if (_trayHinted) return;
        _trayHinted = true;
        Push(new LogEntry("已收进系统托盘：左键托盘图标恢复窗口，右键可退出程序"));
    }

    public async Task PrepareExitAsync()
    {
        foreach (var docs in _pages.Values.OfType<DocsPageViewModel>()) await docs.FlushPendingEditsAsync();
    }

    public void Shutdown()
    {
        // 更新退出时 life.Shutdown() 会再触发一次这个 Exit 回调，
        // 不能再走 DisposeSync() 杀进程树，否则刚拉起的替换脚本被连坐。
        if (_updating) return;
        // 托盘退出会先调一次本方法再关窗，关窗又走一次 Exit 回调——只清理一次。
        if (_exiting) return;
        _exiting = true;
        ThemeService.Changed -= ApplyTheme;
        MenuSettingsService.Changed -= OnMenuSettingsChanged;
        PageNav.Requested -= OnPageNavRequested;
        ClearPluginUiPages();
        foreach (var page in _pages.Values) page.Dispose();
        _rpc.Dispose();
        try { _backend.DisposeSync(); } catch { /* ignore */ }
    }
}
