using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public sealed record ImageBatchRow(string Name, string Status, string Detail, string Path);

public partial class ImageBatchViewModel(Rpc rpc) : ObservableObject
{
    private Rpc _rpc = rpc;
    private string _job = "";
    private string _previewSignature = "";
    private int _previewCount;
    internal Window? PickerOwner { get; set; }
    [ObservableProperty] private string _sourceText = "";
    [ObservableProperty] private string _outputParent = "";
    [ObservableProperty] private bool _recursive = true;
    [ObservableProperty] private int _presetIndex;
    [ObservableProperty] private string _maxEdgeText = "2000";
    [ObservableProperty] private string _qualityText = "85";
    [ObservableProperty] private string _minQualityText = "68";
    [ObservableProperty] private string _targetKbText = "700";
    [ObservableProperty] private string _skipSmallerText = "0";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _status = "添加来源后，先统计图片，再开始处理。";
    [ObservableProperty] private string _summary = "尚未统计";
    [ObservableProperty] private string _warnings = "";
    [ObservableProperty] private string _resultDir = "";
    public ObservableCollection<ImageBatchRow> Rows { get; } = new();
    public string[] Presets { get; } = ["通用 · 2000px / 700KB", "微信分享 · 1600px / 300KB", "网页预览 · 1200px / 150KB", "高清小图 · 3000px / 1024KB"];
    public bool IsIdle => !Busy;
    public bool CanRun => !Busy && _previewCount > 0 && _previewSignature == Signature && !string.IsNullOrWhiteSpace(OutputParent);
    public bool CanCancel => Busy && _job.Length > 0;
    public bool HasResult => ResultDir.Length > 0;
    public bool HasWarnings => Warnings.Length > 0;
    private string[] Inputs => SourceText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(s => s.Trim().Trim('"')).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private string Signature => string.Join("\n", Inputs) + "|" + Recursive;
    public void Rebind(Rpc rpc) => _rpc = rpc;
    partial void OnSourceTextChanged(string value) => InvalidatePreview();
    partial void OnRecursiveChanged(bool value) => InvalidatePreview();
    partial void OnOutputParentChanged(string value) => OnPropertyChanged(nameof(CanRun));
    partial void OnResultDirChanged(string value) => OnPropertyChanged(nameof(HasResult));
    partial void OnWarningsChanged(string value) => OnPropertyChanged(nameof(HasWarnings));
    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle)); OnPropertyChanged(nameof(CanRun)); OnPropertyChanged(nameof(CanCancel));
    }
    private void InvalidatePreview()
    {
        _previewSignature = ""; _previewCount = 0; Summary = "来源已变更，请重新统计";
        OnPropertyChanged(nameof(CanRun));
    }
    partial void OnPresetIndexChanged(int value)
    {
        var preset = value switch { 1 => (1600, 82, 300), 2 => (1200, 80, 150), 3 => (3000, 88, 1024), _ => (2000, 85, 700) };
        MaxEdgeText = preset.Item1.ToString(); QualityText = preset.Item2.ToString(); TargetKbText = preset.Item3.ToString();
    }
    private void Append(IEnumerable<string> paths)
    {
        SourceText = string.Join(Environment.NewLine, Inputs.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase));
        if (OutputParent.Length == 0 && Inputs.FirstOrDefault() is { } first)
            OutputParent = Directory.Exists(first) ? first : Path.GetDirectoryName(first) ?? "";
    }
    [RelayCommand] private async Task AddFilesAsync()
    {
        var paths = await Ui.PickFilesAsync(PickerOwner, "添加批处理图片（可多选）", ("图片", ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp"]));
        if (paths is not null) Append(paths);
    }
    [RelayCommand] private async Task AddFolderAsync()
    {
        var path = await Ui.PickFolderAsync(PickerOwner, "添加图片文件夹"); if (path is not null) Append([path]);
    }
    [RelayCommand] private void Clear() => SourceText = "";
    [RelayCommand] private async Task BrowseOutputAsync()
    {
        var path = await Ui.PickFolderAsync(PickerOwner, "选择输出位置（每次创建新的压缩版子目录）", OutputParent);
        if (path is not null) OutputParent = path;
    }
    private void ProgressChanged(JobProgress p) => Ui.OnUi(() =>
    {
        if (!Busy || p.Job != _job) return;
        if (p.Phase == "output") ResultDir = p.Text;
        else Status = p.Text;
        Progress = p.Total > 0 ? Math.Clamp(p.Done / p.Total * 100, 0, 100) : 0;
    });
    private async Task<T> ExecuteAsync<T>(string method, object request)
    {
        var json = await _rpc.RunJobAsync(method, request, ProgressChanged, timeoutMs: 7200_000,
            onJobStarted: id => Ui.OnUi(() => { _job = id; OnPropertyChanged(nameof(CanCancel)); }));
        return RpcTyped.Parse<T>(json).Value ?? throw new InvalidDataException("任务未返回结果");
    }
    [RelayCommand] private async Task PreviewAsync()
    {
        if (Busy) return;
        Busy = true; Progress = 0; Status = "正在扫描和统计…"; Warnings = ""; Rows.Clear();
        var signature = Signature; var request = new ImageBatchPreviewRequest(Inputs, Recursive);
        try
        {
            var result = await ExecuteAsync<ImageBatchPreview>("imagebatch.preview", request);
            _previewSignature = signature; _previewCount = result.Count;
            Summary = $"{result.Count} 张 · 总计 {Size(result.TotalBytes)} · 单张中位 {Size(result.MedianBytes)}";
            AddRows(result.Items); Warnings = string.Join("\n", result.Warnings);
            Status = result.Count == 0 ? "没有找到支持的图片，请检查来源。" : "统计完成，确认参数和输出位置后开始处理。";
            Progress = 100;
        }
        catch (Exception e) { Failure(e); }
        finally { Finish(); }
    }
    private ImageBatchRunRequest Request()
    {
        static int Number(string text, string name) => int.TryParse(text, out var value) ? value : throw new ArgumentException(name + "请输入整数");
        return new(Inputs, OutputParent.Trim(), Recursive, Number(MaxEdgeText, "长边"), Number(QualityText, "起始质量"),
            Number(MinQualityText, "质量下限"), Number(TargetKbText, "目标体积"), Number(SkipSmallerText, "跳过阈值"));
    }
    [RelayCommand] private async Task RunAsync()
    {
        if (!CanRun) return;
        Busy = true; Progress = 0; Status = "等待执行…"; ResultDir = ""; Warnings = ""; Rows.Clear();
        try
        {
            var result = await ExecuteAsync<ImageBatchResult>("imagebatch.run", Request());
            ResultDir = result.OutputDir; AddRows(result.Items); Warnings = string.Join("\n", result.Warnings);
            var change = result.BeforeBytes > 0 ? (1 - (double)result.AfterBytes / result.BeforeBytes) * 100 : 0;
            var delta = change >= 0 ? $"减少 {change:0.#}%" : $"增加 {-change:0.#}%";
            Summary = $"成功 {result.Succeeded} · 跳过 {result.Skipped} · 失败 {result.Failed} · 超目标 {result.OverTarget}";
            Status = $"处理结束：{Size(result.BeforeBytes)} → {Size(result.AfterBytes)}（{delta}）。完整记录见输出目录的处理报告。";
            Progress = 100;
        }
        catch (Exception e) { Failure(e); }
        finally { Finish(); }
    }
    private void Failure(Exception e)
    {
        Status = e is OperationCanceledException or BackendException { Code: "cancelled" }
            ? "已取消。已输出的图片和处理报告保留在结果目录。" : "处理失败：" + e.Message;
    }
    private void Finish() { _job = ""; Busy = false; }
    private void AddRows(IEnumerable<ImageBatchItem> items)
    {
        foreach (var item in items)
        {
            var detail = item.AfterBytes > 0 ? $"{Size(item.BeforeBytes)} → {Size(item.AfterBytes)} · {item.Width}×{item.Height} · q{item.Quality}" :
                $"{Size(item.BeforeBytes)} · {item.Width}×{item.Height}";
            if (item.OverTarget) detail += " · 达到质量下限，仍超目标体积";
            if (item.Message.Length > 0) detail += " · " + item.Message;
            Rows.Add(new(Path.GetFileName(item.Source), item.Status, detail, item.Source));
        }
    }
    [RelayCommand] private async Task CancelAsync()
    {
        if (!CanCancel) return;
        Status = "已请求停止，等待当前编码步骤结束…";
        try { await _rpc.CancelAsync(_job); }
        catch (Exception e) { Status = "停止请求失败：" + e.Message; }
    }
    [RelayCommand] private async Task OpenOutputAsync()
    {
        if (!HasResult) return;
        try { await _rpc.CallAsync("sys.openPath", new { path = ResultDir }); }
        catch (Exception e) { Status = "打开目录失败：" + e.Message; }
    }
    internal static string Size(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.##} MB" : $"{bytes / 1024d:0.#} KB";
}
