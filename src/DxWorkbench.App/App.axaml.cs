using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Services;
using DxWorkbench.App.Views;

namespace DxWorkbench.App;

public partial class App : Application
{
    private TrayIcon? _tray;

    /// <summary>第二个实例双击时用来叫醒我们；null 表示当前是多开/自测模式。</summary>
    internal static EventWaitHandle? ActivateSignal;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        UiLanguage.Instance.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // 主题要在建窗口之前定好，否则首帧会先闪一下浅色
        DxWorkbench.App.Services.ThemeService.Init();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainWindowViewModel();
            var window = new MainWindow { DataContext = vm };
            if (OperatingSystem.IsMacOS()) window.UseNativeNavigation(vm);
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            // 兜底：无论怎么退出，都不留孤儿子进程
            desktop.Exit += (_, _) =>
            {
                vm.Shutdown();
                DisposeTray();
            };
            // 系统关机/注销时不能让「关闭即收托盘」把流程卡住
            desktop.ShutdownRequested += (_, _) => vm.Shutdown();
            CreateTrayIcon(window, vm);
            StartActivateListener(window);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 托盘图标：左键恢复窗口，右键菜单是唯一的退出入口。
    /// 界面点 × 只隐藏窗口，进程与内核继续在后台跑（定时打卡要用）；最小化走系统任务栏标准行为。
    /// </summary>
    private void CreateTrayIcon(MainWindow window, MainWindowViewModel vm)
    {
        var menu = new NativeMenu();

        var open = new NativeMenuItem("打开主界面");
        open.Click += (_, _) => window.ShowFromTray();

        var exit = new NativeMenuItem("退出大星网络工作台");
        exit.Click += async (_, _) =>
        {
            try { await vm.PrepareExitAsync(); }
            catch(Exception e) { await Ui.InfoAsync("本地资料尚未保存",e.Message);return; }
            vm.Shutdown();   // 让内核自然收尾，不杀进程树
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life) life.Shutdown();
        };

        menu.Items.Add(open);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);

        _tray = new TrayIcon
        {
            ToolTipText = "大星网络工作台",
            Menu = menu,
            IsVisible = true,
        };
        try
        {
            _tray.Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://DxWorkbench/Assets/app.ico")));
        }
        catch
        {
            // 图标读不出来不该拖垮启动，托盘会退化成系统占位图
        }

        void TranslateTray(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
        {
            open.Header = UiLanguage.T("打开主界面");
            exit.Header = UiLanguage.T("退出大星网络工作台");
            if (_tray != null) _tray.ToolTipText = UiLanguage.T("大星网络工作台");
        }
        TranslateTray(null, null);
        UiLanguage.Instance.PropertyChanged += TranslateTray;
        window.Closed += (_, _) => UiLanguage.Instance.PropertyChanged -= TranslateTray;
        _tray.Clicked += (_, _) => window.ShowFromTray();
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
    }

    /// <summary>
    /// 后台等第二个实例的信号，收到就把窗口从托盘翻出来。
    /// 用常驻线程而不是线程池：WaitOne 会长期占住一个池线程。
    /// </summary>
    private static void StartActivateListener(MainWindow window)
    {
        var signal = ActivateSignal;
        if (signal is null) return;

        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (!signal.WaitOne()) return;
                }
                catch { return; }   // 句柄失效就停止监听，不影响主流程

                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        // 留痕：用户说「双击没反应」时能看出信号到底到没到
                        Services.CrashLog.Write("收到第二个实例的激活信号，翻出主窗口");
                        window.ShowFromTray();
                    }
                    catch (Exception ex)
                    {
                        Services.CrashLog.Write($"翻出主窗口失败：{ex.Message}");
                    }
                });
            }
        })
        { IsBackground = true, Name = "single-instance-activate" };
        t.Start();
    }

    private void DisposeTray()
    {
        if (_tray is null) return;
        try { _tray.IsVisible = false; } catch { /* ignore */ }
        _tray = null;
    }
}
