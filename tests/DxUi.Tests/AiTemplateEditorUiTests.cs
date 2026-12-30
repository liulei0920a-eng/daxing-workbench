using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views.Pages;
using Xunit;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxUi.Tests;

public class AiTemplateEditorUiTests
{
    private static void Theme(bool dark)
        => Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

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

    private static void AssertViewportFits(Window window, string label)
    {
        var width = window.ClientSize.Width;
        foreach (var control in window.GetVisualDescendants().OfType<Control>()
                     .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 &&
                                 c is Button or TextBox or TextBlock or ComboBox or CheckBox or SelectableTextBlock))
        {
            if (control.TranslatePoint(default, window) is not { } point) continue;
            Assert.True(point.X >= -1 && point.X + control.Bounds.Width <= width + 1,
                $"{label}: {control.GetType().Name} outside viewport: {point.X} + {control.Bounds.Width} > {width}");
        }
    }

    private sealed class TestAiPageVm(Rpc rpc) : AiPageViewModel(rpc)
    {
        public List<(string Method, object? Parameters)> Calls { get; } = new();
        public Func<string, object?, Task<JsonElement>>? Handler { get; set; }

        protected override Task<JsonElement> CallRpcCoreAsync(string method, object? parameters, int timeoutMs)
        {
            Calls.Add((method, parameters));
            if (Handler is null) throw new InvalidOperationException("没有配置测试 RPC 处理器");
            return Handler(method, parameters);
        }
    }

    private const string ListJson = """
        {"templates":[
          {"id":"translate","name":"文本翻译","description":"把一段文字翻译成目标语言。","kind":"chat","model":"","variables":[
            {"name":"text","label":"待翻译文字","default":"","required":true},
            {"name":"target","label":"目标语言","default":"英文","required":false}
          ]}
        ],"total":1,"dir":"prompts"}
        """;

    private const string DetailJson = """
        {
          "id":"translate",
          "name":"文本翻译",
          "description":"把一段文字翻译成目标语言。",
          "kind":"chat",
          "model":"gpt-test",
          "temperature":0.3,
          "system":"只输出译文，不要解释。",
          "prompt":"把下面的文字翻译成{{target}}：\n\n{{text}}",
          "variables":[
            {"name":"text","label":"待翻译文字","default":"","required":true},
            {"name":"target","label":"目标语言","default":"英文","required":false}
          ],
          "output":"译文"
        }
        """;

    private const string UpdatedListJson = """
        {"templates":[
          {"id":"my-translate","name":"我的翻译","description":"把一段文字翻译成目标语言。","kind":"chat","model":"gpt-test","variables":[
            {"name":"text","label":"待翻译文字","default":"","required":true},
            {"name":"target","label":"目标语言","default":"中文","required":false},
            {"name":"note","label":"备注","default":"无","required":false}
          ]}
        ],"total":1,"dir":"prompts"}
        """;

    [AvaloniaFact]
    public async Task TemplateValidationReportsAllErrorsWithoutSaving()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestAiPageVm(rpc);
        vm.NewTemplateCommand.Execute(null);
        Assert.True(vm.IsTemplateEditorOpen);
        Assert.True(vm.SaveTemplateCommand.CanExecute(null));

        vm.TemplateEditKind = "bad";
        vm.TemplateEditTemperature = "abc";
        vm.TemplateEditOutput = "../outside";
        vm.AddTemplateVariableCommand.Execute(null);
        vm.AddTemplateVariableCommand.Execute(null);
        vm.AddTemplateVariableCommand.Execute(null);
        vm.TemplateEditVariables[1].Name = "text";
        vm.TemplateEditVariables[2].Name = " TEXT ";

        await vm.SaveTemplateCommand.ExecuteAsync(null);
        Assert.Empty(vm.Calls);
        Assert.False(vm.Busy);
        Assert.True(vm.IsTemplateEditorOpen);
        Assert.Contains("模板 ID 不能为空", vm.TemplateEditError);
        Assert.Contains("模板名称不能为空", vm.TemplateEditError);
        Assert.Contains("提示词不能为空", vm.TemplateEditError);
        Assert.Contains("类型仅支持 chat / image / video / audio", vm.TemplateEditError);
        Assert.Contains("温度必须是有效数字", vm.TemplateEditError);
        Assert.Contains("输出子目录不能是绝对路径，也不能包含 ..", vm.TemplateEditError);
        Assert.Contains("第 1 个变量缺少变量名", vm.TemplateEditError);
        Assert.Contains("变量名重复：TEXT", vm.TemplateEditError);
        Assert.Equal("模板校验未通过", vm.TemplateStatus);
    }

    [AvaloniaFact]
    public async Task TemplateReadAndSaveUsesFullFieldsAndSelectsSavedTemplate()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestAiPageVm(rpc);
        using var listDoc = JsonDocument.Parse(ListJson);
        vm.ApplyPromptTemplates(listDoc.RootElement);
        Assert.Equal("translate", vm.SelectedTemplate?.Id);

        var detail = JsonDocument.Parse(DetailJson).RootElement.Clone();
        var saved = JsonDocument.Parse("""{"id":"my-translate","name":"我的翻译"}""").RootElement.Clone();
        var reloaded = JsonDocument.Parse(UpdatedListJson).RootElement.Clone();
        vm.Handler = (method, _) => method switch
        {
            "ai.prompt.get" => Task.FromResult(detail),
            "ai.prompt.save" => Task.FromResult(saved),
            "ai.prompt.list" => Task.FromResult(reloaded),
            _ => throw new InvalidOperationException("unexpected rpc: " + method),
        };

        await vm.LoadTemplateCommand.ExecuteAsync(null);
        Assert.True(vm.IsTemplateEditorOpen);
        Assert.Equal("translate", vm.TemplateEditId);
        Assert.Equal("文本翻译", vm.TemplateEditName);
        Assert.Equal("chat", vm.TemplateEditKind);
        Assert.Equal("gpt-test", vm.TemplateEditModel);
        Assert.Equal("0.3", vm.TemplateEditTemperature);
        Assert.Equal("只输出译文，不要解释。", vm.TemplateEditSystem);
        Assert.Equal("译文", vm.TemplateEditOutput);
        Assert.Equal(2, vm.TemplateEditVariables.Count);
        Assert.True(vm.TemplateEditVariables[0].Required);
        Assert.Equal("英文", vm.TemplateEditVariables[1].Default);
        var getCall = Assert.Single(vm.Calls, c => c.Method == "ai.prompt.get");
        Assert.Equal("translate", Assert.IsType<AiPromptGetRequest>(getCall.Parameters).Id);

        vm.TemplateEditId = " my-translate ";
        vm.TemplateEditName = " 我的翻译 ";
        vm.TemplateEditTemperature = "0.5";
        vm.TemplateEditVariables[1].Default = "中文";
        vm.TemplateEditVariables.Add(new PromptTemplateVariableEditVm
        {
            Name = " note ",
            Label = "备注",
            Default = "无",
            Required = false,
        });

        await vm.SaveTemplateCommand.ExecuteAsync(null);
        Assert.False(vm.IsTemplateEditorOpen);
        Assert.False(vm.Busy);
        Assert.Equal(new[] { "ai.prompt.get", "ai.prompt.save", "ai.prompt.list" },
            vm.Calls.Select(c => c.Method).ToArray());

        var saveCall = vm.Calls.Single(c => c.Method == "ai.prompt.save");
        var request = Assert.IsType<AiPromptSaveRequest>(saveCall.Parameters);
        Assert.NotNull(request.Template);
        var template = request.Template!.Value;
        Assert.Equal("my-translate", template.GetProperty("id").GetString());
        Assert.Equal("我的翻译", template.GetProperty("name").GetString());
        Assert.Equal("把一段文字翻译成目标语言。", template.GetProperty("description").GetString());
        Assert.Equal("chat", template.GetProperty("kind").GetString());
        Assert.Equal("gpt-test", template.GetProperty("model").GetString());
        Assert.Equal(0.5, template.GetProperty("temperature").GetDouble());
        Assert.Equal("只输出译文，不要解释。", template.GetProperty("system").GetString());
        Assert.Contains("{{target}}", template.GetProperty("prompt").GetString());
        Assert.Equal("译文", template.GetProperty("output").GetString());
        var variables = template.GetProperty("variables");
        Assert.Equal(3, variables.GetArrayLength());
        Assert.Equal("note", variables[2].GetProperty("name").GetString());
        Assert.Equal("无", variables[2].GetProperty("default").GetString());
        Assert.False(variables[2].GetProperty("required").GetBoolean());

        Assert.Equal("my-translate", vm.SelectedTemplate?.Id);
        Assert.Equal("我的翻译", vm.SelectedTemplate?.Name);
        Assert.Contains("模板已保存：my-translate", vm.TemplateStatus);
        Assert.Equal("模板已保存：my-translate", vm.Status);
    }

    [AvaloniaFact]
    public async Task TemplateReadAndSaveDisableAndIgnoreDuplicateClicksWhileBusy()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestAiPageVm(rpc);
        using var listDoc = JsonDocument.Parse(ListJson);
        vm.ApplyPromptTemplates(listDoc.RootElement);

        var detail = JsonDocument.Parse(DetailJson).RootElement.Clone();
        var readGate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Handler = (_, _) => readGate.Task;
        var read = vm.LoadTemplateCommand.ExecuteAsync(null);
        Assert.True(vm.Busy);
        Assert.False(vm.LoadTemplateCommand.CanExecute(null));
        Assert.False(vm.NewTemplateCommand.CanExecute(null));
        Assert.False(vm.RefreshTemplatesCommand.CanExecute(null));
        Assert.Single(vm.Calls);
        Assert.Equal("正在读取模板…", vm.Status);

        await vm.LoadTemplateCommand.ExecuteAsync(null);
        Assert.Single(vm.Calls);

        readGate.SetResult(detail);
        await read;
        Assert.False(vm.Busy);
        Assert.True(vm.IsTemplateEditorOpen);
        Assert.True(vm.LoadTemplateCommand.CanExecute(null));
        Assert.True(vm.SaveTemplateCommand.CanExecute(null));

        var saveGate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloaded = JsonDocument.Parse(UpdatedListJson).RootElement.Clone();
        var saveCalls = 0;
        vm.Handler = (method, _) => method switch
        {
            "ai.prompt.save" => ++saveCalls == 1 ? saveGate.Task : Task.FromException<JsonElement>(
                new InvalidOperationException("重复保存")),
            "ai.prompt.list" => Task.FromResult(reloaded),
            _ => throw new InvalidOperationException("unexpected rpc: " + method),
        };

        var save = vm.SaveTemplateCommand.ExecuteAsync(null);
        Assert.True(vm.Busy);
        Assert.False(vm.SaveTemplateCommand.CanExecute(null));
        Assert.False(vm.LoadTemplateCommand.CanExecute(null));
        Assert.False(vm.NewTemplateCommand.CanExecute(null));
        Assert.False(vm.AddTemplateVariableCommand.CanExecute(null));
        Assert.False(vm.CancelTemplateEditCommand.CanExecute(null));
        Assert.Equal(1, saveCalls);
        Assert.Equal("正在保存模板…", vm.Status);

        await vm.SaveTemplateCommand.ExecuteAsync(null);
        Assert.Equal(1, saveCalls);

        saveGate.SetResult(JsonDocument.Parse("""{"id":"translate"}""").RootElement.Clone());
        await save;
        Assert.False(vm.Busy);
        Assert.False(vm.IsTemplateEditorOpen);
        Assert.True(vm.SaveTemplateCommand.CanExecute(null) == false);
        Assert.True(vm.LoadTemplateCommand.CanExecute(null));
        Assert.Equal(1, vm.Calls.Count(c => c.Method == "ai.prompt.save"));
    }

    [AvaloniaFact]
    public async Task TemplateReadFailureShowsClearMessageAndKeepsEditorClosed()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestAiPageVm(rpc);
        using var listDoc = JsonDocument.Parse(ListJson);
        vm.ApplyPromptTemplates(listDoc.RootElement);
        vm.Handler = (_, _) => throw new BackendException("not_found", "找不到模板：translate");

        await vm.LoadTemplateCommand.ExecuteAsync(null);
        Assert.False(vm.IsTemplateEditorOpen);
        Assert.False(vm.Busy);
        Assert.Contains("读取模板失败：找不到模板：translate", vm.TemplateStatus);
        Assert.Equal(vm.TemplateStatus, vm.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplateEditorFitsSupportedWidthsAndThemes(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestAiPageVm(rpc);
        using var listDoc = JsonDocument.Parse(ListJson);
        vm.ApplyPromptTemplates(listDoc.RootElement);
        using var detail = JsonDocument.Parse(DetailJson);
        vm.ApplyTemplateDetail(detail.RootElement);
        vm.TemplateEditVariables.Add(new PromptTemplateVariableEditVm
        {
            Name = "style",
            Label = "视觉风格",
            Default = "简约现代",
            Required = false,
        });
        vm.TemplateEditError = "类型仅支持 chat / image / video / audio";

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

                var label = $"ai-template-editor-{width}-{(dark ? "dark" : "light")}";
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.TemplateEditorTitle);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBox>(),
                    t => t.IsEffectivelyVisible && t.Text == "translate");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBox>(),
                    t => t.IsEffectivelyVisible && (t.Text ?? "").Contains("{{target}}"));
                var save = page.GetVisualDescendants().OfType<Button>()
                    .Single(b => Equals(b.Content, "保存模板"));
                Assert.Same(vm.SaveTemplateCommand, save.Command);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.TemplateEditError);
                AssertViewportFits(host, label);
                Save(host, label);
            }
            finally { host.Close(); }
        }
    }
}