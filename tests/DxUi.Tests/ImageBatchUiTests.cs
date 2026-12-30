using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views.Pages;
using Xunit;

namespace DxUi.Tests;

public class ImageBatchUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchPageFitsSmallAndLargeSizesInStandalonePage(bool dark)
    {
        Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        await using var backend = new BackendClient(); using var rpc = new Rpc(backend);
        var pageVm = new ImageBatchPageViewModel(rpc);
        ImageBatchPageViewModel.QueueSource("/test/素材");
        pageVm.ConsumePendingSource();
        Assert.Equal("/test/素材", pageVm.Batch.SourceText);
        Assert.Equal("/test/素材", pageVm.Batch.OutputParent);
        var page = new ImageBatchPage { DataContext = pageVm };
        var window = new Window { Content = page };
        try
        {
            window.Show();
            foreach (var width in new[] { 700, 1080 })
            {
                window.Width = width; window.Height = width == 700 ? 580 : 740;
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                {
                    var position = button.TranslatePoint(default, window);
                    Assert.NotNull(position);
                    Assert.True(position.Value.X >= -1 && position.Value.X + button.Bounds.Width <= window.ClientSize.Width + 1,
                        $"Batch button clipped: {button.Content} at {width}");
                }
                var run = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "开始处理"));
                Assert.False(run.IsEffectivelyEnabled); // statistics must be collected first
                var origin = run.TranslatePoint(default, window)!.Value;
                Assert.True(origin.Y + run.Bounds.Height <= window.ClientSize.Height + 1);
            }
        }
        finally { window.Close(); }
    }
}