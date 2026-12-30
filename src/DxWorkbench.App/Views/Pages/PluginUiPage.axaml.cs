using Avalonia.Controls;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class PluginUiPage : UserControl
{
    private Control? _attached;

    public PluginUiPage()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is PluginUiPageViewModel vm)
        {
            var view = vm.View;
            if (ReferenceEquals(_attached, view)) return;
            Host.Content = null;
            _attached = view;
            Host.Content = view;
        }
        else
        {
            Host.Content = null;
            _attached = null;
        }
    }
}