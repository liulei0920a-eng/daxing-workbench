using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Avalonia.Styling;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views.Pages;
using Xunit;

namespace DxUi.Tests;

public class PluginDevSkillTests
{
    [Fact]
    public async Task OfflineArchiveAndMarkdownContainTheSameSkill()
    {
        var dir = Directory.CreateTempSubdirectory("dx-skill-");
        try
        {
            var md = Path.Combine(dir.FullName, PluginDevSkill.Document);
            var zip = Path.Combine(dir.FullName, PluginDevSkill.Archive);
            await File.WriteAllTextAsync(md, "previous");
            await PluginDevSkill.SaveAsync(md, false);
            await PluginDevSkill.SaveAsync(zip, true);
            await Assert.ThrowsAsync<ArgumentException>(() => PluginDevSkill.SaveAsync(md, true));
            Assert.Equal(2, dir.GetFiles().Length);
            using var archive = ZipFile.OpenRead(zip);
            Assert.Equal(new[]{
                    "SKILL.md","validate_plugin.py","install_plugin.py","update_skill.py",
                    "templates/title.json","templates/profit.json","templates/stock.json",
                    "native-template/MyPlugin.csproj","native-template/Plugin.cs","native-template/plugin.json",
                    "ui-template/MyUi.Backend.csproj","ui-template/MyUi.Ui.csproj",
                    "ui-template/BackendPlugin.cs","ui-template/UiPlugin.cs","ui-template/plugin.json",
                    "worker-template/MyWorker.csproj","worker-template/Worker.cs","worker-template/plugin.json",
                    "lib/DxRuntime.dll","lib/DxWorkbench.UiContracts.dll","skill-version.json"
                },
                archive.Entries.Select(e=>e.FullName).ToArray());
            using (var contents = new StreamReader(archive.GetEntry("SKILL.md")!.Open()))
            {
                var doc = await File.ReadAllTextAsync(md);
                Assert.StartsWith("---\nname: daxing-plugin-dev\n", doc.ReplaceLineEndings("\n"));
                Assert.Contains("UI 设计规范", doc);
                Assert.Contains("中英文双语交付要求", doc);
                Assert.Contains("Bilingual plugin requirements", doc);
                Assert.Contains("使用前先更新", doc);
                Assert.Contains("update_skill.py", doc);
                Assert.Equal(doc, await contents.ReadToEndAsync());
            }
            using (var updater = new StreamReader(archive.GetEntry("update_skill.py")!.Open()))
            {
                var script = await updater.ReadToEndAsync();
                Assert.Contains("--export-plugin-dev-skill", script);
                Assert.Contains("--zip", script);
                Assert.Contains("skill-version.json", script);
            }
            using (var manifestText = new StreamReader(archive.GetEntry("skill-version.json")!.Open()))
            {
                using var manifest = JsonDocument.Parse(await manifestText.ReadToEndAsync());
                Assert.Equal(1, manifest.RootElement.GetProperty("schema").GetInt32());
                Assert.Equal("daxing-plugin-dev", manifest.RootElement.GetProperty("name").GetString());
                var metadata = typeof(PluginDevSkill).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                    .Cast<System.Reflection.AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
                Assert.Equal(metadata["DxVersion"], manifest.RootElement.GetProperty("version").GetString());
                Assert.Equal(metadata["DxBuild"], manifest.RootElement.GetProperty("build").GetString());
                var hashes = manifest.RootElement.GetProperty("files").EnumerateObject()
                    .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
                Assert.Equal(archive.Entries.Count - 1, hashes.Count);
                foreach (var entry in archive.Entries.Where(e => e.FullName != "skill-version.json"))
                {
                    Assert.True(hashes.ContainsKey(entry.FullName), entry.FullName);
                    await using var stream = entry.Open();
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
                    Assert.Equal(hashes[entry.FullName], actual);
                }
            }
            using (var validator = new StreamReader(archive.GetEntry("validate_plugin.py")!.Open()))
            {
                var script = await validator.ReadToEndAsync();
                Assert.Contains("def validate_package", script);
                Assert.Contains("def validate_native_manifest", script);
                Assert.Contains("uiAssembly", script);
                Assert.Contains("business.read", script);
                Assert.Contains("execution", script);
                Assert.Contains("def evaluate_form", script);
                Assert.Contains("def ui_warnings_for_package", script);
                Assert.Contains("--strict-ui", script);
            }
            using (var installer = new StreamReader(archive.GetEntry("install_plugin.py")!.Open()))
            {
                var script = await installer.ReadToEndAsync();
                Assert.Contains("plugin.inspectLocal", script);
                Assert.Contains("plugin.importLocalNative", script);
                Assert.Contains("--confirm", script);
            }
            var contractsEntry = archive.GetEntry("lib/DxWorkbench.UiContracts.dll")!;
            using (var contracts = contractsEntry.Open())
            {
                Assert.Equal('M', contracts.ReadByte());
                Assert.Equal('Z', contracts.ReadByte());
            }
            var contractsPath = Path.Combine(AppContext.BaseDirectory, "DxWorkbench.UiContracts.dll");
            Assert.True(File.Exists(contractsPath), "DxWorkbench.UiContracts.dll should be copied beside DxWorkbench/test output");
            Assert.Equal(new FileInfo(contractsPath).Length, contractsEntry.Length);
            var runtimeEntry = archive.GetEntry("lib/DxRuntime.dll")!;
            using (var runtime = runtimeEntry.Open())
            {
                Assert.Equal('M', runtime.ReadByte());
                Assert.Equal('Z', runtime.ReadByte());
            }
            var runtimePath = Path.Combine(AppContext.BaseDirectory, "DxRuntime.dll");
            Assert.True(File.Exists(runtimePath), "DxRuntime.dll should be copied beside DxWorkbench/test output");
            Assert.Equal(new FileInfo(runtimePath).Length, runtimeEntry.Length);
            foreach (var name in new[] { "title", "profit", "stock" })
            {
                using var bundled = new StreamReader(archive.GetEntry($"templates/{name}.json")!.Open());
                using var resource = typeof(PluginDevSkill).Assembly.GetManifestResourceStream($"template.{name}.json")!;
                using var expected = new StreamReader(resource);
                Assert.Equal(await expected.ReadToEndAsync(), await bundled.ReadToEndAsync());
            }
            foreach (var name in new[] { "MyPlugin.csproj", "Plugin.cs", "plugin.json" })
            {
                using var bundled = new StreamReader(archive.GetEntry($"native-template/{name}")!.Open());
                using var resource = typeof(PluginDevSkill).Assembly.GetManifestResourceStream($"daxing-plugin-dev/native-template/{name}")!;
                using var expected = new StreamReader(resource);
                Assert.Equal(await expected.ReadToEndAsync(), await bundled.ReadToEndAsync());
            }
            foreach (var name in new[] { "MyUi.Backend.csproj", "MyUi.Ui.csproj", "BackendPlugin.cs", "UiPlugin.cs", "plugin.json" })
            {
                using var bundled = new StreamReader(archive.GetEntry($"ui-template/{name}")!.Open());
                using var resource = typeof(PluginDevSkill).Assembly.GetManifestResourceStream($"daxing-plugin-dev/ui-template/{name}")!;
                using var expected = new StreamReader(resource);
                Assert.Equal(await expected.ReadToEndAsync(), await bundled.ReadToEndAsync());
            }
            foreach (var name in new[] { "MyWorker.csproj", "Worker.cs", "plugin.json" })
            {
                using var bundled = new StreamReader(archive.GetEntry($"worker-template/{name}")!.Open());
                using var resource = typeof(PluginDevSkill).Assembly.GetManifestResourceStream($"daxing-plugin-dev/worker-template/{name}")!;
                using var expected = new StreamReader(resource);
                Assert.Equal(await expected.ReadToEndAsync(), await bundled.ReadToEndAsync());
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task LocalDownloadUsesActivePathsAndHashesThePersonalizedDocument()
    {
        var dir = Directory.CreateTempSubdirectory("dx-local-skill-");
        var oldData = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        var oldCore = Environment.GetEnvironmentVariable("DXB_BACKEND");
        try
        {
            var data = Path.Combine(dir.FullName, "迁移 目录");
            var core = Path.Combine(dir.FullName, "test core");
            await File.WriteAllTextAsync(core, "");
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", data);
            Environment.SetEnvironmentVariable("DXB_BACKEND", core);
            var md = Path.Combine(dir.FullName, PluginDevSkill.Document);
            var zip = Path.Combine(dir.FullName, PluginDevSkill.Archive);
            await PluginDevSkill.SaveAsync(md, false, true);
            await PluginDevSkill.SaveAsync(zip, true, true);
            using var archive = ZipFile.OpenRead(zip);
            string Read(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            var doc = await File.ReadAllTextAsync(md);
            Assert.Equal(doc, Read(PluginDevSkill.Document));
            Assert.StartsWith("---\nname: daxing-plugin-dev\n", doc.ReplaceLineEndings("\n"));
            var json = Read(PluginDevSkill.LocalEntry);
            Assert.Contains(json.ReplaceLineEndings("\n"), doc.ReplaceLineEndings("\n"));
            var info = JsonSerializer.Deserialize<JsonElement>(json);
            Assert.Equal(core, info.GetProperty("coreExecutable").GetString());
            Assert.Equal(Path.Combine(data, "plugins"), info.GetProperty("nativePluginsDir").GetString());
            Assert.Equal(Path.Combine(data, "extensions", "personal"), info.GetProperty("personalPluginsDir").GetString());
            Assert.False(Directory.Exists(data));
            var hashes = JsonSerializer.Deserialize<JsonElement>(Read(PluginDevSkill.ManifestEntry)).GetProperty("files");
            foreach (var entry in new[] { PluginDevSkill.LocalEntry, PluginDevSkill.Document })
            {
                using var stream = archive.GetEntry(entry)!.Open();
                Assert.Equal(hashes.GetProperty(entry).GetString(), Convert.ToHexStringLower(SHA256.HashData(stream)));
            }
            await PluginDevSkill.SaveAsync(md, false);
            Assert.DoesNotContain(dir.FullName, await File.ReadAllTextAsync(md));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", oldData);
            Environment.SetEnvironmentVariable("DXB_BACKEND", oldCore);
            dir.Delete(true);
        }
    }

    [AvaloniaTheory]
    [InlineData("profit",false)]
    [InlineData("stock",true)]
    public async Task PersonalTemplateRendersValues(string template,bool dark)
    {
        Application.Current!.RequestedThemeVariant=dark?ThemeVariant.Dark:ThemeVariant.Light;
        await using var backend=new BackendClient();
        using var rpc=new Rpc(backend);
        using var stream=typeof(PluginDevSkill).Assembly.GetManifestResourceStream($"template.{template}.json")!;
        var manifest=JsonSerializer.Deserialize<JsonElement>(stream);
        var card=new ToolCard("local:mytools."+template,manifest.GetProperty("name").GetString()!,"作者","商品",manifest.GetProperty("description").GetString()!,"1.0.0","form.calculate",
            "digest",true,true,null,null,false,false){Manifest=manifest};
        using var model=new ToolPageViewModel(rpc,card);
        var page=new ToolPage {DataContext=model};
        var window=new Window {Content=page,Width=860,Height=670};
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.All(model.Fields,f=>Assert.Equal(f.Initial,f.Value));
            Assert.Equal(model.Fields.Length,page.GetVisualDescendants().OfType<TextBox>()
                .Count(t=>t.DataContext is InputField && t.IsEffectivelyVisible)+
                page.GetVisualDescendants().OfType<ComboBox>().Count(c=>c.IsEffectivelyVisible));
            Assert.Equal(template=="profit",model.CanLookupCost);
            Assert.Equal(template=="profit",model.CanSaveProduct);
            // Optional integration run with a just-built, explicitly selected test core.
            if (Environment.GetEnvironmentVariable("DXB_TEST_PLUGIN_CORE")=="1")
            {
                Assert.Equal("1",Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST"));
                Assert.True(File.Exists(Environment.GetEnvironmentVariable("DXB_BACKEND")));
                Assert.Equal(Path.Combine(Path.GetTempPath(),"dx-ui-"+Environment.ProcessId),Environment.GetEnvironmentVariable("DXB_DATA_DIR"));
                await backend.StartAsync();
                using var editor=new MarketPageViewModel(rpc){EditorOpen=true};
                await editor.TemplateCommand.ExecuteAsync(template);
                Assert.True(editor.Checked,editor.Diagnostic);
                var preview=editor.Preview!;
                Assert.False(preview.CanLookup);
                await preview.InvokeCommand.ExecuteAsync(null);
                Assert.Contains(template=="profit"?"25.00%":"4.00 件",preview.Report);
                await rpc.RunJobAsync("plugin.importLocal",new{json=editor.Draft,digest=preview.Card.Digest});
                editor.Read(await rpc.MarketListAsync());
                editor.Filter="个人插件";
                Assert.All(editor.Cards,x=>Assert.True(x.Personal));
                var actual=editor.Cards.Single(x=>x.Id==card.Id);
                using var installed=new ToolPageViewModel(rpc,actual);
                await installed.RecordsCommand.ExecuteAsync("save");
                Assert.Single(installed.Entries);
                Assert.Equal(preview.Report,installed.Report);
                page.DataContext=installed;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if(template=="profit" && Environment.GetEnvironmentVariable("DXB_UI_SCREENSHOTS") is {Length:>0} folder)
                {
                    var win=new Window {Content=new MarketPage {DataContext=editor},Width=980,Height=1060};
                    try
                    {
                        win.Show();
                        Dispatcher.UIThread.RunJobs();
                        win.UpdateLayout();
                        Directory.CreateDirectory(folder);
                        using var shot=new RenderTargetBitmap(new PixelSize(980,1060));
                        shot.Render(win);
                        shot.Save(Path.Combine(folder,"developer-center.png"));
                    }
                    finally { win.Close(); }
                }
            }
            if(Environment.GetEnvironmentVariable("DXB_UI_SCREENSHOTS") is {Length:>0} dir)
            {
                Directory.CreateDirectory(dir);
                using var bitmap=new RenderTargetBitmap(new PixelSize(860,670));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(dir,"personal-"+template+".png"));
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SwitchLanguageWithoutReloadingOrEditingDraft()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var model = new MarketPageViewModel(rpc, false);
        var page = new MarketPage { DataContext = model };
        var window = new Window { Content = page, Width = 1050, Height = 700 };
        var language = UiLanguage.Instance;
        var app = Application.Current!;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var toggle = page.FindControl<Button>("DeveloperToggle")!;
            Assert.Equal("开发者中心", toggle.Content);
            toggle.Command!.Execute(null);
            model.Draft = "我的草稿 / draft";
            language.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Back to marketplace", toggle.Content);
            Assert.Contains(page.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Import plugin"));
            Assert.Equal("我的草稿 / draft", model.Draft);
            Assert.Equal("发现", model.Filter);
            Assert.Equal("3 found · 2 installed · 1 available to update", UiLanguage.T("找到 3 个 · 已安装 2 个 · 可更新 1 个"));
            // Composite status/dialog text that previously stayed Chinese in
            // English mode: exact phrases, counts and punctuation normalize,
            // while user-chosen names inside the sentence are preserved.
            Assert.Equal("Read failed: File does not exist", UiLanguage.T("读取失败：文件不存在"));
            Assert.Equal("Saving…", UiLanguage.T("正在保存…"));
            Assert.Equal("3 in total · 2 enabled", UiLanguage.T("共 3 个账号 · 2 个启用"));
            Assert.Equal("12 in total", UiLanguage.T("共 12 条记录"));
            Assert.Equal("Contains 4 folders", UiLanguage.T("包含 4 个文件夹"));
            Assert.Equal("Step 2 of 3 · Processing", UiLanguage.T("第 2 步，共 3 步 · 正在处理"));
            Assert.Equal("Delete account “我的主号”?", UiLanguage.T("删除账号「我的主号」？"));
            Assert.Equal("Delete account “工作区 · 3 个账号”?", UiLanguage.T("删除账号「工作区 · 3 个账号」？"));
            Assert.Equal("Top-level menu", UiLanguage.T("一级菜单"));
            language.Apply(app, false);
            language.Initialize(app);
            Assert.True(language.English);
            language.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("返回插件市场", toggle.Content);
            Assert.Equal("我的草稿 / draft", model.Draft);
        }
        finally
        {
            if (language.English) language.Toggle();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DeveloperCenterButtonTogglesBackToMarket()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var model = new MarketPageViewModel(rpc, false);
        var page = new MarketPage { DataContext = model };
        var window = new Window { Content = page, Width = 1050, Height = 700 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var toggle = page.FindControl<Button>("DeveloperToggle")!;
            var cards = page.FindControl<ItemsControl>("ToolCards")!;
            Assert.True(toggle.IsEffectivelyVisible);
            Assert.Equal("开发者中心", toggle.Content);
            Assert.True(model.Market);
            Assert.True(cards.IsVisible);
            toggle.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(model.EditorOpen);
            Assert.Equal("返回插件市场", toggle.Content);
            Assert.False(cards.IsVisible);
            toggle.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(model.EditorOpen);
            Assert.Equal("开发者中心", toggle.Content);
            Assert.True(cards.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SkillDownloadOpensInWorkspaceAndMarketWithoutBackend(bool home)
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var model = new MarketPageViewModel(rpc, home);
        var page = new MarketPage { DataContext = model };
        var window = new Window { Content = page, Width = 850, Height = 600 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var button = page.FindControl<Button>("SkillDownload")!;
            window.UpdateLayout();
            Assert.True(button.IsEffectivelyVisible);
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            Assert.True(flyout.IsOpen);
            var toggle = Assert.Single(((Control)flyout.Content!).GetVisualDescendants().OfType<CheckBox>());
            Assert.True(toggle.IsChecked);
            toggle.IsChecked = false;
            Assert.False(model.IncludeLocalPaths);
            flyout.Hide();
        }
        finally { window.Close(); }
    }
}
