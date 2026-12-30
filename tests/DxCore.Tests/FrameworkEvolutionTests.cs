using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Checkin;
using DxCore.Config;
using DxCore.Contracts;
using DxCore.Modules;
using DxCore.Shop;
using DxCore.Tasks;
using Xunit;

namespace DxCore.Tests;

public class FrameworkEvolutionTests
{
    [Fact]
    public void SchemaRetainsPreviewDefaultForGeneratedMigrationClients()
    {
        RpcContracts.Track("config.migrateStorage", typeof(ConfigStorageQuery), typeof(ConfigStorageResult));
        var method = RpcSchema.Build("config", verbose: true).Methods.Single(m => m.Name == "config.migrateStorage");
        var field = Assert.Single(method.Request!.Fields!);
        Assert.Equal("dryRun", field.Name);
        Assert.True(field.Default!.GetValue<bool>());
        Assert.True(new DxWorkbench.App.Services.RpcGenerated.ConfigMigrateStorageRequest().DryRun);
        var parameter = typeof(DxWorkbench.App.Services.RpcGenerated).GetMethod("ConfigMigrateStorageAsync")!
            .GetParameters().Single(p => p.Name == "dryRun");
        Assert.Equal(true, parameter.DefaultValue);
    }

    [Fact]
    public void CancelCallbackFiresOnceAndImmediatelyForAlreadyStoppedJob()
    {
        var first = 0;
        var second = 0;
        var job = new Job("test-cancel-callback", "test");
        job.OnCancel(() => Interlocked.Increment(ref first));
        job.Cancel();
        job.Cancel();
        Assert.Equal(1, first);
        job.OnCancel(() => Interlocked.Increment(ref second));
        Assert.Equal(1, second);
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly string? _previous = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        private readonly string? _schedule = Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST");
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "dx-evolution-" + Guid.NewGuid().ToString("N"));
        public Sandbox()
        {
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", Dir);
            Environment.SetEnvironmentVariable("DXB_SCHEDULER_TEST", "1");
        }
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", _previous);
            Environment.SetEnvironmentVariable("DXB_SCHEDULER_TEST", _schedule);
            Directory.Delete(Dir, true);
        }
    }

    [Fact]
    public void SchedulerBoundsItsQueueAndDoesNotCaptureRequestContext()
    {
        using var sandbox = new Sandbox();
        var context = new AsyncLocal<string?> { Value = "request-gate" };
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var scheduler = new JobScheduler(1, 1, _ => 1);
        string? captured = "not-run";
        try
        {
            Assert.True(scheduler.TryEnqueue("a", () => { captured = context.Value; entered.Set(); release.Wait(); }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.Null(captured);
            Assert.True(scheduler.TryEnqueue("a", () => { }));
            Assert.False(scheduler.TryEnqueue("b", () => { }));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void ReservedJobDoesNotExecuteUntilActivatedAndRevokeReleasesReservedSlot()
    {
        using var sandbox = new Sandbox();
        var ran = 0;
        Jobs.BeginRequest();
        var job = Jobs.Reserve("ai-reservation-test", _ =>
        {
            Interlocked.Increment(ref ran);
            return new JsonObject();
        });
        try
        {
            Assert.Equal("queued", job.Snapshot().Status);
            Thread.Sleep(150);
            Assert.Equal(0, ran);
            Assert.True(Jobs.RevokeReservation(job));
            Assert.Null(Jobs.Find(job.Id));
            Assert.Equal(0, ran);
        }
        finally
        {
            Jobs.ReleasePending();
        }

        Jobs.BeginRequest();
        var activated = Jobs.Reserve("ai-reservation-test", _ =>
        {
            Interlocked.Increment(ref ran);
            return new JsonObject();
        });
        try
        {
            Assert.True(Jobs.TryActivateReserved(activated));
            Jobs.AttachToRequest(activated);
            Thread.Sleep(100);
            Assert.Equal(0, ran); // response gate still closed
            Assert.Equal("queued", activated.Snapshot().Status);
        }
        finally
        {
            Jobs.ReleasePending();
        }
        Assert.True(SpinWait.SpinUntil(() => Jobs.StatusOf(activated.Id) == "done", 5000));
        Assert.Equal(1, ran);
    }

    [Fact]
    public void SchedulerReservationDoesNotHoldWorkerAndReleasesCapacity()
    {
        using var scheduler = new JobScheduler(1, 1, _ => 1);
        using var done = new ManualResetEventSlim();
        Assert.True(scheduler.TryReserve());
        Assert.False(scheduler.TryEnqueue("a", () => { }));
        scheduler.ReleaseReservation();
        Assert.True(scheduler.TryReserve());
        var ran = 0;
        Assert.True(scheduler.TryEnqueueReserved("a", () => { Interlocked.Increment(ref ran); done.Set(); }));
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, ran);
    }

    [Fact]
    public void ModuleQuotaDoesNotBlockAnotherEligibleModule()
    {
        using var sandbox = new Sandbox();
        using var first = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        using var other = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var scheduler = new JobScheduler(2, 4, _ => 1);
        try
        {
            scheduler.TryEnqueue("a", () => { first.Set(); release.Wait(); });
            Assert.True(first.Wait(TimeSpan.FromSeconds(5)));
            scheduler.TryEnqueue("a", () => second.Set());
            scheduler.TryEnqueue("b", () => other.Set());
            Assert.True(other.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(second.IsSet);
            release.Set();
            Assert.True(second.Wait(TimeSpan.FromSeconds(5)));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void QueuedCancellationRetainsTaskVisibilityAndRunsReservationCleanup()
    {
        using var sandbox = new Sandbox();
        using var entered = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var ids = new List<string>();
        var cleanup = false;
        var externalWork = false;
        try
        {
            for (var i = 0; i < 2; i++)
                ids.Add(Jobs.Start("ai-review", job => { entered.Signal(); release.Wait(); return new JsonObject(); })["job"]!.GetValue<string>());
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var waiting = Jobs.Start("ai-review", job =>
            {
                try { job.Check(); externalWork = true; return new JsonObject(); }
                finally { cleanup = true; }
            })["job"]!.GetValue<string>();
            ids.Add(waiting);
            Assert.Equal("queued", Jobs.Find(waiting)!.Snapshot().Status);
            Assert.Equal("queued", Jobs.StatusOf(waiting));
            Assert.True(Jobs.HasRunningExcept("storage"));
            Assert.True(Jobs.Cancel(waiting));
            Assert.Equal("stopping", Jobs.StatusOf(waiting));
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => ids.All(id => Jobs.StatusOf(id) is "done" or "cancelled") && !Jobs.HasRunningExcept("none"), 5000));
            Assert.Equal("cancelled", Jobs.StatusOf(waiting));
            Assert.True(cleanup);
            Assert.False(externalWork);
            Assert.False(Jobs.Cancel(waiting));
        }
        finally
        {
            release.Set();
            foreach (var id in ids) Jobs.Cancel(id);
            Assert.True(SpinWait.SpinUntil(() => !Jobs.HasRunningExcept("none"), 5000));
        }
    }

    private static JsonObject Seed()
    {
        var cfg = Store.DefaultConfig();
        cfg["ai"]!["chat_model"] = "original";
        cfg["ai"]!["key"] = "opaque-test-cipher";
        cfg["custom_module"] = new JsonObject { ["retained"] = true };
        Store.SaveConfig(cfg);
        return cfg;
    }

    private static Dictionary<string, string> Files(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(p => Path.GetRelativePath(dir, p), File.ReadAllText);

    [Fact]
    public void StoragePreviewWritesNothingAndMigrationIsIdempotent()
    {
        using var sandbox = new Sandbox();
        Seed();
        var before = Files(sandbox.Dir);
        var preview = ConfigStorage.Migrate(true);
        Assert.True(preview.DryRun);
        Assert.True(preview.Changed);
        Assert.Equal(before.OrderBy(p => p.Key), Files(sandbox.Dir).OrderBy(p => p.Key));
        Assert.False(ConfigStorage.IsSingleFile);
        var result = ConfigStorage.Migrate(false);
        Assert.True(Directory.Exists(result.Backup));
        Assert.True(File.Exists(Path.Combine(result.Backup, "resolved.json")));
        Assert.True(File.Exists(Path.Combine(result.Backup, "config", "ai.json")));
        Assert.True(ConfigStorage.IsSingleFile);
        Assert.False(ConfigStorage.Migrate(false).Changed);
        var current = Store.LoadConfig();
        Assert.Equal("opaque-test-cipher", current["ai"]!["key"]!.GetValue<string>());
        Assert.True(current["custom_module"]!["retained"]!.GetValue<bool>());
        Assert.DoesNotContain("opaque-test-cipher", JsonSerializer.Serialize(ConfigStorage.Info()));
    }

    [Fact]
    public void SingleWriterIgnoresOldShardsAndRollbackPreservesNewSettings()
    {
        using var sandbox = new Sandbox();
        Seed();
        ConfigStorage.Migrate(false);
        var stale = File.ReadAllText(ConfigShards.FileFor("ai"));
        var cfg = Store.LoadConfig();
        cfg["ai"]!["chat_model"] = "edited-after-migration";
        Store.SaveConfig(cfg);
        Assert.Equal(stale, File.ReadAllText(ConfigShards.FileFor("ai")));
        File.WriteAllText(ConfigShards.FileFor("ai"), "{\"chat_model\":\"stale-shard\"}");
        Assert.Equal("edited-after-migration", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
        var before = Files(sandbox.Dir);
        Assert.True(ConfigStorage.Rollback(true).DryRun);
        Assert.Equal(before.OrderBy(p => p.Key), Files(sandbox.Dir).OrderBy(p => p.Key));
        ConfigStorage.Rollback(false);
        Assert.False(ConfigStorage.IsSingleFile);
        Assert.Equal("edited-after-migration", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
        Assert.Equal("edited-after-migration", ConfigShards.LoadShards().Config["ai"]!["chat_model"]!.GetValue<string>());
    }

    [Fact]
    public void SingleFileRecoverySurvivesCorruptMainAndCorruptModeMetadata()
    {
        using var sandbox = new Sandbox();
        Seed();
        ConfigStorage.Migrate(false);
        var cfg = Store.LoadConfig();
        cfg["ai"]!["chat_model"] = "newest";
        Store.SaveConfig(cfg);
        File.WriteAllText(Store.ConfigPath(), "{broken");
        File.WriteAllText(Path.Combine(sandbox.Dir, "config-storage.json"), "{broken");
        Assert.True(ConfigStorage.IsSingleFile);
        Assert.Equal("original", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
        File.WriteAllText(Path.Combine(sandbox.Dir, "config-storage.json"), "{\"backup\":42}");
        Assert.Equal("single-file", ConfigStorage.Info().Mode);
        Assert.Empty(ConfigStorage.Info().Backup);
    }

    [Fact]
    public void FailedRollbackKeepsSingleFileModeUntilAllShardsAreReady()
    {
        using var sandbox = new Sandbox();
        Seed();
        ConfigStorage.Migrate(false);
        var path = ConfigShards.FileFor("shop");
        File.Delete(path);
        Directory.CreateDirectory(path);
        Assert.Throws<IOException>(() => ConfigStorage.Rollback(false));
        Assert.True(ConfigStorage.IsSingleFile);
        Assert.Equal("original", Store.LoadConfig()["ai"]!["chat_model"]!.GetValue<string>());
        Directory.Delete(path);
        ConfigStorage.Rollback(false);
        Assert.False(ConfigStorage.IsSingleFile);
    }

    [Fact]
    public void UnrecoverableConfigIsNotReplacedWithDefaultsDuringMigration()
    {
        using var sandbox = new Sandbox();
        File.WriteAllText(Store.ConfigPath(), "{invalid");
        var before = Files(sandbox.Dir);
        Assert.Throws<RpcException>(() => ConfigStorage.Migrate(false));
        Assert.Equal(before.OrderBy(p => p.Key), Files(sandbox.Dir).OrderBy(p => p.Key));
        Assert.False(ConfigStorage.IsSingleFile);
    }

    [Fact]
    public void MigrationRefusesToChangeStorageWhileTasksAreActive()
    {
        using var sandbox = new Sandbox();
        Seed();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Jobs.Start("files-review", _ => { entered.Set(); release.Wait(); return null; });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var before = Files(sandbox.Dir);
            Assert.Equal("busy", Assert.Throws<RpcException>(() => ConfigStorage.Migrate(false)).Code);
            Assert.Equal(before.OrderBy(p => p.Key), Files(sandbox.Dir).OrderBy(p => p.Key));
        }
        finally
        {
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => !Jobs.HasRunningExcept("none"), 5000));
        }
    }

    private sealed class FixtureConfig : IConfigStore
    {
        public JsonObject Load() => Store.DefaultConfig();
        public void Save(JsonObject cfg) { }
        public string AppDir => Store.AppDir();
    }

    [Fact]
    public void TypedBusinessViewsPreserveExistingJsonWireShapes()
    {
        using var sandbox = new Sandbox();
        var cfg = Seed();
        var oldCheckin = CheckinConfig.View(cfg);
        var typedCheckin = RpcDto.Read<CheckinViewResponse>(oldCheckin);
        Assert.True(JsonNode.DeepEquals(oldCheckin, JsonSerializer.SerializeToNode(typedCheckin, RpcMap.Out)));
        oldCheckin["ok"] = false;
        oldCheckin["message"] = "fixture-schedule-failure";
        Assert.True(JsonNode.DeepEquals(oldCheckin, JsonSerializer.SerializeToNode(RpcDto.Read<CheckinViewResponse>(oldCheckin), RpcMap.Out)));
        var oldShop = new ShopSettings(new FixtureConfig()).View();
        Assert.True(JsonNode.DeepEquals(oldShop, JsonSerializer.SerializeToNode(RpcDto.Read<ShopViewResponse>(oldShop), RpcMap.Out)));
        Assert.DoesNotContain("opaque-test-cipher", JsonSerializer.Serialize(typedCheckin, RpcMap.Out));
    }
}
