using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views.Pages;
using DxWorkbench.UiContracts;
using Xunit;
using HostPage = DxWorkbench.App.Views.Pages.PluginUiPage;
using ContractPage = DxWorkbench.UiContracts.PluginUiPage;

namespace DxUi.Tests;

public class PluginUiHostTests
{
    [Fact]
    public void ParseEntriesReadsUiListPayload()
    {
        using var doc = JsonDocument.Parse("""
        {"count":1,"plugins":[{"name":"hello-ui","version":"1.0.0","dir":"C:/data/plugins/hello-ui",
        "uiAssembly":"HelloUi.Ui.dll","permissions":["ui"]}]}
        """);
        var entries = PluginUiLoader.ParseEntries(doc.RootElement);
        var entry = Assert.Single(entries);
        Assert.Equal("hello-ui", entry.Name);
        Assert.Equal("HelloUi.Ui.dll", entry.UiAssembly);
        Assert.Equal(["ui"], entry.Permissions);
    }

    [Fact]
    public void LoadEntriesRejectsTamperedAssemblyAndUnverifiedUiPermission()
    {
        var originalDev = Environment.GetEnvironmentVariable("DXB_DEV_PLUGINS");
        var originalSched = Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST");
        var root = Directory.CreateTempSubdirectory("dx-uitrust-");
        try
        {
            Environment.SetEnvironmentVariable("DXB_DEV_PLUGINS", null);
            Environment.SetEnvironmentVariable("DXB_SCHEDULER_TEST", null);
            var dataDir = Path.Combine(root.FullName, "data");
            var pluginDir = Path.Combine(dataDir, "plugins", "demo");
            Directory.CreateDirectory(pluginDir);
            File.WriteAllBytes(Path.Combine(pluginDir, "Fake.Ui.dll"), [1, 2, 3]);
            var entry = new PluginUiPluginEntry("demo", "1.0.0", pluginDir, "Fake.Ui.dll", ["ui"]);

            void WriteTrust(string permissionsJson, string hash)
            {
                var trust = "[{\"name\":\"demo\",\"version\":\"1.0.0\",\"assembly\":\"Fake.dll\"," +
                            "\"uiAssembly\":\"Fake.Ui.dll\",\"permissions\":" + permissionsJson +
                            ",\"files\":{\"Fake.Ui.dll\":\"" + hash + "\"}}]";
                File.WriteAllText(Path.Combine(dataDir, "plugins", "trusted.json"), trust, new UTF8Encoding(false));
            }

            // 哈希不一致：直接拒绝，不加载程序集。
            WriteTrust("""["ui"]""", new string('A', 64));
            var mismatch = PluginUiLoader.LoadEntries([entry], () => throw new InvalidOperationException(), dataDir);
            Assert.Empty(mismatch.Pages);
            Assert.Contains(mismatch.Errors, e => e.Contains("哈希不一致"));

            // 信任清单没有 ui 权限：拒绝。
            var realHash = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 }));
            WriteTrust("""["network"]""", realHash);
            var noPermission = PluginUiLoader.LoadEntries([entry], () => throw new InvalidOperationException(), dataDir);
            Assert.Empty(noPermission.Pages);
            Assert.Contains(noPermission.Errors, e => e.Contains("未记录 ui 权限"));

            // 信任通过，但 DLL 不是有效 .NET 程序集：给出明确错误而不是崩宿主。
            WriteTrust("""["ui"]""", realHash);
            var badImage = PluginUiLoader.LoadEntries([entry], () => throw new InvalidOperationException(), dataDir);
            Assert.Empty(badImage.Pages);
            Assert.Contains(badImage.Errors, e => e.Contains("加载界面程序集失败"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DXB_DEV_PLUGINS", originalDev);
            Environment.SetEnvironmentVariable("DXB_SCHEDULER_TEST", originalSched);
            try { root.Delete(true); } catch { /* temp cleanup best effort */ }
        }
    }

    [AvaloniaFact]
    public async Task LoadEntriesLoadsRealUiPluginAssemblyInDevMode()
    {
        var originalDev = Environment.GetEnvironmentVariable("DXB_DEV_PLUGINS");
        var originalSched = Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST");
        var root = Directory.CreateTempSubdirectory("dx-uiload-");
        try
        {
            Environment.SetEnvironmentVariable("DXB_DEV_PLUGINS", "1");
            Environment.SetEnvironmentVariable("DXB_SCHEDULER_TEST", "1");
            var pluginDir = Path.Combine(root.FullName, "plugins", "dxui-test-ui");
            Directory.CreateDirectory(pluginDir);
            var source = Path.Combine(AppContext.BaseDirectory, "DxUi.TestUi.dll");
            Assert.True(File.Exists(source), "DxUi.TestUi.dll should be copied beside tests");
            File.Copy(source, Path.Combine(pluginDir, "DxUi.TestUi.dll"));
            var entry = new PluginUiPluginEntry("dxui-test-ui", "1.0.0", pluginDir, "DxUi.TestUi.dll", ["ui"]);
            var result = PluginUiLoader.LoadEntries([entry], () => throw new InvalidOperationException(), root.FullName, null);
            try
            {
                Assert.Empty(result.Errors);
                Assert.Equal(2, result.Pages.Count);
                Assert.Equal(["pluginui.dxui-test-ui.main", "pluginui.dxui-test-ui.about"],
                    result.Pages.Select(p => p.FullKey).ToArray());
                var view = result.Pages[0].CreateView(result.Contexts[0]);
                var border = Assert.IsType<Border>(view);
                var text = Assert.IsType<TextBlock>(border.Child);
                Assert.Equal("来自测试 UI 插件", text.Text);
                Assert.Equal("测试主页", result.Pages[0].Title);
            }
            finally { result.Dispose(); }
        }
        finally
        {
            Environment.SetEnvironmentVariable("DXB_DEV_PLUGINS", originalDev);
            Environment.SetEnvironmentVariable("DXB_SCHEDULER_TEST", originalSched);
            try { root.Delete(true); } catch { /* temp cleanup best effort */ }
        }
    }

    [Fact]
    public async Task NavigationOpensSubPageAndRpcScopeIsEnforced()
    {
        var nav = new PluginUiNavigation("demo");
        nav.RegisterPage(new ContractPage("main", "首页", "", "", 80, _ => new Panel()));
        nav.RegisterPage(new ContractPage("about", "关于", "", "", 81, _ => new Panel()));
        var opened = new List<string>();
        Action<string> handler = key => opened.Add(key);
        PageNav.Requested += handler;
        try
        {
            Assert.True(nav.Open("about"));
            Assert.Equal("pluginui.demo.about", Assert.Single(opened));
            Assert.False(nav.Open("missing"));
        }
        finally { PageNav.Requested -= handler; }

        var rpc = new PluginUiRpc(() => throw new InvalidOperationException("touched backend"), "demo");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rpc.CallAsync("other.echo"));
        Assert.Contains("本插件前缀", ex.Message);
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() => rpc.CallAsync("demo.echo"));
        Assert.Contains("touched backend", ex2.Message);
    }

    [Fact]
    public void DynamicCatalogPageCanBeRegisteredAndUnregisteredByPrefix()
    {
        var key = "pluginui.testone." + Guid.NewGuid().ToString("N")[..6];
        PageCatalog.Register(new PageDescriptor(key, "测试页", "", 75, _ => throw new InvalidOperationException()) { Subtitle = "副标题" });
        try
        {
            var found = PageCatalog.Find(key);
            Assert.NotNull(found);
            Assert.Equal("副标题", found!.Subtitle);
            var removed = PageCatalog.UnregisterPrefix("pluginui.testone." + key.Split('.')[2]);
            Assert.Contains(key, removed);
            Assert.Null(PageCatalog.Find(key));
        }
        finally { PageCatalog.UnregisterPrefix(key); }
    }

    [AvaloniaFact]
    public async Task HostShellRendersPluginControlAndRunsHooks()
    {
        var root = Directory.CreateTempSubdirectory("dx-uihost-");
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        try
        {
            var entry = new PluginUiPluginEntry("demo", "1.0.0", root.FullName, "Fake.Ui.dll", ["ui"]);
            using var context = new PluginUiContext(entry, root.FullName, () => rpc, null);
            var custom = new Border { Child = new TextBlock { Text = "插件自定义内容" } };
            var refreshCount = 0;
            var disposeCount = 0;
            var registration = new PluginUiRegistration(
                "demo", "main", "pluginui.demo.main", "自定义页面", "副标题", "", 75,
                _ => custom,
                () => { refreshCount++; return Task.CompletedTask; },
                () => disposeCount++, context);
            var vm = new PluginUiPageViewModel(rpc, registration);
            var page = new HostPage { DataContext = vm };
            var window = new Window { Content = page, Width = 640, Height = 420 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Same(custom, vm.View);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "插件自定义内容");
                await vm.EnsureLoadedAsync();
                Assert.True(vm.Loaded);
                Assert.Equal(1, refreshCount);
                page.DataContext = null;
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(page.GetVisualDescendants().OfType<ContentControl>(),
                    c => ReferenceEquals(c.Content, custom));
            }
            finally { window.Close(); }
            vm.Dispose();
            vm.Dispose();
            Assert.Equal(1, disposeCount);
        }
        finally
        {
            try { root.Delete(true); } catch { /* temp cleanup best effort */ }
        }
    }

    [AvaloniaFact]
    public async Task DialogsCloseCustomWindowAndThemeBridgeExposesHostTokens()
    {
        var dialogs = new PluginUiDialogs();
        var dialog = new Window { Title = "插件弹窗", Width = 320, Height = 200, Content = new TextBlock { Text = "自定义弹窗" } };
        var pending = dialogs.ShowDialogAsync<string>(dialog);
        Dispatcher.UIThread.RunJobs();
        Assert.True(dialog.IsVisible || dialogs.HasOpenWindows);
        dialogs.CloseAll();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Null(result);
        Dispatcher.UIThread.RunJobs();
        Assert.False(dialogs.HasOpenWindows);

        var theme = new PluginUiTheme();
        Assert.NotSame(theme.Brush("CardBrush"), theme.Brush("NavBrush"));
        Action changed = () => { };
        theme.Changed += changed;
        theme.Changed -= changed;
    }
}