using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>
/// 宿主壳：承载原生 UI 插件通过 IPluginUi.Register 返回的任意 Avalonia Control。
/// 页面内部布局、颜色、字体、子导航完全由插件自己决定；宿主只提供标题、
/// 菜单项与刷新/释放生命周期。
/// </summary>
public sealed class PluginUiPageViewModel : PageViewModel
{
    private readonly PluginUiRegistration _registration;
    private Control? _view;
    private bool _disposed;

    internal PluginUiPageViewModel(Rpc rpc, PluginUiRegistration registration) : base(rpc)
    {
        _registration = registration;
        Title = registration.Title;
        Subtitle = registration.Subtitle;
    }

    public string PluginName => _registration.PluginName;
    public string PageKey => _registration.PageKey;
    public string FullKey => _registration.FullKey;

    /// <summary>插件页面根控件；第一次访问时创建，之后复用同一实例。</summary>
    public Control View
    {
        get
        {
            if (_view is not null) return _view;
            try
            {
                _view = _registration.CreateView(_registration.Context);
            }
            catch (Exception e)
            {
                CrashLog.Write($"[plugin-ui:{PluginName}] CreateView 抛异常：{e}");
                _view = BuildErrorView($"插件页面创建失败：{e.Message}");
            }
            return _view;
        }
    }

    private static Control BuildErrorView(string message) => new Border
    {
        Padding = new Thickness(16),
        Child = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        },
    };

    protected override async Task LoadCoreAsync()
    {
        if (_disposed || _registration.Refresh is null) return;
        await _registration.Refresh();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _registration.Dispose?.Invoke(); }
        catch (Exception e) { CrashLog.Write($"[plugin-ui:{PluginName}] Dispose 抛异常：{e}"); }
        _view = null;
    }
}