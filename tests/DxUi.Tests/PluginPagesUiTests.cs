using System.Text.Json;
using System.Text.Json.Nodes;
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

namespace DxUi.Tests;

public class PluginPagesUiTests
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
                                 c is Button or TextBox or TextBlock or ComboBox or SelectableTextBlock))
        {
            if (control.TranslatePoint(default, window) is not { } point) continue;
            Assert.True(point.X >= -1 && point.X + control.Bounds.Width <= width + 1,
                $"{label}: {control.GetType().Name} outside viewport: {point.X} + {control.Bounds.Width} > {width}");
        }
    }

    private sealed class TestPluginPagesVm(Rpc rpc) : PluginPagesViewModel(rpc)
    {
        public List<(string Method, object? Parameters)> JobCalls { get; } = new();
        public Func<string, object?, Action<JobProgress>?, Task<JsonElement>>? JobHandler { get; set; }

        public void LoadJson(string json)
            => PopulateFromResponse(JsonDocument.Parse(json).RootElement.Clone());

        protected override Task<JsonElement> RunJobCoreAsync(string method, object? parameters,
            Action<JobProgress>? onProgress)
        {
            JobCalls.Add((method, parameters));
            if (JobHandler is null) throw new InvalidOperationException("没有配置测试任务处理器");
            return JobHandler(method, parameters, onProgress);
        }
    }

    private const string FormJson = """
    {
      "pages": [
        {
          "id": "plugin.demo.form",
          "plugin": "demo",
          "key": "form",
          "title": "测试表单",
          "kind": "form",
          "submitRpc": "demo.submit",
          "fields": [
            { "name": "name", "label": "名称", "type": "text", "required": true },
            { "name": "count", "label": "数量", "type": "number", "required": true },
            { "name": "memo", "label": "备注", "type": "text" }
          ]
        }
      ],
      "count": 1,
      "errors": []
    }
    """;

    [AvaloniaFact]
    public async Task FormValidationBlocksSubmitAndReportsEveryFieldName()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestPluginPagesVm(rpc);
        vm.LoadJson(FormJson);
        var page = Assert.Single(vm.Pages);
        Assert.Same(page, vm.SelectedPage);
        var name = page.Fields.Single(f => f.Name == "name");
        var count = page.Fields.Single(f => f.Name == "count");
        Assert.True(vm.SubmitCommand.CanExecute(null));

        count.Value = "abc";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Empty(vm.JobCalls);
        Assert.False(vm.Busy);
        Assert.Contains("字段「名称」为必填项", page.Status);
        Assert.Contains("字段「数量」不是有效数字", page.Status);
        Assert.Equal("必填项未填写", name.ErrorMessage);
        Assert.Equal("请输入有效数字", count.ErrorMessage);

        name.Value = "测试任务";
        Assert.Equal("", name.ErrorMessage);
        count.Value = "2";
        Assert.Equal("", count.ErrorMessage);
        vm.JobHandler = (_, _, _) =>
            Task.FromResult(JsonDocument.Parse("""{"message":"已保存"}""").RootElement.Clone());
        await vm.SubmitCommand.ExecuteAsync(null);
        var call = Assert.Single(vm.JobCalls);
        Assert.Equal("demo.submit", call.Method);
        var payload = Assert.IsType<JsonObject>(call.Parameters);
        Assert.Equal("测试任务", payload["name"]!.GetValue<string>());
        Assert.Equal(2, payload["count"]!.GetValue<int>());
        Assert.Equal("提交成功：已保存", page.Status);
    }

    [AvaloniaFact]
    public async Task SubmitDisablesAndIgnoresDuplicateCallsWhileRunning()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestPluginPagesVm(rpc);
        vm.LoadJson(FormJson);
        var page = Assert.Single(vm.Pages);
        page.Fields.Single(f => f.Name == "name").Value = "测试任务";
        page.Fields.Single(f => f.Name == "count").Value = "1";
        var gate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.JobHandler = (_, _, _) => gate.Task;

        var first = vm.SubmitCommand.ExecuteAsync(null);
        Assert.True(vm.Busy);
        Assert.False(vm.SubmitCommand.CanExecute(null));
        Assert.False(vm.ReloadDataCommand.CanExecute(null));
        Assert.Single(vm.JobCalls);
        Assert.Equal("正在提交…", page.Status);

        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Single(vm.JobCalls);

        gate.SetResult(JsonDocument.Parse("""{"message":"完成"}""").RootElement.Clone());
        await first;
        Assert.False(vm.Busy);
        Assert.True(vm.SubmitCommand.CanExecute(null));
        Assert.Equal("提交成功：完成", page.Status);
    }

    [AvaloniaFact]
    public async Task StepShowsRunningThenFailureAndRejectsDuplicateExecution()
    {
        Theme(false);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        using var vm = new TestPluginPagesVm(rpc);
        vm.LoadJson("""
        {
          "pages": [{
            "id": "plugin.demo.steps",
            "plugin": "demo",
            "key": "steps",
            "title": "测试步骤",
            "kind": "steps",
            "steps": [{ "key": "run", "title": "生成日报", "rpc": "demo.step" }]
          }],
          "count": 1,
          "errors": []
        }
        """);
        var page = Assert.Single(vm.Pages);
        var step = Assert.Single(page.Steps);
        Assert.True(step.CanRun);
        var gate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = "";
        vm.JobHandler = (_, _, onProgress) =>
        {
            onProgress?.Invoke(new JobProgress("job-1", "work", 1, 3, "步骤 1/3"));
            progress = step.Text;
            return gate.Task;
        };

        var run = vm.RunStepCommand.ExecuteAsync(step);
        Assert.Equal("进行中…", step.Status);
        Assert.True(step.IsRunning);
        Assert.True(vm.Busy);
        Assert.False(step.CanRun);
        Assert.False(vm.RunStepCommand.CanExecute(step));
        Assert.Single(vm.JobCalls);
        Assert.Equal("步骤 1/3", progress);

        await vm.RunStepCommand.ExecuteAsync(step);
        Assert.Single(vm.JobCalls);

        gate.SetException(new BackendException("job_failed", "示例失败"));
        await run;
        Assert.Equal("失败", step.Status);
        Assert.Equal("示例失败", step.Text);
        Assert.False(step.IsRunning);
        Assert.True(step.CanRun);
        Assert.Contains("生成日报 失败：示例失败", vm.Status);
        Assert.Equal("生成日报 失败：示例失败", page.Status);

        vm.JobHandler = (_, _, _) =>
            Task.FromResult(JsonDocument.Parse("""{"status":"完成","text":"全部完成"}""").RootElement.Clone());
        await vm.RunStepCommand.ExecuteAsync(step);
        Assert.Equal("完成", step.Status);
        Assert.Equal("全部完成", step.Text);
        Assert.True(step.CanRun);
        Assert.Contains("生成日报：完成", vm.Status);
        Assert.Equal("生成日报：完成", page.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginPagesShowDeclarationErrorsTableEmptyAndActionFeedback(bool dark)
    {
        Theme(dark);
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        const string json = """
        {
          "pages": [
            {
              "id": "plugin.demo.form",
              "plugin": "demo",
              "key": "form",
              "title": "测试表单",
              "kind": "form",
              "submitRpc": "demo.submit",
              "fields": [
                { "name": "name", "label": "任务名称", "type": "text", "required": true },
                { "name": "count", "label": "数量", "type": "number", "required": true }
              ]
            },
            {
              "id": "plugin.demo.table",
              "plugin": "demo",
              "key": "table",
              "title": "空表格",
              "kind": "table",
              "columns": [
                { "key": "name", "title": "名称", "width": 160 },
                { "key": "status", "title": "状态", "width": 120 }
              ]
            },
            {
              "id": "plugin.demo.steps",
              "plugin": "demo",
              "key": "steps",
              "title": "测试步骤",
              "kind": "steps",
              "steps": [{ "key": "run", "title": "生成日报", "rpc": "demo.step" }]
            },
            {
              "id": "plugin.demo.bad",
              "plugin": "demo",
              "key": "bad",
              "title": "坏页面",
              "kind": "unknown",
              "error": "kind 不支持：wat"
            }
          ],
          "count": 4,
          "errors": ["demo/bad: kind 不支持：wat", "demo/duplicate: 页面 key 重复：form"]
        }
        """;

        foreach (var width in new[] { 1080, 1280 })
        {
            using var vm = new TestPluginPagesVm(rpc);
            vm.LoadJson(json);
            var formPage = vm.Pages.Single(p => p.Key == "form");
            var tablePage = vm.Pages.Single(p => p.Key == "table");
            var stepsPage = vm.Pages.Single(p => p.Key == "steps");
            var badPage = vm.Pages.Single(p => p.Key == "bad");
            Assert.True(vm.HasDeclarationErrors);
            Assert.Contains("kind 不支持：wat", vm.DeclarationErrorText);
            Assert.Contains("页面 key 重复：form", vm.DeclarationErrorText);
            Assert.Contains("2 处问题", vm.DeclarationErrorTitle);
            Assert.True(badPage.HasError);

            var page = new PluginPagesPage { DataContext = vm };
            var host = new Window { Width = width, Height = width == 1080 ? 720 : 880, Content = page };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();

                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.DeclarationErrorTitle);
                Assert.Contains(page.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == vm.DeclarationErrorText);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "声明异常");

                var count = formPage.Fields.Single(f => f.Name == "count");
                count.Value = "abc";
                await vm.SubmitCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.Contains("字段「任务名称」为必填项", formPage.Status);
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "必填项未填写");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "请输入有效数字");
                var submit = page.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && Equals(b.Content, "提交"));
                Assert.Same(vm.SubmitCommand, submit.Command);
                Assert.True(submit.IsEnabled);
                vm.Busy = true;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.False(submit.IsEnabled);
                vm.Busy = false;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.True(submit.IsEnabled);

                var formLabel = $"plugin-form-{width}-{(dark ? "dark" : "light")}";
                AssertViewportFits(host, formLabel);
                Save(host, formLabel);

                vm.SelectedPage = tablePage;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.True(tablePage.HasNoRows);
                var empty = page.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.IsEffectivelyVisible && t.Text == tablePage.EmptyTableText);
                Assert.True(empty.Bounds.Width > 0 && empty.Bounds.Height > 0);
                var reload = page.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && Equals(b.Content, "重新加载数据"));
                Assert.Same(vm.ReloadDataCommand, reload.Command);
                var tableLabel = $"plugin-table-{width}-{(dark ? "dark" : "light")}";
                AssertViewportFits(host, tableLabel);
                Save(host, tableLabel);

                vm.SelectedPage = stepsPage;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var step = Assert.Single(stepsPage.Steps);
                var gate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.JobHandler = (_, _, _) => gate.Task;
                var run = vm.RunStepCommand.ExecuteAsync(step);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.Equal("进行中…", step.Status);
                var execute = page.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && Equals(b.Content, "执行"));
                Assert.False(execute.IsEnabled);
                Assert.Contains("进行中…", page.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
                var stepsLabel = $"plugin-steps-{width}-{(dark ? "dark" : "light")}";
                AssertViewportFits(host, stepsLabel);
                Save(host, stepsLabel);

                gate.SetException(new BackendException("job_failed", "模拟失败"));
                await run;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.Equal("失败", step.Status);
                Assert.True(execute.IsEnabled);
                Assert.Contains(page.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "模拟失败");
                AssertViewportFits(host, stepsLabel + "-failed");
                Save(host, stepsLabel + "-failed");
            }
            finally { host.Close(); }
        }
    }
}