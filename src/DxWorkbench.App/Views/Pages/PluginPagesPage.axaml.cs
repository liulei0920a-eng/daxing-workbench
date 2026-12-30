using Avalonia.Controls;
using Avalonia.Interactivity;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class PluginPagesPage : UserControl
{
    public PluginPagesPage()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 步骤按钮在 DataTemplate 里，Binding 只能拿到当前步骤；用 Tag 带过去，
    /// 和 TasksPage 的行内按钮一个套路。
    /// </summary>
    private void RunStep_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PluginStepVm step } && DataContext is PluginPagesViewModel vm &&
            step.CanRun && vm.RunStepCommand.CanExecute(step))
            vm.RunStepCommand.Execute(step);
    }
}
