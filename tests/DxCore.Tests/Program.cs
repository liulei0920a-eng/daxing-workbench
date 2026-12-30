using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using DxCore;
using DxCore.Config;
using DxCore.Contracts;
using DxCore.Modules;
using DxCore.Tasks;
using Xunit;

// 所有用例共用进程级 DXB_DATA_DIR 与静态注册状态，关掉并行确保隔离稳定。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DxCore.Tests;

/// <summary>
/// 能力层兜底测试。全部是 xUnit [Fact]，dotnet test 直接跑。
/// 所有磁盘动作都在临时目录里，靠 DXB_DATA_DIR 隔离，不碰真实 AppDir。
/// </summary>
public class DxCoreTests
{
    private const string DataDirEnv = "DXB_DATA_DIR";

    // ------------------------------------------------------------ 用例
    [Fact]
    public void DefaultsCoverEveryField()
    {
        var cfg = ConfigSchema.Defaults();
        Assert.True(ConfigSchema.All.Count >= 6, "内置配置节太少，疑似漏登记");
        foreach (var section in ConfigSchema.All)
        {
            Assert.True(section.Defaults.Count > 0, $"{section.Name} 没有默认值");
            Assert.Same(section, ConfigSchema.Find(section.Name));
            foreach (var field in section.Fields)
                Assert.True(section.Defaults.ContainsKey(field.Name), $"{section.Name}.{field.Name} 缺默认值");
            if (section.Name == "core")
                foreach (var kv in section.Defaults) Assert.True(cfg.ContainsKey(kv.Key), $"顶层缺 {kv.Key}");
            else
                Assert.IsType<JsonObject>(cfg[section.Name]);
        }
    }

    [Fact]
    public void ValidateRejectsBrokenFields()
    {
        var cfg = ConfigSchema.Defaults();
        Assert.Empty(ConfigSchema.Validate(cfg));
        cfg["shop"]!["password"] = 123;
        var problems = ConfigSchema.Validate(cfg);
        Assert.Contains(problems, p => p.Contains("shop.password", StringComparison.Ordinal));
        cfg["accounts"] = new JsonObject();
        Assert.Contains(ConfigSchema.Validate(cfg), p => p.StartsWith("accounts", StringComparison.Ordinal));
    }

    [Fact]
    public void ShardRoundTrip()
    {
        WithTempDataDir(dir =>
        {
            var cfg = ConfigSchema.Defaults();
            ConfigMigration.Upgrade(cfg, out _);
            cfg["shop"]!["output_dir"] = @"D:\roundtrip\images";
            var errors = ConfigShards.SaveShards(cfg, dir);
            Assert.Empty(errors);
            Assert.True(ConfigShards.HasShards(dir), "分片目录不完整");
            var loaded = ConfigShards.LoadShards(dir);
            Assert.True(loaded.Ok, "读分片失败：" + string.Join("；", loaded.Errors));
            Assert.Equal(cfg.ToJsonString(), loaded.Config.ToJsonString());
            var status = ConfigShards.Describe(dir);
            Assert.Equal(ConfigSchema.All.Count, status.Count);
            Assert.All(status.Sections, s => { Assert.True(s.Exists); Assert.True(s.Size > 0); });
        });
    }

    [Fact]
    public void CorruptedShardFallsBack()
    {
        WithTempDataDir(dir =>
        {
            const string marker = @"D:\legacy\still-here";
            var cfg = ConfigSchema.Defaults();
            ConfigMigration.Upgrade(cfg, out _);
            cfg["shop"]!["output_dir"] = marker;
            File.WriteAllText(Path.Combine(dir, "config.json"), cfg.ToJsonString(), new UTF8Encoding(false));
            Assert.Empty(ConfigShards.SaveShards(cfg, dir));

            File.WriteAllText(ConfigShards.FileFor("ai", dir), "{ this is not json", new UTF8Encoding(false));
            Assert.True(ConfigShards.HasShards(dir), "文件都在时应视为分片完整");
            var broken = ConfigShards.LoadShards(dir);
            Assert.False(broken.Ok);
            Assert.NotEmpty(broken.Errors);

            var loaded = Store.LoadConfig();
            Assert.Equal(marker, loaded["shop"]!["output_dir"]!.GetValue<string>());
        });
    }

    [Fact]
    public void LegacyConfigJsonStillWorks()
    {
        WithTempDataDir(dir =>
        {
            const string marker = "legacy-token";
            var cfg = ConfigSchema.Defaults();
            ConfigMigration.Upgrade(cfg, out _);
            cfg["update"]!["skipped_version"] = marker;
            File.WriteAllText(Path.Combine(dir, "config.json"), cfg.ToJsonString(), new UTF8Encoding(false));
            Assert.False(ConfigShards.HasShards(dir), "不该凭空出现分片目录");
            var loaded = Store.LoadConfig();
            Assert.Equal(marker, loaded["update"]!["skipped_version"]!.GetValue<string>());
        });
    }

    [Fact]
    public void RpcMethodNamesUnique()
    {
        EnsureModulesRegistered();
        var names = RpcContracts.Methods().Select(m => m.Name).ToList();
        Assert.Contains("config.shards", names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(RpcContracts.Methods(), m => m.Name == "config.shards" && m.Typed);
    }

    [Fact]
    public void AllRegisteredMethodsTyped()
    {
        EnsureModulesRegistered();
        var methods = RpcContracts.Methods();
        Assert.NotEmpty(methods);
        Assert.Equal(RpcContracts.TypedCount(), methods.Count);
        Assert.All(methods, m => { Assert.True(m.Typed); Assert.NotNull(m.RequestType); Assert.NotNull(m.ResponseType); });
    }

    [Fact]
    public void MigrationChainIsIdempotent()
    {
        var cfg = new JsonObject { ["enabled"] = true };
        var steps = ConfigMigration.Upgrade(cfg, out var from);
        Assert.Equal(0, from);
        Assert.True(steps.Count >= 3, "v0→v3 迁移步骤不足");
        Assert.Equal(ConfigSchema.Version, ConfigMigration.VersionOf(cfg));
        foreach (var section in ConfigSchema.All.Where(s => s.Name != "core"))
            Assert.IsType<JsonObject>(cfg[section.Name]);
        Assert.IsType<JsonArray>(cfg["accounts"]);
        var again = ConfigMigration.Upgrade(cfg, out var from2);
        Assert.Empty(again);
        Assert.Equal(ConfigSchema.Version, from2);
    }

    [Fact]
    public void PublicConfigHidesSecrets()
    {
        var cfg = ConfigSchema.Defaults();
        cfg["shop"]!["password"] = "pw";
        cfg["ai"]!["key"] = "key";
        cfg["update"]!["token"] = "token";
        cfg["accounts"] = new JsonArray
        {
            new JsonObject { ["username"] = "u", ["password"] = "secret" },
        };
        var pub = Store.PublicConfig(cfg);
        foreach (var (parent, key) in new[] { ("shop", "password"), ("ai", "key"), ("update", "token") })
        {
            Assert.Equal("", pub[parent]![key]!.GetValue<string>());
            Assert.True(pub[parent]![key + "_set"]!.GetValue<bool>());
        }
        var account = pub["accounts"]![0]!;
        Assert.Null(account["password"]);
        Assert.True(account["password_set"]!.GetValue<bool>());
        Assert.Equal("pw", cfg["shop"]!["password"]!.GetValue<string>());
    }

    [Fact]
    public void DualWriteKeepsLegacyFile()
    {
        WithTempDataDir(dir =>
        {
            const string marker = "dual-write-check";
            var cfg = ConfigSchema.Defaults();
            ConfigMigration.Upgrade(cfg, out _);
            cfg["toolbox"]!["last_dir"] = marker;
            Store.SaveConfig(cfg);

            var legacyPath = Path.Combine(dir, "config.json");
            Assert.True(File.Exists(legacyPath), "config.json 没写");
            var legacy = JsonNode.Parse(File.ReadAllText(legacyPath, Encoding.UTF8)) as JsonObject;
            Assert.NotNull(legacy);
            Assert.Equal(marker, legacy!["toolbox"]!["last_dir"]!.GetValue<string>());
            Assert.True(ConfigShards.HasShards(dir), "分片没写全");
            Assert.Equal(marker, Store.LoadConfig()["toolbox"]!["last_dir"]!.GetValue<string>());
        });
    }

    // ------------------------------------------------------------ 硬取消
    [Fact]
    public async Task CancelledJobRejectsBeforeBodyRuns()
    {
        var job = new Job("cancel-entry", "取消入口");
        job.Cancel();
        var bodyRan = false;

        await Assert.ThrowsAsync<JobCancelledException>(() => WorkflowRunner.RunAsync(job, ctx =>
        {
            bodyRan = true;
            return Task.FromResult(42);
        }));

        Assert.False(bodyRan, "入口已取消时不应启动业务体");
    }

    [Fact]
    public async Task CancelDuringRunStopsWithinWatchdogBudget()
    {
        var job = new Job("cancel-running", "取消运行中");
        var canceller = Task.Run(async () =>
        {
            await Task.Delay(50);
            job.Cancel();
        });

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<JobCancelledException>(() => WorkflowRunner.RunAsync(job, async ctx =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            return 1;
        }));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3),
            $"取消收尾太慢：{sw.Elapsed}，看门狗应在约 200ms 内竞速成功");
        await canceller;
    }

    [Fact]
    public async Task CancelledRunDoesNotSaveResult()
    {
        await WithTempDataDirAsync(async dir =>
        {
            var resultDir = Path.Combine(dir, "workflows");
            Directory.CreateDirectory(resultDir);
            var job = new Job("cancel-nosave", "取消不落盘");

            await Assert.ThrowsAsync<JobCancelledException>(() => WorkflowRunner.RunAsync(job, async ctx =>
            {
                job.Cancel();
                await Task.Delay(TimeSpan.FromSeconds(10));
                return 7;
            }, new WorkflowOptions { SaveResult = true, Directory = resultDir }));

            Assert.Empty(Directory.GetFiles(resultDir, "*.json"));
        });
    }

    [Fact]
    public async Task SuccessfulRunSavesResult()
    {
        await WithTempDataDirAsync(async dir =>
        {
            var resultDir = Path.Combine(dir, "workflows");
            Directory.CreateDirectory(resultDir);
            var job = new Job("ok-save", "正常落盘");

            var value = await WorkflowRunner.RunAsync(job, ctx => Task.FromResult("ok"),
                new WorkflowOptions { SaveResult = true, Directory = resultDir });

            Assert.Equal("ok", value);
            var files = Directory.GetFiles(resultDir, "*.json");
            Assert.Single(files);
            var saved = JsonNode.Parse(File.ReadAllText(files[0], Encoding.UTF8));
            Assert.Equal("ok", saved!.GetValue<string>());
        });
    }

    // ------------------------------------------------------------ 辅助
    private static bool _registered;
    private static void EnsureModulesRegistered()
    {
        if (_registered) return;
        var store = new MemoryStore(ConfigSchema.Defaults());
        new ConfigModule(store).Register(RpcContracts.Map);
        _registered = true;
    }

    private sealed class MemoryStore : IConfigStore
    {
        private JsonObject _cfg;
        public MemoryStore(JsonObject cfg) => _cfg = cfg.DeepClone().AsObject();
        public JsonObject Load() => _cfg.DeepClone().AsObject();
        public void Save(JsonObject cfg) => _cfg = cfg.DeepClone().AsObject();
        public string AppDir => Path.GetTempPath();
    }

    private static void WithTempDataDir(Action<string> body)
    {
        var previous = Environment.GetEnvironmentVariable(DataDirEnv);
        var dir = Path.Combine(Path.GetTempPath(), "dxcore-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable(DataDirEnv, dir);
        try { body(dir); }
        finally
        {
            Environment.SetEnvironmentVariable(DataDirEnv, previous);
            try { Directory.Delete(dir, recursive: true); } catch { /* 临时目录删不掉不影响断言 */ }
        }
    }

    private static async Task WithTempDataDirAsync(Func<string, Task> body)
    {
        var previous = Environment.GetEnvironmentVariable(DataDirEnv);
        var dir = Path.Combine(Path.GetTempPath(), "dxcore-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable(DataDirEnv, dir);
        try { await body(dir); }
        finally
        {
            Environment.SetEnvironmentVariable(DataDirEnv, previous);
            try { Directory.Delete(dir, recursive: true); } catch { /* 临时目录删不掉不影响断言 */ }
        }
    }
}
