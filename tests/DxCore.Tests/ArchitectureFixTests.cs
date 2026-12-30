using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace DxCore.Tests;

public sealed class ArchitectureFixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dx-arch-fix-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldData = Environment.GetEnvironmentVariable("DXB_DATA_DIR");

    public ArchitectureFixTests()
    {
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", _root);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", _oldData);
        try { Directory.Delete(_root, true); } catch { /* 临时目录清理失败不影响断言 */ }
    }

    [Fact]
    public void TaskHistoryKeepsOnlyStatusAndSummaryWithoutRawInputs()
    {
        var result = JsonNode.Parse("""
            {"rows":[{"input":"SECRET-COST-123","lines":["x"]}],"defaults":[{"input":"SECRET-COST-123"}],
             "format":1,"ok":true,"message":"完成","count":2,"input":"raw-text"}
            """)!;
        var summary = Jobs.SummarizeResult(result)!.AsObject();
        Assert.Equal(1, summary["rows"]!.GetValue<int>());
        Assert.Equal(2, summary["count"]!.GetValue<int>());
        Assert.Equal("完成", summary["message"]!.GetValue<string>());
        Assert.True(summary["ok"]!.GetValue<bool>());
        Assert.Null(summary["input"]);
        Assert.Null(summary["defaults"]);
        Assert.DoesNotContain("SECRET-COST-123", summary.ToJsonString());
    }

    [Fact]
    public void TaskHistoryFileDropsLegacyInputsAndNewRecordsStoreOnlySummary()
    {
        var now = DateTimeOffset.UtcNow;
        var legacy = new JobHistoryEntry("legacy-1", "market-records", "done", now, now,
            JsonNode.Parse("""{"rows":[{"created":"2026-12-26T00:00:00Z","input":"LEGACY-COST-456"}]}"""), null);
        var path = Path.Combine(_root, "tasks.jsonl");
        File.WriteAllText(path, JsonSerializer.Serialize(legacy) + "\n", new UTF8Encoding(false));

        var loaded = Jobs.History();
        Assert.Contains(loaded, h => h.Job == "legacy-1");
        Assert.DoesNotContain("LEGACY-COST-456", File.ReadAllText(path));
        Assert.Null(loaded.Single(h => h.Job == "legacy-1").Result!["input"]);

        var done = new ManualResetEventSlim();
        var started = Jobs.Start("plugin.records", _ =>
        {
            done.Set();
            return JsonNode.Parse("""{"rows":[{"input":"NEW-SECRET-789"}],"defaults":[]}""");
        });
        var jid = started["job"]!.GetValue<string>();
        Assert.True(done.Wait(3000));
        Assert.True(SpinWait.SpinUntil(() => Jobs.History(jid) is not null, 3000));
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("NEW-SECRET-789", text);
        var entry = Jobs.History(jid)!;
        Assert.Equal(1, entry.Result!["rows"]!.GetValue<int>());
        Assert.Null(entry.Result["defaults"]);
    }

    [Fact]
    public void MarketRefreshDoesNotBlockLocalPluginJob()
    {
        var refreshEntered = new ManualResetEventSlim();
        var releaseRefresh = new ManualResetEventSlim();
        var localRan = new ManualResetEventSlim();
        try
        {
            var refresh = Jobs.Start("market-refresh", _ =>
            {
                refreshEntered.Set();
                releaseRefresh.Wait(5000);
                return new JsonObject();
            });
            Assert.True(refreshEntered.Wait(3000), "目录刷新任务未启动");
            var invoke = Jobs.Start("market-invoke", _ =>
            {
                localRan.Set();
                return new JsonObject();
            });
            Assert.True(localRan.Wait(1500), "本地插件任务被目录刷新阻塞");

            var refreshId = refresh["job"]!.GetValue<string>();
            var invokeId = invoke["job"]!.GetValue<string>();
            releaseRefresh.Set();
            Assert.True(SpinWait.SpinUntil(() => Jobs.History(refreshId) is not null && Jobs.History(invokeId) is not null, 5000));
        }
        finally
        {
            releaseRefresh.Set();
        }
    }
}