using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Workspace.SizeChanged += (_, e) => PluginShelf.Fit(e.NewSize.Width);
        if (OperatingSystem.IsWindows())
        {
            // 参考 WorkBuddy：让页面导航直接成为系统标题栏，窗口控制按钮仍在同一行右上角。
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
            ExtendClientAreaTitleBarHeightHint = 40;
            CaptionButtonSpacer.IsVisible = true;
        }
    }

    private void OnLanguageSwitch(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => ToggleLanguage();

    private async void ToggleLanguage()
    {
        try { UiLanguage.Instance.Toggle(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Ui.InfoAsync("无法保存语言设置 / Unable to save language", e.Message);
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual source &&
            (source is Button or ListBoxItem ||
             source.GetVisualAncestors().Any(a => a is Button or ListBoxItem)))
            return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        if (OperatingSystem.IsWindows())
            BeginMoveDrag(e);
    }

    private void OnPageMenuPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel) return;
        if (PageMenu.SelectedItem is NavItem { IsGroup: true } group)
        {
            ShowGroupFlyout(group);
            e.Handled = true;
        }
    }

    private void OnPageMenuKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel) return;
        if (PageMenu.SelectedItem is not NavItem { IsGroup: true } group) return;
        if (e.Key is Key.Enter or Key.Space or Key.Right)
        {
            ShowGroupFlyout(group);
            e.Handled = true;
        }
    }

    private void ShowGroupFlyout(NavItem group)
    {
        if (group.Flyout is null) return;
        if (PageMenu.ContainerFromItem(group) is not Control container) return;
        foreach (var (item, child) in group.Flyout.Items.OfType<MenuItem>().Zip(group.Children))
        {
            item.Header = UiLanguage.T(child.Title);
            ToolTip.SetTip(item, UiLanguage.T(child.Subtitle));
        }
        group.Flyout.Closed -= OnGroupFlyoutClosed;
        group.Flyout.Closed += OnGroupFlyoutClosed;
        group.Flyout.ShowAt(container);
    }

    private void OnGroupFlyoutClosed(object? sender, EventArgs e)
    {
        if (sender is MenuFlyout flyout) flyout.Closed -= OnGroupFlyoutClosed;
        if (DataContext is MainWindowViewModel vm) vm.RestoreSelectionToCurrentPage();
    }

    internal void UseNativeNavigation(MainWindowViewModel vm)
    {
        var entries = new Dictionary<NavItem, NativeMenuItem>();
        var workspaceRoot = new NativeMenuItem("工作区");
        var log = new NativeMenuItem(UiLanguage.T(vm.LogToggleText)) { Command = vm.ToggleLogCommand };
        var theme = new NativeMenuItem(UiLanguage.T(vm.ThemeLabel)) { Command = vm.CycleThemeCommand };
        // macOS hides the in-window top bar, so the language switch must also
        // live in the native menu or it is only reachable from the status bar.
        var language = new NativeMenuItem(UiLanguage.Instance.English ? "简体中文" : "English")
        {
            Command = new RelayCommand(ToggleLanguage)
        };
        var view = new NativeMenu
        {
            new NativeMenuItem("刷新当前页面") { Command = vm.ReloadPageCommand },
            theme,
            log,
            new NativeMenuItem("打开数据目录") { Command = vm.OpenDataDirCommand },
            language
        };

        void RebuildPages()
        {
            var pages = new NativeMenu();
            entries.Clear();
            foreach (var nav in vm.NavItems)
            {
                if (nav.IsGroup && nav.Children.Count > 0)
                {
                    var groupMenu = new NativeMenu();
                    foreach (var child in nav.Children)
                    {
                        var childItem = new NativeMenuItem(UiLanguage.T(child.Title))
                        {
                            ToggleType = NativeMenuItemToggleType.CheckBox,
                            Command = new RelayCommand(() =>
                            {
                                vm.OpenNavItem(child);
                                if (WindowState == WindowState.Minimized) ShowFromTray();
                            })
                        };
                        groupMenu.Add(childItem);
                        entries[child] = childItem;
                    }
                    var groupItem = new NativeMenuItem(UiLanguage.T(nav.Title))
                    {
                        ToggleType = NativeMenuItemToggleType.CheckBox,
                        Menu = groupMenu
                    };
                    pages.Add(groupItem);
                    entries[nav] = groupItem;
                }
                else
                {
                    var item = new NativeMenuItem(UiLanguage.T(nav.Title))
                    {
                        ToggleType = NativeMenuItemToggleType.CheckBox,
                        Command = new RelayCommand(() =>
                        {
                            vm.OpenNavItem(nav);
                            if (WindowState == WindowState.Minimized) ShowFromTray();
                        })
                    };
                    pages.Add(item);
                    entries[nav] = item;
                }
            }
            workspaceRoot.Menu = pages;
        }

        void UpdateSelectedPage()
        {
            foreach (var (nav, item) in entries)
                item.IsChecked = nav.IsGroup
                    ? nav.Children.Any(child => ReferenceEquals(child.Page, vm.CurrentPage))
                    : ReferenceEquals(nav.Page, vm.CurrentPage);
        }

        var viewRoot = new NativeMenuItem("视图") { Menu = view };
        void TranslateMenu(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
        {
            workspaceRoot.Header = UiLanguage.T("工作区");
            viewRoot.Header = UiLanguage.T("视图");
            ((NativeMenuItem)view.Items[0]).Header = UiLanguage.T("刷新当前页面");
            ((NativeMenuItem)view.Items[3]).Header = UiLanguage.T("打开数据目录");
            theme.Header = UiLanguage.T(vm.ThemeLabel);
            log.Header = UiLanguage.T(vm.LogToggleText);
            language.Header = UiLanguage.Instance.English ? "简体中文" : "English";
            RebuildPages();
            UpdateSelectedPage();
        }
        TranslateMenu(null, null);
        UiLanguage.Instance.PropertyChanged += TranslateMenu;
        Closed += (_, _) => UiLanguage.Instance.PropertyChanged -= TranslateMenu;
        NativeMenu.SetMenu(this, new NativeMenu { workspaceRoot, viewRoot });
        WindowNavigation.IsVisible = false;

        vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainWindowViewModel.NavRevision):
                    RebuildPages();
                    UpdateSelectedPage();
                    break;
                case nameof(MainWindowViewModel.SelectedNav):
                case nameof(MainWindowViewModel.CurrentPage):
                    UpdateSelectedPage();
                    break;
                case nameof(MainWindowViewModel.LogToggleText): log.Header = UiLanguage.T(vm.LogToggleText); break;
                case nameof(MainWindowViewModel.ThemeLabel): theme.Header = UiLanguage.T(vm.ThemeLabel); break;
            }
        };
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Ui.Shell = this;
        if (DataContext is not MainWindowViewModel vm) return;

        // 新日志追加时贴底（Background 优先级，避免每来一行都打断布局）
        vm.LogLines.CollectionChanged += (_, _) =>
            Dispatcher.UIThread.Post(ScrollLogToEnd, DispatcherPriority.Background);
        // 日志抽屉展开时也贴一次底
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.LogVisible) && vm.LogVisible)
                Dispatcher.UIThread.Post(ScrollLogToEnd, DispatcherPriority.Background);
        };

        await vm.InitializeAsync();

        // 历史日志是一批灌进来的，等布局落定再贴一次底
        await Task.Delay(250);
        ScrollLogToEnd();
        DispatcherTimer.RunOnce(ScrollLogToEnd, TimeSpan.FromMilliseconds(250));
    }

    private void ScrollLogToEnd()
    {
        if (LogScroll is null) return;
        LogScroll.ScrollToEnd();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 点 × 不退出，收进托盘；真正退出只走托盘右键菜单（见 App.CreateTrayIcon）。
        // 更新流程会先把 IsExiting 置 true，这时必须放行——否则替换脚本等不到窗口释放。
        if (DataContext is MainWindowViewModel vm)
        {
            if (!vm.IsExiting)
            {
                e.Cancel = true;
                // 延迟到关闭事件完全处理完再隐藏，避免在关闭流程里直接改 WindowState
                // 被 Avalonia mac 后端吞掉（表现为「点×关不掉」）。
                Dispatcher.UIThread.Post(HideToTray, DispatcherPriority.Background);
                return;
            }
            vm.Shutdown();
        }
        base.OnClosing(e);
    }

    /// <summary>最小化：Windows 保持系统标准行为缩到底部任务栏；其它平台沿用原托盘逻辑。点 × 才收进右下角托盘。</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (!OperatingSystem.IsWindows() && change.Property == WindowStateProperty && WindowState == WindowState.Minimized)
            Dispatcher.UIThread.Post(HideToTray, DispatcherPriority.Background);
    }

    /// <summary>防止「最小化 → 隐藏」在同一次状态变化里重复触发。</summary>
    private bool _hiding;

    public void HideToTray()
    {
        if (_hiding || !IsVisible) return;
        _hiding = true;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // macOS：Dock 点击 reopen 不会唤回 Hide() 掉的窗口（Avalonia mac 后端
                // 不转发 reopen → Show），导致「收进托盘后 Dock 点不开」。mac 上改为
                // 最小化到 Dock 而非 Hide：进程与内核继续跑，点 Dock 图标即恢复（系统标准行为）。
                WindowState = WindowState.Minimized;
                if (DataContext is MainWindowViewModel vmMac) vmMac.NoteHiddenToTray();
                return;
            }
            Hide();
            // 隐藏状态下把最小化状态复位，否则下次 Show() 出来仍是任务栏里的最小化态
            WindowState = WindowState.Normal;
            if (DataContext is MainWindowViewModel vm) vm.NoteHiddenToTray();
        }
        finally
        {
            _hiding = false;
        }
    }

    /// <summary>从托盘恢复：先复位状态再显示，避免从「最小化后隐藏」回来时还是个缩略条。</summary>
    public void ShowFromTray()
    {
        WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        Activate();
        // Windows 不允许后台进程硬抢前台，闪一下 Topmost 是最稳的绕法
        Topmost = true;
        Topmost = false;
    }
}
