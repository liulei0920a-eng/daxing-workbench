using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using DxWorkbench.App.Views;
using DxWorkbench.App.Views.Pages;
using Xunit;

namespace DxUi.Tests;

public class InteractionTests
{
    [AvaloniaTheory]
    [InlineData("build")]
    [InlineData("upload")]
    public async Task FullStepProgressDoesNotDeclareReleaseSuccess(string phase)
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        var vm = new ReleasePanelViewModel(rpc) { Busy = true, Status = "等待最终校验" };
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(ReleasePanelViewModel).GetField("_job", flags)!.SetValue(vm, "fixture");
        typeof(ReleasePanelViewModel).GetMethod("OnProgress", flags)!
            .Invoke(vm, new object[] { new JobProgress("fixture", phase, 100, 100, "最后一步") });
        Assert.True(vm.Busy);
        Assert.Equal("等待最终校验", vm.Status);
        Assert.DoesNotContain("完成", vm.ProgressText);
    }

    [AvaloniaFact]
    public async Task ReleaseCancellationWaitsForTheRealTerminalState()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        var vm = new ReleasePanelViewModel(rpc) { Busy = true, ProgressText = "等待执行" };
        typeof(ReleasePanelViewModel).GetField("_job", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(vm, "queued-fixture");
        await vm.CancelCommand.ExecuteAsync(null);
        Assert.True(vm.Busy);
        Assert.Equal("等待执行", vm.ProgressText);
        Assert.Contains("正在取消", vm.Status);
    }

    [AvaloniaFact]
    public async Task TaskEventsFollowTheReconnectedBackendAndDetachOnDispose()
    {
        await using var oldBackend = new BackendClient();
        await using var newBackend = new BackendClient();
        using var oldRpc = new Rpc(oldBackend);
        using var newRpc = new Rpc(newBackend);
        using var vm = new TasksPageViewModel(oldRpc);
        vm.Rebind(newRpc);
        const string terminal = "{\"event\":\"job.done\",\"data\":{\"job\":\"fixture\"}}";
        newBackend.HandleLine(terminal);
        Dispatcher.UIThread.RunJobs();
        // The new backend is deliberately stopped; an automatic reload must visibly report that.
        Assert.StartsWith("读取失败", vm.Status);
        vm.Status = "idle";
        oldBackend.HandleLine(terminal);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("idle", vm.Status);
        vm.Dispose();
        newBackend.HandleLine(terminal);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("idle", vm.Status);
    }

    [AvaloniaFact]
    public async Task CtrlEnterInImagePromptDoesNotSendAnUnrelatedChatDraft()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        var vm = new AiPageViewModel(rpc) { ChatInput = "保留这个对话草稿", ChatModel = "fixture-model" };
        var view = new AiPage { DataContext = vm };
        var window = new Window { Width = 1080, Height = 720, Content = view };
        try
        {
            window.Show();
            var tabs = view.GetVisualDescendants().OfType<TabControl>().Single();
            tabs.SelectedIndex = 1;
            window.UpdateLayout();
            var prompt = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn && t.IsEffectivelyVisible);
            prompt.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(vm.Messages);
            Assert.Equal("保留这个对话草稿", vm.ChatInput);
            Assert.False(vm.SendCommand.IsRunning);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task HeaderRefreshDoesNotReloadAnActiveOperation()
    {
        var vm = new MainWindowViewModel();
        var original = new MainWindow { DataContext = vm };
        var content = (Control)original.Content!;
        original.Content = null;
        var window = new Window { Content = content, DataContext = vm, Width = 1080, Height = 720 };
        try
        {
            vm.CurrentPage!.Loaded = true;
            window.Show();
            vm.CurrentPage.Busy = true;
            Dispatcher.UIThread.RunJobs();
            var refresh = window.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Command, vm.ReloadPageCommand));
            Assert.False(refresh.IsEnabled);
            var before = vm.StatusText;
            await vm.ReloadPageCommand.ExecuteAsync(null);
            Assert.Equal(before, vm.StatusText); // no implicit backend restart either
            vm.CurrentPage.Busy = false;
            vm.IsBusy = true;
            var rpc = vm.Rpc;
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Same(rpc, vm.Rpc); // automatic/user reconnect cannot replace an initializing connection
            Assert.Equal(before, vm.StatusText);
        }
        finally { window.Close(); vm.Shutdown(); }
    }
}
