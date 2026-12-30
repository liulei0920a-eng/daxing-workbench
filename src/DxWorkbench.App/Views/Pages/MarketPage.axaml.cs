using Avalonia.Controls;
using Avalonia.Interactivity;
using DxWorkbench.App.ViewModels;
namespace DxWorkbench.App.Views.Pages;
public partial class MarketPage : UserControl
{
    public MarketPage()
    {
        InitializeComponent();
        _ = new Controls.ToolReorder(ToolCards, (from, to) =>
        {
            if (DataContext is MarketPageViewModel { Home: true } vm) vm.Shell?.MoveTool(from, to, false);
        });
    }
    private async void DownloadSkillClick(object? sender, RoutedEventArgs args)
    {
        SkillDownload.Flyout?.Hide();
        if (sender is Button { Tag: string format } && DataContext is MarketPageViewModel vm)
            await vm.DownloadSkillAsync(format == "zip");
    }

    private void OnCardsResize(object? sender,SizeChangedEventArgs e)
    {
        if(DataContext is MarketPageViewModel vm)vm.Fit(e.NewSize.Width);
    }
    private async void ActionClick(object? sender,RoutedEventArgs args)
    {
        if(sender is Button {DataContext:ToolCard card, Tag:string op} && DataContext is MarketPageViewModel vm)
            await vm.ActAsync(card,op);
    }
}
