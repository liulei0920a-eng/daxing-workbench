using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Schedules;

internal sealed class StoredSchedule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Method { get; set; } = "";
    public JsonObject Params { get; set; } = new();
    public string Frequency { get; set; } = "daily";
    public string Time { get; set; } = "09:00";
    public int IntervalMinutes { get; set; }
    public DateTimeOffset? RunAt { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? NextRun { get; set; }
    public DateTimeOffset? LastRun { get; set; }
    public string LastStatus { get; set; } = "never";
    public string LastError { get; set; } = "";
    public string LastResult { get; set; } = "";
    public string Owner { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public StoredSchedule Clone() => new()
    {
        Id = Id,
        Name = Name,
        Method = Method,
        Params = (JsonObject?)Params.DeepClone() ?? new JsonObject(),
        Frequency = Frequency,
        Time = Time,
        IntervalMinutes = IntervalMinutes,
        RunAt = RunAt,
        Enabled = Enabled,
        NextRun = NextRun,
        LastRun = LastRun,
        LastStatus = LastStatus,
        LastError = LastError,
        LastResult = LastResult,
        Owner = Owner,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}

internal sealed class ScheduleState
{
    public int Version { get; set; } = 1;
    public List<StoredSchedule> Tasks { get; set; } = new();
}

/// <summary>定时任务的持久化与校验。磁盘文件为数据目录下的 schedules.json。</summary>
internal sealed class ScheduledTaskStore
{
    internal const int MaxTasks = 200;
    internal const int MaxNameLength = 60;
    internal const int MaxParamsBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Func<string, bool> _methodExists;
    private readonly bool _useDefaultCatalog;
    private readonly List<StoredSchedule> _tasks = new();

    internal ScheduledTaskStore(string path, Func<string, bool>? methodExists = null)
    {
        _path = path;
        _useDefaultCatalog = methodExists is null;
        _methodExists = methodExists ?? ScheduleMethodCatalog.IsScheduledMethod;
        Load();
    }

    internal string Path => _path;

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            var state = JsonSerializer.Deserialize<ScheduleState>(File.ReadAllText(_path), Json);
            if (state?.Tasks is null) return;
            _tasks.AddRange(state.Tasks.Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Id)).Select(Sanitize));
        }
        catch (Exception e)
        {
            Store.Log($"[定时任务] 读取 {System.IO.Path.GetFileName(_path)} 失败：{e.Message}");
            try { File.Copy(_path, _path + ".bad", true); }
            catch { /* 备份失败不阻塞，后续保存会重建文件 */ }
            _tasks.Clear();
        }
    }

    private static StoredSchedule Sanitize(StoredSchedule rec)
    {
        rec.Params ??= new JsonObject();
        rec.Name = (rec.Name ?? "").Trim();
        rec.Method = (rec.Method ?? "").Trim();
        rec.Frequency = string.IsNullOrWhiteSpace(rec.Frequency) ? "daily" : rec.Frequency.Trim().ToLowerInvariant();
        rec.Time = rec.Time ?? "";
        rec.LastStatus = string.IsNullOrWhiteSpace(rec.LastStatus) ? "never" : rec.LastStatus;
        // 上次运行中工作台退出或崩溃：重启后不能永久停留在 running，也不能立刻重跑可能带副作用的接口。
        if (rec.LastStatus == "running")
        {
            rec.LastStatus = "failed";
            rec.LastError = "上次执行被中断（工作台退出或异常）";
            if (rec.Frequency == "once")
            {
                rec.Enabled = false;
                rec.NextRun = null;
            }
            else if (rec.Enabled)
            {
                rec.NextRun = ScheduleRules.ComputeNext(rec, DateTimeOffset.Now);
            }
        }
        rec.LastError ??= "";
        rec.LastResult ??= "";
        return rec;
    }

    private void SaveLocked()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new ScheduleState { Version = 1, Tasks = _tasks }, Json);
        AtomicFile.AtomicWrite(_path, bytes);
    }

    internal IReadOnlyList<ScheduleTaskDto> List(bool includeDisabled = true)
    {
        lock (_gate)
        {
            return _tasks
                .Where(t => includeDisabled || t.Enabled)
                .OrderBy(t => t.Enabled ? 0 : 1)
                .ThenBy(t => t.NextRun ?? DateTimeOffset.MaxValue)
                .ThenBy(t => t.CreatedAt)
                .Select(t => ToDto(t.Clone()))
                .ToList();
        }
    }

    internal StoredSchedule? GetRecord(string id)
    {
        lock (_gate)
        {
            var hit = _tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            return hit?.Clone();
        }
    }

    internal IReadOnlyList<StoredSchedule> Due(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _tasks.Where(t => t.Enabled && t.NextRun is { } next && next <= now && t.LastStatus != "running")
                .Select(t => t.Clone())
                .ToList();
        }
    }

    internal ScheduleTaskDto Create(ScheduleCreateRequest req, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.Now;
        var name = CleanName(req.Name ?? "", required: true);
        var method = (req.Method ?? "").Trim();
        if (method.Length == 0) throw new ArgumentException("请填写要调用的插件接口");
        ValidateMethod(method, existing: null);
        var frequency = NormalizeFrequency(req.Frequency ?? "");
        var args = ValidateSchedule(frequency, req.Time, req.IntervalMinutes, req.RunAt);
        var prms = CloneParams(req.Params);
        ValidateParams(prms);

        lock (_gate)
        {
            if (_tasks.Count >= MaxTasks) throw new ArgumentException($"最多创建 {MaxTasks} 个定时任务");
            var rec = new StoredSchedule
            {
                Id = "sch-" + Guid.NewGuid().ToString("N")[..10],
                Name = name,
                Method = method,
                Owner = ResolveOwner(method),
                Params = prms,
                Frequency = frequency,
                Time = args.Time,
                IntervalMinutes = args.IntervalMinutes,
                RunAt = args.RunAt,
                Enabled = req.Enabled ?? true,
                CreatedAt = now,
                UpdatedAt = now,
                LastStatus = "never",
            };
            if (rec.Enabled && rec.Frequency == "once" && rec.RunAt is { } onceAt && onceAt <= now)
                throw new ArgumentException("单次执行时间必须晚于当前时间");
            if (rec.Enabled) rec.NextRun = ScheduleRules.ComputeNext(rec, now);
            _tasks.Add(rec);
            SaveLocked();
            return ToDto(rec.Clone());
        }
    }

    internal ScheduleTaskDto Update(ScheduleUpdateRequest req, DateTimeOffset? nowOverride = null)
    {
        var id = (req.Id ?? "").Trim();
        if (id.Length == 0) throw new ArgumentException("缺少定时任务 ID");
        var now = nowOverride ?? DateTimeOffset.Now;

        lock (_gate)
        {
            var stored = _tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal))
                         ?? throw RpcException.NotFound("定时任务");
            var old = stored.Clone();
            var next = stored.Clone();

            if (req.Name is not null) next.Name = CleanName(req.Name, required: true);
            if (req.Method is not null)
            {
                var method = req.Method.Trim();
                if (method.Length == 0) throw new ArgumentException("请填写要调用的插件接口");
                ValidateMethod(method, existing: old.Method);
                next.Method = method;
                next.Owner = ResolveOwner(method);
            }
            if (req.Params is not null)
            {
                next.Params = CloneParams(req.Params);
                ValidateParams(next.Params);
            }

            var frequency = req.Frequency is null ? old.Frequency : NormalizeFrequency(req.Frequency);
            var time = req.Time is null ? old.Time : req.Time.Trim();
            var interval = req.IntervalMinutes ?? old.IntervalMinutes;
            var runAt = req.RunAt is null ? old.RunAt : ScheduleRules.ParseRunAt(req.RunAt, required: frequency == "once");
            var args = ValidateSchedule(frequency, time, interval, runAt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            next.Frequency = frequency;
            next.Time = args.Time;
            next.IntervalMinutes = args.IntervalMinutes;
            next.RunAt = args.RunAt;

            var oldEnabled = old.Enabled;
            if (req.Enabled is not null) next.Enabled = req.Enabled.Value;

            var scheduleChanged = old.Frequency != next.Frequency ||
                                  old.Time != next.Time ||
                                  old.IntervalMinutes != next.IntervalMinutes ||
                                  old.RunAt != next.RunAt;

            if (next.Enabled && next.Frequency == "once" && next.RunAt is { } onceAt &&
                onceAt <= now && (!oldEnabled || scheduleChanged))
                throw new ArgumentException("单次执行时间必须晚于当前时间");

            if (!next.Enabled) next.NextRun = null;
            else if (!oldEnabled || scheduleChanged) next.NextRun = ScheduleRules.ComputeNext(next, now);
            // 已启用的任务只改名称/参数/开关状态时保留原定下一次时间，避免每次编辑都推后计划。

            next.UpdatedAt = now;
            CopyInto(stored, next);
            SaveLocked();
            return ToDto(stored.Clone());
        }
    }

    internal ScheduleDeleteResult Delete(string id)
    {
        id = (id ?? "").Trim();
        if (id.Length == 0) return new ScheduleDeleteResult(false, "缺少定时任务 ID");
        lock (_gate)
        {
            var index = _tasks.FindIndex(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            if (index < 0) return new ScheduleDeleteResult(false, "定时任务不存在或已删除");
            _tasks.RemoveAt(index);
            SaveLocked();
            return new ScheduleDeleteResult(true, "定时任务已删除");
        }
    }

    internal ScheduleTaskDto? MarkRunning(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            var rec = _tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            if (rec is null) return null;
            rec.LastStatus = "running";
            rec.LastRun = now;
            rec.LastError = "";
            rec.LastResult = "";
            SaveLocked();
            return ToDto(rec.Clone());
        }
    }

    internal ScheduleTaskDto? Finish(string id, string status, string result, string error,
        bool advance, DateTimeOffset now)
    {
        lock (_gate)
        {
            var rec = _tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            if (rec is null) return null;
            rec.LastStatus = status;
            rec.LastRun = now;
            rec.LastResult = result;
            rec.LastError = error;
            if (advance)
            {
                if (!rec.Enabled)
                {
                    rec.NextRun = null;
                }
                else if (rec.Frequency == "once")
                {
                    // 单次任务执行完自动停用，避免后续反复触发。
                    rec.Enabled = false;
                    rec.NextRun = null;
                }
                else
                {
                    rec.NextRun = ScheduleRules.ComputeNext(rec, now);
                }
                rec.UpdatedAt = now;
            }
            SaveLocked();
            return ToDto(rec.Clone());
        }
    }

    private string ResolveOwner(string method)
        => _useDefaultCatalog ? ScheduleMethodCatalog.Find(method)?.Plugin ?? "" : "";

    private void ValidateMethod(string method, string? existing)
    {
        if (existing is not null && string.Equals(existing, method, StringComparison.Ordinal)) return;
        if (!ScheduleRules.IsAllowedMethod(method))
            throw new ArgumentException("该接口属于不可逆或受保护操作，不能用于定时任务");
        if (!_methodExists(method))
            throw new ArgumentException($"接口不在可定时调用白名单中（插件未启用、未加载或方法不存在）：{method}");
    }

    private static string CleanName(string raw, bool required)
    {
        var name = (raw ?? "").Trim();
        if (name.Length == 0 && required) throw new ArgumentException("请填写定时任务名称");
        if (name.Length > MaxNameLength) throw new ArgumentException($"任务名称不能超过 {MaxNameLength} 个字符");
        return name;
    }

    private static string NormalizeFrequency(string raw)
    {
        var freq = (raw ?? "").Trim().ToLowerInvariant();
        if (freq is not ("daily" or "interval" or "once"))
            throw new ArgumentException("执行频率只支持 daily、interval 或 once");
        return freq;
    }

    private static (string Time, int IntervalMinutes, DateTimeOffset? RunAt) ValidateSchedule(
        string frequency, string? timeRaw, int? intervalRaw, string? runAtRaw)
    {
        if (frequency == "daily")
        {
            var time = (timeRaw ?? "").Trim();
            if (!TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                throw new ArgumentException("每天执行时间格式必须是 HH:mm，例如 09:00");
            return (parsed.ToString("HH:mm", CultureInfo.InvariantCulture), 0, null);
        }
        if (frequency == "interval")
        {
            var minutes = intervalRaw ?? 0;
            if (minutes is < 1 or > 10080) throw new ArgumentException("间隔分钟数必须在 1 到 10080 之间");
            return ("", minutes, null);
        }
        var runAt = ScheduleRules.ParseRunAt(runAtRaw ?? "", required: true)
                    ?? throw new ArgumentException("单次执行时间格式必须是 yyyy-MM-dd HH:mm");
        return ("", 0, runAt);
    }

    private static JsonObject CloneParams(JsonObject? source)
        => source is null ? new JsonObject() : (JsonObject?)source.DeepClone() ?? new JsonObject();

    private static void ValidateParams(JsonObject prms)
    {
        var json = prms.ToJsonString();
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxParamsBytes)
            throw new ArgumentException("参数 JSON 不能超过 64 KB");
    }

    private static void CopyInto(StoredSchedule target, StoredSchedule source)
    {
        target.Name = source.Name;
        target.Method = source.Method;
        target.Params = source.Params;
        target.Frequency = source.Frequency;
        target.Time = source.Time;
        target.IntervalMinutes = source.IntervalMinutes;
        target.RunAt = source.RunAt;
        target.Enabled = source.Enabled;
        target.NextRun = source.NextRun;
        target.Owner = source.Owner;
        target.UpdatedAt = source.UpdatedAt;
    }

    internal static ScheduleTaskDto ToDto(StoredSchedule rec) => new(
        rec.Id,
        rec.Name,
        rec.Method,
        "",
        (JsonObject?)rec.Params.DeepClone() ?? new JsonObject(),
        rec.Frequency,
        rec.Frequency == "daily" ? rec.Time : "",
        rec.Frequency == "interval" ? rec.IntervalMinutes : 0,
        rec.Frequency == "once" ? ScheduleRules.Format(rec.RunAt) : "",
        rec.Enabled,
        ScheduleRules.ScheduleText(rec),
        ScheduleRules.Format(rec.NextRun),
        ScheduleRules.Format(rec.LastRun),
        string.IsNullOrWhiteSpace(rec.LastStatus) ? "never" : rec.LastStatus,
        rec.LastError ?? "",
        rec.LastResult ?? "",
        ScheduleRules.Format(rec.CreatedAt),
        ScheduleRules.Format(rec.UpdatedAt),
        ScheduleRules.ClassifyRisk(rec.Method),
        rec.Owner ?? "");

    internal static ScheduleTaskDto WithLabel(ScheduleTaskDto dto, string label) => dto with { MethodLabel = label };
}

internal static class ScheduleRules
{
    internal const string TimeFormat = "yyyy-MM-dd HH:mm";

    private static readonly string[] DeniedPrefixes =
        ["schedule.", "sys.", "update.", "plugin.", "config."];

    private static readonly string[] ReadVerbs =
        ["list", "get", "info", "status", "methods", "preview", "check", "query", "search", "count", "stats", "history", "peek", "health", "version", "find", "describe", "resolve"];

    private static readonly string[] IrreversibleVerbs =
        ["delete", "remove", "clear", "purge", "reset", "uninstall", "shutdown", "stop", "kill", "publish", "install", "revoke", "wipe", "destroy", "drop", "logout"];

    internal static bool IsAllowedMethod(string method)
    {
        if (string.IsNullOrWhiteSpace(method)) return false;
        if (DeniedPrefixes.Any(p => method.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return false;
        return ClassifyRisk(method) != "irreversible";
    }

    /// <summary>按方法名分级：只读 read / 写入 write / 不可逆 irreversible。未知方法按写入处理。</summary>
    internal static string ClassifyRisk(string method)
    {
        var lower = (method ?? "").Trim().ToLowerInvariant();
        var dot = lower.LastIndexOf('.');
        var tail = dot >= 0 ? lower[(dot + 1)..] : lower;
        if (IrreversibleVerbs.Any(v => tail.StartsWith(v, StringComparison.Ordinal))) return "irreversible";
        if (ReadVerbs.Any(v => tail.StartsWith(v, StringComparison.Ordinal))) return "read";
        return "write";
    }

    internal static string Format(DateTimeOffset? value)
        => value?.ToString(TimeFormat, CultureInfo.InvariantCulture) ?? "";

    internal static string ScheduleText(StoredSchedule rec) => rec.Frequency switch
    {
        "daily" => "每天 " + rec.Time,
        "interval" => $"每 {rec.IntervalMinutes} 分钟",
        "once" => "单次 " + Format(rec.RunAt),
        _ => rec.Frequency,
    };

    internal static DateTimeOffset? ParseRunAt(string text, bool required)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
        {
            if (required) throw new ArgumentException("请填写单次执行时间");
            return null;
        }
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var parsed))
        {
            if (DateTimeOffset.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out parsed)) { }
            else
                throw new ArgumentException("单次执行时间格式必须是 yyyy-MM-dd HH:mm");
        }
        parsed = parsed.ToLocalTime();
        return new DateTimeOffset(parsed.Year, parsed.Month, parsed.Day, parsed.Hour, parsed.Minute, 0, parsed.Offset);
    }

    internal static DateTimeOffset ComputeNext(StoredSchedule rec, DateTimeOffset now)
    {
        now = now.ToLocalTime();
        if (rec.Frequency == "interval")
            return now.AddMinutes(Math.Clamp(rec.IntervalMinutes, 1, 10080));

        if (rec.Frequency == "once")
            return rec.RunAt ?? now;

        if (!TimeOnly.TryParseExact(rec.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            t = new TimeOnly(9, 0);
        var local = now.LocalDateTime;
        var candidate = new DateTimeOffset(local.Year, local.Month, local.Day, t.Hour, t.Minute, 0, now.Offset);
        if (candidate <= now) candidate = candidate.AddDays(1);
        return candidate;
    }
}
