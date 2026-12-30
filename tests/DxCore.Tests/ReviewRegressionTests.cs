using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Ai;
using DxCore.Config;
using DxCore.Modules;
using DxCore.Update;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using Xunit;

namespace DxCore.Tests;

public class ReviewRegressionTests
{
    private sealed class MemoryConfig : IConfigStore
    {
        private JsonObject _config = Store.DefaultConfig();
        public JsonObject Load() => (JsonObject)_config.DeepClone();
        public void Save(JsonObject cfg) => _config = (JsonObject)cfg.DeepClone();
        public string AppDir => Path.GetTempPath();
    }

    [Fact]
    public async Task AtomicConfigUpdatesPreserveConcurrentModuleChanges()
    {
        IConfigStore store = new MemoryConfig();
        var workers = Enumerable.Range(0, 6).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
                store.Update(cfg =>
                {
                    var value = cfg["review-count"]?.GetValue<int>() ?? 0;
                    Thread.Yield();
                    cfg["review-count"] = value + 1;
                    cfg["module-" + worker] = i;
                });
        }));
        await Task.WhenAll(workers);
        var final = store.Load();
        Assert.Equal(240, final["review-count"]!.GetValue<int>());
        for (var i = 0; i < 6; i++) Assert.Equal(39, final["module-" + i]!.GetValue<int>());
        Assert.Throws<InvalidOperationException>(() => store.Update(cfg =>
        {
            cfg["review-count"] = -1;
            throw new InvalidOperationException("abort before save");
        }));
        Assert.Equal(240, store.Load()["review-count"]!.GetValue<int>());
    }

    [Fact]
    public void IncompleteShardWriteCannotBecomeAuthoritative()
    {
        WithDataDir(dir =>
        {
            var old = Store.DefaultConfig();
            old["ai"]!["chat_model"] = "old-model";
            Assert.Empty(ConfigShards.SaveShards(old, dir));
            var current = (JsonObject)old.DeepClone();
            current["ai"]!["chat_model"] = "new-model";
            File.WriteAllText(Store.ConfigPath(), current.ToJsonString());
            ConfigShards.RecordBaseline(Store.ConfigPath(), dir, complete: false);
            Assert.False(ConfigShards.PreferShards(Store.ConfigPath(), dir));
            Assert.Equal("new-model", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
            Store.SaveConfig(current);
            Assert.True(ConfigShards.PreferShards(Store.ConfigPath(), dir));
            Assert.Equal("new-model", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
        });
    }

    [Fact]
    public void FailedMainWriteDoesNotPublishNewShards()
    {
        WithDataDir(dir =>
        {
            var old = Store.DefaultConfig();
            old["ai"]!["chat_model"] = "saved-model";
            Assert.Empty(ConfigShards.SaveShards(old, dir));
            Directory.CreateDirectory(Store.ConfigPath()); // deterministic rename failure on both platforms
            var modified = (JsonObject)old.DeepClone();
            modified["ai"]!["chat_model"] = "must-not-publish";
            // Windows抛出UnauthorizedAccessException，Unix抛出IOException，两者都表示rename失败
            var ex = Record.Exception(() => Store.SaveConfig(modified));
            Assert.True(ex is IOException or UnauthorizedAccessException,
                $"rename失败应抛IO/Unauthorized异常，实际：{ex?.GetType().Name ?? "无异常"}");
            Assert.Equal("saved-model", ConfigShards.LoadShards(dir).Config["ai"]!["chat_model"]!.GetValue<string>());
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        });
    }

    [Fact]
    public void CorruptMainFileRecoversFromCompleteShards()
    {
        WithDataDir(_ =>
        {
            var config = Store.DefaultConfig();
            config["ai"]!["chat_model"] = "preserved-model";
            Store.SaveConfig(config);
            File.WriteAllText(Store.ConfigPath(), "{incomplete");
            Assert.Equal("preserved-model", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
        });
    }

    [Fact]
    public async Task ShopCancellationIsCheckedBeforeOpeningBrowserOrCreatingOutput()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-shop-cancel-" + Guid.NewGuid());
        var result = await ShopScraper.RunAsync(new JsonObject { ["keywords"] = new JsonArray("fixture"), ["output_dir"] = dir }, () => true);
        Assert.Equal(0, result.Images);
        Assert.False(Directory.Exists(dir));
        Assert.False(await ShopScraper.ManualLoginAsync(() => true));
    }

    [Fact]
    public void ShopProfileOperationsAreMutuallyExclusiveAndReleaseOnCancellation()
    {
        var tasks = new HeldTasks();
        var module = new DxCore.Shop.ShopModule(new MemoryConfig(), tasks);
        var start = module.GetType().GetMethod("StartBrowserJob", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Func<Job, JsonNode?> body = _ => null;
        start.Invoke(module, new object[] { "shop-run", body });
        var busy = Assert.Throws<TargetInvocationException>(() => start.Invoke(module, new object[] { "shop-login", body }));
        Assert.IsType<DxCore.Contracts.RpcException>(busy.InnerException);
        var stopped = new Job("stopped", "shop-run");
        stopped.Cancel();
        Assert.Throws<JobCancelledException>(() => tasks.Work!(stopped));
        start.Invoke(module, new object[] { "shop-login", body });
        tasks.Work!(new Job("next", "shop-login"));
    }

    [Theory]
    [InlineData("ai-chat")]
    [InlineData("ai-generate")]
    [InlineData("shop")]
    [InlineData("checkin")]
    public void PreCancelledBusinessTaskStopsBeforeOpeningExternalServices(string kind)
    {
        var job = new Job("pre-cancel", kind);
        job.Cancel();
        Assert.Throws<JobCancelledException>(() =>
        {
            _ = kind switch
            {
                "ai-chat" => AiGenerate.Chat(null!, job),
                "ai-generate" => AiGenerate.Generate(null!, job, ""),
                "shop" => DxCore.Shop.ShopJobs.Run(new JsonObject(), job),
                _ => DxCore.Checkin.CheckinRunner.RunAll(new JsonObject(), job),
            };
        });
    }

    [Fact]
    public void FinishedTaskDoesNotAcceptCancellation()
    {
        WithDataDir(_ =>
        {
            var result = Jobs.Start("review-finished", _ => new JsonObject { ["ok"] = true });
            var id = result["job"]!.GetValue<string>();
            Assert.True(SpinWait.SpinUntil(() => Jobs.StatusOf(id) == "done", 5000));
            Assert.False(Jobs.Cancel(id));
            Assert.False(Jobs.Find(id)!.Stopping);
            Assert.True(SpinWait.SpinUntil(() => !Jobs.HasRunningExcept("none"), 5000));
        });
    }

    private sealed class HeldTasks : ITaskRunner
    {
        public Func<Job, JsonNode?>? Work;
        public JsonObject Start(string name, Func<Job, JsonNode?> fn)
        { Work = fn; return new JsonObject { ["job"] = "held" }; }
        public bool HasRunningExcept(string name) => false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCancelledDownloadReleasesItsReservation(bool mac)
    {
        var tasks = new HeldTasks();
        object module = mac ? new DxCore.MacUpdate.MacUpdateModule(new MemoryConfig(), tasks)
            : new UpdateModule(new MemoryConfig(), tasks);
        var start = module.GetType().GetMethod("StartDownload", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var ran = false;
        Func<Job, JsonNode?> body = _ => { ran = true; return null; };
        start.Invoke(module, new object[] { "review-download", body });
        var job = new Job("held", "review-download");
        job.Cancel();
        Assert.Throws<JobCancelledException>(() => tasks.Work!(job));
        Assert.False(ran);
        start.Invoke(module, new object[] { "review-download", body }); // reservation was released
        tasks.Work!(new Job("second", "review-download"));
        Assert.True(ran);
    }

    private sealed class DelayedPage : PageViewModel
    {
        public int Loads;
        public int Rebindings;
        public TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DelayedPage(Rpc rpc) : base(rpc) { }
        protected override Task LoadCoreAsync() { Loads++; return Completion.Task; }
        protected override void OnRpcChanged(Rpc rpc) => Rebindings++;
    }

    [Fact]
    public async Task PageLoadIsSharedAndSameConnectionDoesNotDuplicateSubscriptions()
    {
        await using var backend = new BackendClient();
        using var rpc = new Rpc(backend);
        var page = new DelayedPage(rpc);
        var first = page.EnsureLoadedAsync();
        var second = page.EnsureLoadedAsync();
        Assert.Same(first, second);
        Assert.Equal(1, page.Loads);
        page.Rebind(rpc);
        Assert.Equal(0, page.Rebindings);
        page.Completion.SetResult();
        await first;
        Assert.False(page.Loaded); // completion from the invalidated load cannot mark the new data loaded
        await page.EnsureLoadedAsync();
        Assert.True(page.Loaded);
    }

    [Fact]
    public async Task DisposedRpcDetachesFromItsBackend()
    {
        await using var backend = new BackendClient();
        var rpc = new Rpc(backend);
        var events = 0;
        rpc.Event += (_, _) => events++;
        backend.HandleLine("{\"event\":\"review\",\"data\":{}}");
        rpc.Dispose();
        backend.HandleLine("{\"event\":\"review\",\"data\":{}}");
        Assert.Equal(1, events);
        Assert.Throws<ObjectDisposedException>(() => { _ = rpc.CallAsync("sys.ping"); });
    }

    [Fact]
    public async Task BadProtocolLinesAndBrokenListenersDoNotPoisonTransport()
    {
        await using var backend = new BackendClient();
        backend.EventReceived += (_, _) => throw new InvalidOperationException("broken observer");
        backend.LogLine += _ => throw new InvalidOperationException("broken logger");
        using var rpc = new Rpc(backend);
        var received = false;
        rpc.Event += (name, _) => received = name == "valid";
        foreach (var line in new[] { "[]", "null", "42", "{\"id\":\"bad\"}", "{\"event\":42}", "not-json" })
            backend.HandleLine(line);
        backend.HandleLine("{\"event\":\"valid\",\"data\":{}}");
        Assert.True(received);
    }

    private static void WithDataDir(Action<string> body)
    {
        var previous = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        var dir = Path.Combine(Path.GetTempPath(), "dx-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", dir);
        try { body(dir); }
        finally { Environment.SetEnvironmentVariable("DXB_DATA_DIR", previous); Directory.Delete(dir, true); }
    }
}
