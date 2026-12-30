using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Schedules;
using Xunit;

namespace DxCore.Tests;

public class ScheduleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dx-sched-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public ScheduleTests()
    {
        Directory.CreateDirectory(_root);
        _path = Path.Combine(_root, "schedules.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录清理失败不影响断言 */ }
    }

    private ScheduledTaskStore Store(Func<string, bool>? exists = null)
        => new(_path, exists ?? (m => m is "demo.run" or "demo.other"));

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute = 0)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    [Fact]
    public void CreateValidatesMethodScheduleAndParamsAndPersists()
    {
        var store = Store();
        var now = At(2026, 12, 29, 10);
        var created = store.Create(new ScheduleCreateRequest(
            "  每天巡检  ", "demo.run", new JsonObject { ["limit"] = 5 },
            "daily", "09:00"), now);
        Assert.StartsWith("sch-", created.Id);
        Assert.Equal("每天巡检", created.Name);
        Assert.Equal("每天 09:00", created.ScheduleText);
        Assert.Equal("2026-12-30 09:00", created.NextRun);
        Assert.True(created.Enabled);
        Assert.Equal("never", created.LastStatus);
        Assert.Equal(5, created.Params["limit"]!.GetValue<int>());
        Assert.Equal("", created.MethodLabel);

        // 重新读取磁盘文件，确保任务被持久化
        var reopened = Store();
        var listed = Assert.Single(reopened.List());
        Assert.Equal(created.Id, listed.Id);
        Assert.Equal("demo.run", listed.Method);
        Assert.Equal("09:00", listed.Time);

        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("", "demo.run", null, "daily", "09:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest(new string('x', 61), "demo.run", null, "daily", "09:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "", null, "daily", "09:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "schedule.list", null, "daily", "09:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "sys.shutdown", null, "daily", "09:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "missing.method", null, "daily", "09:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "daily", "25:00"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "interval", null, 0), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "interval", null, 10081), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "weekly", null), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "once", null, null, "2026-12-29 09:59"), now));
        Assert.Throws<ArgumentException>(() => store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "once", null, null, "不是时间"), now));
    }

    [Fact]
    public void UpdateKeepsNextRunUnlessScheduleChangesAndHandlesEnableDisable()
    {
        var store = Store();
        var now = At(2026, 12, 29, 10);
        var task = store.Create(new ScheduleCreateRequest("巡检", "demo.run", null, "daily", "09:00"), now);
        var originalNext = task.NextRun;

        // 仅改名/参数/启停开关不推后下一次计划时间
        var renamed = store.Update(new ScheduleUpdateRequest(task.Id, Name: "新名字", Params: new JsonObject { ["a"] = 1 }), now.AddHours(2));
        Assert.Equal("新名字", renamed.Name);
        Assert.Equal(originalNext, renamed.NextRun);
        Assert.Equal(1, renamed.Params["a"]!.GetValue<int>());

        // 修改时间后重新计算
        var retimed = store.Update(new ScheduleUpdateRequest(task.Id, Frequency: "daily", Time: "08:30"), now);
        Assert.Equal("2026-12-30 08:30", retimed.NextRun);
        Assert.Equal("每天 08:30", retimed.ScheduleText);

        var disabled = store.Update(new ScheduleUpdateRequest(task.Id, Enabled: false), now);
        Assert.False(disabled.Enabled);
        Assert.Equal("", disabled.NextRun);
        var enabled = store.Update(new ScheduleUpdateRequest(task.Id, Enabled: true), now);
        Assert.True(enabled.Enabled);
        Assert.Equal("2026-12-30 08:30", enabled.NextRun);

        // 间隔任务：从现在起算
        var interval = store.Update(new ScheduleUpdateRequest(task.Id, Frequency: "interval", IntervalMinutes: 45), now);
        Assert.Equal("每 45 分钟", interval.ScheduleText);
        Assert.Equal("2026-12-29 10:45", interval.NextRun);

        // 切换到单次任务：过去时间被拒
        Assert.Throws<ArgumentException>(() => store.Update(new ScheduleUpdateRequest(task.Id, Frequency: "once", RunAt: "2026-12-29 09:00"), now));
        var once = store.Update(new ScheduleUpdateRequest(task.Id, Frequency: "once", RunAt: "2026-12-29 12:00"), now);
        Assert.Equal("单次 2026-12-29 12:00", once.ScheduleText);
        Assert.Equal("2026-12-29 12:00", once.NextRun);

        Assert.Throws<RpcException>(() => store.Update(new ScheduleUpdateRequest("sch-missing", Name: "x"), now));
        Assert.Throws<ArgumentException>(() => store.Update(new ScheduleUpdateRequest(task.Id, Method: "missing.method"), now));
    }

    [Fact]
    public void OnceTaskAutoDisablesAfterScheduledRunAndCrudPersistsAcrossReload()
    {
        var store = Store();
        var now = At(2026, 12, 29, 10);
        var once = store.Create(new ScheduleCreateRequest("单次", "demo.run", null, "once", null, null, "2026-12-29 12:00"), now);
        Assert.Equal("2026-12-29 12:00", once.NextRun);

        store.MarkRunning(once.Id, At(2026, 12, 29, 12));
        var finished = store.Finish(once.Id, "success", "完成", "", advance: true, At(2026, 12, 29, 12, 0));
        Assert.NotNull(finished);
        Assert.False(finished!.Enabled);
        Assert.Equal("", finished.NextRun);
        Assert.Equal("success", finished.LastStatus);
        Assert.Equal("完成", finished.LastResult);

        var reopened = Store();
        var persisted = Assert.Single(reopened.List());
        Assert.False(persisted.Enabled);
        Assert.Equal("success", persisted.LastStatus);

        // 手动执行单次任务不应自动停用或改动下次时间
        var manual = reopened.Create(new ScheduleCreateRequest("手动单次", "demo.run", null, "once", null, null, "2026-12-30 12:00"), now);
        var before = manual.NextRun;
        reopened.MarkRunning(manual.Id, now);
        var afterManual = reopened.Finish(manual.Id, "success", "", "", advance: false, now);
        Assert.True(afterManual!.Enabled);
        Assert.Equal(before, afterManual.NextRun);

        Assert.True(reopened.Delete(manual.Id).Ok);
        Assert.False(reopened.Delete(manual.Id).Ok);
        Assert.Empty(reopened.List(includeDisabled: false));
        Assert.Single(reopened.List(includeDisabled: true));
    }

    [Fact]
    public void DisabledOrCorruptStoreFallsBackSafely()
    {
        var store = Store();
        var now = At(2026, 12, 29, 10);
        var task = store.Create(new ScheduleCreateRequest("任务", "demo.run", null, "daily", "09:00"), now);
        store.Create(new ScheduleCreateRequest("停用任务", "demo.other", null, "daily", "09:00", null, null, false), now);
        Assert.Equal(2, store.List().Count);
        var enabledOnly = store.List(includeDisabled: false);
        Assert.Single(enabledOnly);
        Assert.Equal(task.Id, enabledOnly[0].Id);

        File.WriteAllText(_path, "{ 这不是合法 JSON");
        var recovered = Store();
        Assert.Empty(recovered.List());
        Assert.True(File.Exists(_path + ".bad"));
    }

    [Fact]
    public void RestartRecoversTasksLeftRunningWithoutImmediateReplay()
    {
        var store = Store();
        var now = At(2026, 12, 29, 10);
        var daily = store.Create(new ScheduleCreateRequest("每日任务", "demo.run", null, "daily", "09:00"), now);
        var once = store.Create(new ScheduleCreateRequest("单次任务", "demo.run", null, "once", null, null, "2026-12-29 12:00"), now);
        store.MarkRunning(daily.Id, now);
        store.MarkRunning(once.Id, now);

        var reopened = Store();
        var dailyAfter = reopened.GetRecord(daily.Id)!;
        Assert.Equal("failed", dailyAfter.LastStatus);
        Assert.Contains("中断", dailyAfter.LastError);
        Assert.True(dailyAfter.Enabled);
        Assert.NotNull(dailyAfter.NextRun);
        Assert.True(dailyAfter.NextRun > now);

        var onceAfter = reopened.GetRecord(once.Id)!;
        Assert.Equal("failed", onceAfter.LastStatus);
        Assert.False(onceAfter.Enabled);
        Assert.Null(onceAfter.NextRun);
    }

    [Fact]
    public async Task EngineRunsManualAndDueTasksAndRecordsResultStatus()
    {
        var store = Store();
        var invoked = new List<(string Method, JsonObject Params)>();
        var engine = new ScheduleEngine(
            store,
            (method, prms) =>
            {
                lock (invoked) invoked.Add((method, (JsonObject)prms.DeepClone()));
                return new JsonObject { ["message"] = "处理完成" };
            },
            m => "演示插件 · " + m,
            () => new[] { new ScheduleMethodDto("demo.run", "演示插件 · demo.run", "demo", "plugin", "演示") });
        using var _ = engine;
        var now = At(2026, 12, 29, 10);

        var daily = store.Create(new ScheduleCreateRequest("每日巡检", "demo.run", new JsonObject { ["n"] = 1 },
            "daily", "09:00"), now);
        var nextBefore = daily.NextRun;
        var running = engine.Run(daily.Id);
        Assert.Equal("running", running.LastStatus);
        Assert.Equal("演示插件 · demo.run", running.MethodLabel);

        var done = await WaitDone(engine, daily.Id);
        Assert.Equal("success", done.LastStatus);
        Assert.Equal("处理完成", done.LastResult);
        Assert.Equal("", done.LastError);
        Assert.Equal(nextBefore, done.NextRun); // 手动执行不改下次计划
        var call = Assert.Single(invoked);
        Assert.Equal("demo.run", call.Method);
        Assert.Equal(1, call.Params["n"]!.GetValue<int>());

        // 到期自动执行：单次任务执行完自动停用
        var dueAt = now.AddMinutes(5);
        var once = store.Create(new ScheduleCreateRequest("到点一次", "demo.run", null, "once", null, null,
            "2026-12-29 10:05"), now);
        await engine.RunDueAsync(dueAt.AddSeconds(-1));
        Assert.Equal("never", engine.Get(once.Id)!.LastStatus);
        await engine.RunDueAsync(dueAt);
        var fired = engine.Get(once.Id)!;
        Assert.Equal("success", fired.LastStatus);
        Assert.False(fired.Enabled);
        Assert.Equal("", fired.NextRun);
        Assert.Equal(2, invoked.Count);
    }

    [Fact]
    public async Task EngineCapturesFailuresAndCancellationAndRejectsDuplicateRun()
    {
        var store = Store();
        var gate = new ManualResetEventSlim(false);
        var started = new ManualResetEventSlim(false);
        var mode = "block";
        var engine = new ScheduleEngine(
            store,
            (method, _) =>
            {
                if (mode == "fail") throw new InvalidOperationException("插件炸了");
                if (mode == "cancel") throw new RpcException("cancelled", "任务已取消");
                started.Set();
                gate.Wait(5000);
                return new JsonObject { ["message"] = "ok" };
            },
            m => m,
            () => new[] { new ScheduleMethodDto("demo.run", "演示插件 · demo.run", "demo", "plugin", "演示") });
        using var _ = engine;
        var now = At(2026, 12, 29, 10);
        var task = store.Create(new ScheduleCreateRequest("测试", "demo.run", null, "interval", null, 10), now);

        engine.Run(task.Id);
        Assert.True(started.Wait(3000));
        var busy = Assert.Throws<RpcException>(() => engine.Run(task.Id));
        Assert.Equal("busy", busy.Code);
        gate.Set();
        Assert.Equal("success", (await WaitDone(engine, task.Id)).LastStatus);

        mode = "fail";
        engine.Run(task.Id);
        var failed = await WaitDone(engine, task.Id);
        Assert.Equal("failed", failed.LastStatus);
        Assert.Contains("插件炸了", failed.LastError);
        Assert.Equal("", failed.LastResult);

        mode = "cancel";
        engine.Run(task.Id);
        var cancelled = await WaitDone(engine, task.Id);
        Assert.Equal("cancelled", cancelled.LastStatus);
        Assert.Contains("取消", cancelled.LastError);

        Assert.Throws<ArgumentException>(() => engine.Run(""));
        Assert.Throws<RpcException>(() => engine.Run("sch-missing"));
    }

    [Fact]
    public async Task EngineWaitsForApiResultRatherThanThrowingOnNull()
    {
        var store = Store();
        var engine = new ScheduleEngine(store, (_, _) => null, m => m,
            () => new[] { new ScheduleMethodDto("demo.run", "演示插件 · demo.run", "demo", "plugin", "演示") });
        using var _ = engine;
        var now = At(2026, 12, 29, 10);
        var task = store.Create(new ScheduleCreateRequest("空结果", "demo.run", null, "daily", "09:00"), now);
        engine.Run(task.Id);
        var done = await WaitDone(engine, task.Id);
        Assert.Equal("success", done.LastStatus);
        Assert.Equal("执行成功", done.LastResult);
        Assert.Equal("2026-12-30 09:00", done.NextRun);
    }

    [Fact]
    public void RiskClassificationAndProtectedMethods()
    {
        Assert.Equal("read", ScheduleRules.ClassifyRisk("ai.chat.list"));
        Assert.Equal("read", ScheduleRules.ClassifyRisk("gallery.get"));
        Assert.Equal("write", ScheduleRules.ClassifyRisk("checkin.run"));
        Assert.Equal("irreversible", ScheduleRules.ClassifyRisk("xiumi.deleteAccount"));
        Assert.Equal("irreversible", ScheduleRules.ClassifyRisk("plugin.clearCache"));
        Assert.False(ScheduleRules.IsAllowedMethod("schedule.list"));
        Assert.False(ScheduleRules.IsAllowedMethod("sys.shutdown"));
        Assert.False(ScheduleRules.IsAllowedMethod("update.install"));
        Assert.False(ScheduleRules.IsAllowedMethod("demo.deleteAll"));
        Assert.True(ScheduleRules.IsAllowedMethod("demo.list"));
        Assert.Equal("ok token=***&x=1", ScheduleEngine.RedactText("ok token=secret123&x=1"));
        Assert.Equal("Authorization: ***", ScheduleEngine.RedactText("Authorization: Bearer abc.def"));
        Assert.Equal("Bearer ***", ScheduleEngine.RedactText("Bearer abc.def"));
        Assert.Equal("https://x/y?token=***&a=1", ScheduleEngine.RedactText("https://x/y?token=abc&a=1"));
    }

    [Fact]
    public async Task ExecutionRechecksWhitelistAndRedactsSummaryAndErrors()
    {
        var store = Store();
        var mode = "ok";
        var engine = new ScheduleEngine(
            store,
            (_, _) => mode == "ok"
                ? new JsonObject { ["message"] = "完成 password=hunter2" }
                : throw new InvalidOperationException("token=abc123 失败"),
            m => m,
            () => new[] { new ScheduleMethodDto("demo.run", "演示插件 · demo.run", "demo", "plugin", "演示") });
        using var _ = engine;
        var now = At(2026, 12, 29, 10);
        var task = store.Create(new ScheduleCreateRequest("脱敏测试", "demo.run", null, "daily", "09:00"), now);
        engine.Run(task.Id);
        var ok = await WaitDone(engine, task.Id);
        Assert.Equal("success", ok.LastStatus);
        Assert.Equal("完成 password=***", ok.LastResult);

        mode = "fail";
        engine.Run(task.Id);
        var failed = await WaitDone(engine, task.Id);
        Assert.Equal("failed", failed.LastStatus);
        Assert.Equal("token=*** 失败", failed.LastError);

        // 插件卸载/移除白名单后，执行前复核直接失败，不调用接口
        var removedEngine = new ScheduleEngine(store, (_, _) => new JsonObject { ["message"] = "不应调用" }, m => m,
            () => Array.Empty<ScheduleMethodDto>());
        using var _removed = removedEngine;
        removedEngine.Run(task.Id);
        var blocked = await WaitDone(removedEngine, task.Id);
        Assert.Equal("failed", blocked.LastStatus);
        Assert.Contains("白名单", blocked.LastError);
    }

    private static async Task<ScheduleTaskDto> WaitDone(ScheduleEngine engine, string id)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < end)
        {
            var task = engine.Get(id);
            if (task is not null && task.LastStatus != "running") return task;
            await Task.Delay(20);
        }
        throw new TimeoutException("定时任务未在 5 秒内完成：" + id);
    }
}
