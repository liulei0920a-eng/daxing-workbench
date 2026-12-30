using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>
/// 插件页面聚合页：从 plugin.pages 读声明，按 kind 渲染 table / form / steps。
/// 刻意做成一个页面而不是往 PageCatalog 动态塞 N 项 —— 后者是窗口创建时
/// 遍历一次的静态表，运行后再追加不会出现在导航菜单里。
/// </summary>
public partial class PluginPagesViewModel : PageViewModel
{
    public PluginPagesViewModel(Rpc rpc) : base(rpc)
    {
        Title = "插件页面";
        Subtitle = "插件声明的表格 / 表单 / 步骤";
    }

    public ObservableCollection<PluginPageVm> Pages { get; } = new();

    [ObservableProperty] private PluginPageVm? _selectedPage;
    [ObservableProperty] private string _dataStatus = "";
    [ObservableProperty] private string _declarationErrorTitle = "";
    [ObservableProperty] private string _declarationErrorText = "";

    public bool NoPages => Pages.Count == 0;
    public bool HasSelection => SelectedPage is not null;
    public bool IsTable => SelectedPage?.Kind == "table";
    public bool IsForm => SelectedPage?.Kind == "form";
    public bool IsSteps => SelectedPage?.Kind == "steps";
    public bool HasDeclarationErrors => DeclarationErrorText.Length > 0;

    partial void OnDeclarationErrorTextChanged(string value)
        => OnPropertyChanged(nameof(HasDeclarationErrors));

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName != nameof(Busy)) return;
        SubmitCommand.NotifyCanExecuteChanged();
        ReloadDataCommand.NotifyCanExecuteChanged();
        RunStepCommand.NotifyCanExecuteChanged();
        foreach (var page in Pages)
            foreach (var step in page.Steps)
                step.PageBusy = Busy;
    }

    partial void OnSelectedPageChanged(PluginPageVm? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsTable));
        OnPropertyChanged(nameof(IsForm));
        OnPropertyChanged(nameof(IsSteps));
        if (!Busy) Status = "";
        SubmitCommand.NotifyCanExecuteChanged();
        ReloadDataCommand.NotifyCanExecuteChanged();
        RunStepCommand.NotifyCanExecuteChanged();
        _ = LoadPageDataAsync(value);
    }

    protected override async Task LoadCoreAsync()
    {
        var res = await Rpc.CallAsync("plugin.pages", new { }, 15000);
        PopulateFromResponse(res);
    }

    internal void PopulateFromResponse(JsonElement res)
    {
        SelectedPage = null;
        Pages.Clear();
        OnPropertyChanged(nameof(NoPages));

        var pageErrors = new List<string>();
        foreach (var el in Items(res, "pages"))
        {
            var page = ParsePage(el);
            if (page is null) continue;
            Pages.Add(page);
            if (page.Error.Length > 0)
                pageErrors.Add($"{page.Plugin}/{page.Title}：{page.Error}");
        }
        OnPropertyChanged(nameof(NoPages));

        var errors = ErrorItems(res);
        foreach (var line in pageErrors)
        {
            var detail = line[(line.LastIndexOf('：') + 1)..];
            if (!errors.Any(e => detail.Length > 0 && e.Contains(detail, StringComparison.Ordinal)))
                errors.Add(line);
        }
        DeclarationErrorText = string.Join("\n", errors.Select(e => "• " + e));
        DeclarationErrorTitle = errors.Count == 0 ? "" : $"插件页面声明有 {errors.Count} 处问题：";
        DataStatus = Pages.Count == 0 ? "" : $"共 {Pages.Count} 个插件页面。";
        SelectedPage = Pages.FirstOrDefault();
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task ReloadDataAsync()
    {
        await GuardAsync(async () => await LoadPageDataAsync(SelectedPage), "正在加载数据…");
    }

    private bool CanReload() => !Busy;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync()
    {
        var page = SelectedPage;
        if (page is null || page.Kind != "form" || Busy) return;
        var rpc = string.IsNullOrEmpty(page.SubmitRpc) ? page.Rpc : page.SubmitRpc;
        if (string.IsNullOrEmpty(rpc))
        {
            page.Status = "未配置提交 rpc（submitRpc / rpc）";
            return;
        }
        if (!ValidateForm(page, out var validationError))
        {
            page.Status = validationError;
            Status = page.Title + "：" + validationError;
            return;
        }

        var payload = new JsonObject();
        foreach (var f in page.Fields) payload[f.Name] = f.ToJsonValue();

        await GuardAsync(async () =>
        {
            page.Status = "正在提交…";
            try
            {
                var res = await RunJobCoreAsync(rpc!, payload, p => Ui.OnUi(() =>
                {
                    if (!string.IsNullOrWhiteSpace(p.Text)) page.Status = p.Text;
                }));
                var msg = FirstText(res, "message", "text", "status", "result");
                page.Status = msg.Length == 0 ? "提交成功。" : "提交成功：" + msg;
                Status = page.Title + "：" + page.Status;
            }
            catch (BackendException e) when (e.Code == "cancelled")
            {
                page.Status = "已取消";
                Status = page.Title + "：已取消";
            }
            catch (Exception e)
            {
                page.Status = "提交失败：" + e.Message;
                Status = page.Title + "：提交失败";
            }
        }, "正在提交…");
    }

    private bool CanSubmit() => !Busy && SelectedPage is { Kind: "form" };

    [RelayCommand(CanExecute = nameof(CanRunStep))]
    private async Task RunStepAsync(PluginStepVm? step)
    {
        var page = SelectedPage;
        if (page is null || step is null || step.IsRunning || Busy) return;
        var rpc = string.IsNullOrEmpty(step.Rpc) ? page.Rpc : step.Rpc;
        if (string.IsNullOrEmpty(rpc))
        {
            step.Status = "未配置 rpc";
            return;
        }

        step.IsRunning = true;
        step.Status = "进行中…";
        try
        {
            await GuardAsync(async () =>
            {
                try
                {
                    var res = await RunJobCoreAsync(rpc!, new { step = step.Key, key = step.Key }, p => Ui.OnUi(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(p.Text))
                        {
                            step.Text = p.Text;
                            page.Status = step.Title + "：" + p.Text;
                        }
                    }));
                    step.Status = FirstText(res, "status", "state");
                    if (step.Status.Length == 0) step.Status = "已完成";
                    var text = FirstText(res, "text", "message", "detail");
                    if (text.Length > 0) step.Text = text;
                    page.Status = step.Title + "：" + step.Status;
                    Status = page.Status;
                }
                catch (BackendException e) when (e.Code == "cancelled")
                {
                    step.Status = "已取消";
                    page.Status = step.Title + "：已取消";
                    Status = page.Status;
                }
                catch (Exception e)
                {
                    step.Status = "失败";
                    step.Text = e.Message.Length > 0 ? e.Message : "执行失败";
                    page.Status = step.Title + " 失败：" + step.Text;
                    Status = page.Status;
                }
            }, "正在执行：" + step.Title);
        }
        finally
        {
            step.IsRunning = false;
            RunStepCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanRunStep(PluginStepVm? step)
        => !Busy && SelectedPage is { Kind: "steps" } && step is not null && !step.IsRunning;

    protected virtual Task<JsonElement> RunJobCoreAsync(string method, object? parameters,
        Action<JobProgress>? onProgress)
        => Rpc.RunJobAsync(method, parameters, onProgress);

    internal static bool ValidateForm(PluginPageVm page, out string message)
    {
        var errors = new List<string>();
        foreach (var field in page.Fields)
        {
            if (!field.Validate(out var error)) errors.Add(error);
        }
        message = errors.Count == 0 ? "" : "无法提交：" + string.Join("；", errors);
        return errors.Count == 0;
    }

    private async Task LoadPageDataAsync(PluginPageVm? page)
    {
        if (page is null) return;
        if (page.Error.Length > 0)
        {
            page.Status = "声明有问题：" + page.Error;
            if (page.Kind == "table") page.HasNoRows = true;
            return;
        }
        if (string.IsNullOrEmpty(page.Rpc))
        {
            page.Status = page.Kind switch
            {
                "form" => "没有 rpc，可填写后直接提交。",
                "steps" when page.Steps.Any(s => !string.IsNullOrEmpty(s.Rpc)) => "点击步骤右侧「执行」运行。",
                _ => "没有配置 rpc，暂无数据。",
            };
            if (page.Kind == "table") page.HasNoRows = true;
            return;
        }

        try
        {
            var res = await Rpc.CallAsync(page.Rpc!, new { }, 15000);
            if (page.Kind == "table")
            {
                page.Rows.Clear();
                var i = 0;
                foreach (var row in RowsOf(res)) page.Rows.Add(BuildRow(row, page.Columns, i++));
                page.HasNoRows = page.Rows.Count == 0;
                page.Status = page.Rows.Count == 0 ? "没有数据。" : $"共 {page.Rows.Count} 行。";
            }
            else if (page.Kind == "steps")
            {
                ApplyStepStatus(page, res);
                page.Status = "步骤状态已更新。";
            }
            else if (page.Kind == "form")
            {
                ApplyFormDefaults(page, res);
                page.Status = "已读取默认值。";
            }
        }
        catch (Exception e)
        {
            // 单页失败只写这一页的状态，其它页面照常能用
            page.Status = "读取失败：" + e.Message;
            if (page.Kind == "table") page.HasNoRows = page.Rows.Count == 0;
        }
    }

    private static void ApplyStepStatus(PluginPageVm page, JsonElement res)
    {
        var source = res.ValueKind == JsonValueKind.Object && res.TryGetProperty("steps", out var s)
            ? s : res;
        foreach (var step in page.Steps)
        {
            JsonElement hit = default;
            var found = false;
            if (source.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in source.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.Object && Str(x, "key") == step.Key)
                    {
                        hit = x;
                        found = true;
                        break;
                    }
                }
            }
            else if (source.ValueKind == JsonValueKind.Object && step.Key.Length > 0 &&
                     source.TryGetProperty(step.Key, out var v))
            {
                hit = v;
                found = true;
            }
            if (!found) continue;

            var status = hit.ValueKind == JsonValueKind.Object ? Str(hit, "status") : ValueText(hit);
            if (status.Length > 0) step.Status = status;
            var text = hit.ValueKind == JsonValueKind.Object ? Str(hit, "text") : "";
            if (text.Length > 0) step.Text = text;
        }
    }

    private static void ApplyFormDefaults(PluginPageVm page, JsonElement res)
    {
        if (res.ValueKind != JsonValueKind.Object) return;
        foreach (var f in page.Fields)
        {
            if (!res.TryGetProperty(f.Name, out var v)) continue;
            if (v.ValueKind is not (JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False)) continue;
            var value = f.Type == "checkbox" &&
                        (v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                ? (v.GetBoolean() ? "true" : "false")
                : ValueText(v);
            if (value.Length > 0) f.Value = value;
        }
    }

    private static PluginPageVm? ParsePage(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var key = Str(e, "key");
        var title = Str(e, "title");
        if (title.Length == 0) title = key.Length > 0 ? key : "(未命名页面)";
        var kind = Str(e, "kind", "table");
        var page = new PluginPageVm(
            Str(e, "id"), Str(e, "plugin"), key, title, kind, Int(e, "order"),
            Str(e, "icon"), NullIfEmpty(Str(e, "rpc")), NullIfEmpty(Str(e, "submitRpc")),
            Str(e, "error"), ConfigSummary(e));

        foreach (var c in Items(e, "columns"))
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var header = Str(c, "title");
            if (header.Length == 0) header = Str(c, "label");
            if (header.Length == 0) header = Str(c, "key");
            var field = Str(c, "key");
            if (field.Length == 0) field = Str(c, "field");
            var width = Dbl(c, "width", 150);
            if (width < 90 || width > 600) width = 150;
            page.Columns.Add(new PluginColumnVm(header, field, width));
        }

        foreach (var f in Items(e, "fields"))
        {
            if (f.ValueKind != JsonValueKind.Object) continue;
            var name = Str(f, "name");
            if (name.Length == 0) name = Str(f, "key");
            if (name.Length == 0) continue;
            var label = Str(f, "label");
            if (label.Length == 0) label = name;
            page.Fields.Add(new PluginFieldVm(name, label, Str(f, "value"),
                Str(f, "placeholder"), Str(f, "type", "text"), Bool(f, "required"),
                ParseOptions(f)));
        }

        foreach (var s in Items(e, "steps"))
        {
            if (s.ValueKind != JsonValueKind.Object) continue;
            var stepKey = Str(s, "key");
            var stepTitle = Str(s, "title");
            if (stepTitle.Length == 0) stepTitle = stepKey;
            if (stepTitle.Length == 0) continue;
            page.Steps.Add(new PluginStepVm(stepKey, stepTitle, NullIfEmpty(Str(s, "rpc")),
                Str(s, "status"), Str(s, "text")));
        }
        return page;
    }

    private static PluginRowVm BuildRow(JsonElement e, IReadOnlyList<PluginColumnVm> columns, int index)
    {
        var cells = new List<PluginCellVm>();
        if (columns.Count > 0)
        {
            foreach (var c in columns) cells.Add(new PluginCellVm(CellText(e, c.Key), c.Width));
        }
        else if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject()) cells.Add(new PluginCellVm(ValueText(p.Value), 150));
        }
        else
        {
            cells.Add(new PluginCellVm(ValueText(e), 150));
        }
        return new PluginRowVm(index + 1, cells);
    }

    private static string CellText(JsonElement obj, string key)
        => obj.ValueKind == JsonValueKind.Object && key.Length > 0 && obj.TryGetProperty(key, out var v)
            ? ValueText(v) : "";

    private static string ValueText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(),
        JsonValueKind.Object or JsonValueKind.Array => v.ToString(),
        _ => "",
    };

    private static string FirstText(JsonElement obj, params string[] names)
    {
        foreach (var n in names)
        {
            var s = Str(obj, n);
            if (s.Length > 0) return s;
        }
        return "";
    }

    /// <summary>取数组：既支持裸数组，也支持 { rows / items / data / list: [...] }。</summary>
    private static IEnumerable<JsonElement> RowsOf(JsonElement res)
    {
        if (res.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in res.EnumerateArray()) yield return x;
            yield break;
        }
        if (res.ValueKind != JsonValueKind.Object) yield break;
        foreach (var name in new[] { "rows", "items", "data", "list", "result" })
        {
            if (!res.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) continue;
            foreach (var x in v.EnumerateArray()) yield return x;
            yield break;
        }
    }

    /// <summary>取声明里的配置数组（columns / fields / steps / pages）。</summary>
    private static IEnumerable<JsonElement> Items(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) yield break;
        if (v.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in v.EnumerateArray()) yield return x;
            yield break;
        }
        if (v.ValueKind == JsonValueKind.Object)
        {
            foreach (var x in RowsOf(v)) yield return x;
        }
    }

    /// <summary>读取 plugin.pages 顶层的声明错误列表，兼容字符串与对象两种条目。</summary>
    private static List<string> ErrorItems(JsonElement res)
    {
        var errors = new List<string>();
        if (res.ValueKind != JsonValueKind.Object) return errors;
        JsonElement raw;
        if (!res.TryGetProperty("errors", out raw) && !res.TryGetProperty("Errors", out raw)) return errors;
        if (raw.ValueKind != JsonValueKind.Array) return errors;
        foreach (var item in raw.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.String
                ? item.GetString() ?? ""
                : FirstText(item, "message", "error", "detail");
            if (text.Length > 0) errors.Add(text);
        }
        return errors;
    }

    /// <summary>config 只读摘要：后端给的是 JsonObject，转成紧凑文本并截断，避免长配置撑破页面。</summary>
    private static string ConfigSummary(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("config", out var c)) return "";
        if (c.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return "";
        try
        {
            var s = c.ToString();
            return s.Length <= 600 ? s : s.Substring(0, 600) + "…";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>select 的 options：支持字符串数组 / {value,label} 数组 / {key:label} 对象，缺失返回空。</summary>
    private static IReadOnlyList<PluginOptionVm> ParseOptions(JsonElement field)
    {
        var options = new List<PluginOptionVm>();
        if (field.ValueKind != JsonValueKind.Object ||
            !field.TryGetProperty("options", out var raw)) return options;

        if (raw.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in raw.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString() ?? "";
                    if (s.Length > 0) options.Add(new PluginOptionVm(s, s));
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    var value = Str(item, "value");
                    if (value.Length == 0) value = Str(item, "key");
                    if (value.Length == 0) value = Str(item, "name");
                    var label = Str(item, "label");
                    if (label.Length == 0) label = Str(item, "title");
                    if (label.Length == 0) label = value;
                    if (value.Length > 0) options.Add(new PluginOptionVm(label, value));
                }
            }
        }
        else if (raw.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in raw.EnumerateObject())
            {
                var label = ValueText(p.Value);
                if (label.Length == 0) label = p.Name;
                options.Add(new PluginOptionVm(label, p.Name));
            }
        }
        return options;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

/// <summary>一条插件页面声明的界面模型。</summary>
public sealed partial class PluginPageVm : ObservableObject
{
    public PluginPageVm(string id, string plugin, string key, string title, string kind, int order,
        string icon, string? rpc, string? submitRpc, string error, string configSummary)
    {
        Id = id;
        Plugin = plugin;
        Key = key;
        Title = title;
        Kind = kind;
        Order = order;
        Icon = icon;
        Rpc = rpc;
        SubmitRpc = submitRpc;
        Error = error;
        ConfigSummary = configSummary;
        IconGeometry = ResolveIcon(icon);
        _status = "";
    }

    public string Id { get; }
    public string Plugin { get; }
    public string Key { get; }
    public string Title { get; }
    public string Kind { get; }
    public int Order { get; }
    public string Icon { get; }
    public string? Rpc { get; }
    public string? SubmitRpc { get; }
    public string Error { get; }

    /// <summary>页面声明里 config 的紧凑 JSON 摘要（已截断）。</summary>
    public string ConfigSummary { get; }
    public bool HasConfig => ConfigSummary.Length > 0;

    /// <summary>icon 解析结果；null 时界面退化成文字标签，不抛异常。</summary>
    public Geometry? IconGeometry { get; }
    public bool HasIcon => IconGeometry is not null;
    public bool HasIconText => !HasIcon && IconText.Length > 0;
    public string IconText
    {
        get
        {
            if (HasIcon) return "";
            var s = Icon.Trim();
            return s.Length <= 8 ? s : s.Substring(0, 8) + "…";
        }
    }

    /// <summary>
    /// icon 容错：先按图标 key 找 Tokens.axaml 里的 StreamGeometry，再当路径解析；
    /// 两种都失败返回 null，由界面退化成文字标签。任何异常都在这里吃掉。
    /// </summary>
    private static Geometry? ResolveIcon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        try
        {
            var app = Application.Current;
            if (app is not null)
            {
                var keys = s.StartsWith("Icon", StringComparison.OrdinalIgnoreCase)
                    ? new[] { s }
                    : new[] { "Icon" + char.ToUpperInvariant(s[0]) + s.Substring(1), s };
                foreach (var key in keys)
                {
                    if (app.TryFindResource(key, app.ActualThemeVariant, out var res) && res is Geometry geo)
                        return geo;
                }
            }
            return StreamGeometry.Parse(s);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public ObservableCollection<PluginColumnVm> Columns { get; } = new();
    public ObservableCollection<PluginFieldVm> Fields { get; } = new();
    public ObservableCollection<PluginStepVm> Steps { get; } = new();
    public ObservableCollection<PluginRowVm> Rows { get; } = new();

    [ObservableProperty] private string _status;
    [ObservableProperty] private bool _hasNoRows = true;
    public string EmptyTableText => "暂无数据。";

    public bool HasError => Error.Length > 0;
    public string KindLabel => Kind switch
    {
        "table" => "表格",
        "form" => "表单",
        "steps" => "步骤",
        _ => "未知",
    };
}

/// <summary>一列的定义。Width 同时用于表头和单元格，保证对齐。</summary>
public sealed record PluginColumnVm(string Header, string Key, double Width);

/// <summary>select 的一个可选项：Label 用于显示，Value 用于提交。</summary>
public sealed record PluginOptionVm(string Label, string Value);

/// <summary>
/// 表单字段。Value 可编辑；类型决定渲染哪种控件，提交时再还原成 string / number / bool。
/// </summary>
public sealed partial class PluginFieldVm : ObservableObject
{
    public PluginFieldVm(string name, string label, string value, string placeholder, string type,
        bool required, IReadOnlyList<PluginOptionVm>? options)
    {
        Name = name;
        Label = label;
        Placeholder = placeholder;
        Required = required;
        Options = options ?? Array.Empty<PluginOptionVm>();

        var normalized = NormalizeType(type);
        // select 没给 options 就没法选，老老实实当 text，别让 ComboBox 空着。
        Type = normalized == "select" && Options.Count == 0 ? "text" : normalized;
        _value = value;
    }

    public string Name { get; }
    public string Label { get; }
    public string Placeholder { get; }
    public string Type { get; }
    public bool Required { get; }

    /// <summary>必填字段在标签后加个星号；提交前由 Validate 统一校验并阻断。</summary>
    public string LabelDisplay => Required ? Label + " *" : Label;

    public IReadOnlyList<PluginOptionVm> Options { get; }
    public bool IsText => Type == "text";
    public bool IsPassword => Type == "password";
    public bool IsTextArea => Type == "textarea";
    public bool IsNumber => Type == "number";
    public bool IsCheckBox => Type == "checkbox";
    public bool IsSelect => Type == "select";

    /// <summary>checkbox 的 IsChecked 与 Value("true"/"false") 互转。</summary>
    public bool BoolValue
    {
        get => string.Equals(Value, "true", StringComparison.OrdinalIgnoreCase) || Value == "1";
        set => Value = value ? "true" : "false";
    }

    /// <summary>ComboBox 的 SelectedItem 与 Value 互转。</summary>
    public PluginOptionVm? SelectedOption
    {
        get => Options.FirstOrDefault(o => string.Equals(o.Value, Value, StringComparison.Ordinal));
        set { if (value is not null) Value = value.Value; }
    }

    [ObservableProperty] private string _value;
    [ObservableProperty] private string _errorMessage = "";
    public bool HasError => ErrorMessage.Length > 0;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnValueChanged(string value)
    {
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(SelectedOption));
        if (ErrorMessage.Length > 0) ErrorMessage = "";
    }

    /// <summary>提交前校验必填与数字格式；失败时写入字段级错误，页面再汇总字段名。</summary>
    public bool Validate(out string message)
    {
        var label = string.IsNullOrWhiteSpace(Label) ? Name : Label;
        var missing = Type == "checkbox" ? !BoolValue : string.IsNullOrWhiteSpace(Value);
        if (Required && missing)
        {
            ErrorMessage = Type == "checkbox" ? "必须勾选" : "必填项未填写";
            message = Type == "checkbox" ? $"字段「{label}」必须勾选" : $"字段「{label}」为必填项";
            return false;
        }
        if (Type == "number" && !string.IsNullOrWhiteSpace(Value) && !TryGetNumber(out _))
        {
            ErrorMessage = "请输入有效数字";
            message = $"字段「{label}」不是有效数字";
            return false;
        }
        ErrorMessage = "";
        message = "";
        return true;
    }

    /// <summary>数字字段：优先整数，其次浮点数；空值允许，非法值返回 false 由调用方拦截。</summary>
    public bool TryGetNumber(out JsonNode? node)
    {
        var s = (Value ?? "").Trim();
        if (s.Length == 0) { node = null; return true; }
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            node = JsonValue.Create(i);
            return true;
        }
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            node = JsonValue.Create(d);
            return true;
        }
        node = null;
        return false;
    }

    /// <summary>提交时按字段类型还原成原始 JSON 类型。</summary>
    public JsonNode? ToJsonValue() => Type switch
    {
        "checkbox" => JsonValue.Create(BoolValue),
        "number" => TryGetNumber(out var n) ? n : null,
        _ => string.IsNullOrEmpty(Value) ? null : JsonValue.Create(Value),
    };

    private static string NormalizeType(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "password" or "secret" => "password",
        "textarea" or "multiline" or "text-area" => "textarea",
        "number" or "numeric" or "int" or "integer" or "decimal" or "float" => "number",
        "checkbox" or "bool" or "boolean" or "toggle" => "checkbox",
        "select" or "dropdown" or "choice" or "combobox" => "select",
        _ => "text",
    };
}

public sealed record PluginCellVm(string Text, double Width);

public sealed record PluginRowVm(int Index, IReadOnlyList<PluginCellVm> Cells);

/// <summary>步骤项。状态可由 rpc 刷新，也可点「执行」后更新。</summary>
public sealed partial class PluginStepVm : ObservableObject
{
    public PluginStepVm(string key, string title, string? rpc, string status, string text)
    {
        Key = key;
        Title = title;
        Rpc = rpc;
        _status = status.Length > 0 ? status : "待执行";
        _text = text;
    }

    public string Key { get; }
    public string Title { get; }
    public string? Rpc { get; }

    [ObservableProperty] private string _status;
    [ObservableProperty] private string _text;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _pageBusy;

    public bool HasText => Text.Length > 0;
    public bool CanRun => !PageBusy && !IsRunning;
    public bool IsFailed => Status == "失败";

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(HasText));
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(IsFailed));
    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanRun));
    partial void OnPageBusyChanged(bool value) => OnPropertyChanged(nameof(CanRun));
}
