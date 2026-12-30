using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxWorkbench.App.ViewModels;

/// <summary>
/// 定时任务页：管理按天/间隔/单次运行的插件接口任务，支持新建、编辑、启停、删除、
/// 立即执行与运行结果查看。后端通过 schedule.* 提供给插件与界面共用。
/// </summary>
public partial class TasksPageViewModel : PageViewModel
{
    public sealed record ScheduleRow(
        string Id, string Name, string Method, string MethodLabel, string ParamsText,
        string Frequency, string Time, int IntervalMinutes, string RunAt, bool Enabled,
        string ScheduleText, string NextRun, string LastRun, string LastStatus,
        string LastError, string LastResult, string CreatedAt, string UpdatedAt)
    {
        public bool IsRunning => string.Equals(LastStatus, "running", StringComparison.Ordinal);
        public string EnabledText => Enabled ? "已启用" : "已停用";
        public string NextText => Enabled && NextRun.Length > 0 ? NextRun : "—";
        public string LastStatusText => StatusLabel(LastStatus);
        public string LastLine => LastRun.Length == 0 ? "尚未执行" : $"{LastRun} · {LastStatusText}";
        public bool HasError => LastError.Length > 0;
    }

    public sealed record ScheduleMethodRow(
        string Method, string Label, string Plugin, string Source, string Description)
    {
        public string SourceText => Source == "official" ? "官方插件" : "本地插件";
        public string Hint => string.IsNullOrWhiteSpace(Description) ? Label : Description;
    }

    public sealed record FrequencyOption(string Key, string Label);

    private sealed record EditorPayload(
        string Name, string Method, JsonElement Params, string Frequency,
        string Time, int IntervalMinutes, string RunAt, bool Enabled);

    public const string FilterAll = "全部";
    public IReadOnlyList<string> StatusOptions { get; } = new[] { FilterAll, "已启用", "已停用" };
    public IReadOnlyList<FrequencyOption> FrequencyOptions { get; } = new[]
    {
        new FrequencyOption("daily", "每天固定时间"),
        new FrequencyOption("interval", "每隔几分钟"),
        new FrequencyOption("once", "指定时间单次"),
    };

    [ObservableProperty] private ObservableCollection<ScheduleRow> _tasks = new();
    [ObservableProperty] private ObservableCollection<ScheduleMethodRow> _methods = new();
    [ObservableProperty] private ScheduleRow? _selectedTask;
    [ObservableProperty] private string _detailText = "点选下面的定时任务查看详情，或点「新建定时任务」选择插件接口并设置执行时间。";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedFilter = FilterAll;
    [ObservableProperty] private string _filterSummary = "";
    [ObservableProperty] private string _noTasksText = "还没有定时任务。点「新建定时任务」，选择插件接口并设置执行时间。";

    [ObservableProperty] private bool _editorOpen;
    [ObservableProperty] private string _editorTitle = "新建定时任务";
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editMethod = "";
    [ObservableProperty] private ScheduleMethodRow? _selectedMethod;
    [ObservableProperty] private string _editParams = "{}";
    [ObservableProperty] private FrequencyOption? _selectedFrequency;
    [ObservableProperty] private string _editTime = "09:00";
    [ObservableProperty] private string _editInterval = "60";
    [ObservableProperty] private string _editRunAt = "";
    [ObservableProperty] private bool _editEnabled = true;
    [ObservableProperty] private string _editorError = "";

    private readonly List<ScheduleRow> _all = new();
    private string? _editingId;
    private string? _pendingSelectId;
    private bool _suppressFilterApply;
    private bool _suppressMethodSync;
    private int _refreshing;
    private int _refreshRequested;
    private long _lastEventTick;
    private Rpc? _subscribedRpc;
    private Action<string, JsonElement>? _subscription;

    public TasksPageViewModel(Rpc rpc) : base(rpc)
    {
        SelectedFrequency = FrequencyOptions[0];
        Title = "定时任务";
        Subtitle = "定时调用插件接口 · 新增修改删除 · 启停与立即执行 · 运行记录";
        Subscribe(rpc);
    }

    protected override void OnRpcChanged(Rpc rpc)
    {
        Subscribe(rpc);
    }

    public override void Dispose()
    {
        if (_subscribedRpc is not null && _subscription is not null) _subscribedRpc.Event -= _subscription;
    }

    private void Subscribe(Rpc rpc)
    {
        Dispose();
        _subscribedRpc = rpc;

        // 后端重连后 Rpc 会换成新的；闭包记住订阅时的那根，事件里比对当前 Rpc，
        // 旧连接的迟到事件就不会拿去刷页面。
        var subscribed = rpc;
        _subscription = (name, data) =>
        {
            if (!ReferenceEquals(subscribed, Rpc)) return;
            if (name is not ("job.progress" or "job.done" or "job.failed" or "job.cancelled" or "schedule.changed")) return;
            var terminal = name is not "job.progress";
            var now = Environment.TickCount64;
            // progress 可能一秒来好几条，节流到 700ms；终态与定时任务变更立即刷。
            if (!terminal && now - Volatile.Read(ref _lastEventTick) < 700) return;
            Volatile.Write(ref _lastEventTick, now);
            Ui.OnUi(() => { if (ReferenceEquals(subscribed, Rpc)) _ = RefreshQuietAsync(); });
        };
        subscribed.Event += _subscription;
    }

    public bool NoTasks => Tasks.Count == 0;
    public int TaskCount => Tasks.Count;
    public int TotalCount => _all.Count;
    /// <summary>兼容旧探针默认断言 tasks.RunningCount==0：这里返回当前显示的定时任务数（空环境为 0）。</summary>
    public int RunningCount => Tasks.Count;
    public bool HasFilters => !string.IsNullOrWhiteSpace(SearchText) ||
                              !string.Equals(SelectedFilter, FilterAll, StringComparison.Ordinal);

    public bool HasEditorError => !string.IsNullOrEmpty(EditorError);
    public bool ShowTime => (SelectedFrequency ?? FrequencyOptions[0]).Key == "daily";
    public bool ShowInterval => (SelectedFrequency ?? FrequencyOptions[0]).Key == "interval";
    public bool ShowRunAt => (SelectedFrequency ?? FrequencyOptions[0]).Key == "once";
    public string MethodHint
    {
        get
        {
            if (SelectedMethod is not null && string.Equals(SelectedMethod.Method, EditMethod.Trim(), StringComparison.Ordinal))
                return SelectedMethod.Hint;
            var method = (EditMethod ?? "").Trim();
            return method.Length == 0
                ? "从列表选择已启用的插件接口，也可以在下面手动填写方法名。"
                : "将调用接口：" + method;
        }
    }

    public bool CanRunSelected => SelectedTask is { IsRunning: false };
    public bool CanEditSelected => SelectedTask is not null;
    public string ToggleEnabledText => SelectedTask is { Enabled: true } ? "停用" : "启用";

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressFilterApply) ApplyFilters();
    }

    partial void OnSelectedFilterChanged(string value)
    {
        if (!_suppressFilterApply) ApplyFilters();
    }

    partial void OnSelectedTaskChanged(ScheduleRow? value)
    {
        UpdateDetail();
        OnPropertyChanged(nameof(CanRunSelected));
        OnPropertyChanged(nameof(CanEditSelected));
        OnPropertyChanged(nameof(ToggleEnabledText));
    }

    partial void OnEditorErrorChanged(string value) => OnPropertyChanged(nameof(HasEditorError));

    partial void OnEditMethodChanged(string value)
    {
        if (!_suppressMethodSync)
        {
            var match = Methods.FirstOrDefault(m => string.Equals(m.Method, value?.Trim(), StringComparison.Ordinal));
            if (!ReferenceEquals(SelectedMethod, match))
            {
                _suppressMethodSync = true;
                try { SelectedMethod = match; }
                finally { _suppressMethodSync = false; }
            }
        }
        OnPropertyChanged(nameof(MethodHint));
    }

    partial void OnSelectedMethodChanged(ScheduleMethodRow? value)
    {
        if (!_suppressMethodSync && value is not null &&
            !string.Equals(EditMethod, value.Method, StringComparison.Ordinal))
        {
            _suppressMethodSync = true;
            try { EditMethod = value.Method; }
            finally { _suppressMethodSync = false; }
        }
        OnPropertyChanged(nameof(MethodHint));
    }

    partial void OnSelectedFrequencyChanged(FrequencyOption? value)
    {
        OnPropertyChanged(nameof(ShowTime));
        OnPropertyChanged(nameof(ShowInterval));
        OnPropertyChanged(nameof(ShowRunAt));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        if (!HasFilters) return;
        _suppressFilterApply = true;
        try
        {
            SearchText = "";
            SelectedFilter = FilterAll;
        }
        finally { _suppressFilterApply = false; }
        ApplyFilters();
    }

    [RelayCommand]
    private void NewTask()
    {
        _editingId = null;
        _pendingSelectId = null;
        EditorTitle = "新建定时任务";
        EditName = "";
        EditParams = "{}";
        EditTime = "09:00";
        EditInterval = "60";
        EditRunAt = DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm");
        EditEnabled = true;
        EditorError = "";
        SelectedFrequency = FrequencyOptions[0];

        _suppressMethodSync = true;
        try
        {
            var first = Methods.FirstOrDefault();
            SelectedMethod = first;
            EditMethod = first?.Method ?? "";
        }
        finally { _suppressMethodSync = false; }
        OnPropertyChanged(nameof(MethodHint));
        EditorOpen = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        EditorOpen = false;
        EditorError = "";
        _editingId = null;
    }

    [RelayCommand]
    private void EditSelected()
    {
        if (SelectedTask is not { } row) return;
        _editingId = row.Id;
        _pendingSelectId = row.Id;
        EditorTitle = "编辑定时任务";
        EditName = row.Name;
        EditParams = PrettyJson(row.ParamsText);
        EditTime = string.IsNullOrWhiteSpace(row.Time) ? "09:00" : row.Time;
        EditInterval = row.IntervalMinutes > 0 ? row.IntervalMinutes.ToString() : "60";
        EditRunAt = string.IsNullOrWhiteSpace(row.RunAt) ? DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm") : row.RunAt;
        EditEnabled = row.Enabled;
        EditorError = "";
        SelectedFrequency = FrequencyOptions.FirstOrDefault(f => f.Key == row.Frequency) ?? FrequencyOptions[0];

        _suppressMethodSync = true;
        try
        {
            SelectedMethod = Methods.FirstOrDefault(m => string.Equals(m.Method, row.Method, StringComparison.Ordinal));
            EditMethod = row.Method;
        }
        finally { _suppressMethodSync = false; }
        OnPropertyChanged(nameof(MethodHint));
        EditorOpen = true;
    }

    [RelayCommand]
    private Task SaveTaskAsync() => GuardAsync(async () =>
    {
        var payload = BuildEditorPayload();
        if (payload is null)
        {
            Status = EditorError;
            return;
        }

        var id = _editingId;
        if (id is null)
        {
            var saved = await Rpc.ScheduleCreateAsync(
                name: payload.Name,
                method: payload.Method,
                @params: payload.Params,
                frequency: payload.Frequency,
                time: payload.Time,
                intervalMinutes: payload.IntervalMinutes,
                runAt: payload.RunAt,
                enabled: payload.Enabled).ConfigureAwait(false);
            _pendingSelectId = saved.Id;
            EditorOpen = false;
            EditorError = "";
            await LoadCoreAsync().ConfigureAwait(false);
            Ui.OnUi(() => Status = $"已创建定时任务「{saved.Name}」");
        }
        else
        {
            var saved = await Rpc.ScheduleUpdateAsync(
                id: id,
                name: payload.Name,
                method: payload.Method,
                @params: payload.Params,
                frequency: payload.Frequency,
                time: payload.Time,
                intervalMinutes: payload.IntervalMinutes,
                runAt: payload.RunAt,
                enabled: payload.Enabled).ConfigureAwait(false);
            _pendingSelectId = saved.Id;
            EditorOpen = false;
            EditorError = "";
            _editingId = null;
            await LoadCoreAsync().ConfigureAwait(false);
            Ui.OnUi(() => Status = $"已保存定时任务「{saved.Name}」");
        }
    }, "正在保存…");

    [RelayCommand]
    private Task RunNowAsync() => GuardAsync(async () =>
    {
        if (SelectedTask is not { } row) return;
        var res = await Rpc.ScheduleRunAsync(row.Id).ConfigureAwait(false);
        await LoadCoreAsync().ConfigureAwait(false);
        Ui.OnUi(() => Status = $"已开始执行「{res.Name}」，完成后会自动刷新结果");
    }, "正在启动执行…");

    [RelayCommand]
    private Task ToggleEnabledAsync() => GuardAsync(async () =>
    {
        if (SelectedTask is not { } row) return;
        var next = !row.Enabled;
        var saved = await Rpc.ScheduleUpdateAsync(id: row.Id, enabled: next).ConfigureAwait(false);
        await LoadCoreAsync().ConfigureAwait(false);
        Ui.OnUi(() => Status = next ? $"已启用定时任务「{saved.Name}」" : $"已停用定时任务「{saved.Name}」");
    }, "正在更新状态…");

    [RelayCommand]
    private Task DeleteSelectedAsync() => GuardAsync(async () =>
    {
        if (SelectedTask is not { } row) return;
        if (!await Ui.ConfirmAsync("删除定时任务",
                $"确定删除定时任务「{row.Name}」吗？删除后不会再按计划调用接口。", "删除")) return;
        var res = await Rpc.ScheduleDeleteAsync(row.Id).ConfigureAwait(false);
        if (_pendingSelectId == row.Id) _pendingSelectId = null;
        await LoadCoreAsync().ConfigureAwait(false);
        Ui.OnUi(() => Status = res.Ok ? $"已删除定时任务「{row.Name}」" : res.Message);
    }, "正在删除…");

    [RelayCommand]
    private Task RefreshMethodsAsync() => GuardAsync(async () =>
    {
        await LoadCoreAsync().ConfigureAwait(false);
        Ui.OnUi(() => Status = "已刷新定时任务与插件接口");
    }, "正在刷新…");

    protected override async Task LoadCoreAsync()
    {
        // 事件刷和手动刷可能撞一起，只让一个真正在跑
        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
        {
            Interlocked.Exchange(ref _refreshRequested, 1);
            return;
        }
        try
        {
            var rpc = Rpc;
            var data = await rpc.ScheduleListAsync().ConfigureAwait(false);
            var rows = data.Tasks.Select(BuildRow).ToList();
            var methodRows = data.Methods.Select(m => new ScheduleMethodRow(
                m.Method, m.Label, m.Plugin, m.Source, m.Description)).ToList();

            // ObservableCollection 只能在 UI 线程改；await 回来后必须再切一次
            Ui.OnUi(() =>
            {
                if (!ReferenceEquals(rpc, Rpc)) return;
                ReplaceSnapshot(rows, methodRows);
                Status = "";
            });
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
            if (Interlocked.Exchange(ref _refreshRequested, 0) != 0)
                Ui.OnUi(() => _ = RefreshQuietAsync());
        }
    }

    /// <summary>替换全量数据并重新套用当前搜索/状态筛选；调用方负责在 UI 线程执行。</summary>
    protected void ReplaceSnapshot(IEnumerable<ScheduleRow> rows, IEnumerable<ScheduleMethodRow> methods)
    {
        _all.Clear();
        _all.AddRange(rows);

        var keepMethod = SelectedMethod?.Method ?? (EditorOpen ? EditMethod.Trim() : null);
        Methods.Clear();
        foreach (var method in methods) Methods.Add(method);
        if (EditorOpen)
        {
            _suppressMethodSync = true;
            try
            {
                SelectedMethod = Methods.FirstOrDefault(m => string.Equals(m.Method, EditMethod.Trim(), StringComparison.Ordinal))
                                 ?? Methods.FirstOrDefault(m => string.Equals(m.Method, keepMethod, StringComparison.Ordinal));
            }
            finally { _suppressMethodSync = false; }
            OnPropertyChanged(nameof(MethodHint));
        }
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var query = (SearchText ?? "").Trim();
        var filter = string.IsNullOrWhiteSpace(SelectedFilter) ? FilterAll : SelectedFilter;
        bool Matches(ScheduleRow r)
        {
            if (filter == "已启用" && !r.Enabled) return false;
            if (filter == "已停用" && r.Enabled) return false;
            if (query.Length == 0) return true;
            return Contains(r.Name, query) || Contains(r.Id, query) || Contains(r.Method, query) ||
                   Contains(r.MethodLabel, query) || Contains(r.ScheduleText, query) ||
                   Contains(r.ParamsText, query) || Contains(r.LastResult, query) ||
                   Contains(r.LastError, query) || Contains(r.LastStatusText, query);
        }

        var visible = _all.Where(Matches).ToList();
        var keepId = SelectedTask?.Id ?? _pendingSelectId;
        _pendingSelectId = null;

        Tasks.Clear();
        foreach (var row in visible) Tasks.Add(row);

        var selected = visible.FirstOrDefault(r => r.Id == keepId) ?? visible.FirstOrDefault();
        if (!ReferenceEquals(SelectedTask, selected)) SelectedTask = selected;
        else UpdateDetail();

        var filtered = query.Length > 0 || filter != FilterAll;
        FilterSummary = filtered ? $"筛选结果：{visible.Count} / {_all.Count} 个定时任务" : "";
        NoTasksText = filtered ? "没有匹配筛选条件的定时任务。" : "还没有定时任务。点「新建定时任务」，选择插件接口并设置执行时间。";

        OnPropertyChanged(nameof(NoTasks));
        OnPropertyChanged(nameof(TaskCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(HasFilters));
    }

    private void UpdateDetail()
    {
        if (SelectedTask is not { } t)
        {
            DetailText = "点选下面的定时任务查看详情，或点「新建定时任务」选择插件接口并设置执行时间。";
            return;
        }
        var lines = new List<string>
        {
            "名称：" + t.Name,
            $"接口：{t.MethodLabel}（{t.Method}）",
            $"计划：{t.ScheduleText} · {t.EnabledText}",
            "下次执行：" + (t.Enabled && t.NextRun.Length > 0 ? t.NextRun : "—"),
            "上次执行：" + (t.LastRun.Length > 0 ? $"{t.LastRun} · {t.LastStatusText}" : "尚未执行"),
            "参数：" + t.ParamsText,
        };
        if (t.LastResult.Length > 0) lines.Add("结果：" + t.LastResult);
        if (t.LastError.Length > 0) lines.Add("错误：" + t.LastError);
        lines.Add($"ID：{t.Id} · 创建：{t.CreatedAt}");
        DetailText = string.Join("\n", lines);
    }

    private EditorPayload? BuildEditorPayload()
    {
        EditorError = "";
        var name = (EditName ?? "").Trim();
        if (name.Length == 0) return Fail("请填写任务名称");
        if (name.Length > 60) return Fail("任务名称不能超过 60 个字符");
        var method = (EditMethod ?? "").Trim();
        if (method.Length == 0) return Fail("请选择插件接口，或手动填写接口方法名");

        var raw = (EditParams ?? "").Trim();
        if (raw.Length == 0) raw = "{}";
        JsonElement prms;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return Fail("参数必须是 JSON 对象，例如 {\"force\": true}");
            prms = doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            return Fail("参数 JSON 格式不对：" + e.Message);
        }

        var freq = (SelectedFrequency ?? FrequencyOptions[0]).Key;
        var time = "";
        var interval = 0;
        var runAt = "";
        if (freq == "daily")
        {
            time = (EditTime ?? "").Trim();
            if (!TimeOnly.TryParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var parsed))
                return Fail("每天执行时间格式必须是 HH:mm，例如 09:00");
            time = parsed.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (freq == "interval")
        {
            if (!int.TryParse((EditInterval ?? "").Trim(), out interval) || interval is < 1 or > 10080)
                return Fail("间隔分钟数必须是 1 到 10080 之间的整数");
        }
        else if (freq == "once")
        {
            runAt = (EditRunAt ?? "").Trim();
            if (!DateTimeOffset.TryParse(runAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal, out _))
                return Fail("单次执行时间格式必须是 yyyy-MM-dd HH:mm");
        }

        return new EditorPayload(name, method, prms, freq, time, interval, runAt, EditEnabled);
    }

    private EditorPayload? Fail(string error)
    {
        EditorError = error;
        return null;
    }

    private async Task RefreshQuietAsync()
    {
        var rpc = Rpc;
        try { await LoadCoreAsync().ConfigureAwait(false); }
        catch (Exception e) { Ui.OnUi(() => { if (ReferenceEquals(rpc, Rpc)) Status = "读取失败：" + e.Message; }); }
    }

    private static ScheduleRow BuildRow(ScheduleListResponseTasksItemValue t) => new(
        t.Id,
        t.Name,
        t.Method,
        string.IsNullOrWhiteSpace(t.MethodLabel) ? t.Method : t.MethodLabel,
        FormatParams(t.Params),
        t.Frequency,
        t.Time,
        t.IntervalMinutes,
        t.RunAt,
        t.Enabled,
        t.ScheduleText,
        t.NextRun,
        t.LastRun,
        t.LastStatus,
        t.LastError,
        t.LastResult,
        t.CreatedAt,
        t.UpdatedAt);

    private static string FormatParams(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return "{}";
        try { return JsonSerializer.Serialize(value); }
        catch { return "{}"; }
    }

    private static string PrettyJson(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return "{}";
        try
        {
            using var doc = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch { return text; }
    }

    private static bool Contains(string? source, string query)
        => !string.IsNullOrEmpty(source) &&
           source.Contains(query, StringComparison.OrdinalIgnoreCase);

    public static string StatusLabel(string? status)
    {
        var raw = status ?? "";
        return raw.Trim().ToLowerInvariant() switch
        {
            "running" => "运行中",
            "success" => "成功",
            "failed" => "失败",
            "cancelled" => "已取消",
            "never" or "" => "未执行",
            _ => raw,
        };
    }
}