using System.Text.Json;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.Services;

public sealed record JobProgress(string Job, string Phase, double Done, double Total, string Text)
{
    public bool HasTotal => Total > 0;
    public double Percent => Total > 0 ? Math.Clamp(Done / Total * 100, 0, 100) : 0;
}

/// <summary>
/// 业务调用门面：普通请求直接等结果，长动作走 job（进度/流式文本用事件推）。
/// 后端协议见 protocol.py。
/// </summary>
public sealed class Rpc : IDisposable
{
    private bool _disposed;
    private sealed class Waiter
    {
        public required TaskCompletionSource<JsonElement> Tcs { get; init; }
        public Action<JobProgress>? OnProgress { get; init; }
        public Action<string>? OnDelta { get; init; }
    }

    private readonly BackendClient _backend;
    private readonly Dictionary<string, Waiter> _jobs = new();
    private readonly object _gate = new();

    /// <summary>
    /// 早到的事件。后端是「先回 job id、再推事件」，但极快的任务（检查更新常常
    /// 300 毫秒就完）可能在界面登记 waiter 之前就把 job.done 推过来了。
    /// 这里按 job id 存住最近的事件，登记 waiter 时立刻补发，避免界面永久卡在
    /// 「正在检查更新…」。
    /// </summary>
    private readonly Dictionary<string, List<(string Name, JsonElement Data)>> _early = new();
    private readonly Queue<string> _earlyOrder = new();

    public Rpc(BackendClient backend)
    {
        _backend = backend;
        _backend.EventReceived += OnEvent;
        // 后端中途挂掉：把还在等 job 的调用立刻失败掉，别让界面干等到超时
        _backend.Crashed += FailAllJobs;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backend.EventReceived -= OnEvent;
        _backend.Crashed -= FailAllJobs;
        FailAllJobs(new BackendException("disconnected", "后端连接已关闭"));
        Event = null;
    }

    private void FailAllJobs(Exception e)
    {
        List<Waiter> waiters;
        lock (_gate)
        {
            waiters = _jobs.Values.ToList();
            _jobs.Clear();
            _early.Clear();
            _earlyOrder.Clear();
        }
        foreach (var w in waiters)
            w.Tcs.TrySetException(e is BackendException be
                ? be
                : new BackendException("crashed", e.Message));
    }

    /// <summary>全局事件（app.restarting、ai.balance 之类），页面按需订阅。</summary>
    public event Action<string, JsonElement>? Event;

    private void OnEvent(string name, JsonElement data)
    {
        try
        {
            switch (name)
            {
                case "job.progress":
                    {
                        var job = Str(data, "job");
                        if (job.Length == 0) return;
                        var p = new JobProgress(job, Str(data, "phase"),
                            Num(data, "done"), Num(data, "total"), Str(data, "text"));
                        Waiter? w;
                        lock (_gate)
                        {
                            if (!_jobs.TryGetValue(job, out w)) Remember(job, name, data);
                        }
                        if (w is not null) Notify(() => w.OnProgress?.Invoke(p));
                        break;
                    }
                case "job.done":
                    {
                        var job = Str(data, "job");
                        Waiter? w;
                        lock (_gate)
                        {
                            if (!_jobs.TryGetValue(job, out w))
                            {
                                Remember(job, name, data);
                                Dbg($"done-miss '{job}'（登记表里没有，已缓存）");
                            }
                            else _jobs.Remove(job);
                        }
                        if (w is null) break;
                        Dbg($"done-hit '{job}'");
                        w.Tcs.TrySetResult(data.TryGetProperty("result", out var r) ? r.Clone() : default);
                        break;
                    }
                case "job.failed":
                    {
                        var job = Str(data, "job");
                        Waiter? w;
                        lock (_gate)
                        {
                            if (!_jobs.TryGetValue(job, out w)) Remember(job, name, data);
                            else _jobs.Remove(job);
                        }
                        if (w is null) break;
                        var msg = Str(data, "message");
                        var detail = Str(data, "detail");
                        w.Tcs.TrySetException(new BackendException("job_failed", msg, detail));
                        break;
                    }
                case "job.cancelled":
                    {
                        var job = Str(data, "job");
                        Waiter? w;
                        lock (_gate)
                        {
                            if (!_jobs.TryGetValue(job, out w)) Remember(job, name, data);
                            else _jobs.Remove(job);
                        }
                        if (w is null) break;
                        w.Tcs.TrySetException(new BackendException("cancelled", "任务已取消"));
                        break;
                    }
                case "ai.delta":
                    {
                        var job = Str(data, "job");
                        var delta = Str(data, "delta");
                        if (job.Length == 0 || delta.Length == 0) return;
                        Waiter? w;
                        lock (_gate) _jobs.TryGetValue(job, out w);
                        if (w is not null) Notify(() => w.OnDelta?.Invoke(delta));
                        break;
                    }
            }
            if (Event is { } subscribers)
                foreach (Action<string, JsonElement> subscriber in subscribers.GetInvocationList())
                    Notify(() => subscriber(name, data));
        }
        catch (Exception e) { _backend.ReportDiagnostic("RPC 事件处理失败：" + e.Message); }
    }

    private void Notify(Action callback)
    {
        try { callback(); }
        catch (Exception e) { _backend.ReportDiagnostic("RPC 回调失败：" + e.Message); }
    }

    public Task<JsonElement> CallAsync(string method, object? parameters = null,
        int timeoutMs = 30000, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _backend.RequestAsync(method, parameters, timeoutMs, ct);
    }

    public async Task<JsonElement> RunJobAsync(string method, object? parameters = null,
        Action<JobProgress>? onProgress = null, Action<string>? onDelta = null,
        int timeoutMs = 600000, CancellationToken ct = default,
        Action<string>? onJobStarted = null)
    {
        var res = await CallAsync(method, parameters, timeoutMs, ct).ConfigureAwait(false);
        var job = Str(res, "job");
        Dbg($"call {method} -> job='{job}'");
        if (job.Length == 0) return res;
        // 让调用方拿到 job id，才能主动取消（「停止」按钮靠它）
        Notify(() => onJobStarted?.Invoke(job));

        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<(string Name, JsonElement Data)>? early;
        lock (_gate)
        {
            _jobs[job] = new Waiter { Tcs = tcs, OnProgress = onProgress, OnDelta = onDelta };
            early = Take(job);
        }
        Dbg($"reg {job} early={early?.Count.ToString() ?? "null"}");

        // 补发登记之前就到达的事件（终态事件直接结束本次等待）
        if (early is not null)
        {
            foreach (var (name, data) in early)
            {
                switch (name)
                {
                    case "job.progress":
                        var p = new JobProgress(job, Str(data, "phase"),
                            Num(data, "done"), Num(data, "total"), Str(data, "text"));
                        Notify(() => onProgress?.Invoke(p));
                        break;
                    case "job.done":
                        lock (_gate) _jobs.Remove(job);
                        tcs.TrySetResult(data.TryGetProperty("result", out var r) ? r.Clone() : default);
                        break;
                    case "job.failed":
                        lock (_gate) _jobs.Remove(job);
                        tcs.TrySetException(new BackendException("job_failed",
                            Str(data, "message"), Str(data, "detail")));
                        break;
                    case "job.cancelled":
                        lock (_gate) _jobs.Remove(job);
                        tcs.TrySetException(new BackendException("cancelled", "任务已取消"));
                        break;
                }
            }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        using var monitorStop = new CancellationTokenSource();
        var monitor = RecoverJobAsync(job, tcs, onProgress, monitorStop.Token);
        try
        {
            var done = await tcs.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            Dbg($"fin {method} {job}");
            return done;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Dbg($"timeout {method} {job}");
            lock (_gate) _jobs.Remove(job);
            await TryCancelAsync(job).ConfigureAwait(false);
            throw new BackendException("timeout", $"任务 {method} 超时");
        }
        catch (OperationCanceledException)
        {
            await TryCancelAsync(job).ConfigureAwait(false);
            throw;
        }
        finally
        {
            lock (_gate) _jobs.Remove(job);
            monitorStop.Cancel();
            await monitor.ConfigureAwait(false);
        }
    }

    // Events provide low latency; snapshots recover missed terminal events without user refresh.
    private async Task RecoverJobAsync(string job, TaskCompletionSource<JsonElement> waiter,
        Action<JobProgress>? progress, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && !waiter.Task.IsCompleted)
        {
            try
            {
                await Task.Delay(2000, stop).ConfigureAwait(false);
                var state = await CallAsync("task.snapshot", new { job }, 5000, stop).ConfigureAwait(false);
                if (waiter.Task.IsCompleted) return;
                switch (Str(state, "status"))
                {
                    case "done":
                        waiter.TrySetResult(state.TryGetProperty("result", out var result) ? result.Clone() : default);
                        return;
                    case "failed":
                        waiter.TrySetException(new BackendException("job_failed", Str(state, "error")));
                        return;
                    case "cancelled":
                        waiter.TrySetException(new BackendException("cancelled", "任务已取消"));
                        return;
                    default:
                        Notify(() => progress?.Invoke(new JobProgress(job, Str(state, "phase"),
                            Num(state, "done"), Num(state, "total"), Str(state, "text"))));
                        break;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (BackendException e) when (e.Code == "unknown_method") { return; } // older kernels
            catch (Exception e) { _backend.ReportDiagnostic("任务状态恢复：" + e.Message); }
        }
    }

    /// <summary>排错开关：设 DX_UI_DEBUG=1 才写日志，平时不落盘。</summary>
    internal static void Dbg(string s)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("DX_UI_DEBUG") != "1") return;
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "dxui.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {s}\n");
        }
        catch { }
    }

    /// <summary>记下早到的事件；只保留最近 32 个 job，避免长时间运行后堆积。</summary>
    private void Remember(string job, string name, JsonElement data)
    {
        if (!_early.TryGetValue(job, out var list))
        {
            list = new List<(string, JsonElement)>(4);
            _early[job] = list;
            _earlyOrder.Enqueue(job);
            while (_earlyOrder.Count > 32)
            {
                var old = _earlyOrder.Dequeue();
                _early.Remove(old);
            }
        }
        if (name == "job.progress") list.RemoveAll(e => e.Name == "job.progress");
        if (list.Count >= 128) list.RemoveAt(0);
        list.Add((name, data.Clone()));
    }

    private List<(string Name, JsonElement Data)>? Take(string job)
    {
        if (!_early.TryGetValue(job, out var list)) return null;
        _early.Remove(job);
        return list;
    }

    public async Task CancelAsync(string job)
    {
        try { await CallAsync("job.cancel", new { job }, 8000).ConfigureAwait(false); }
        catch { /* 任务可能已结束 */ }
    }

    private async Task TryCancelAsync(string job)
    {
        try { await CallAsync("job.cancel", new { job }, 3000).ConfigureAwait(false); }
        catch { /* ignore */ }
    }

    private static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double Num(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;
}
