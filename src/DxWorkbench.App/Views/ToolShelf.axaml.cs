using Avalonia.Controls;
using Avalonia.Interactivity;
using DxWorkbench.App.Controls;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views;

public partial class ToolShelf : UserControl
{
    public ToolShelf()
    {
        InitializeComponent();
        _ = new ToolReorder(Shortcuts, (from, to) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.MoveTool(from, to, true);
        });
    }

    internal void Fit(double width) => Shelf.Classes.Set("compact", width < 1240);

    private void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ToolCard card } && DataContext is MainWindowViewModel vm)
            vm.OpenTool(card.Id);
    }
}
