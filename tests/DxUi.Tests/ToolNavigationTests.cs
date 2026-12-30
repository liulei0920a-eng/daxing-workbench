using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views;
using Xunit;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxUi.Tests;

public class ToolNavigationTests
{
    private static MarketListResponse Catalog(string? disabled = null)
    {
        var tools = new (string id, string name, string description)[]
        {
            ("daxing.ai","AI 应用","配置模型服务，创作文本与图片。"),
            ("daxing.gallery","产品图管理","管理多个图片工作区、备注和回收站。"),
            ("daxing.imagebatch","图片批处理","批量缩放、转换格式和压缩图片。"),
            ("demo.title","短标题检查","逐行检查标题长度、空格和重复词。"),
            ("daxing.business","业务数据","本地数据和 MySQL 同步。"),
            ("daxing.release","提交发布","管理源码、打包与发布令牌。"),
            ("daxing.toolbox","全能助手","命令行扩展，提供浏览器和表格处理接口。")
        };
        return new MarketListResponse
        {
            Items = tools.Select(t => new MarketListResponseItemsItemValue
            {
                Package = JsonSerializer.SerializeToElement(new
                {
                    t.id, t.name, t.description, version = "2.0.0", category = "效率", author = "大星网络",
                    action = t.id == "demo.title" ? "text.check" : "native"
                }),
                Enabled = t.id != disabled, Installed = true, Digest = t.id
            }).ToList()
        };
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PinDragNavigateAndRestore(bool dark)
    {
        Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (File.Exists(ToolLayout.FilePath)) File.Delete(ToolLayout.FilePath);
        var vm = new MainWindowViewModel();
        vm.ApplyMarket(Catalog());
        foreach (var item in vm.AllPageLeaves) item.Page.Loaded = true;
        vm.NavigateToPageKey("workspace");
        var home = Assert.IsType<MarketPageViewModel>(vm.CurrentPage);
        home.Status = "";
        vm.StatusText = "本地测试";
        var shell = new MainWindow { DataContext = vm };
        var content = (Control)shell.Content!;
        shell.Content = null;
        var window = new Window { DataContext = vm, Content = content, Width = 1280, Height = 820 };
        void Layout() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
        T Find<T>(Func<T,bool> test) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.IsEffectivelyVisible && test(c));
        Button Action(string id, string tag) => Find<Button>(b => b.DataContext is ToolCard c && c.Id == id && Equals(b.Tag, tag));
        Button Shortcut(string id) => Find<Button>(b => b.Classes.Contains("shortcut") && b.DataContext is ToolCard c && c.Id == id);
        Point At(Control c) => c.TranslatePoint(new Point(c.Bounds.Width/2,c.Bounds.Height/2),window)!.Value;
        void Click(Control c)
        {
            var p = At(c);
            window.MouseDown(p,MouseButton.Left); window.MouseUp(p,MouseButton.Left);
            Layout();
        }
        void Drag(Control a,Control b)
        {
            var start = At(a);
            var end = At(b);
            window.MouseDown(start,MouseButton.Left);
            window.MouseMove(start + new Point(7,0),RawInputModifiers.LeftMouseButton);
            window.MouseMove(end,RawInputModifiers.LeftMouseButton);
            window.MouseUp(end,MouseButton.Left);
            Layout();
        }
        void Save(string name)
        {
            if (Environment.GetEnvironmentVariable("DXB_UI_SCREENSHOTS") is not {Length:>0} dir) return;
            Directory.CreateDirectory(dir);
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width,(int)window.ClientSize.Height));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(dir, $"tools-{name}-{(dark?"dark":"light")}.png"));
        }
        try
        {
            window.Show(); Layout();
            Assert.False(vm.ShowShelf);
            var addTool = Find<Button>(b => Equals(b.Content, "＋ 添加工具"));
            var skillDownload = Find<Button>(b => b.Name == "SkillDownload");
            Assert.True(At(addTool).X < At(skillDownload).X);
            Assert.True(Math.Abs(At(addTool).Y - At(skillDownload).Y) < 2);
            Assert.All(home.Cards, c => Assert.Equal("默认打开", c.DefaultOpenText));
            Click(Action("daxing.ai", "default"));
            Assert.Equal("启动", home.Cards.Single(c => c.Id == "daxing.ai").DefaultOpenText);
            Assert.Equal("daxing.ai", ToolLayout.Load().DefaultOpen);
            Click(Action("demo.title", "default"));
            Assert.Equal("默认打开", home.Cards.Single(c => c.Id == "daxing.ai").DefaultOpenText);
            Assert.Equal("启动", home.Cards.Single(c => c.Id == "demo.title").DefaultOpenText);
            Assert.Equal("demo.title", ToolLayout.Load().DefaultOpen);
            foreach (var id in new[] {"daxing.ai","daxing.gallery","daxing.imagebatch","demo.title"}) Click(Action(id,"pin"));
            Assert.Equal(4,vm.PinnedTools.Length);
            Border Grip(string id) => Find<Border>(b => b.Classes.Contains("grip") && b.DataContext is ToolCard c && c.Id == id);
            Drag(Grip("daxing.ai"),Grip("daxing.gallery"));
            Assert.Equal("daxing.gallery", home.Cards[0].Id);
            Assert.Equal("daxing.ai", vm.PinnedTools[0].Id);
            Save("workspace");
            Click(Action("daxing.ai","open"));
            Assert.True(vm.ShowShelf);
            Assert.IsType<AiPageViewModel>(vm.CurrentPage);
            Assert.True(vm.PinnedTools[0].Active);
            Drag(Shortcut("daxing.ai"),Shortcut("daxing.imagebatch"));
            Assert.Equal("daxing.ai",vm.PinnedTools[2].Id);
            Assert.IsType<AiPageViewModel>(vm.CurrentPage);
            Save("ai");
            Click(Shortcut("demo.title"));
            var tool = Assert.IsType<ToolPageViewModel>(vm.CurrentPage);
            tool.Input = "示例标题";
            Assert.Equal("demo.title",vm.ActiveTool?.Id);
            Click(Shortcut("daxing.imagebatch"));
            var batchPage = Assert.IsType<ImageBatchPageViewModel>(vm.CurrentPage);
            Assert.NotNull(batchPage.Batch);
            Find<Button>(b=>Equals(b.Content,"开始处理"));
            window.Width = 1080; Layout();
            Save("compact");
            Click(Shortcut("demo.title"));
            Assert.Equal("示例标题",Assert.IsType<ToolPageViewModel>(vm.CurrentPage).Input);
            Click(Find<Button>(b=>ReferenceEquals(b.Command,vm.ToggleCurrentPinCommand)));
            Assert.DoesNotContain(vm.PinnedTools,t=>t.Id=="demo.title");
            Click(Find<Button>(b=>ReferenceEquals(b.Command,vm.ReturnToWorkspaceCommand)));
            Assert.Same(home,vm.CurrentPage);
            vm.NavigateToPageKey("plugin-pages"); Layout();
            Click(Action("demo.title","pin"));
            Assert.True(home.Cards.Single(c => c.Id=="demo.title").Pinned);
            Click(Action("demo.title","pin"));
            Assert.False(home.Cards.Single(c => c.Id=="demo.title").Pinned);
            foreach (var (id,tab) in new[] {("daxing.business",4),("daxing.release",5)})
            {
                vm.OpenTool(id); Layout();
                Assert.Equal(tab,Assert.IsType<AboutPageViewModel>(vm.CurrentPage).SettingsIndex);
                Assert.Equal(id,vm.ActiveTool?.Id);
            }
            vm.OpenTool("daxing.toolbox"); Layout();
            Assert.True(Assert.IsType<ToolPageViewModel>(vm.CurrentPage).IsHelp);
            vm.ApplyMarket(Catalog("daxing.gallery")); Layout();
            Assert.DoesNotContain(vm.PinnedTools,c=>c.Id=="daxing.gallery");
            vm.OpenTool("daxing.gallery");
            Assert.Equal("daxing.toolbox",vm.ActiveTool?.Id);
            vm.ApplyMarket(Catalog("daxing.toolbox"));
            Assert.Same(home,vm.CurrentPage);
            var restored = new MainWindowViewModel();
            try
            {
                restored.ApplyMarket(Catalog());
                Assert.Equal(new[]{"daxing.gallery","daxing.imagebatch","daxing.ai"},restored.PinnedTools.Select(c=>c.Id));
                restored.NavigateToPageKey("workspace");
                Assert.Equal("daxing.gallery",Assert.IsType<MarketPageViewModel>(restored.CurrentPage).Cards[0].Id);
                Assert.True(restored.OpenDefaultToolOnStartup());
                Assert.IsType<ToolPageViewModel>(restored.CurrentPage);
                Assert.Equal("demo.title",restored.ActiveTool?.Id);
                Assert.False(restored.OpenDefaultToolOnStartup());
            }
            finally { restored.Shutdown(); }
        }
        finally { window.Close(); vm.Shutdown(); if (File.Exists(ToolLayout.FilePath)) File.Delete(ToolLayout.FilePath); }
    }

    [AvaloniaFact]
    public void DefaultOpenFallsBackToWorkspaceWhenToolUnavailable()
    {
        if (File.Exists(ToolLayout.FilePath)) File.Delete(ToolLayout.FilePath);
        try
        {
            new ToolLayout([], [], "daxing.gallery").Save();
            var vm = new MainWindowViewModel();
            try
            {
                vm.ApplyMarket(Catalog("daxing.gallery"));
                vm.NavigateToPageKey("workspace");
                Assert.False(vm.OpenDefaultToolOnStartup());
                Assert.IsType<MarketPageViewModel>(vm.CurrentPage);
            }
            finally { vm.Shutdown(); }
        }
        finally { if (File.Exists(ToolLayout.FilePath)) File.Delete(ToolLayout.FilePath); }
    }
}
