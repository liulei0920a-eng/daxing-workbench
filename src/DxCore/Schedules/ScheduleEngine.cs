using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Schedules;

/// <summary>
/// 定时任务执行引擎：后台轮询到期任务，通过 RPC 调用插件接口并记录结果。
/// 同时提供插件可调用的增删改查能力（与 schedule.* RPC 共用同一套存储）。
/// </summary>
internal sealed class ScheduleEngine : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(10);

    private readonly ScheduledTaskStore _store;
    private readonly Func<string, JsonObject, JsonNode?> _invoke;
    private readonly Func<string, string> _labeler;
    private readonly Func<IReadOnlyList<ScheduleMethodDto>> _methodCatalog;
    private readonly object _runGate = new();
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private int _started;
    private bool _disposed;

    internal ScheduleEngine(
        ScheduledTaskStore store,
        Func<string, JsonObject, JsonNode?>? invoke = null,
        Func<string, string>? labeler = null,
        Func<IReadOnlyList<ScheduleMethodDto>>? methodCatalog = null)
    {
        _store = store;
        _invoke = invoke ?? InvokeRpc;
        _labeler = labeler ?? ScheduleMethodCatalog.LabelFor;
        _methodCatalog = methodCatalog ?? ScheduleMethodCatalog.Snapshot;
    }

    internal ScheduledTaskStore Store => _store;

    internal void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _loop = Task.Run(LoopAsync);
    }

    internal void Stop()
    {
        if (!_cts.IsCancellationRequested) _cts.Cancel();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _cts.Dispose();
    }

    private async Task LoopAsync()
    {
        try
        {
            await Task.Delay(StartDelay, _cts.Token).ConfigureAwait(false);
            while (!_cts.IsCancellationRequested)
            {
                try { await RunDueAsync(DateTimeOffset.Now).ConfigureAwait(false); }
                catch (Exception e) { global::DxCore.Store.Log($"[定时任务] 轮询失败：{e.Message}"); }
                await Task.Delay(TickInterval, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* 正常退出 */ }
    }

    // ------------------------------------------------------------ 查询与 CRUD

    internal ScheduleListResult List(bool includeDisabled = true, DateTimeOffset? nowOverride = null)
    {
        var tasks = _store.List(includeDisabled).Select(Decorate).ToList();
        var methods = Methods();
        var now = nowOverride ?? DateTimeOffset.Now;
        return new ScheduleListResult(tasks, tasks.Count, methods, now.ToString("yyyy-MM-dd HH:mm:ss"));
    }

    internal ScheduleTaskDto? Get(string id)
    {
        var rec = _store.GetRecord((id ?? "").Trim());
        return rec is null ? null : Decorate(ScheduledTaskStore.ToDto(rec));
    }

    internal IReadOnlyList<ScheduleMethodDto> Methods() => _methodCatalog();

    internal ScheduleTaskDto Create(ScheduleCreateRequest request)
    {
        var dto = Decorate(_store.Create(request));
        EmitChanged();
        return dto;
    }

    internal ScheduleTaskDto Update(ScheduleUpdateRequest request)
    {
        var dto = Decorate(_store.Update(request));
        EmitChanged();
        return dto;
    }

    internal ScheduleDeleteResult Delete(string id)
    {
        var result = _store.Delete(id);
        if (result.Ok) EmitChanged();
        return result;
    }

    internal ScheduleTaskDto Run(string id)
    {
        id = (id ?? "").Trim();
        if (id.Length == 0) throw new ArgumentException("缺少定时任务 ID");
        var rec = _store.GetRecord(id) ?? throw RpcException.NotFound("定时任务");
        if (!TryBegin(id)) throw RpcException.Busy("定时任务正在执行中");
        var running = _store.MarkRunning(id, DateTimeOffset.Now);
        if (running is null)
        {
            EndRun(id);
            throw RpcException.NotFound("定时任务");
        }
        EmitChanged();
        _ = Task.Run(() => ExecuteAsync(rec, id, manual: true));
        return Decorate(running);
    }

    // ------------------------------------------------------------ 执行

    /// <summary>执行所有到期任务并等待它们结束。测试可直接传入固定时间。</summary>
    internal async Task RunDueAsync(DateTimeOffset now)
    {
        var due = _store.Due(now);
        if (due.Count == 0) return;
        var running = new List<Task>();
        foreach (var rec in due)
        {
            if (!TryBegin(rec.Id)) continue;
            var started = _store.MarkRunning(rec.Id, now);
            if (started is null)
            {
                EndRun(rec.Id);
                continue;
            }
            EmitChanged();
            running.Add(ExecuteAsync(rec, rec.Id, manual: false));
        }
        if (running.Count > 0) await Task.WhenAll(running).ConfigureAwait(false);
    }

    private async Task ExecuteAsync(StoredSchedule rec, string id, bool manual)
    {
        string status;
        string resultText = "";
        string error = "";
        try
        {
            // 执行前复核：方法仍在白名单、风险等级允许、归属没有变化（插件卸载/停用/同名替换都会失败）。
            if (!ScheduleRules.IsAllowedMethod(rec.Method))
                throw new InvalidOperationException("接口属于受保护或不可逆操作，已禁止定时执行");
            var hit = ScheduleMethodCatalog.Find(rec.Method, _methodCatalog())
                      ?? throw new InvalidOperationException($"接口不在当前定时任务白名单中：{rec.Method}（插件可能已停用或卸载）");
            if (!string.IsNullOrWhiteSpace(rec.Owner) &&
                !string.Equals(rec.Owner, hit.Plugin, StringComparison.Ordinal))
                throw new InvalidOperationException($"接口归属已变化（任务创建时为 {rec.Owner}，当前为 {hit.Plugin}），请重新创建任务");

            var cloned = (JsonObject?)rec.Params.DeepClone() ?? new JsonObject();
            var result = await Task.Run(() => _invoke(rec.Method, cloned)).ConfigureAwait(false);
            status = "success";
            resultText = Summarize(result);
        }
        catch (RpcException e) when (e.Code == "cancelled")
        {
            status = "cancelled";
            error = RedactText(e.Message);
        }
        catch (JobCancelledException e)
        {
            status = "cancelled";
            error = RedactText(e.Message);
        }
        catch (Exception e)
        {
            status = "failed";
            error = Truncate(RedactText(e.Message), 500);
        }

        try
        {
            _store.Finish(id, status, resultText, error, advance: !manual, DateTimeOffset.Now);
        }
        catch (Exception e)
        {
            global::DxCore.Store.Log($"[定时任务] 保存执行结果失败（{id}）：{e.Message}");
        }
        finally
        {
            EndRun(id);
            EmitChanged();
        }
    }

    private bool TryBegin(string id)
    {
        lock (_runGate)
        {
            if (!_running.Add(id)) return false;
            return true;
        }
    }

    private void EndRun(string id)
    {
        lock (_runGate) _running.Remove(id);
    }

    private void EmitChanged()
    {
        try { RpcHost.Emit("schedule.changed", new JsonObject { ["at"] = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss") }); }
        catch { /* 事件通道不可用时忽略 */ }
    }

    private ScheduleTaskDto Decorate(ScheduleTaskDto dto)
    {
        var label = _labeler(dto.Method);
        return ScheduledTaskStore.WithLabel(dto, label);
    }

    // ------------------------------------------------------------ 默认 RPC 调用实现

    private static JsonNode? InvokeRpc(string method, JsonObject prms)
    {
        Jobs.BeginRequest();
        JsonNode? result;
        try
        {
            result = RpcHost.Call(method, prms);
        }
        finally
        {
            Jobs.ReleasePending();
        }
        if (result is JsonObject started &&
            started["job"] is JsonValue jobValue &&
            jobValue.TryGetValue<string>(out var jobId) &&
            !string.IsNullOrWhiteSpace(jobId))
        {
            return WaitForJob(jobId);
        }
        return result;
    }

    private static JsonNode? WaitForJob(string jobId)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var job = Jobs.Find(jobId);
            if (job is not null)
            {
                var snap = job.Snapshot();
                if (snap.Status is not ("queued" or "running" or "stopping"))
                {
                    if (snap.Status == "done") return snap.Result;
                    if (snap.Status == "cancelled") throw new RpcException("cancelled", "任务已取消");
                    throw new RpcException("job_failed", snap.Error ?? "任务执行失败");
                }
            }
            else
            {
                var hist = Jobs.History(jobId);
                if (hist is not null)
                {
                    if (hist.Status == "done") return hist.Result;
                    if (hist.Status == "cancelled") throw new RpcException("cancelled", "任务已取消");
                    throw new RpcException("job_failed", hist.Error ?? "任务执行失败");
                }
            }

            if (sw.Elapsed > JobTimeout)
            {
                Jobs.Cancel(jobId);
                throw new RpcException("timeout", "接口执行超时（10 分钟），已尝试取消任务");
            }
            Thread.Sleep(150);
        }
    }

    private static string Summarize(JsonNode? result)
    {
        if (result is null) return "执行成功";
        if (result is JsonValue value && value.TryGetValue<string>(out var text))
            return Truncate(RedactText(string.IsNullOrEmpty(text) ? "执行成功" : text), 300);
        if (result is JsonObject obj)
        {
            foreach (var key in new[] { "message", "summary", "text" })
            {
                if (obj[key] is JsonValue mv && mv.TryGetValue<string>(out var message) && !string.IsNullOrWhiteSpace(message))
                    return Truncate(RedactText(message), 300);
            }
        }
        return Truncate(RedactText(result.ToJsonString()), 300);
    }

    internal static string RedactText(string? text)
    {
        var value = text ?? "";
        if (value.Length == 0) return "";
        value = System.Text.RegularExpressions.Regex.Replace(value,
            @"(Bearer\s+)[A-Za-z0-9._~+/=-]+", "$1***",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        value = System.Text.RegularExpressions.Regex.Replace(value,
            @"(authorization\s*[:=：]\s*)(?:bearer\s+)?[^\s""',;，；&]+", "$1***",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        value = System.Text.RegularExpressions.Regex.Replace(value,
            @"((?:password|passwd|pwd|token|secret|api[_-]?key|access[_-]?key|cookie)\s*[:=：]\s*)([""']?)[^\s""',;，；&]+",
            "$1$2***",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        value = System.Text.RegularExpressions.Regex.Replace(value,
            @"([?&](?:token|key|secret|password|code)=)[^&\s]+", "$1***",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return value;
    }

    private static string Truncate(string text, int max)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }
}
