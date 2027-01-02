using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DxWorkbench.App.Controls;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views;
using DxWorkbench.App.Views.Dialogs;
using DxWorkbench.App.Views.Pages;
using Xunit;
using ShapePath = Avalonia.Controls.Shapes.Path;

[assembly: AvaloniaTestApplication(typeof(DxUi.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DxUi.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        // Headless rendering uses the real application resources without opening user data or a tray.
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", Path.Combine(Path.GetTempPath(), "dx-ui-" + Environment.ProcessId));
        return AppBuilder.Configure<DxWorkbench.App.App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

public class UiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfflineDocsReaderKeepsTextAndActionsWithinTheWindow(bool dark)
    {
        Theme(dark);await using var backend=new BackendClient();using var rpc=new Rpc(backend);using var vm=new DocsPageViewModel(rpc);
        vm.RawMarkdown="# 开发文档\n\n这是已保存的本地资料，断网后仍可以打开。\n\n## 构建与发布\n\n```sh\npython tools/dev.py build\n```\n\n| 平台 | 状态 |\n| --- | --- |\n| Windows | 离线可读 |\n| macOS | 离线可读 |";
        vm.Content="本地内容";vm.VersionText="本地修订 2";
        vm.Docs.Add(new("通用 · 开发与验证工作流","",false));vm.Docs.Add(new("Windows · 构建发版命令","",false));
        var page=new DocsPage{DataContext=vm};var window=new Window{Width=1120,Height=800,Content=page};
        try{window.Show();Dispatcher.UIThread.RunJobs();window.UpdateLayout();var reader=page.FindControl<DxWorkbench.App.Controls.LocalMarkdownView>("MarkdownReader")!;Assert.True(reader.Bounds.Width>300);Assert.Contains(reader.GetVisualDescendants().OfType<TextBlock>(),x=>x.Text=="开发文档");foreach(var button in page.GetVisualDescendants().OfType<Button>().Where(x=>x.IsEffectivelyVisible&&x.Bounds.Width>0)){var point=button.TranslatePoint(default,window);if(point is null)continue;Assert.True(point.Value.X+button.Bounds.Width<=window.ClientSize.Width+2,$"Button clipped: {button.Content}");}Save(window,dark?"workbench-docs-dark":"workbench-docs-light");}
        finally{window.Close();}
    }
    private static void Theme(bool dark) => Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static double Luminance(Color color)
    {
        static double Linear(byte c) => c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }
    private static double Contrast(Color a, Color b)
    {
        var x = Luminance(a); var y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
    private static void Save(Window window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("DXB_UI_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        window.UpdateLayout();
        using var frame = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height));
        frame.Render(window);
        frame.Save(Path.Combine(dir, name + ".png"));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckGlyphContrastsInEverySelectedState(bool dark)
    {
        Theme(dark);
        var check = new CheckBox { Content = "启用每日自动打卡", IsChecked = true };
        var window = new Window { Width = 360, Height = 120, Content = check };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            void Verify()
            {
                var glyph = check.GetVisualDescendants().OfType<ShapePath>().Single(p => p.Name == "CheckGlyph");
                var box = check.GetVisualDescendants().OfType<Border>().Single(p => p.Name == "NormalRectangle");
                Assert.True(Contrast(ColorOf(glyph.Fill), ColorOf(box.Background)) >= 4.5,
                    $"Insufficient check contrast: {glyph.Fill} on {box.Background}");
            }
            Verify();
            check.IsThreeState = true;
            check.IsChecked = null;
            Verify();
            check.IsChecked = true;
            var point = check.TranslatePoint(new Point(12, 16), window)!.Value;
            window.MouseMove(point);
            Verify();
            window.MouseDown(point, MouseButton.Left);
            Verify();
            window.MouseUp(point, MouseButton.Left);
            check.IsChecked = true;
            check.IsEnabled = false;
            Verify();
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ButtonsCenterContentsAndKeepPrimaryContrast(bool dark)
    {
        Theme(dark);
        var button = new Button { Content = "添加账号", Width = 140 };
        button.Classes.Add("primary");
        var window = new Window { Width = 360, Height = 160, Content = button };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().First();
            Assert.Equal(HorizontalAlignment.Center, presenter.HorizontalContentAlignment);
            Assert.Equal(VerticalAlignment.Center, presenter.VerticalContentAlignment);
            var text = presenter.GetVisualDescendants().OfType<TextBlock>().First();
            var origin = text.TranslatePoint(default, button)!.Value;
            Assert.InRange(Math.Abs(origin.X + text.Bounds.Width / 2 - button.Bounds.Width / 2), 0, 1.5);
            Assert.InRange(Math.Abs(origin.Y + text.Bounds.Height / 2 - button.Bounds.Height / 2), 0, 1.5);
            Assert.True(Contrast(ColorOf(presenter.Foreground), ColorOf(presenter.Background)) >= 4.5);
            window.MouseMove(button.TranslatePoint(new Point(20, 16), window)!.Value);
            Assert.True(Contrast(ColorOf(presenter.Foreground), ColorOf(presenter.Background)) >= 4.5);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DialogsRenderCenteredActionsAndSupportKeyboard(bool dark)
    {
        Theme(dark);
        var message = new MessageDialog();
        message.Configure("安装更新", "更新包已下载并校验完成。\n安装后工作台会自动重启。", "安装并重启", "取消");
        try
        {
            message.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Avalonia.Media.TextAlignment.Center, message.FindControl<TextBlock>("HeaderText")!.TextAlignment);
            Assert.Equal(Avalonia.Media.TextAlignment.Center, message.FindControl<TextBlock>("MessageText")!.TextAlignment);
            var buttons = message.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("dialog-action")).ToList();
            Assert.Equal(2, buttons.Count);
            Assert.All(buttons, b => Assert.Equal(HorizontalAlignment.Center, b.HorizontalContentAlignment));
            Save(message, dark ? "dialog-dark" : "dialog-light");
            message.KeyPressQwerty(PhysicalKey.Escape, default);
            Assert.False(message.IsVisible);
            Assert.False(message.Confirmed);
        }
        finally { message.Close(); }

        var account = new AccountDialog();
        try { account.Show(); Dispatcher.UIThread.RunJobs(); Save(account, dark ? "account-dark" : "account-light"); }
        finally { account.Close(); }

        var prompt = new PromptDialog();
        prompt.Configure("批量添加", "每行输入一个项目", "第一行\n第二行", multiline: true, password: false);
        try
        {
            prompt.Show();
            Dispatcher.UIThread.RunJobs();
            var input = prompt.FindControl<TextBox>("InputBox")!;
            Assert.Equal(VerticalAlignment.Top, input.VerticalContentAlignment);
            Save(prompt, dark ? "prompt-dark" : "prompt-light");
            input.SelectionStart = input.SelectionEnd = input.CaretIndex = input.Text!.Length;
            prompt.KeyPressQwerty(PhysicalKey.Enter, default);
            Assert.True(prompt.IsVisible); // Enter edits a multiline value; Ctrl+Enter confirms.
            prompt.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.False(prompt.IsVisible);
            Assert.NotNull(prompt.Result);
            Assert.Contains("第一行", prompt.Result);
        }
        finally { prompt.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FocusAndDangerStatesUseTheActivePalette(bool dark)
    {
        Theme(dark);
        var input = new TextBox { Text = "编辑内容" };
        var danger = new Button { Content = "删除项目", Width = 140 };
        danger.Classes.Add("danger");
        var expander = new Expander { Header = "高级设置", HorizontalAlignment = HorizontalAlignment.Stretch };
        var window = new Window { Width = 440, Height = 280,
            Content = new StackPanel { Spacing = 12, Margin = new Thickness(24), Children = { input, danger, expander } } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            input.Focus();
            var border = input.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
            Assert.Equal(ColorOf(input.Background), ColorOf(border.Background));
            var header = expander.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ToggleButtonBackground");
            var app = Application.Current!;
            app.TryFindResource("CardBrush", app.ActualThemeVariant, out var cardBrush);
            Assert.Equal(ColorOf((IBrush)cardBrush!), ColorOf(header.Background));
            window.MouseMove(danger.TranslatePoint(new Point(20, 16), window)!.Value);
            var presenter = danger.GetVisualDescendants().OfType<ContentPresenter>().First();
            var text = presenter.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.True(Contrast(ColorOf(text.Foreground), ColorOf(presenter.Background)) >= 4.5);
            Save(window, dark ? "controls-dark" : "controls-light");
            Theme(!dark);
            Assert.Equal(ColorOf(input.Background), ColorOf(border.Background));
            Assert.True(Contrast(ColorOf(text.Foreground), ColorOf(presenter.Background)) >= 4.5);
        }
        finally { window.Close(); }

        Theme(dark);
        var gallery = new GalleryPage();
        var host = new Window { Width = 1080, Height = 720, Content = gallery };
        var menu = (ContextMenu)gallery.Resources["ItemMenu"]!;
        try
        {
            host.Show();
            menu.Open(gallery);
            Dispatcher.UIThread.RunJobs();
            var pill = (Border)((MenuItem)menu.Items[0]!).Header!;
            var text = ((StackPanel)pill.Child!).Children.OfType<TextBlock>().Last();
            Assert.True(Contrast(ColorOf(text.Foreground), ColorOf(pill.Background)) >= 4.5);
            var before = ColorOf(pill.Background);
            Theme(!dark);
            Assert.NotEqual(before, ColorOf(pill.Background));
            Assert.True(Contrast(ColorOf(text.Foreground), ColorOf(pill.Background)) >= 4.5);
        }
        finally { menu.Close(); host.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllPagesRenderAtSupportedWidths(bool dark)
    {
        Theme(dark);
        var vm = new MainWindowViewModel();
        var original = new MainWindow { DataContext = vm };
        var content = (Control)original.Content!;
        original.Content = null; // Reuse the actual shell without its backend-starting OnOpened handler.
        var window = new Window { DataContext = vm, Content = content, Width = 1080, Height = 720 };
        var workspace = original.FindControl<Grid>("Workspace")!;
        var menu = original.FindControl<ListBox>("PageMenu")!;
        original.FindControl<Border>("CaptionButtonSpacer")!.IsVisible = true;
        try
        {
            foreach (var nav in vm.AllPageLeaves)
            {
                nav.Page.Loaded = true; // fixtures only; no external site, keys or user accounts
                if (nav.Page is MarketPageViewModel market)
                {
                    var cards = new[] {"图片尺寸检查","商品标题检查","报价计算器","图片批处理","文案字数统计","产品图管理"};
                    market.Read(new RpcGenerated.MarketListResponse {
                        Items=cards.Select((name,i)=>new RpcGenerated.MarketListResponseItemsItemValue
                        {
                            Package=JsonSerializer.SerializeToElement(new {id=i==1?"sample.short-title":"daxing.tool"+i,name,
                                description=new[]{"读取所选图片的宽高，标记非正方形图片。","逐行检查标题长度、重复词和空格。","按进价与毛利率估算建议售价。","批量转换格式、调整尺寸并保留原图。","统计字数、行数与阅读时间。","管理多个工作区与图片备注。"}[i],
                                version="1.0.0",author=i==1?"示例作者":"大星网络",category=new[]{"图片","商品","商品","图片","内容","图片"}[i],action="text.count"}),
                            Installed=i is 1 or 3,Enabled=i is 1 or 3,Available=i==1?"1.1.0":null
                        }).ToList()
                    });
                }
                if (nav.Page is AiPageViewModel ai)
                {
                    ai.Checkin.ScheduleText = "计划任务已就绪";
                    ai.Checkin.Accounts.Add(new AccountRow { Label = "示例账号", Username = "demo@example.com", Enabled = true, PasswordSet = true });
                }
            }
            window.Show();
            foreach (var nav in vm.AllPageLeaves)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var menuItem = vm.NavItems.FirstOrDefault(entry => entry.Key == nav.Key);
                ListBoxItem? item = null;
                if (menuItem is not null)
                {
                    item = (ListBoxItem)menu.ContainerFromItem(menuItem)!;
                    var click = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(click, MouseButton.Left);
                    window.MouseUp(click, MouseButton.Left);
                }
                else
                {
                    Assert.True(vm.NavigateToPageKey(nav.Key));
                }
                Assert.Same(nav.Page, vm.CurrentPage);
                if (item is not null)
                {
                    Assert.True(item.IsSelected);
                    Assert.Equal(menuItem!.Title, Avalonia.Automation.AutomationProperties.GetName(item));
                    var indicator = item.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("nav-indicator"));
                    Assert.Equal(1, indicator.Opacity);
                }
                else
                {
                    Assert.Null(vm.SelectedNav);
                }
                nav.Page.Status = "";
                Dispatcher.UIThread.RunJobs();
                var tabs = window.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
                void CheckViewport(string suffix)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var width = window.ClientSize.Width;
                    Assert.Equal(width, workspace.Bounds.Width);
                    var menuPosition = menu.TranslatePoint(default, window)!.Value;
                    Assert.InRange(menuPosition.Y, 0, workspace.Bounds.Top - menu.Bounds.Height);
                    foreach (var entry in vm.NavItems)
                    {
                        var container = Assert.IsType<ListBoxItem>(menu.ContainerFromItem(entry));
                        var point = container.TranslatePoint(default, menu)!.Value;
                        Assert.InRange(point.X + container.Bounds.Width, 0, menu.Bounds.Width);
                        Assert.True(point.X >= 0);
                    }
                    foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0))
                    {
                        if (button.TranslatePoint(default, window) is { } point)
                            Assert.True(point.X >= -1 && point.X + button.Bounds.Width <= width + 1,
                                $"{nav.Key}{suffix} button {button.Content} is outside viewport: {point.X} + {button.Bounds.Width} > {width}");
                        if (nav.Page is GalleryPageViewModel && button.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("card")) is { } card)
                        {
                            var relative = button.TranslatePoint(default, card)!.Value;
                            Assert.True(relative.X >= -1 && relative.X + button.Bounds.Width <= card.Bounds.Width + 1,
                                $"Gallery action {button.Content} is clipped by its card at {suffix}");
                        }
                    }
                    var captionReserve = window.GetVisualDescendants().OfType<Border>()
                        .SingleOrDefault(b => b.Name == "CaptionButtonSpacer" && b.IsEffectivelyVisible);
                    if (captionReserve is not null)
                    {
                        var captionLeft = captionReserve.TranslatePoint(default, window)!.Value.X;
                        foreach (var command in new[] { vm.CycleThemeCommand, vm.ToggleLogCommand, vm.OpenDataDirCommand })
                        {
                            var titleButton = window.GetVisualDescendants().OfType<Button>()
                                .Single(b => ReferenceEquals(b.Command, command) && b.IsEffectivelyVisible);
                            var titleButtonPos = titleButton.TranslatePoint(default, window)!.Value;
                            Assert.True(titleButtonPos.X + titleButton.Bounds.Width <= captionLeft + 1,
                                $"Titlebar action overlaps system caption buttons at {nav.Key}{suffix}: {titleButtonPos.X + titleButton.Bounds.Width} > {captionLeft}");
                        }
                    }
                    Assert.True(content.Bounds.Width <= width + 1, $"Shell overflow: {content.Bounds} vs {window.ClientSize}");
                    Save(window, $"{nav.Key}{suffix}-{(dark ? "dark" : "light")}-{width}");
                }
                foreach (var width in new[] { 1080, 1280 })
                {
                    window.Width = width;
                    window.Height = width == 1080 ? 720 : 880;
                    if (nav.Page is GalleryPageViewModel browser) browser.PanelMode = GalleryPanelMode.Collapsed;
                    var count = tabs?.ItemCount ?? 1;
                    for (var tabIndex = 0; tabIndex < count; tabIndex++)
                    {
                        if (tabs is not null) tabs.SelectedIndex = tabIndex;
                        CheckViewport(tabIndex == 0 ? "" : "-tab" + tabIndex);
                    }
                    if (nav.Page is GalleryPageViewModel gallery)
                    {
                        gallery.Workspaces =
                        [
                            new("first", "新品素材", ["/fixture/product/商品主图", "/fixture/product/详情页素材"]),
                            new("second", "历史归档", []),
                        ];
                        Dispatcher.UIThread.RunJobs();
                        CheckViewport("-workspaces");
                        var entry = window.GetVisualDescendants().OfType<Button>()
                            .Single(button => Equals(button.CommandParameter, gallery.Workspaces[0])
                                && ReferenceEquals(button.Command, gallery.EnterWorkspaceCommand));
                        entry.Command!.Execute(entry.CommandParameter);
                        Assert.Equal("first", gallery.ActiveWorkspace?.Id);
                        foreach (var mode in new[] { GalleryPanelMode.Normal, GalleryPanelMode.Wide, GalleryPanelMode.Full })
                        { gallery.PanelMode = mode; CheckViewport("-" + mode); }
                        gallery.ReturnToWorkspacesCommand.Execute(null);
                        Assert.True(gallery.IsWorkspaceBoard);
                    }
                    if (nav.Page is AiPageViewModel ai)
                    {
                        var expander = window.GetVisualDescendants().OfType<Expander>().First();
                        expander.IsExpanded = true;
                        CheckViewport("-settings");
                        expander.IsExpanded = false;
                        Assert.Contains(window.GetVisualDescendants().OfType<TabItem>(),
                            item => Equals(item.Header, "每日打卡"));
                    }
                }
            }

            PageNav.Go("docs");
            Dispatcher.UIThread.RunJobs();
            Assert.IsType<DocsPageViewModel>(vm.CurrentPage);
            Assert.Null(vm.SelectedNav);
            Assert.Null(menu.SelectedItem);
            var tasksNav = vm.NavItems.Single(nav => nav.Key == "tasks");
            var tasksItem = (ListBoxItem)menu.ContainerFromItem(tasksNav)!;
            Assert.True(tasksItem.Focus());
            window.KeyPressQwerty(PhysicalKey.ArrowRight, default);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("plugin-pages", vm.SelectedNav?.Key);
            Assert.IsType<MarketPageViewModel>(vm.CurrentPage);
            Assert.Equal(new[] { "workspace", "tasks", "plugin-pages", "update" }, vm.NavItems.Select(nav => nav.Key));

            var logButton = window.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.ToggleLogCommand) && button.IsEffectivelyVisible);
            var logPosition = logButton.TranslatePoint(new Point(logButton.Bounds.Width / 2, logButton.Bounds.Height / 2), window)!.Value;
            window.MouseDown(logPosition, MouseButton.Left);
            window.MouseUp(logPosition, MouseButton.Left);
            window.UpdateLayout();
            Assert.True(vm.LogVisible);
            var after = logButton.TranslatePoint(new Point(logButton.Bounds.Width / 2, logButton.Bounds.Height / 2), window)!.Value;
            Assert.InRange(Math.Abs(after.X - logPosition.X), 0, 0.01);
            Assert.InRange(Math.Abs(after.Y - logPosition.Y), 0, 0.01);
        }
        finally { window.Close(); vm.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkCanvasChromeColorsFollowThemeTokens(bool dark)
    {
        Theme(dark);
        var gallery = new GalleryPage();
        var window = new Window { Width = 1080, Height = 720, Content = gallery };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var canvas = gallery.FindControl<MarkCanvas>("AiCanvas")!;
            var app = Application.Current!;

            void VerifyTokens()
            {
                Assert.True(app.TryFindResource("MarkAccentBrush", app.ActualThemeVariant, out var accent));
                Assert.True(app.TryFindResource("MarkBadgeBrush", app.ActualThemeVariant, out var badge));
                Assert.Equal(ColorOf((IBrush)accent!), ColorOf(canvas.AccentBrush));
                Assert.Equal(ColorOf((IBrush)badge!), ColorOf(canvas.BadgeBrush));
            }

            VerifyTokens();
            var accent = ColorOf(canvas.AccentBrush);
            var badge = ColorOf(canvas.BadgeBrush);
            Theme(!dark);
            Dispatcher.UIThread.RunJobs();
            VerifyTokens();
            Assert.NotEqual(accent, ColorOf(canvas.AccentBrush));
            Assert.NotEqual(badge, ColorOf(canvas.BadgeBrush));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AiTemplateRejectsMissingRequiredVariableBeforeRpc()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AiPageViewModel(rpc);
        using var doc = JsonDocument.Parse(TemplateFixture);
        vm.ApplyPromptTemplates(doc.RootElement);
        Assert.Equal(2, vm.Templates.Count);
        var translate = Assert.Single(vm.Templates, t => t.Id == "translate");
        Assert.Equal("文本翻译", translate.Name);
        Assert.Equal("英文", Assert.Single(translate.Variables, v => v.Name == "target").Value);
        Assert.True(vm.HasSelectedTemplateVariables);
        Assert.Same(translate, vm.SelectedTemplate);

        await vm.RunTemplateCommand.ExecuteAsync(null);
        Assert.Contains("请填写必填变量：待翻译文字", vm.TemplateStatus);
        Assert.False(vm.Busy);
        Assert.Equal("", vm.TemplateResultText);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AiToolsTabShowsTemplatesVariablesAndResultWithinSupportedWidths(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AiPageViewModel(rpc);
        using var doc = JsonDocument.Parse(TemplateFixture);
        vm.ApplyPromptTemplates(doc.RootElement);
        Assert.NotNull(vm.SelectedTemplate);
        vm.SelectedTemplate!.Variables[0].Value = "新品上市文案";
        vm.TemplateStatus = "完成 · 128 字";
        vm.TemplateResultText = "Hello, new product launch copy.\n第二行结果";
        vm.TemplateResultMeta = "完成";
        vm.TemplateFiles.Add(new MediaFile { Path = @"D:\素材\输出\海报_01.png" });

        foreach (var width in new[] { 1080, 1280 })
        {
            var page = new AiPage { DataContext = vm };
            var host = new Window { Width = width, Height = width == 1080 ? 720 : 880, Content = page };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var tabs = page.GetVisualDescendants().OfType<TabControl>().Single();
                var index = -1;
                for (var i = 0; i < tabs.Items.Count; i++)
                    if (tabs.Items[i] is TabItem item && Equals(item.Header, "AI 工具")) index = i;
                Assert.True(index >= 0, "AI 工具 tab not found");
                tabs.SelectedIndex = index;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();

                var label = $"ai-tools-{width}-{(dark ? "dark" : "light")}";
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "文本翻译");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBox>(),
                    t => t.IsEffectivelyVisible && t.Text == "新品上市文案");
                Assert.Contains(page.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.IsEffectivelyVisible && (t.Text ?? "").Contains("Hello, new product"));
                AssertViewportFits(host, label);
                Save(host, label);
            }
            finally { host.Close(); }
        }
    }

    private const string TemplateFixture = """
        {"templates":[
          {"id":"translate","name":"文本翻译","description":"把一段文字翻译成目标语言。","kind":"chat","model":"","variables":[
            {"name":"text","label":"待翻译文字","default":"","required":true},
            {"name":"target","label":"目标语言","default":"英文","required":false}
          ]},
          {"id":"poster","name":"主题海报","description":"按主题生成海报。","kind":"image","model":"seedream","variables":[
            {"name":"topic","label":"海报主题","default":"","required":true}
          ]}
        ],"total":2,"dir":"prompts"}
        """;

    [AvaloniaFact]
    public async Task AiPageShowsSavedDefaultModelsInBoundSelectors()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AiPageViewModel(rpc);
        var page = new AiPage { DataContext = vm };
        var window = new Window { Width = 1080, Height = 720, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var response = new RpcGenerated.AiGetResponse
            {
                ChatModel = "gem-3.8-flash",
                ImageModel = "tt-image-2.5",
                VideoModel = "seedance-2.0-anci",
                AudioModel = "suno-v6",
                Models =
                [
                    new() { Name = "gem-3.8-flash", Kind = "chat" },
                    new() { Name = "tt-image-2.5", Kind = "image" },
                    new() { Name = "seedance-2.0-anci", Kind = "video" },
                    new() { Name = "suno-v6", Kind = "audio" },
                ],
            };
            vm.Apply(response);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var chatBox = page.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => ReferenceEquals(c.ItemsSource, vm.ChatModels));
            Assert.Equal("gem-3.8-flash", chatBox.SelectedItem);
            Assert.Equal("gem-3.8-flash", vm.ChatModel);
            Assert.Equal("tt-image-2.5", vm.ImageModel);
            Assert.Equal("seedance-2.0-anci", vm.VideoModel);
            Assert.Equal("suno-v6", vm.AudioModel);

            // Reloading the same config must keep the bound ComboBox selection (it clears and refills the list).
            vm.Apply(response);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal("gem-3.8-flash", chatBox.SelectedItem);
            Assert.Equal("gem-3.8-flash", vm.ChatModel);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageBatchAndTasksStayInsideSupportedWidths(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        foreach (var width in new[] { 1080, 1280 })
        {
            var pageVm = new ImageBatchPageViewModel(rpc);
            var batchVm = pageVm.Batch;
            batchVm.Rows.Add(new ImageBatchRow("商品主图_A.jpg", "已完成", "860 KB → 420 KB", @"D:\素材\新品\主图\商品主图_A.jpg"));
            batchVm.Rows.Add(new ImageBatchRow("详情页_B.png", "处理中", "长边 4032px → 2000px", @"D:\素材\新品\主图\详情页_B.png"));
            batchVm.SourceText = @"D:\素材\新品\主图\商品主图_A.jpg" + Environment.NewLine + @"D:\素材\新品\主图\详情页_B.png";
            batchVm.OutputParent = @"D:\素材\压缩输出";
            batchVm.Summary = "已统计 12 张图片";
            batchVm.Warnings = "有 1 张图片低于跳过阈值，将按规则跳过。";
            batchVm.ResultDir = @"D:\素材\压缩输出\_压缩版_20261218_1027_01";
            batchVm.Status = "处理中：3 / 12";
            batchVm.Progress = 25;
            var batch = new Window { Width = width, Height = 820, Content = new ImageBatchPage { DataContext = pageVm } };
            try
            {
                batch.Show();
                Dispatcher.UIThread.RunJobs();
                batch.UpdateLayout();
                AssertViewportFits(batch, $"image-batch-{width}-{(dark ? "dark" : "light")}");
                foreach (var label in new[] { "打开结果目录", "停止", "开始处理" })
                {
                    var button = batch.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
                    var pos = button.TranslatePoint(default, batch)!.Value;
                    Assert.True(pos.Y >= 0 && pos.Y + button.Bounds.Height <= batch.ClientSize.Height + 1,
                        $"image-batch-{width}: footer button {label} clipped vertically: {pos.Y} + {button.Bounds.Height} > {batch.ClientSize.Height}");
                }
                Save(batch, $"image-batch-{width}-{(dark ? "dark" : "light")}");
            }
            finally { batch.Close(); }

            var tasksVm = new TestTasksVm(rpc);
            var page = new TasksPage { DataContext = tasksVm };
            var host = new Window { Width = width, Height = width == 1080 ? 720 : 880, Content = page };
            try
            {
                tasksVm.SetSnapshot(
                    new[]
                    {
                        ScheduleTaskRow("sch-1", "每天检查更新", "update.check", "设置与更新 · update.check",
                            "daily", "09:00", 0, "", true, "每天 09:00", "2026-12-30 09:00",
                            "2026-12-29 09:00", "success", "", "当前 2.4.13 · 已是最新"),
                    },
                    new[]
                    {
                        new TasksPageViewModel.ScheduleMethodRow("update.check", "设置与更新 · update.check",
                            "daxing.update", "official", "检查更新"),
                    });
                tasksVm.DetailText = "名称：每天检查更新\n接口：设置与更新 · update.check\n计划：每天 09:00 · 已启用\n下次执行：2026-12-30 09:00";
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                AssertViewportFits(host, $"tasks-{width}-{(dark ? "dark" : "light")}");
                Save(host, $"tasks-{width}-{(dark ? "dark" : "light")}");

                tasksVm.NewTaskCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                AssertViewportFits(host, $"tasks-editor-{width}-{(dark ? "dark" : "light")}");
                Save(host, $"tasks-editor-{width}-{(dark ? "dark" : "light")}");
                tasksVm.CancelEditCommand.Execute(null);

                tasksVm.SearchText = "不存在";
                tasksVm.SelectedFilter = "已停用";
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var clear = host.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "清除筛选"));
                Assert.True(clear.IsEffectivelyVisible);
                Assert.Contains("没有匹配", tasksVm.NoTasksText);
                AssertViewportFits(host, $"tasks-filtered-{width}-{(dark ? "dark" : "light")}");
                Save(host, $"tasks-filtered-{width}-{(dark ? "dark" : "light")}");
            }
            finally { host.Close(); tasksVm.Dispose(); }
        }
    }

    [AvaloniaFact]
    public async Task TasksSearchStatusFilterAndClearStayInSync()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestTasksVm(rpc);
        vm.SetSnapshot(
            new[]
            {
                ScheduleTaskRow("sch-1", "每天检查更新", "update.check", "设置与更新 · update.check",
                    "daily", "09:00", 0, "", true, "每天 09:00", "2026-12-30 09:00",
                    "2026-12-29 09:00", "success", "", "当前 2.4.13 · 已是最新"),
                ScheduleTaskRow("sch-2", "AI 对话", "ai.chat", "AI 应用 · ai.chat",
                    "interval", "", 30, "", true, "每 30 分钟", "2026-12-29 10:30",
                    "2026-12-29 10:00", "failed", "网络超时", ""),
                ScheduleTaskRow("sch-3", "清理图片缓存", "imagebatch.clear", "图片批处理 · imagebatch.clear",
                    "daily", "23:00", 0, "", false, "每天 23:00", "", "", "never", "", ""),
            },
            new[]
            {
                new TasksPageViewModel.ScheduleMethodRow("update.check", "设置与更新 · update.check",
                    "daxing.update", "official", "检查更新"),
            });

        Assert.Equal(3, vm.TaskCount);
        Assert.Equal("每天检查更新", vm.Tasks[0].Name);
        Assert.False(vm.HasFilters);

        vm.SearchText = "超时";
        Assert.Equal(1, vm.TaskCount);
        Assert.Equal("AI 对话", vm.Tasks[0].Name);
        Assert.Equal("筛选结果：1 / 3 个定时任务", vm.FilterSummary);
        Assert.False(vm.NoTasks);

        vm.SearchText = "update.check";
        Assert.Equal(1, vm.TaskCount);
        Assert.Equal("sch-1", vm.Tasks[0].Id);

        vm.SearchText = "不存在";
        Assert.Equal(0, vm.TaskCount);
        Assert.True(vm.NoTasks);
        Assert.Contains("匹配", vm.NoTasksText);

        vm.SearchText = "";
        vm.SelectedFilter = "已停用";
        Assert.Equal(1, vm.TaskCount);
        Assert.Equal("清理图片缓存", vm.Tasks[0].Name);
        Assert.Equal("清理图片缓存", vm.SelectedTask?.Name);

        vm.SelectedFilter = "已启用";
        Assert.Equal(2, vm.TaskCount);
        Assert.All(vm.Tasks, row => Assert.True(row.Enabled));

        vm.SearchText = "不存在";
        Assert.Equal(0, vm.TaskCount);
        Assert.True(vm.NoTasks);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal("", vm.SearchText);
        Assert.Equal("全部", vm.SelectedFilter);
        Assert.False(vm.HasFilters);
        Assert.Equal(3, vm.TaskCount);
        Assert.Equal("", vm.FilterSummary);
    }

    private static TasksPageViewModel.ScheduleRow ScheduleTaskRow(
        string id, string name, string method, string label, string frequency, string time,
        int intervalMinutes, string runAt, bool enabled, string scheduleText, string nextRun,
        string lastRun, string status, string error, string result) => new(
        id, name, method, label, "{\"force\":true}", frequency, time, intervalMinutes, runAt, enabled,
        scheduleText, nextRun, lastRun, status, error, result, "2026-12-29 08:00", "2026-12-29 08:00");

    private sealed class TestTasksVm(Rpc rpc) : TasksPageViewModel(rpc)
    {
        public void SetSnapshot(IEnumerable<TasksPageViewModel.ScheduleRow> rows,
            IEnumerable<TasksPageViewModel.ScheduleMethodRow> methods) => ReplaceSnapshot(rows, methods);
    }

    private static void AssertViewportFits(Window window, string label)
    {
        var width = window.ClientSize.Width;
        foreach (var control in window.GetVisualDescendants().OfType<Control>()
                     .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 &&
                                 c is Button or TextBox or TextBlock or ComboBox or SelectableTextBlock))
        {
            if (control.TranslatePoint(default, window) is not { } point) continue;
            Assert.True(point.X >= -1 && point.X + control.Bounds.Width <= width + 1,
                $"{label}: {control.GetType().Name} outside viewport: {point.X} + {control.Bounds.Width} > {width}");
        }
    }

    [AvaloniaFact]
    public void WindowsTitleBarMergesNavigationIntoSystemTitleBar()
    {
        if (!OperatingSystem.IsWindows()) return;
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };
        try
        {
            Assert.True(window.ExtendClientAreaToDecorationsHint);
            Assert.Equal(ExtendClientAreaChromeHints.PreferSystemChrome, window.ExtendClientAreaChromeHints);
            Assert.Equal(40, window.ExtendClientAreaTitleBarHeightHint);
            var spacer = window.FindControl<Border>("CaptionButtonSpacer")!;
            Assert.True(spacer.IsVisible);
            Assert.Equal(138, spacer.Width);
        }
        finally { vm.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AboutUpdateProgressBarStaysVisibleAndInsideWindow(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc)
        {
            ShowUpdateProgress = true,
            UpdateProgress = 64,
            ProgressText = "正在替换文件，请稍候…",
        };
        foreach (var width in new[] { 1080, 1280 })
        {
            var page = new AboutPage { DataContext = vm };
            var window = new Window { Width = width, Height = 800, Content = page };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var bar = page.GetVisualDescendants().OfType<ProgressBar>()
                    .FirstOrDefault(x => x.IsEffectivelyVisible && Math.Abs(x.Value - 64) < 0.1);
                Assert.NotNull(bar);
                Assert.Contains("update-progress", bar!.Classes);
                var app = Application.Current!;
                Assert.True(app.TryFindResource("AccentSolidBrush", app.ActualThemeVariant, out var accent));
                Assert.Equal(ColorOf((IBrush)accent!), ColorOf(bar.Foreground));
                Assert.True(bar!.Bounds.Width > 100);
                var point = bar.TranslatePoint(default, window);
                Assert.NotNull(point);
                Assert.True(point!.Value.X >= -1 && point.Value.X + bar.Bounds.Width <= window.ClientSize.Width + 1);
                Save(window, $"about-update-progress-{width}-{(dark ? "dark" : "light")}");
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task PublicRepositoryLinksWorkWithoutSourceOrToken()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc) { SettingsIndex = 5 };
        var page = new AboutPage { DataContext = vm };
        var window = new Window { Width = 860, Height = 680, Content = page };
        try
        {
            window.Show();
            vm.SettingsIndex = 5;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var button = page.FindControl<Button>("OpenSourceMenu")!;
            Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            Assert.Null(button.Command);
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            var links = ((StackPanel)flyout.Content!).Children.OfType<Button>().ToList();
            Assert.Equal(3, links.Count);
            Assert.All(links, b => Assert.Same(vm.Release.OpenRepositoryCommand, b.Command));
            Assert.Equal("https://github.com/liulei0920a-eng/daxing-workbench",
                ReleasePanelViewModel.RepositoryUrl((string?)links[0].CommandParameter));
            Assert.Equal("https://gitee.com/ldaxing/daxing-workbench",
                ReleasePanelViewModel.RepositoryUrl((string?)links[1].CommandParameter));
            Assert.Equal("https://52agent.cn",
                ReleasePanelViewModel.RepositoryUrl((string?)links[2].CommandParameter));
            flyout.Hide();
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AboutUpdateOffersOneClickAndKeepsManualStepButtons(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc);
        var page = new AboutPage { DataContext = vm };
        var window = new Window { Width = 1080, Height = 820, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var buttons = page.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0).ToList();
            var oneClick = buttons.Single(b => (b.Content as string) == "一键更新");
            Assert.Contains("primary", oneClick.Classes);
            Assert.Same(vm.OneClickUpdateCommand, oneClick.Command);
            foreach (var label in new[] { "检查更新", "下载更新", "安装并重启", "跳过此版本" })
            {
                var button = buttons.Single(b => (b.Content as string) == label);
                Assert.NotNull(button.Command);
            }
            Assert.False(buttons.Single(b => (b.Content as string) == "安装并重启").IsEnabled);
            foreach (var button in buttons)
            {
                var point = button.TranslatePoint(default, window);
                if (point is null) continue;
                Assert.True(point.Value.X >= -1 && point.Value.X + button.Bounds.Width <= window.ClientSize.Width + 1,
                    $"About button clipped: {button.Content} at {point.Value.X}+{button.Bounds.Width}");
            }
            Save(window, $"about-one-click-update-{(dark ? "dark" : "light")}");
        }
        finally { window.Close(); }
    }

    private sealed class FakeOneClickUpdateVm(Rpc rpc) : AboutPageViewModel(rpc)
    {
        public List<string> Calls { get; } = new();
        public string StagePath { get; init; } = "";

        protected override Task<JsonElement> RunUpdateCheckJobAsync(bool force, Action<JobProgress>? onProgress, int timeoutMs)
        {
            Calls.Add($"check:force={force}");
            using var doc = JsonDocument.Parse("""{"newer":true,"current":"2.4.14","version":"9.9.9","size":1048576}""");
            return Task.FromResult(doc.RootElement.Clone());
        }

        protected override Task<JsonElement> RunUpdateDownloadJobAsync(Action<JobProgress>? onProgress, int timeoutMs)
        {
            Calls.Add("download");
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                stage = StagePath,
                version = "9.9.9",
                cache_bytes = 1048576,
            }));
            return Task.FromResult(doc.RootElement.Clone());
        }

        protected override Task RunUpdateInstallAsync(string stage)
        {
            Calls.Add("install:" + stage);
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyUpdateVm(Rpc rpc, bool fail) : AboutPageViewModel(rpc)
    {
        protected override Task<JsonElement> RunUpdateCheckJobAsync(bool force, Action<JobProgress>? onProgress, int timeoutMs)
            => fail ? throw new Exception("UpdateMacError: 连接更新服务超时，请稍后重试。") :
                Task.FromResult(JsonSerializer.SerializeToElement(new { newer=false, no_release=true }));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateCheckAlwaysClearsThePendingState(bool fail)
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new EmptyUpdateVm(rpc, fail);
        foreach (var command in new[] { vm.OneClickUpdateCommand, vm.CheckCommand })
        {
            vm.NewVersion = "9.9.9";
            await command.ExecuteAsync(null);
            Assert.False(vm.HasUpdate);
            Assert.False(vm.ShowUpdateProgress);
            Assert.False(vm.UpdateProgressIndeterminate);
            Assert.Empty(vm.ProgressText);
            Assert.Contains(fail ? "失败" : "暂无正式版", vm.LastCheck);
            Assert.StartsWith(fail ? "检查失败：连接" : "暂无正式安装包", vm.UpdateStatus);
            Assert.DoesNotContain("正在", vm.LastCheck);
        }
    }

    [AvaloniaFact]
    public async Task OneClickUpdateRunsCheckDownloadAndInstallInOrder()
    {
        var stage = Path.Combine(Path.GetTempPath(), "dx-oneclick-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            await using var backend = new BackendClient();
            using var rpc = new Rpc(backend);
            using var vm = new FakeOneClickUpdateVm(rpc) { StagePath = stage };
            await vm.OneClickUpdateCommand.ExecuteAsync(null);

            Assert.Equal(new[] { "check:force=True", "download", "install:" + stage }, vm.Calls);
            Assert.True(vm.CanInstall);
            Assert.False(vm.Busy);
            Assert.StartsWith("已启动替换脚本", vm.UpdateStatus);
            Assert.Contains("会自动重启", vm.UpdateStatus);
            Assert.Contains("完成后会自动重启", vm.ProgressText);
            Assert.Contains("已下载 v9.9.9", vm.StagedText);
            Assert.Contains("发现 v9.9.9", vm.LastCheck);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AboutBusinessDatabaseTabFitsSupportedWidthsAndBindsActions(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc)
        {
            BusinessHost = "mysql.example.com",
            BusinessPort = "3306",
            BusinessDatabase = "dx_workbench_test",
            BusinessUsername = "dx_sync",
            BusinessPasswordHint = "已保存密码（留空保留）",
            BusinessTls = "校验证书（推荐）",
            BusinessLocalPath = @"D:\数据\DailyCheckin\business\business.db",
            BusinessCounts = "本地 12 条业务记录 · 本地数据结构 3 项 · 待同步 3 条",
            BusinessLastSync = "最近同步 2026-12-20 10:10:00",
            BusinessStatus = "远程连接已配置，可手动同步；本地和服务器均已修改的记录会暂停，确认保留版本后再同步。",
            BusinessLocalDataSummary = "已收录 4 项本地数据结构 · 已保存 1 项 · 待同步 1 条",
            BusinessLocalDataStatus = "已保存 1 项到业务数据库；待同步 1 条",
        };
        vm.BusinessLocalDataRows.Add(new AboutPageViewModel.BusinessLocalDataRow(
            "config", "工作台配置", "基础配置 · 6 个配置分区", "已保存到数据库", true));
        vm.BusinessLocalDataRows.Add(new AboutPageViewModel.BusinessLocalDataRow(
            "prompts", "提示词模板", "内容数据 · 2 个模板", "未保存到数据库", true));
        vm.BusinessConflict = null;

        foreach (var width in new[] { 1080, 1280 })
        {
            vm.BusinessConflict = null;
            var page = new AboutPage { DataContext = vm };
            var host = new Window { Width = width, Height = width == 1080 ? 720 : 880, Content = page };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var tabs = page.GetVisualDescendants().OfType<TabControl>().Single();
                var index = -1;
                for (var i = 0; i < tabs.Items.Count; i++)
                    if (tabs.Items[i] is TabItem item && Equals(item.Header, "业务数据")) index = i;
                Assert.True(index >= 0, "业务数据 tab not found");
                tabs.SelectedIndex = index;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();

                Assert.Equal("业务数据", Assert.IsType<TabItem>(tabs.SelectedItem).Header);
                var status = page.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.IsEffectivelyVisible && t.Text == vm.BusinessStatus);
                Assert.Equal(TextWrapping.Wrap, status.TextWrapping);
                var path = page.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.IsEffectivelyVisible && t.Text == vm.BusinessLocalPath);
                Assert.Equal(TextWrapping.Wrap, path.TextWrapping);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.BusinessCounts);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBox>(),
                    t => t.IsEffectivelyVisible && t.Text == "mysql.example.com");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBox>(),
                    t => t.IsEffectivelyVisible && t.PasswordChar == '●');

                static Button ButtonByContent(Control root, string content) =>
                    root.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.IsEffectivelyVisible && Equals(b.Content, content));

                foreach (var (text, command) in new (string, object?)[]
                         {
                             ("保存全部到数据库", vm.SaveAllLocalDataCommand),
                             ("保存连接", vm.SaveBusinessCommand),
                             ("测试连接", vm.TestBusinessCommand),
                             ("同步数据", vm.SyncBusinessCommand),
                             ("断开连接", vm.DisconnectBusinessCommand),
                             ("解除同步关系", vm.DetachBusinessCommand),
                         })
                {
                    var button = ButtonByContent(page, text);
                    Assert.Same(command, button.Command);
                    Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0);
                }
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.BusinessLocalDataSummary);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "工作台配置");
                var saveRow = page.GetVisualDescendants().OfType<Button>()
                    .First(b => b.IsEffectivelyVisible && Equals(b.Content, "保存"));
                Assert.Same(vm.SaveLocalDataCommand, saveRow.Command);
                Assert.IsType<AboutPageViewModel.BusinessLocalDataRow>(saveRow.CommandParameter);

                Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                    b => b.IsEffectivelyVisible && Equals(b.Content, "保留本机版本"));
                vm.BusinessConflict = new AboutPageViewModel.ConflictChoice(
                    "product", "P-1001", "local-token-1234567890", "remote-token-0987654321");
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var keepLocal = ButtonByContent(page, "保留本机版本");
                var keepRemote = ButtonByContent(page, "采用服务器版本");
                Assert.Same(vm.KeepLocalBusinessCommand, keepLocal.Command);
                Assert.Same(vm.KeepRemoteBusinessCommand, keepRemote.Command);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.BusinessStatus);

                var label = $"about-business-{width}-{(dark ? "dark" : "light")}";
                AssertViewportFits(host, label);
                Save(host, label);
            }
            finally { host.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AboutConfigBackupTabFitsSupportedWidthsAndBindsActions(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc);
        var backup = new AboutPageViewModel.DatabaseBackupChoice(
            "backup-20261220", "2026-12-20T02:10:00Z", "大星网络本机", "Windows", "1.9.61", 128000);
        vm.DatabaseBackups.Add(backup);
        vm.DatabaseBackups.Add(new AboutPageViewModel.DatabaseBackupChoice(
            "backup-20261219", "2026-12-19T13:45:00Z", "另一台电脑", "Windows", "1.9.61", 126000));
        vm.SelectedDatabaseBackup = backup;
        vm.ConfigBackupPassword = "backup-pass-123";
        vm.HasPreviousBackups = true;
        vm.HasNextBackups = true;
        vm.ConfigBackupStatus = "共 2 份备份 · 当前第 1–2 份";
        vm.FixBackupPaths = true;
        vm.ImportFileName = "大星网络工作台-配置-20261220.json";
        vm.ImportSummary = "包含 2 个打卡账号、3 个下载关键词和 4 个图库工作区";
        vm.ImportWarnings = "部分输出路径在当前电脑不存在，导入时会按勾选项自动调整。";

        foreach (var width in new[] { 1080, 1280 })
        {
            var page = new AboutPage { DataContext = vm };
            var host = new Window { Width = width, Height = width == 1080 ? 720 : 880, Content = page };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var tabs = page.GetVisualDescendants().OfType<TabControl>().Single();
                var index = -1;
                for (var i = 0; i < tabs.Items.Count; i++)
                    if (tabs.Items[i] is TabItem item && Equals(item.Header, "配置备份")) index = i;
                Assert.True(index >= 0, "配置备份 tab not found");
                tabs.SelectedIndex = index;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();

                Assert.Equal("配置备份", Assert.IsType<TabItem>(tabs.SelectedItem).Header);
                var status = page.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.IsEffectivelyVisible && t.Text == vm.ConfigBackupStatus);
                Assert.Equal(TextWrapping.Wrap, status.TextWrapping);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "数据库配置备份");
                Assert.Contains(page.GetVisualDescendants().OfType<ComboBox>(),
                    c => c.IsEffectivelyVisible && ReferenceEquals(c.SelectedItem, backup));
                Assert.Contains(page.GetVisualDescendants().OfType<CheckBox>(),
                    c => c.IsEffectivelyVisible && Equals(c.Content, "自动调整原电脑上已失效的路径") && c.IsChecked == true);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBox>(),
                    t => t.IsEffectivelyVisible && t.PasswordChar == '●');

                static Button ButtonByContent(Control root, string content) =>
                    root.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.IsEffectivelyVisible && Equals(b.Content, content));

                foreach (var (label, command) in new (string, object?)[]
                         {
                             ("上传当前配置", vm.UploadDatabaseConfigCommand),
                             ("刷新备份列表", vm.RefreshDatabaseBackupsCommand),
                             ("上一页", vm.PreviousDatabaseBackupsCommand),
                             ("下一页", vm.NextDatabaseBackupsCommand),
                             ("下载并恢复配置", vm.RestoreDatabaseConfigCommand),
                         })
                {
                    var button = ButtonByContent(page, label);
                    Assert.Same(command, button.Command);
                    Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0);
                }

                AssertViewportFits(host, $"about-config-backup-{width}-{(dark ? "dark" : "light")}");
                Save(host, $"about-config-backup-{width}-{(dark ? "dark" : "light")}");
            }
            finally { host.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginInstallDialogWalksThroughIntroConfirmCompleteAndError(bool dark)
    {
        Theme(dark);
        var info = new PluginInstallInfo("产品图管理", "daxing.gallery", "2.4.9", "大星网络",
            "管理多个图片工作区、备注和回收站。", "官方 · 大星网络", "图片", "native",
            "产品图管理 v2.4.9 · 大星网络\n安装后启用全部功能", "ABCDEF012345", false, false);
        var calls = 0;
        var dialog = new PluginInstallDialog();
        dialog.Configure(info, (_, _) => { calls++; return Task.CompletedTask; });
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(1, dialog.Step);
            Assert.True(dialog.FindControl<StackPanel>("IntroPanel")!.IsVisible);
            Assert.False(dialog.FindControl<StackPanel>("ConfirmPanel")!.IsVisible);
            Assert.Equal("下一步", dialog.FindControl<Button>("NextButton")!.Content);
            Assert.True(dialog.ClientSize.Width <= 640);

            dialog.GoNext();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(2, dialog.Step);
            Assert.True(dialog.FindControl<StackPanel>("ConfirmPanel")!.IsVisible);
            Assert.False(dialog.FindControl<StackPanel>("IntroPanel")!.IsVisible);
            Assert.Equal("开始安装", dialog.FindControl<Button>("NextButton")!.Content);
            Assert.True(dialog.FindControl<Button>("BackButton")!.IsVisible);
            Save(dialog, dark ? "plugin-install-confirm-dark" : "plugin-install-confirm-light");

            await dialog.InstallAsync();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(3, dialog.Step);
            Assert.True(dialog.Installed);
            Assert.Equal(1, calls);
            Assert.True(dialog.FindControl<StackPanel>("DonePanel")!.IsVisible);
            Assert.Equal("完成", dialog.FindControl<Button>("NextButton")!.Content);
            Assert.True(dialog.ClientSize.Height <= 720);
            Save(dialog, dark ? "plugin-install-done-dark" : "plugin-install-done-light");
        }
        finally { dialog.Close(); }

        var failing = new PluginInstallDialog();
        failing.Configure(info, (_, _) => throw new InvalidOperationException("模拟安装失败"));
        try
        {
            failing.Show();
            Dispatcher.UIThread.RunJobs();
            failing.GoNext();
            await failing.InstallAsync();
            Dispatcher.UIThread.RunJobs();
            failing.UpdateLayout();
            Assert.False(failing.Installed);
            Assert.Equal("安装失败", failing.FindControl<TextBlock>("HeaderText")!.Text);
            Assert.True(failing.FindControl<Border>("ErrorBox")!.IsVisible);
            Assert.Contains("模拟安装失败", failing.FindControl<TextBlock>("ErrorText")!.Text);
            Assert.Equal("重试", failing.FindControl<Button>("NextButton")!.Content);
            failing.GoBack();
            Assert.Equal(2, failing.Step);
            Assert.True(failing.FindControl<StackPanel>("ConfirmPanel")!.IsVisible);
        }
        finally { failing.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginInstallDialogRequiresApiKeyForAiPlugin(bool dark)
    {
        Theme(dark);
        var info = new PluginInstallInfo("AI 应用", "daxing.ai", "2.4.9", "大星网络",
            "配置模型服务，创作文本与图片。", "官方 · 大星网络", "效率", "native",
            "AI 应用 v2.4.9 · 大星网络\n安装后启用全部功能", "ABCDEF012345", false, false,
            RequiresApiKey: true);
        string? received = null;
        PluginAiSelection? receivedModels = null;
        var catalog = new PluginAiModels(
            new[] { "text-a", "text-b" }, new[] { "img-a", "img-b" }, new[] { "vid-a", "vid-b" },
            DefaultText: "text-a", DefaultImage: "img-a", DefaultVideo: "vid-a");
        var dialog = new PluginInstallDialog();
        dialog.Configure(info, (key, models) => { received = key; receivedModels = models; return Task.CompletedTask; },
            _ => Task.FromResult(catalog));
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(1, dialog.Step);
            Assert.True(dialog.FindControl<StackPanel>("ApiKeyPanel")!.IsVisible);
            Assert.False(dialog.FindControl<StackPanel>("IntroPanel")!.IsVisible);
            Assert.Equal("注册并填写 API Key", dialog.FindControl<TextBlock>("HeaderText")!.Text);
            Assert.Equal("注册聚合AI账号", dialog.FindControl<Button>("RegisterButton")!.Content);
            Assert.Equal("获取 API Key", dialog.FindControl<Button>("KeyPageButton")!.Content);
            Assert.Equal("https://best.lk888.ai", PluginInstallDialog.RegisterUrl);
            Assert.Equal("https://best.lk888.ai/api/console/keys", PluginInstallDialog.KeyPageUrl);
            Assert.False(dialog.FindControl<Button>("NextButton")!.IsEnabled);

            dialog.GoNext();
            Assert.Equal(1, dialog.Step);
            Assert.True(dialog.FindControl<TextBlock>("ApiKeyError")!.IsVisible);

            var input = dialog.FindControl<TextBox>("ApiKeyInput")!;
            input.Text = "sk-test-123";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.True(dialog.FindControl<Button>("NextButton")!.IsEnabled);
            Save(dialog, dark ? "plugin-install-api-key-dark" : "plugin-install-api-key-light");

            dialog.GoNext();
            Assert.Equal(2, dialog.Step);
            await dialog.ModelsLoadTask!;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.True(dialog.FindControl<StackPanel>("ModelsPanel")!.IsVisible);
            Assert.False(dialog.FindControl<StackPanel>("ConfirmPanel")!.IsVisible);
            Assert.Equal("选择默认模型", dialog.FindControl<TextBlock>("HeaderText")!.Text);
            Assert.Contains("文本、图片、视频默认模型", dialog.FindControl<TextBlock>("SubtitleText")!.Text);
            var textBox = dialog.FindControl<ComboBox>("TextModelBox")!;
            var imageBox = dialog.FindControl<ComboBox>("ImageModelBox")!;
            var videoBox = dialog.FindControl<ComboBox>("VideoModelBox")!;
            Assert.Equal("text-a", textBox.SelectedItem);
            Assert.Equal("img-a", imageBox.SelectedItem);
            Assert.Equal("vid-a", videoBox.SelectedItem);
            var next = dialog.FindControl<Button>("NextButton")!;
            Assert.Equal("开始安装", next.Content);
            Assert.True(next.IsEnabled);
            Save(dialog, dark ? "plugin-install-models-dark" : "plugin-install-models-light");

            textBox.SelectedItem = "text-b";
            imageBox.SelectedItem = "img-b";
            videoBox.SelectedItem = "vid-b";
            Dispatcher.UIThread.RunJobs();
            await dialog.InstallAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.Installed);
            Assert.Equal("sk-test-123", received);
            Assert.Equal(new PluginAiSelection("text-b", "img-b", "vid-b"), receivedModels);
        }
        finally { dialog.Close(); }

        var existing = new PluginInstallDialog();
        existing.Configure(info with { HasApiKey = true }, (_, _) => Task.CompletedTask, _ => Task.FromResult(catalog));
        try
        {
            existing.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(existing.FindControl<Button>("NextButton")!.IsEnabled);
            existing.GoNext();
            Assert.Equal(2, existing.Step);
            await existing.ModelsLoadTask!;
            Dispatcher.UIThread.RunJobs();
            existing.UpdateLayout();
            Assert.True(existing.FindControl<Button>("NextButton")!.IsEnabled);
        }
        finally { existing.Close(); }

        var attempts = 0;
        var retry = new PluginInstallDialog();
        retry.Configure(info with { HasApiKey = true }, (_, _) => Task.CompletedTask, _ =>
        {
            attempts++;
            if (attempts == 1) throw new InvalidOperationException("模拟拉取失败");
            return Task.FromResult(catalog);
        });
        try
        {
            retry.Show();
            Dispatcher.UIThread.RunJobs();
            retry.GoNext();
            await retry.ModelsLoadTask!;
            Dispatcher.UIThread.RunJobs();
            retry.UpdateLayout();
            Assert.Equal(2, retry.Step);
            Assert.True(retry.FindControl<Border>("ModelsErrorBox")!.IsVisible);
            Assert.Contains("模拟拉取失败", retry.FindControl<TextBlock>("ModelsErrorText")!.Text);
            Assert.False(retry.FindControl<Button>("NextButton")!.IsEnabled);

            await retry.LoadModelsAsync();
            Dispatcher.UIThread.RunJobs();
            retry.UpdateLayout();
            Assert.False(retry.FindControl<Border>("ModelsErrorBox")!.IsVisible);
            Assert.True(retry.FindControl<StackPanel>("ModelsPanel")!.IsVisible);
            Assert.True(retry.FindControl<Button>("NextButton")!.IsEnabled);
        }
        finally { retry.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateDialogRendersReleaseNotesAsStructuredContent(bool dark)
    {
        Theme(dark);
        var notes = "## 安装（Windows 10/11 x64）\n\n" +
                    "下载 **DailyCheckin-1.9.56-Setup.exe**，双击按向导安装。\n\n" +
                    "## 本版改动（v1.9.56）\n\n" +
                    "- 产品图管理工具条上移到页头。\n" +
                    "- 下载更新进度条改为绿色。";
        var dialog = new UpdateDialog();
        dialog.Configure("1.9.56", "1.9.55", "78.8 MB", notes);
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            static string TextOf(TextBlock block) => !string.IsNullOrEmpty(block.Text)
                ? block.Text
                : string.Concat(block.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? []);
            var texts = dialog.GetVisualDescendants().OfType<TextBlock>()
                .Select(TextOf).Where(text => text.Length > 0).ToList();
            Assert.DoesNotContain(texts, text => text.Contains("##") || text.Contains("**") || text.StartsWith("- "));
            Assert.Contains(texts, text => text == "安装（Windows 10/11 x64）");
            Assert.Contains(texts, text => text == "本版改动（v1.9.56）");
            Assert.Contains(texts, text => text.Contains("DailyCheckin-1.9.56-Setup.exe"));
            Assert.Equal("1.9.56", dialog.FindControl<TextBlock>("VersionValue")!.Text);
            Assert.Equal("1.9.55", dialog.FindControl<TextBlock>("CurrentValue")!.Text);
            Assert.Equal("78.8 MB", dialog.FindControl<TextBlock>("SizeValue")!.Text);
            Assert.True(dialog.ClientSize.Width <= 640);
            Assert.True(dialog.ClientSize.Height <= 700);
            Save(dialog, dark ? "update-dialog-dark" : "update-dialog-light");
            dialog.KeyPressQwerty(PhysicalKey.Escape, default);
            Assert.False(dialog.IsVisible);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedTabUsesSolidAccentFillAndKeepsContrastOnHover(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc);
        var page = new AboutPage { DataContext = vm };
        var window = new Window { Width = 1080, Height = 720, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var app = Application.Current!;
            Assert.True(app.TryFindResource("AccentSolidBrush", app.ActualThemeVariant, out var solid));
            Assert.True(app.TryFindResource("AccentSolidHoverBrush", app.ActualThemeVariant, out var hover));
            Assert.True(app.TryFindResource("TextOnAccentBrush", app.ActualThemeVariant, out var onAccent));
            var tabs = page.GetVisualDescendants().OfType<TabControl>().Single();
            var selected = Assert.IsType<TabItem>(tabs.SelectedItem);
            var layoutRoot = selected.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_LayoutRoot");
            var presenter = selected.GetVisualDescendants().OfType<ContentPresenter>().First();
            Assert.Equal(ColorOf((IBrush)solid!), ColorOf(layoutRoot.Background));
            Assert.Equal(ColorOf((IBrush)onAccent!), ColorOf(presenter.Foreground));
            Assert.True(Contrast(ColorOf(presenter.Foreground), ColorOf(layoutRoot.Background)) >= 4.5);

            var point = selected.TranslatePoint(new Point(selected.Bounds.Width / 2, selected.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ColorOf((IBrush)hover!), ColorOf(layoutRoot.Background));
            Assert.True(Contrast(ColorOf(presenter.Foreground), ColorOf(layoutRoot.Background)) >= 4.5,
                $"hover contrast fg={presenter.Foreground} bg={layoutRoot.Background}");
            Save(window, $"about-selected-tab-hover-{(dark ? "dark" : "light")}");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void GalleryFolderToolbarCompactInHeaderAndFitsOneRow(bool dark, bool english)
    {
        Theme(dark);
        var vm = new MainWindowViewModel();
        foreach (var nav in vm.AllPageLeaves) nav.Page.Loaded = true;
        Assert.True(vm.NavigateToPageKey("gallery"));
        var gallery = Assert.IsType<GalleryPageViewModel>(vm.CurrentPage);
        var workspace = new GalleryWorkspaceCard("demo", "默认工作区", [@"C:\fixture\商战图片"]);
        gallery.Workspaces = [workspace];
        var root = new GalleryFolderNode { Path = @"C:\fixture\商战图片", Name = "商战图片", IsRoot = true, Count = 16 };
        gallery.Roots.Add(root);

        var original = new MainWindow { DataContext = vm };
        var content = (Control)original.Content!;
        original.Content = null;
        var window = new Window { DataContext = vm, Content = content, Width = 1080, Height = 720 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (english)
            {
                var switcher = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "LanguageSwitch");
                Assert.Equal("English", switcher.Content);
                switcher.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("简体中文", switcher.Content);
            }
            gallery.ActiveWorkspace = workspace;
            gallery.SelectedRoot = root;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var actions = window.GetVisualDescendants().OfType<ContentControl>()
                .Single(control => control.Name == "PageHeaderActions");
            Assert.True(actions.IsVisible);
            Assert.True(actions.Bounds.Height <= 72, $"Header actions too tall: {actions.Bounds.Height}");
            var buttons = actions.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Bounds.Width > 0).ToList();
            Assert.Equal(8, buttons.Count);
            var title = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == (english ? "Product gallery" : "产品图管理") && text.Classes.Contains("h1"));
            var pageRefresh = window.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.ReloadPageCommand));
            var label = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == (english ? "Manage folders" : "管理文件夹"));
            Assert.Contains(actions.GetVisualDescendants(), text => ReferenceEquals(text, label));

            foreach (var width in new[] { 1080, 1280 })
            {
                window.Width = width;
                window.Height = width == 1080 ? 720 : 880;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var actionsOrigin = actions.TranslatePoint(default, window)!.Value;
                var refreshOrigin = pageRefresh.TranslatePoint(default, window)!.Value;
                var titleOrigin = title.TranslatePoint(default, window)!.Value;
                Assert.True(titleOrigin.X + title.Bounds.Width <= actionsOrigin.X + 1,
                    $"Header actions overlap title at {width}");
                Assert.True(actionsOrigin.X + actions.Bounds.Width <= refreshOrigin.X + 1,
                    $"Header actions overlap refresh at {width}");
                var rowY = buttons[0].TranslatePoint(default, window)!.Value.Y;
                foreach (var button in buttons)
                {
                    var origin = button.TranslatePoint(default, window)!.Value;
                    Assert.InRange(Math.Abs(origin.Y - rowY), 0, 1);
                    Assert.True(origin.X >= -1 && origin.X + button.Bounds.Width <= width + 1,
                        $"Header action outside viewport at {width}: {button.Content}");
                }
                var browseGrid = window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "BrowseGrid");
                var browseTop = browseGrid.TranslatePoint(default, window)!.Value.Y;
                Save(window, $"gallery-header-toolbar-{(english ? "en" : "zh")}-{width}-{(dark ? "dark" : "light")}");
                Assert.True(browseTop <= 205, $"Workspace did not move up enough: {browseTop}, actionsHeight={actions.Bounds.Height}");
            }
        }
        finally
        {
            if (UiLanguage.Instance.English) UiLanguage.Instance.Toggle();
            window.Close();
            vm.Shutdown();
        }
    }

    [AvaloniaFact]
    public void TopLanguageSwitchIsVisibleAndSyncsWithStatusBarSwitch()
    {
        Theme(false);
        var vm = new MainWindowViewModel();
        foreach (var nav in vm.AllPageLeaves) nav.Page.Loaded = true;
        var original = new MainWindow { DataContext = vm };
        var content = (Control)original.Content!;
        original.Content = null;
        var window = new Window { DataContext = vm, Content = content, Width = 1080, Height = 720 };
        try
        {
            if (UiLanguage.Instance.English) UiLanguage.Instance.Toggle();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var top = window.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "TopLanguageSwitch");
            var bottom = window.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "LanguageSwitch");
            Assert.True(top.IsEffectivelyVisible);
            Assert.True(bottom.IsEffectivelyVisible);
            Assert.Equal("English", top.Content);
            Assert.Equal("English", bottom.Content);
            var topOrigin = top.TranslatePoint(default, window)!.Value;
            Assert.True(topOrigin.Y < 60, $"Top language switch is not in the top bar: y={topOrigin.Y}");
            Assert.True(topOrigin.X + top.Bounds.Width <= window.ClientSize.Width + 1,
                "Top language switch is clipped at 1080 width");
            var menu = window.GetVisualDescendants().OfType<ListBox>()
                .Single(list => list.Name == "PageMenu");
            var menuOrigin = menu.TranslatePoint(default, window)!.Value;
            Assert.True(menuOrigin.X + menu.Bounds.Width <= topOrigin.X + 1,
                "Top language switch overlaps the page navigation at 1080 width");

            top.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(UiLanguage.Instance.English);
            Assert.Equal("简体中文", top.Content);
            Assert.Equal("简体中文", bottom.Content);

            bottom.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(UiLanguage.Instance.English);
            Assert.Equal("English", top.Content);
            Assert.Equal("English", bottom.Content);
        }
        finally
        {
            if (UiLanguage.Instance.English) UiLanguage.Instance.Toggle();
            window.Close();
            vm.Shutdown();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task XiumiPageShowsAccountCredentialsAndFitsSupportedWidths(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new XiumiPageViewModel(rpc)
        {
            Headless = true,
            Query = "活动",
            TitleInWebsite = "活动文章",
            AccountCountText = "1 个账号 · 1 个启用",
            PortalAccountCountText = "2 个账号 · 2 个启用",
            WorkflowStatus = "已自动登录秀米账号「秀米主号」。读取到 1 篇当前可见图文，请选择要处理的文章。",
        };
        var row = new AccountRow { Label = "秀米主号", Username = "writer@example.com", Enabled = true, PasswordSet = true };
        vm.Accounts.Add(row);
        vm.SelectedAccount = row;
        var portalRow = new PortalAccountRow
        {
            Label = "活动站",
            Portal = "https://demo.webportal.top/portal.jsp",
            Username = "portal-user",
            Enabled = true,
            PasswordSet = true,
            Lang = "en",
            TargetAccount = "目标公众号",
            Category = "Eventin 2026",
        };
        var secondPortal = new PortalAccountRow
        {
            Label = "中文站",
            Portal = "https://cn.webportal.top/portal.jsp",
            Username = "cn-user",
            Enabled = true,
            PasswordSet = true,
            Lang = "zh",
            TargetAccount = "中文公众号",
            Category = "2026年活动",
        };
        vm.PortalAccounts.Add(portalRow);
        vm.PortalAccounts.Add(secondPortal);
        vm.SelectedPortalAccount = portalRow;
        vm.Articles.Add(new("活动文章", "https://xiumi.us/studio/v5#/paper/for/123"));
        vm.SelectedArticle = vm.Articles[0];

        foreach (var width in new[] { 1080, 1280 })
        {
            var page = new XiumiPage { DataContext = vm };
            var host = new Window { Width = width, Height = width == 1080 ? 720 : 880, Content = page };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "portal-user");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "https://demo.webportal.top/portal.jsp");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "Eventin 2026");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "当前网站后台：活动站 · English（en） · 公众号：目标公众号 · 分类：Eventin 2026");
                Assert.Contains(page.GetVisualDescendants().OfType<CheckBox>(),
                    c => c.IsEffectivelyVisible && c.IsChecked == true && Equals(c.Content, "后台静默运行（不显示浏览器窗口，遇验证码请关闭后人工接管）"));
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "writer@example.com");
                Assert.Equal("Eventin 2026", vm.SelectedPortalAccount?.Category);

                static Button ButtonByContent(Control root, string content) =>
                    root.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.IsEffectivelyVisible && Equals(b.Content, content));

                foreach (var (text, command) in new (string, object?)[]
                         {
                             ("保存设置", vm.SaveSettingsCommand),
                             ("导出设置", vm.ExportSettingsCommand),
                             ("导入设置", vm.ImportSettingsCommand),
                             ("添加账号", vm.AddAccountCommand),
                             ("添加后台账号", vm.AddPortalAccountCommand),
                             ("编辑后台账号", vm.EditPortalAccountCommand),
                             ("登录并读取图文", vm.RunCommand),
                             ("登录网站后台", vm.RunCommand),
                             ("调整文章分类", vm.RunCommand),
                         })
                {
                    var button = ButtonByContent(page, text);
                    Assert.Same(command, button.Command);
                    Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0);
                }

                var label = $"xiumi-{width}-{(dark ? "dark" : "light")}";
                AssertViewportFits(host, label);
                Save(host, label);
            }
            finally { host.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task PortalAccountLanguageChangeOnlyTranslatesEmptyFields()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new XiumiPageViewModel(rpc);
        var row = new PortalAccountRow { Portal = "https://demo.example/工作区", TargetAccount = "开发文档" };
        vm.PortalAccounts.Add(row);
        var page = new XiumiPage { DataContext = vm };
        var host = new Window { Width = 1280, Height = 880, Content = page };
        var language = UiLanguage.Instance;
        var original = language.English;
        try
        {
            host.Show();
            language.Apply(Application.Current!, true);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var labels = page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible);
            Assert.Contains(labels, t => t.Text == row.Portal);
            Assert.Contains(labels, t => t.Text == "开发文档");
            Assert.Contains(labels, t => t.Text == "(Not set)");
            row.Category = "我的工作区";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(labels, t => t.Text == "我的工作区");
        }
        finally
        {
            language.Apply(Application.Current!, original);
            host.Close();
        }
    }

    [AvaloniaFact]
    public void PortalAccountDialogRequiresPortalAndPasswordAndKeepsSavedPasswordOptional()
    {
        var (missingPassword, noEdit) = PortalAccountDialog.Validate("集团账号", "https://wd98smsc.webportal.top",
            "ustfg", "", true, "zh", "大星网络", "2026年活动", isNew: true, passwordSet: false);
        Assert.Contains("密码", missingPassword);
        Assert.Null(noEdit);

        var (missingPortal, _) = PortalAccountDialog.Validate("集团账号", "", "ustfg", "secret",
            true, "zh", "大星网络", "2026年活动", isNew: true, passwordSet: false);
        Assert.Contains("会员中心", missingPortal);

        var (existingNoPassword, _) = PortalAccountDialog.Validate("集团账号", "https://wd98smsc.webportal.top",
            "ustfg", "", true, "zh", "大星网络", "2026年活动", isNew: false, passwordSet: false);
        Assert.Contains("密码", existingNoPassword);

        var (okNew, created) = PortalAccountDialog.Validate("集团账号", "https://wd98smsc.webportal.top",
            "ustfg", "secret", true, "zh", "大星网络", "2026年活动", isNew: true, passwordSet: false);
        Assert.Null(okNew);
        Assert.NotNull(created);
        Assert.Equal("集团账号", created!.Label);
        Assert.Equal("ustfg", created.Username);
        Assert.Equal("secret", created.Password);

        var (okKeep, kept) = PortalAccountDialog.Validate("集团账号", "https://wd98smsc.webportal.top",
            "ustfg", "", true, "zh", "大星网络", "2026年活动", isNew: false, passwordSet: true);
        Assert.Null(okKeep);
        Assert.Equal("", kept!.Password);
    }

    [AvaloniaFact]
    public async Task XiumiDuplicatePortalAccountCopiesFieldsAndUsesUniqueLabel()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new XiumiPageViewModel(rpc);
        var source = new PortalAccountRow
        {
            Label = "集团账号",
            Portal = "https://demo.webportal.top/portal.jsp",
            Username = "ustfg",
            Enabled = true,
            PasswordSet = true,
            Lang = "zh",
            TargetAccount = "大星网络",
            Category = "2026年活动",
        };
        vm.PortalAccounts.Add(source);
        vm.SelectedPortalAccount = source;
        vm.DuplicatePortalAccountCommand.Execute(null);
        Assert.Equal(2, vm.PortalAccounts.Count);
        var copy = vm.PortalAccounts[1];
        Assert.Equal("集团账号 副本", copy.Label);
        Assert.Equal(source.Portal, copy.Portal);
        Assert.Equal(source.Username, copy.Username);
        Assert.True(copy.Enabled);
        Assert.True(copy.PasswordSet);
        Assert.Equal(source.Lang, copy.Lang);
        Assert.Equal(source.TargetAccount, copy.TargetAccount);
        Assert.Equal(source.Category, copy.Category);
        Assert.Same(copy, vm.SelectedPortalAccount);
        Assert.NotEqual(source.Key, copy.Key);

        vm.SelectedPortalAccount = source;
        vm.DuplicatePortalAccountCommand.Execute(null);
        Assert.Equal(3, vm.PortalAccounts.Count);
        Assert.Contains(vm.PortalAccounts, row => row.Label == "集团账号 副本 2");
        Assert.Single(vm.PortalAccounts, row => row.Label == "集团账号 副本");
    }

    [AvaloniaFact]
    public async Task XiumiPortalAccountRightClickMenuCopiesAccount()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new XiumiPageViewModel(rpc);
        var source = new PortalAccountRow
        {
            Label = "集团账号",
            Portal = "https://demo.webportal.top/portal.jsp",
            Username = "ustfg",
            Enabled = true,
            PasswordSet = true,
            Lang = "zh",
            TargetAccount = "大星网络",
            Category = "2026年活动",
        };
        vm.PortalAccounts.Add(source);
        var page = new XiumiPage { DataContext = vm };
        var window = new Window { Width = 1200, Height = 980, Content = page };
        ContextMenu? menu = null;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var list = page.FindControl<ListBox>("PortalAccountList")!;
            var item = (ListBoxItem)list.ContainerFromItem(source)!;
            Assert.True(item.Bounds.Width > 0 && item.Bounds.Height > 0);
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            menu = list.ContextMenu!;
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen, "右键应打开网站后台账号菜单");
            var duplicate = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "复制后台账号"));
            duplicate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, vm.PortalAccounts.Count);
            Assert.Equal("集团账号 副本", vm.PortalAccounts[1].Label);
            Assert.Equal("ustfg", vm.PortalAccounts[1].Username);
            Assert.Equal("2026年活动", vm.PortalAccounts[1].Category);
        }
        finally
        {
            menu?.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MenuSettingsNormalizeKeepsSettingsVisibleAndAppendsNewPages()
    {
        MenuSettingsService.Reset();
        try
        {
            var raw = new MenuLayoutData
            {
                Groups = { new MenuGroupData { Id = "g1", Title = " 常用工具 ", Order = 10 } },
                Items =
                {
                    new MenuPageData { Key = "tasks", Title = " 任务调度 ", Parent = "g1", Order = 20 },
                    new MenuPageData { Key = "plugin-pages", Parent = "g1", Order = 10 },
                    new MenuPageData { Key = "update", Title = "设置中心", Parent = "g1", Order = 30, Hidden = true },
                    new MenuPageData { Key = "shop", Title = "旧插件页", Order = 5 },
                    new MenuPageData { Key = "ghost", Title = "已下线页面", Parent = "", Order = 1 },
                    new MenuPageData { Key = "tasks", Title = "重复项", Parent = "", Order = 2 }
                }
            };
            var normalized = MenuSettingsService.Normalize(raw);

            Assert.Equal(new[] { "workspace", "tasks", "plugin-pages", "update" },
                normalized.Items.Select(i => i.Key).ToArray());
            Assert.DoesNotContain(normalized.Items, i => i.Key is "ghost" or "shop");
            var group = Assert.Single(normalized.Groups);
            Assert.Equal("常用工具", group.Title);
            Assert.Equal(10, group.Order);

            var tasks = normalized.Items.Single(i => i.Key == "tasks");
            Assert.Equal("任务调度", tasks.Title);
            Assert.Equal("g1", tasks.Parent);
            Assert.Equal(20, tasks.Order);
            var pluginPages = normalized.Items.Single(i => i.Key == "plugin-pages");
            Assert.Equal("g1", pluginPages.Parent);
            Assert.Equal(10, pluginPages.Order);
            var update = normalized.Items.Single(i => i.Key == "update");
            Assert.Equal("设置中心", update.Title);
            Assert.False(update.Hidden);
            Assert.Equal("g1", update.Parent);
            Assert.Equal(30, update.Order);

            // 未出现在保存数据里的基础页面自动补回一级菜单，不能丢失。
            var workspace = normalized.Items.Single(i => i.Key == "workspace");
            Assert.Equal("", workspace.Parent);
            Assert.Equal("", workspace.Title);
            Assert.False(workspace.Hidden);
            Assert.Equal(20, workspace.Order);
            Assert.All(normalized.Items, i => Assert.True(i.Order > 0));

            // 非法归属与重复 id 也被修正
            var repaired = MenuSettingsService.Normalize(new MenuLayoutData
            {
                Groups =
                {
                    new MenuGroupData { Id = "g1", Title = "", Order = 10 },
                    new MenuGroupData { Id = "g1", Title = "重复", Order = 20 }
                },
                Items = { new MenuPageData { Key = "tasks", Parent = "missing", Order = 10 } }
            });
            Assert.Equal("新分组", Assert.Single(repaired.Groups).Title);
            Assert.Equal("", repaired.Items.Single(i => i.Key == "tasks").Parent);
        }
        finally { MenuSettingsService.Reset(); }
    }

    [AvaloniaFact]
    public void MenuSettingsRoundTripPersistsRenamesGroupsOrderAndHiddenState()
    {
        MenuSettingsService.Reset();
        try
        {
            MenuSettingsService.Save(new MenuLayoutData
            {
                Groups = { new MenuGroupData { Id = "g1", Title = "快捷入口", Order = 10 } },
                Items =
                {
                    new MenuPageData { Key = "update", Title = "设置中心", Order = 20 },
                    new MenuPageData { Key = "tasks", Title = "任务中心", Parent = "g1", Order = 10 },
                    new MenuPageData { Key = "plugin-pages", Title = "插件市场", Parent = "g1", Order = 20 },
                    new MenuPageData { Key = "workspace", Title = "首页", Order = 30, Hidden = true },
                    new MenuPageData { Key = "checkin", Title = "打卡旧入口", Order = 40 }
                }
            });

            Assert.True(File.Exists(MenuSettingsService.LayoutPath));
            var json = File.ReadAllText(MenuSettingsService.LayoutPath);
            Assert.Contains("快捷入口", json);
            Assert.Contains("插件市场", json);

            var loaded = MenuSettingsService.Load();
            var group = Assert.Single(loaded.Groups);
            Assert.Equal("快捷入口", group.Title);
            Assert.Equal(4, loaded.Items.Count);
            Assert.Equal("设置中心", loaded.Items.Single(i => i.Key == "update").Title);
            Assert.Equal(20, loaded.Items.Single(i => i.Key == "update").Order);
            Assert.Equal("任务中心", loaded.Items.Single(i => i.Key == "tasks").Title);
            Assert.Equal(group.Id, loaded.Items.Single(i => i.Key == "tasks").Parent);
            Assert.Equal("插件市场", loaded.Items.Single(i => i.Key == "plugin-pages").Title);
            Assert.Equal("首页", loaded.Items.Single(i => i.Key == "workspace").Title);
            Assert.False(loaded.Items.Single(i => i.Key == "workspace").Hidden);
            Assert.DoesNotContain(loaded.Items, i => i.Key == "checkin");
        }
        finally { MenuSettingsService.Reset(); }
    }

    [AvaloniaFact]
    public async Task MenuSettingsEditorCreatesGroupsReordersValidatesAndSaves()
    {
        MenuSettingsService.Reset();
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc);
        try
        {
            vm.LoadMenuSettings();
            Assert.Equal(PageCatalog.TopMenuPages.Count, vm.MenuRows.Count(r => r.IsPage));
            Assert.Equal(4, vm.MenuRows.Count(r => r.IsPage));
            Assert.Equal("4 个显示页面 · 0 个二级菜单 · 0 个隐藏页面", vm.MenuSummaryText);

            var tasks = vm.MenuRows.Single(r => r.PageKey == "tasks");
            tasks.Title = "任务中心测试";

            vm.AddMenuGroupCommand.Execute(null);
            var group = vm.MenuRows.Single(r => r.IsGroup);
            Assert.Equal("新分组", group.Title);
            group.Title = "常用入口";

            // 模拟下拉框把页面归入新建的二级菜单
            vm.MenuRows.Single(r => r.PageKey == "plugin-pages").ParentId = group.GroupId;
            Dispatcher.UIThread.RunJobs();
            vm.MenuRows.Single(r => r.PageKey == "tasks").ParentId = group.GroupId;
            Dispatcher.UIThread.RunJobs();
            group = vm.MenuRows.Single(r => r.IsGroup);
            var children = vm.MenuRows.Where(r => !r.IsGroup && r.ParentId == group.GroupId).Select(r => r.PageKey).ToList();
            Assert.Equal(new[] { "plugin-pages", "tasks" }, children);
            Assert.Equal("2 个页面", group.ChildCountText);

            vm.MoveMenuRowUpCommand.Execute(vm.MenuRows.Single(r => r.PageKey == "tasks"));
            children = vm.MenuRows.Where(r => !r.IsGroup && r.ParentId == group.GroupId).Select(r => r.PageKey).ToList();
            Assert.Equal(new[] { "tasks", "plugin-pages" }, children);

            vm.MenuRows.Single(r => r.PageKey == "plugin-pages").Title = "插件市场测试";
            Assert.All(vm.MenuRows.Where(r => !r.IsGroup), row =>
            {
                Assert.True(row.IsFixedSettings);
                Assert.False(row.CanHide);
            });
            Assert.False(vm.MenuRows.Single(r => r.PageKey == "update").CanHide);

            // 同组页面重名必须拦截
            vm.MenuRows.Single(r => r.PageKey == "plugin-pages").Title = "任务中心测试";
            vm.SaveMenuSettingsCommand.Execute(null);
            Assert.True(vm.MenuSettingsError);
            Assert.Contains("不能重复", vm.MenuSettingsStatus);
            Assert.False(File.Exists(MenuSettingsService.LayoutPath));

            // 改为合法名称并调整顺序后保存
            vm.MenuRows.Single(r => r.PageKey == "plugin-pages").Title = "插件市场测试";
            vm.MenuRows.Single(r => r.PageKey == "update").Title = "设置中心";
            vm.MoveMenuRowDownCommand.Execute(vm.MenuRows.Single(r => r.PageKey == "tasks"));
            vm.SaveMenuSettingsCommand.Execute(null);
            Assert.False(vm.MenuSettingsError);
            Assert.Contains("已保存", vm.MenuSettingsStatus);

            var loaded = MenuSettingsService.Load();
            var savedGroup = Assert.Single(loaded.Groups);
            Assert.Equal("常用入口", savedGroup.Title);
            Assert.Equal("任务中心测试", loaded.Items.Single(i => i.Key == "tasks").Title);
            Assert.Equal("插件市场测试", loaded.Items.Single(i => i.Key == "plugin-pages").Title);
            Assert.Equal("设置中心", loaded.Items.Single(i => i.Key == "update").Title);
            Assert.Equal(new[] { "plugin-pages", "tasks" },
                loaded.Items.Where(i => i.Parent == savedGroup.Id).OrderBy(i => i.Order).Select(i => i.Key).ToArray());

            // 恢复默认只填入编辑区，保存前不改线上文件
            vm.ResetMenuDefaultsCommand.Execute(null);
            Assert.DoesNotContain(vm.MenuRows, r => r.IsGroup);
            Assert.Equal("4 个显示页面 · 0 个二级菜单 · 0 个隐藏页面", vm.MenuSummaryText);
            Assert.Contains("常用入口", File.ReadAllText(MenuSettingsService.LayoutPath));
            vm.SaveMenuSettingsCommand.Execute(null);
            Assert.Empty(MenuSettingsService.Load().Groups);
            Assert.Equal("定时任务", vm.MenuRows.Single(r => r.PageKey == "tasks").Watermark);
        }
        finally { MenuSettingsService.Reset(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MenuSettingsTabRendersGroupsWithinSupportedWidths(bool dark)
    {
        MenuSettingsService.Reset();
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new AboutPageViewModel(rpc);
        try
        {
            vm.LoadMenuSettings();
            vm.AddMenuGroupCommand.Execute(null);
            var group = vm.MenuRows.Single(r => r.IsGroup);
            group.Title = "常用入口";
            vm.MenuRows.Single(r => r.PageKey == "plugin-pages").ParentId = group.GroupId;
            Dispatcher.UIThread.RunJobs();
            vm.MenuRows.Single(r => r.PageKey == "tasks").ParentId = group.GroupId;
            Dispatcher.UIThread.RunJobs();
            vm.MenuRows.Single(r => r.PageKey == "plugin-pages").Title = "市场入口";
            vm.MenuRows.Single(r => r.PageKey == "tasks").Title = "任务入口";
            vm.SaveMenuSettingsCommand.Execute(null);

            var page = new AboutPage { DataContext = vm };
            var window = new Window { Width = 1080, Height = 720, Content = page };
            try
            {
                window.Show();
                var tabs = page.FindControl<TabControl>("SettingsTabs")!;
                tabs.SelectedIndex = 1;
                foreach (var width in new[] { 1080, 1280 })
                {
                    window.Width = width;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var list = page.FindControl<ItemsControl>("MenuSettingList")!;
                    Assert.Equal(PageCatalog.TopMenuPages.Count + 1, list.ItemCount);
                    var groupRow = vm.MenuRows.Single(r => r.IsGroup);
                    Assert.False(string.IsNullOrEmpty(groupRow.ChildCountText));
                    foreach (var button in page.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0))
                    {
                        var point = button.TranslatePoint(default, window);
                        if (point is null) continue;
                        Assert.True(point.Value.X >= -1 && point.Value.X + button.Bounds.Width <= width + 1,
                            $"Menu settings button clipped: {button.Content} at {point.Value.X}+{button.Bounds.Width} > {width}");
                    }
                    Save(window, $"workbench-menu-{width}-{(dark ? "dark" : "light")}");
                }
            }
            finally { window.Close(); }
        }
        finally { MenuSettingsService.Reset(); }
    }

    [AvaloniaFact]
    public void MainWindowMenuGroupsOpenChildrenAndRefreshWhenLayoutSaved()
    {
        MenuSettingsService.Reset();
        MainWindowViewModel? vm = null;
        Window? host = null;
        try
        {
            MenuSettingsService.Save(new MenuLayoutData
            {
                Groups = { new MenuGroupData { Id = "g1", Title = "常用入口", Order = 10 } },
                Items =
                {
                    new MenuPageData { Key = "workspace", Title = "首页", Order = 30 },
                    new MenuPageData { Key = "tasks", Title = "任务", Parent = "g1", Order = 10 },
                    new MenuPageData { Key = "plugin-pages", Title = "插件市场", Parent = "g1", Order = 20 },
                    new MenuPageData { Key = "update", Order = 40 }
                }
            });
            vm = new MainWindowViewModel();
            Assert.True(vm.NavItems[0].IsGroup);
            var group = vm.NavItems[0];
            Assert.Equal("常用入口", group.Title);
            Assert.Equal(new[] { "任务", "插件市场" }, group.Children.Select(c => c.Title).ToArray());
            Assert.Equal("首页", vm.NavItems[1].Title);
            var workspace = vm.NavItems[1];
            // 第一个顶部菜单是分组时，默认打开分组的第一页
            Assert.Same(group, vm.SelectedNav);
            Assert.Same(group.Children[0].Page, vm.CurrentPage);
            Assert.Equal("任务", vm.PageTitle);
            vm.SelectedNav = workspace;
            Assert.Same(workspace.Page, vm.CurrentPage);

            // 选中分组本身不切页；关闭二级弹层后高亮恢复到当前页面所属顶部项
            vm.SelectedNav = group;
            Assert.Same(workspace.Page, vm.CurrentPage);
            vm.RestoreSelectionToCurrentPage();
            Assert.Same(workspace, vm.SelectedNav);

            // 打开分组并点击二级菜单子项
            var original = new MainWindow { DataContext = vm };
            var content = (Control)original.Content!;
            original.Content = null;
            host = new Window { DataContext = vm, Content = content, Width = 1080, Height = 720 };
            host.Show();
            foreach (var nav in vm.AllPageLeaves) nav.Page.Loaded = true;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var menu = original.FindControl<ListBox>("PageMenu")!;
            var groupContainer = (ListBoxItem)menu.ContainerFromItem(group)!;
            var click = groupContainer.TranslatePoint(new Point(groupContainer.Bounds.Width / 2, groupContainer.Bounds.Height / 2), host)!.Value;
            host.MouseDown(click, MouseButton.Left);
            host.MouseUp(click, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(group.Flyout);
            Assert.True(group.Flyout!.IsOpen);
            var marketItem = Assert.IsType<MenuItem>(group.Flyout.Items[1]);
            Assert.Equal("插件市场", marketItem.Header);
            marketItem.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(group.Children[1].Page, vm.CurrentPage);
            Assert.Equal("插件市场", vm.PageTitle);
            Assert.Same(group, vm.SelectedNav);
            Assert.True(marketItem.IsChecked);
            group.Flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(group, vm.SelectedNav);

            // 保存布局后顶部菜单实时刷新，当前页面保持不变
            var saved = MenuSettingsService.Load();
            saved.Groups[0].Title = "快捷工具";
            saved.Items.Single(i => i.Key == "tasks").Title = "任务啦";
            MenuSettingsService.Save(saved);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("快捷工具", vm.NavItems[0].Title);
            Assert.Equal("任务啦", vm.NavItems[0].Children.Single(n => n.Key == "tasks").Title);
            Assert.Same(group.Children[1].Page, vm.CurrentPage);
            Assert.Same(vm.NavItems[0], vm.SelectedNav);
        }
        finally
        {
            host?.Close();
            vm?.Shutdown();
            MenuSettingsService.Reset();
        }
    }

    [AvaloniaFact]
    public void NativeWorkspaceMenuBuildsSubmenusForGroups()
    {
        MenuSettingsService.Reset();
        MainWindowViewModel? vm = null;
        try
        {
            MenuSettingsService.Save(new MenuLayoutData
            {
                Groups = { new MenuGroupData { Id = "g1", Title = "常用入口", Order = 10 } },
                Items =
                {
                    new MenuPageData { Key = "workspace", Order = 30 },
                    new MenuPageData { Key = "plugin-pages", Title = "市场", Parent = "g1", Order = 10 },
                    new MenuPageData { Key = "tasks", Title = "任务", Parent = "g1", Order = 20 },
                    new MenuPageData { Key = "update", Order = 40 }
                }
            });
            vm = new MainWindowViewModel();
            var window = new MainWindow { DataContext = vm };
            try
            {
                foreach (var nav in vm.AllPageLeaves) nav.Page.Loaded = true;
                window.UseNativeNavigation(vm);
                var menu = NativeMenu.GetMenu(window)!;
                var workspace = Assert.IsType<NativeMenuItem>(menu.Items[0]);
                var entries = workspace.Menu!.Items.Cast<NativeMenuItem>().ToArray();
                Assert.Equal(3, entries.Length);
                Assert.Equal("常用入口", entries[0].Header);
                var children = entries[0].Menu!.Items.Cast<NativeMenuItem>().ToArray();
                Assert.Equal(new[] { "市场", "任务" }, children.Select(i => i.Header).ToArray());
                children[1].Command!.Execute(null);
                Assert.Same(vm.NavItems[0].Children[1].Page, vm.CurrentPage);
                Assert.True(entries[0].IsChecked);
                Assert.True(children[1].IsChecked);

                var flat = entries[1];
                Assert.Equal("工作区", flat.Header);
                flat.Command!.Execute(null);
                Assert.True(flat.IsChecked);
                Assert.False(entries[0].IsChecked);
            }
            finally { window.Close(); }
        }
        finally
        {
            vm?.Shutdown();
            MenuSettingsService.Reset();
        }
    }

    [AvaloniaFact]
    public void NativeWorkspaceMenuKeepsSelectionInSyncWithPageNavigation()
    {
        MenuSettingsService.Reset();
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };
        try
        {
            foreach (var nav in vm.AllPageLeaves) nav.Page.Loaded = true;
            window.UseNativeNavigation(vm);
            Assert.False(window.FindControl<Border>("WindowNavigation")!.IsVisible);
            var menu = NativeMenu.GetMenu(window)!;
            var workspace = Assert.IsType<NativeMenuItem>(menu.Items[0]);
            Assert.Equal("工作区", workspace.Header);
            var entries = workspace.Menu!.Items.Cast<NativeMenuItem>().ToArray();
            Assert.Equal(new[] { "工作区", "定时任务", "插件市场", "设置与更新" }, entries.Select(item => item.Header).ToArray());
            Assert.Equal(vm.NavItems.Select(nav => nav.Title), entries.Select(item => item.Header));
            foreach (var (item, nav) in entries.Zip(vm.NavItems))
            {
                item.Command!.Execute(null);
                Assert.Same(nav.Page, vm.CurrentPage);
                Assert.Same(item, Assert.Single(entries, entry => entry.IsChecked));
            }
            PageNav.Go("gallery");
            Dispatcher.UIThread.RunJobs();
            Assert.IsType<GalleryPageViewModel>(vm.CurrentPage);
            Assert.DoesNotContain(entries, entry => entry.IsChecked);
            Assert.Null(vm.SelectedNav);
            Assert.Equal(new[] { "workspace", "tasks", "plugin-pages", "update" }, vm.NavItems.Select(nav => nav.Key));

            // macOS hides the in-window top bar, so the native View menu must
            // offer the same language switch as the top/status bars.
            var view = Assert.IsType<NativeMenuItem>(menu.Items[1]);
            var language = view.Menu!.Items.Cast<NativeMenuItem>().Last();
            Assert.Equal(UiLanguage.Instance.English ? "简体中文" : "English", language.Header);
            var wasEnglish = UiLanguage.Instance.English;
            language.Command!.Execute(null);
            Assert.Equal(!wasEnglish, UiLanguage.Instance.English);
            Assert.Same(menu, NativeMenu.GetMenu(window));
            Assert.Equal(new[] { "Workspace", "View" }, menu.Items.Cast<NativeMenuItem>().Select(i => i.Header));
            var translatedView = Assert.IsType<NativeMenuItem>(menu.Items[1]);
            Assert.NotSame(view, translatedView);
            var switchBack = translatedView.Menu!.Items.Cast<NativeMenuItem>().Last();
            Assert.Equal("简体中文", switchBack.Header);
            switchBack.Command!.Execute(null);
            Assert.Equal(wasEnglish, UiLanguage.Instance.English);
            Assert.Equal(new[] { "工作区", "视图" }, menu.Items.Cast<NativeMenuItem>().Select(i => i.Header));
            Assert.IsType<GalleryPageViewModel>(vm.CurrentPage);
        }
        finally
        {
            if (UiLanguage.Instance.English) UiLanguage.Instance.Toggle();
            vm.Shutdown();
            MenuSettingsService.Reset();
        }
    }

    [AvaloniaFact]
    public void TopMenuOnlyShowsFourBasePagesAndPluginPagesStillOpen()
    {
        MenuSettingsService.Reset();
        var vm = new MainWindowViewModel();
        try
        {
            Assert.Equal(new[] { "workspace", "tasks", "plugin-pages", "update" },
                vm.NavItems.Select(nav => nav.Key).ToArray());
            Assert.Equal(new[] { "工作区", "定时任务", "插件市场", "设置与更新" },
                vm.NavItems.Select(nav => nav.Title).ToArray());
            Assert.All(vm.NavItems, nav => Assert.False(nav.IsGroup));
            Assert.Contains(vm.AllPageLeaves, leaf => leaf.Key == "gallery");
            Assert.False(vm.ShowShelf);

            foreach (var topKey in new[] { "tasks", "plugin-pages", "update" })
            {
                Assert.True(vm.NavigateToPageKey(topKey));
                Assert.False(vm.ShowShelf);
            }

            Assert.True(vm.NavigateToPageKey("gallery"));
            Assert.IsType<GalleryPageViewModel>(vm.CurrentPage);
            Assert.Equal("产品图管理", vm.PageTitle);
            Assert.Null(vm.SelectedNav);
            Assert.Equal(4, vm.NavItems.Count);
            Assert.True(vm.ShowShelf);

            Assert.True(vm.NavigateToPageKey("tasks"));
            Assert.Equal("tasks", vm.SelectedNav?.Key);
            Assert.Equal("定时任务", vm.PageTitle);
            Assert.False(vm.ShowShelf);
        }
        finally
        {
            vm.Shutdown();
            MenuSettingsService.Reset();
        }
    }
}
