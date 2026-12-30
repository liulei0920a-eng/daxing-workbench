using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Tasks;

namespace DxCore;

/// <summary>任务被取消时抛出，由 RpcHost 统一转成 job.cancelled 事件。</summary>
public sealed class JobCancelledException : Exception
{
    public JobCancelledException() : base("任务已取消") { }
}

/// <summary>
/// 一条已结束的任务记录。运行中的任务不在这里（由 Map 提供），
/// Finished 为空只出现在 task.detail 为运行中任务临时拼出的快照里。
/// </summary>
public sealed record JobHistoryEntry(
    string Job,
    string Name,
    string Status,
    DateTimeOffset Created,
    DateTimeOffset? Finished,
    JsonNode? Result,
    string? Error);

/// <summary>
/// 一个长动作的句柄：进度、日志、取消都挂在它身上。
///
/// 为什么不用线程池：打卡/抓图/AI 生成动辄几十秒到几分钟，占住核心队列会让
/// 界面所有调用（读配置、拉日志）一起卡死，所以通过独立的固定工作线程执行，
/// RPC 只负责收请求并立刻回 job id；队列最多等待 32 个任务，工作线程最多 4 个。
/// </summary>
public sealed record JobSnapshot(string Job, string Name, string Status, string Phase,
    double Done, double Total, string Text, JsonNode? Result, string? Error);

public sealed class Job
{
    private readonly ManualResetEventSlim _gate = new(false);

    public Job(string id, string name)
    {
        Id = id;
        Name = name;
        Created = DateTimeOffset.UtcNow;
    }

    public string Id { get; }
    public string Name { get; }
    public DateTimeOffset Created { get; }

    private volatile bool _stop;
    private Action? _cancelCallbacks;

    public bool Stopping => _stop;
    private readonly object _stateGate = new();
    private JobSnapshot? _snapshot;
    public JobSnapshot Snapshot()
    {
        lock (_stateGate)
        {
            var s = _snapshot ?? new JobSnapshot(Id, Name, "running", "", 0, 0, "", null, null);
            return s with { Result = s.Result?.DeepClone() };
        }
    }
    internal void Complete(string status, JsonNode? result = null, string? error = null)
    {
        lock (_stateGate)
        {
            var s = Snapshot();
            _snapshot = s with { Status = status, Result = result?.DeepClone(), Error = error };
        }
    }

    /// <summary>请求取消。业务循环里要主动调 <see cref="Check"/> 才会真正中断。</summary>
    public void Cancel()
    {
        Action? callbacks;
        lock (_stateGate)
        {
            if (_stop) return;
            _stop = true;
            callbacks = _cancelCallbacks;
            _cancelCallbacks = null;
        }
        try { callbacks?.Invoke(); }
        catch { /* 取消通知失败不能影响任务状态 */ }
    }

    /// <summary>取消请求到达时立即通知一次；已经取消时立刻回调。用于把取消转发给 worker 子进程。</summary>
    public void OnCancel(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        bool invokeNow;
        lock (_stateGate)
        {
            invokeNow = _stop;
            if (!invokeNow) _cancelCallbacks += callback;
        }
        if (invokeNow)
        {
            try { callback(); }
            catch { }
        }
    }

    internal void Queue()
    {
        lock (_stateGate) _snapshot = new JobSnapshot(Id, Name, "queued", "queue", 0, 0, "等待执行", null, null);
    }

    internal void BeginRun()
    {
        lock (_stateGate)
        {
            _startFailedCallbacks = null;
            _snapshot = new JobSnapshot(Id, Name, "running", "", 0, 0, "", null, null);
        }
    }

    public void Check()
    {
        if (_stop) throw new JobCancelledException();
    }

    /// <summary>
    /// 响应（带 job id）写出去之后才放行工作线程。否则像「检查更新」这种
    /// 一眨眼就结束的任务，job.done 会抢在响应前面到达前端：前端还没登记
    /// 这个 job，事件就被丢掉了，界面于是一直停在「正在检查更新…」。
    /// </summary>
    public void WaitForGate(TimeSpan timeout) => _gate.Wait(timeout);

    internal bool WaitForGateResult(TimeSpan timeout) => _gate.Wait(timeout);

    public void OpenGate() => _gate.Set();

    private Action? _startFailedCallbacks;

    /// <summary>响应未能在防呆时限内释放、任务体还没开始时的清理回调（用于撤销 worker 预留）。</summary>
    internal void OnStartFailed(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_stateGate) _startFailedCallbacks += callback;
    }

    internal void NotifyStartFailed()
    {
        Action? callbacks;
        lock (_stateGate)
        {
            callbacks = _startFailedCallbacks;
            _startFailedCallbacks = null;
        }
        try { callbacks?.Invoke(); }
        catch { /* 启动失败清理不能再次阻断任务收尾 */ }
    }

    public void Progress(string phase = "", double done = 0, double total = 0, string text = "")
    {
        lock (_stateGate)
        {
            if (_snapshot is { Status: not "running" }) return;
            _snapshot = new JobSnapshot(Id, Name, "running", phase, done, total, text, null, null);
        }
        RpcHost.Emit("job.progress", new JsonObject
        {
            ["job"] = Id,
            ["name"] = Name,
            ["phase"] = phase,
            ["done"] = done,
            ["total"] = total,
            ["text"] = text,
        });
    }

    public void Status(string text) => Progress(text: text);
}

/// <summary>登记并启动长任务；fn(job) 的返回值会随 job.done 推给前端。</summary>
public static class Jobs
{
    private static readonly Dictionary<string, Job> Map = new();
    private static readonly Dictionary<string, Func<Job, JsonNode?>> Reservations = new();
    private static readonly object Gate = new();
    private static int _seq;
    private static readonly HashSet<string> Active = new();
    private static readonly string Session = Guid.NewGuid().ToString("N")[..8];
    private static readonly Lazy<JobScheduler> Scheduler = new(() => new JobScheduler(4, 32, ModuleLimit));

    private static int ModuleLimit(string group) => group switch
    {
        "market-refresh" or "market-write" or "xiumi" or "library" or "business" or "checkin" or "shop" or "gallery" or "imagebatch" or "release" or "update" or "env" or "storage" => 1,
        _ => 2,
    };

    private static string GroupOf(string name)
    {
        if (name.EndsWith("-stop", StringComparison.Ordinal)) return "control";
        // Market network fetch, local calculation and short state commits have
        // different locking needs. Never let a slow catalog download hold the
        // same module slot as a local form plugin or block a state switch.
        if (name == "market-refresh") return "market-refresh";
        if (name is "market-apply" or "market-import" or "market-native" or "market-records") return "market-write";
        if (name is "market-invoke" or "market-preview") return "market-local";
        var dash = name.IndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }

    // 任务历史：内存环形表 + 同目录 tasks.jsonl（一行一条，坏行跳过）。
    // 事件与 Map 的行为保持原样，历史只是旁路记录，写不进去也不能影响任务。
    private const int HistoryLimit = 100;
    // 磁盘上允许比内存环形多留一点余量；超过就重写裁剪，避免 tasks.jsonl 无限增长。
    private const int HistoryFileLimit = 120;
    private static readonly HashSet<string> HistorySummaryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "count", "total", "succeeded", "failed", "skipped", "moved", "overTarget",
        "uploaded", "downloaded", "pending", "newer", "current", "version", "ok",
        "files", "models", "items", "rows", "records", "templates", "workflows", "tasks",
        "summary", "message",
    };
    private static readonly List<JobHistoryEntry> _history = new();
    private static readonly JsonSerializerOptions HistoryJson = new()
    {
        PropertyNameCaseInsensitive = true,
    };
    private static readonly object HistoryLoadGate = new();
    private static volatile bool _historyLoaded;
    private static string? _historyPathLoaded;
    private static string HistoryPath => Path.Combine(Store.AppDir(), "tasks.jsonl");

    public static bool HasRunningExcept(string name)
    {
        lock (Gate) return Map.Values.Any(j => Active.Contains(j.Id) && j.Name != name);
    }

    /// <summary>
    /// 当前请求线程里新起的 job，等响应写完后统一放行。
    /// 用 AsyncLocal 而不是 [ThreadStatic]：契约层的 HandleAsync 会在 await 之后
    /// 换到线程池线程继续执行，ThreadStatic 到那时就丢了上下文，job 会抢跑在
    /// 响应前面（前端还没登记 job id 就收到 job.done，界面永久卡住）。
    /// </summary>
    private static readonly AsyncLocal<List<Job>?> Pending = new();

    internal static void BeginRequest() => Pending.Value = new List<Job>();

    internal static void ReleasePending()
    {
        var jobs = Pending.Value;
        Pending.Value = null;
        if (jobs is null) return;
        foreach (var job in jobs) job.OpenGate();
    }

    public static JsonObject Start(string name, Func<Job, JsonNode?> fn)
    {
        var job = Enqueue(name, fn);
        AttachToRequest(job);
        return new JsonObject { ["job"] = job.Id, ["name"] = name };
    }

    /// <summary>只登记编号并预留队列容量，不创建等待工作线程的任务；原调用认领句柄后再提交执行。</summary>
    internal static Job Reserve(string name, Func<Job, JsonNode?> fn)
    {
        Job job;
        lock (Gate)
        {
            if (!Scheduler.Value.TryReserve())
                throw RpcException.Busy("任务队列已满，请等待当前任务结束后重试");
            var jid = NextIdLocked();
            job = new Job(jid, name);
            try
            {
                job.Queue();
                Map[jid] = job;
                Active.Add(jid);
                Reservations[jid] = fn;
                TrimMapLocked(jid);
            }
            catch
            {
                Map.Remove(jid);
                Active.Remove(jid);
                Reservations.Remove(jid);
                Scheduler.Value.ReleaseReservation();
                throw;
            }
        }
        return job;
    }

    internal static bool TryActivateReserved(Job job)
    {
        lock (Gate)
        {
            if (!Reservations.TryGetValue(job.Id, out var fn)) return false;
            if (!Map.TryGetValue(job.Id, out var current) || !ReferenceEquals(current, job) || !Active.Contains(job.Id))
            {
                Reservations.Remove(job.Id);
                Scheduler.Value.ReleaseReservation();
                return false;
            }
            if (!Scheduler.Value.TryEnqueueReserved(GroupOf(job.Name), () => Run(job, fn)))
            {
                Reservations.Remove(job.Id);
                Scheduler.Value.ReleaseReservation();
                Map.Remove(job.Id);
                Active.Remove(job.Id);
                return false;
            }
            Reservations.Remove(job.Id);
            return true;
        }
    }

    internal static bool RevokeReservation(Job job)
    {
        lock (Gate)
        {
            if (!Reservations.Remove(job.Id)) return false;
            Scheduler.Value.ReleaseReservation();
            Map.Remove(job.Id);
            Active.Remove(job.Id);
            return true;
        }
    }

    /// <summary>把已经登记的任务挂到当前 RPC 请求上，响应写完后统一 <see cref="OpenGate"/>。</summary>
    internal static void AttachToRequest(Job job)
    {
        var pending = Pending.Value;
        if (pending is not null) pending.Add(job);
        else job.OpenGate();
    }

    private static string NextIdLocked()
    {
        _seq++;
        // id 里带上进程号和启动时刻：内核中途重启后 _seq 会从 1 重新数，
        // 前端那张「还在等的作业」表里可能还留着上一次的 j1，两者一撞，
        // 新作业的 job.done 就会被旧的等待者吃掉 —— 界面永久卡在「上传中」。
        return $"j{Environment.ProcessId:x}{Session}{_seq}";
    }

    private static void TrimMapLocked(string keepId)
    {
        // 只留最近的，避免长时间运行后无限增长
        if (Map.Count <= 64) return;
        foreach (var old in Map.OrderBy(kv => kv.Value.Created).Take(Map.Count - 64).ToList())
        {
            if (old.Key != keepId && !Active.Contains(old.Key)) Map.Remove(old.Key);
        }
    }

    private static Job Enqueue(string name, Func<Job, JsonNode?> fn)
    {
        Job job;
        lock (Gate)
        {
            var jid = NextIdLocked();
            job = new Job(jid, name);
            job.Queue();
            Map[jid] = job;
            Active.Add(jid);
            if (!Scheduler.Value.TryEnqueue(GroupOf(name), () => Run(job, fn)))
            {
                Map.Remove(jid);
                Active.Remove(jid);
                throw RpcException.Busy("任务队列已满，请等待当前任务结束后重试");
            }
            TrimMapLocked(jid);
        }
        return job;
    }

    private static void Run(Job job, Func<Job, JsonNode?> fn)
    {
        // 等主线程把 {"job": jid} 的响应写完再开工（最多等 5 秒，防呆）。
        // 超时绝不能继续执行任务体：那会让写操作先于调用确认发生，调用方重试可能重复写入。
        if (!job.WaitForGateResult(TimeSpan.FromSeconds(5)))
        {
            const string error = "任务响应未在 5 秒内释放，任务体未执行；请确认当前请求状态后再决定是否重试";
            job.NotifyStartFailed();
            job.Complete("failed", error: error);
            Record(job, "failed", null, error);
            Store.Log($"[{job.Name}] 失败：{error}");
            RpcHost.Emit("job.failed", new JsonObject
            {
                ["job"] = job.Id,
                ["name"] = job.Name,
                ["message"] = error,
                ["detail"] = "",
            });
            lock (Gate) Active.Remove(job.Id);
            return;
        }
        job.BeginRun();
        try
        {
            var result = fn(job);
            job.Check();
            job.Complete("done", result);
            Record(job, "done", result, null);
            RpcHost.Emit("job.done", new JsonObject
            {
                ["job"] = job.Id,
                ["name"] = job.Name,
                ["result"] = result,
            });
        }
        catch (JobCancelledException)
        {
            job.Complete("cancelled", error: "已取消");
            Record(job, "cancelled", null, "已取消");
            Store.Log($"[{job.Name}] 已取消");
            RpcHost.Emit("job.cancelled", new JsonObject { ["job"] = job.Id, ["name"] = job.Name });
        }
        catch (Exception e)
        {
            var message = $"{e.GetType().Name}: {e.Message}";
            job.Complete("failed", error: message);
            Record(job, "failed", null, message);
            Store.Log($"[{job.Name}] 失败：{message}");
            RpcHost.Emit("job.failed", new JsonObject
            {
                ["job"] = job.Id,
                ["name"] = job.Name,
                ["message"] = message,
                ["detail"] = e.ToString()[..Math.Min(1500, e.ToString().Length)],
            });
        }
        finally { lock (Gate) Active.Remove(job.Id); } // 唯一出口：done/cancelled/failed 统一从 Active 移除
    }

    public static bool Cancel(string jid)
    {
        lock (Gate)
        {
            if (!Map.TryGetValue(jid, out var job) || !Active.Contains(jid) || job.Snapshot().Status is not ("running" or "queued")) return false;
            job.Cancel();
            return true;
        }
    }

    public static JsonObject List()
    {
        var items = new JsonArray();
        lock (Gate)
        {
            foreach (var j in Map.Values)
            {
                items.Add(new JsonObject
                {
                    ["job"] = j.Id,
                    ["name"] = j.Name,
                    ["stopping"] = j.Stopping,
                    ["age"] = Math.Round((DateTimeOffset.UtcNow - j.Created).TotalSeconds, 1),
                });
            }
        }
        return new JsonObject { ["jobs"] = items };
    }

    /// <summary>按 id 找一个 job（含已结束但还在 Map 里的）。</summary>
    public static Job? Find(string jid)
    {
        lock (Gate) return Map.TryGetValue(jid, out var job) ? job : null;
    }

    /// <summary>当前 Map 的快照，供 task.list 组装 typed 响应。</summary>
    public static IReadOnlyList<Job> Snapshot()
    {
        lock (Gate) return Map.Values.ToList();
    }

    /// <summary>running / stopping / done|cancelled|failed（已结束的从历史取）。</summary>
    public static string StatusOf(string jid)
    {
        var job = Find(jid);
        if (job is not null)
        {
            var state = job.Snapshot();
            if (state.Status is not ("running" or "queued")) return state.Status;
            if (job.Stopping) return "stopping";
            lock (Gate) if (Active.Contains(jid)) return state.Status;
        }
        return History(jid)?.Status ?? "done";
    }

    /// <summary>历史快照，最新的在最前面。</summary>
    public static IReadOnlyList<JobHistoryEntry> History()
    {
        EnsureHistoryLoaded();
        lock (Gate)
        {
            var items = new List<JobHistoryEntry>(_history.Count);
            for (var i = _history.Count - 1; i >= 0; i--) items.Add(_history[i]);
            return items;
        }
    }

    public static JobHistoryEntry? History(string jid)
    {
        EnsureHistoryLoaded();
        lock (Gate)
        {
            for (var i = _history.Count - 1; i >= 0; i--)
                if (_history[i].Job == jid) return _history[i];
            return null;
        }
    }

    /// <summary>清空任务历史：内存环形表与磁盘 tasks.jsonl 一起清。运行中的任务不受影响。</summary>
    public static int ClearHistory()
    {
        EnsureHistoryLoaded();
        int removed;
        lock (Gate)
        {
            removed = _history.Count;
            _history.Clear();
        }
        try
        {
            lock (Store.SyncRoot)
            {
                var path = HistoryPath;
                if (File.Exists(path)) File.WriteAllText(path, "", new UTF8Encoding(false));
            }
        }
        catch (Exception e)
        {
            Store.Log($"[任务历史] 清空落盘失败：{e.GetType().Name}: {e.Message}");
        }
        return removed;
    }

    /// <summary>
    /// 任务历史只保存状态与摘要：不落原始输入、记录行、表单预设或完整结果。
    /// 白名单字段仅保留计数、状态和短文本，数组只保留长度。
    /// </summary>
    internal static JsonNode? SummarizeResult(JsonNode? result)
    {
        if (result is null) return null;
        var summary = new JsonObject();
        if (result is JsonObject source)
        {
            foreach (var (key, value) in source)
            {
                if (value is null || !HistorySummaryKeys.Contains(key)) continue;
                if (value is JsonArray array) { summary[key] = array.Count; continue; }
                if (value is not JsonValue scalar) continue;
                if (scalar.TryGetValue<string>(out var text)) summary[key] = Clip(text, 240);
                else if (scalar.TryGetValue<bool>(out var flag)) summary[key] = flag;
                else if (scalar.TryGetValue<long>(out var number))
                {
                    if (number is >= int.MinValue and <= int.MaxValue) summary[key] = (int)number;
                    else summary[key] = number;
                }
                else if (scalar.TryGetValue<double>(out var real)) summary[key] = real;
            }
        }
        else if (result is JsonArray rows) summary["count"] = rows.Count;
        else if (result is JsonValue scalar && scalar.TryGetValue<string>(out var text)) summary["summary"] = Clip(text, 240);
        return summary.Count > 0 ? summary : null;
    }

    private static string? Clip(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max] + "…";

    private static void RewriteHistory(string path, IEnumerable<JobHistoryEntry> entries)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var sb = new StringBuilder();
            foreach (var entry in entries) sb.Append(JsonSerializer.Serialize(entry, HistoryJson)).Append('\n');
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 临时文件清不掉不影响历史 */ }
        }
    }

    private static void Record(Job job, string status, JsonNode? result, string? error)
    {
        try
        {
            EnsureHistoryLoaded();
            var entry = new JobHistoryEntry(job.Id, job.Name, status, job.Created,
                DateTimeOffset.UtcNow, SummarizeResult(result), Clip(error, 300));
            AppendHistory(entry);
            lock (Gate)
            {
                _history.Add(entry);
                if (_history.Count > HistoryLimit)
                    _history.RemoveRange(0, _history.Count - HistoryLimit);
            }
        }
        catch (Exception e)
        {
            Store.Log($"[{job.Name}] 任务历史写入失败：{e.GetType().Name}: {e.Message}");
        }
    }

    private static void EnsureHistoryLoaded()
    {
        var currentPath=HistoryPath;
        if (_historyLoaded && _historyPathLoaded==currentPath) return;
        lock (HistoryLoadGate)
        {
            if (_historyLoaded && _historyPathLoaded==currentPath) return;
            _historyLoaded = true;
            _historyPathLoaded = currentPath;
            lock (Gate) _history.Clear();
            try
            {
                var path = currentPath;
                if (!File.Exists(path)) return;
                // 和追加/裁剪共用 SyncRoot：裁剪走「临时文件 + 原子替换」，
                // 这里不锁的话可能读到替换过程中的中间态。
                lock (Store.SyncRoot)
                {
                    var migrated = false;
                    foreach (var line in File.ReadLines(path))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var entry = JsonSerializer.Deserialize<JobHistoryEntry>(line, HistoryJson);
                            if (entry is null) continue;
                            var summarized = SummarizeResult(entry.Result);
                            var error = Clip(entry.Error, 300);
                            if (!JsonNode.DeepEquals(entry.Result, summarized) || entry.Error != error)
                                migrated = true;
                            entry = entry with { Result = summarized, Error = error };
                            lock (Gate)
                            {
                                _history.Add(entry);
                                if (_history.Count > HistoryLimit)
                                    _history.RemoveRange(0, _history.Count - HistoryLimit);
                            }
                        }
                        catch { /* 单行损坏不拖垮整份历史 */ }
                    }
                    // 旧版本曾把 plugin.records 的输入写进历史；启动时按摘要重写，
                    // 确保残留的原始输入随迁移一起清掉。
                    if (migrated)
                    {
                        List<JobHistoryEntry> copy;
                        lock (Gate) copy = _history.ToList();
                        RewriteHistory(path, copy);
                    }
                }
            }
            catch (Exception e)
            {
                Store.Log($"[任务历史] 读取失败：{e.GetType().Name}: {e.Message}");
            }
        }
    }

    private static void AppendHistory(JobHistoryEntry entry)
    {
        try
        {
            var line = JsonSerializer.Serialize(entry, HistoryJson);
            lock (Store.SyncRoot)
            {
                var path = HistoryPath;
                File.AppendAllText(path, line + "\n", new UTF8Encoding(false));
                TrimHistoryFile(path);
            }
        }
        catch (Exception e)
        {
            Store.Log($"[{entry.Name}] 任务历史落盘失败：{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// 把 tasks.jsonl 裁到最多 HistoryFileLimit 条最新记录。
    /// 用定长环形缓冲只读尾部：老版本可能已经把文件写得很长，不能整份 ReadAllLines。
    /// 重写走临时文件 + File.Move(overwrite)，同盘 rename 是原子的，
    /// 中途崩溃只会留下一个 .tmp（下次清掉），不会把已落盘的历史截断成半截。
    /// 顺手丢弃坏行，让磁盘内容和内存环形保持一致。
    /// </summary>
    private static void TrimHistoryFile(string path)
    {
        try
        {
            var keep = new Queue<string>(HistoryFileLimit);
            var total = 0;
            foreach (var line in File.ReadLines(path))
            {
                total++;
                if (keep.Count == HistoryFileLimit) keep.Dequeue();
                keep.Enqueue(line);
            }
            if (total <= HistoryFileLimit) return;   // 没超就不动磁盘

            var valid = new List<string>(keep.Count);
            foreach (var line in keep)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<JobHistoryEntry>(line, HistoryJson) is not null)
                        valid.Add(line);
                }
                catch { /* 坏行在重写时丢弃 */ }
            }

            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // 保持和追加写一致的 "\n" 行尾（WriteAllLines 在 Windows 会写 "\r\n"）。
                var sb = new StringBuilder();
                foreach (var line in valid) sb.Append(line).Append('\n');
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 临时文件清不掉不影响历史 */ }
            }
        }
        catch (Exception e)
        {
            Store.Log($"[任务历史] 裁剪失败：{e.GetType().Name}: {e.Message}");
        }
    }

    public static void CancelAll()
    {
        lock (Gate) foreach (var job in Map.Values.Where(j => Active.Contains(j.Id))) job.Cancel();
    }

    public static void Clear()
    {
        lock (Gate)
        {
            if (Reservations.Count > 0)
            {
                foreach (var _ in Reservations) Scheduler.Value.ReleaseReservation();
                Reservations.Clear();
            }
            Map.Clear();
            Active.Clear();
        }
    }
}
