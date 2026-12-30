using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>「提交发布」面板：选源码目录 → 写版本号 → 打包 → 上传。</summary>
public partial class ReleasePanelViewModel : ObservableObject
{
    private const int MaxLogLines = 250;

    private Rpc _rpc;
    private readonly Queue<string> _log = new();
    private bool _logDirty;
    private bool _flushScheduled;
    private DateTime _lastFlush = DateTime.MinValue;
    /// <summary>当前在等的作业号。写在后台线程、读在界面线程，所以要 volatile。</summary>
    private volatile string _job = "";

    public ReleasePanelViewModel(Rpc rpc) => _rpc = rpc;

    public ObservableCollection<ReleaseArtifact> Artifacts { get; } = new();

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _loaded;

    [ObservableProperty] private string _platformText = "—";
    [ObservableProperty] private string _channelText = "—";
    [ObservableProperty] private string _sourceDir = "";
    /// <summary>「skill 文档」下到哪儿。默认桌面\DailyCheckin-skills，可改，存进配置。</summary>
    [ObservableProperty] private string _skillDir = "";
    [ObservableProperty] private bool _sourceOk;
    [ObservableProperty] private string _sourceError = "还没有选择源码目录";
    [ObservableProperty] private string _currentVersion = "—";
    [ObservableProperty] private string _nextVersion = "";
    [ObservableProperty] private string _buildDate = DateTime.Now.ToString("yyyy-MM-dd");
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _token = "";
    [ObservableProperty] private bool _tokenSet;
    [ObservableProperty] private string _python = "";
    [ObservableProperty] private string _nsis = "";
    [ObservableProperty] private string _archives = "";
    [ObservableProperty] private string _outDir = "";
    [ObservableProperty] private string _arch = "x64";
    /// <summary>Windows 上「连运行环境分卷一起传」（传到 ldaxing/huanjing）。</summary>
    [ObservableProperty] private bool _withEnv;

    [ObservableProperty] private string _status = "先选源码目录，再填版本号";
    [ObservableProperty] private string _progressText = "";
    /// <summary>「更新 / skill 文档」的结果。这两个按钮在卡片顶部，而 Status 显示在下面的
    /// 打包区，点完不滚下去就一点反馈都看不到——所以在这里就地显示一行。</summary>
    [ObservableProperty] private string _quickStatus = "";
    [ObservableProperty] private bool _quickFailed;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _buildLog = "";
    [ObservableProperty] private string _uploadUrl = "";
    [ObservableProperty] private string _artifactsHint = "还没有打好的包";

    public bool IsMac => OperatingSystem.IsMacOS();
    public bool IsWindows => !OperatingSystem.IsMacOS();
    public string[] ArchOptions { get; } = { "arm64", "x64" };
    public bool HasLog => BuildLog.Length > 0;
    public bool HasQuickStatus => QuickStatus.Length > 0 && !QuickFailed;
    partial void OnQuickStatusChanged(string value) => OnPropertyChanged(nameof(HasQuickStatus));
    partial void OnQuickFailedChanged(bool value) => OnPropertyChanged(nameof(HasQuickStatus));
    public bool HasArtifacts => Artifacts.Count > 0;
    public bool HasUploadUrl => UploadUrl.Length > 0;
    public bool CanEdit => !Busy;
    public bool CanEditVersion => !Busy && SourceOk;
    partial void OnSourceOkChanged(bool value) => OnPropertyChanged(nameof(CanEditVersion));
    public string TokenLabel => IsMac ? "GitHub 令牌（勾 repo）" : "Gitee 令牌（勾 projects）";
    public string SourceHint => IsMac
        ? "源码目录要包含 version.json、build_mac.sh"
        : "源码目录要包含 version.json、tools/build.py";

    partial void OnBuildLogChanged(string value) => OnPropertyChanged(nameof(HasLog));
    partial void OnUploadUrlChanged(string value) => OnPropertyChanged(nameof(HasUploadUrl));
    partial void OnBusyChanged(bool value) { OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanEditVersion)); }

    public void Rebind(Rpc rpc) { _rpc = rpc; Loaded = false; }

    /// <summary>页面首次进入 / 后端重连后调用：换掉旧管道并拉一次信息。</summary>
    public Task EnsureLoadedAsync(Rpc rpc)
    {
        if (!ReferenceEquals(_rpc, rpc)) { _rpc = rpc; Loaded = false; }
        return Loaded ? Task.CompletedTask : LoadAsync();
    }

    // ------------------------------------------------------------ 载入
    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var v = await _rpc.CallAsync("release.info", null, 20000);
            Apply(v);
            Loaded = true;
        }
        catch (Exception e)
        {
            Status = "读取发版信息失败：" + e.Message;
        }
    }

    private string _loadedSourceDir = "";

    internal void Apply(JsonElement v)
    {
        PlatformText = Str(v, "platform_text");
        ChannelText = Str(v, "channel_text");
        var sourceChanged = _loadedSourceDir != Str(v, "source_dir");
        _loadedSourceDir = Str(v, "source_dir");
        var previousSourceVersion = CurrentVersion;
        SourceDir = Str(v, "source_dir");
        SkillDir = Str(v, "skills_dir");
        SourceOk = Bool(v, "source_ok");
        SourceError = Str(v, "source_error");
        CurrentVersion = Str(v, "current_version");
        if (!SourceOk) NextVersion = "";
        else if (sourceChanged || string.IsNullOrWhiteSpace(NextVersion) || previousSourceVersion != CurrentVersion)
            NextVersion = Str(v, "suggested_version");
        Python = Str(v, "python");
        Nsis = Str(v, "nsis");
        Archives = Str(v, "archives");
        OutDir = Str(v, "out_dir");
        Arch = Str(v, "arch");
        TokenSet = Bool(v, "token_set");
        if (TokenSet && Token.Length == 0) Token = "";
        Artifacts.Clear();
        if (v.TryGetProperty("artifacts", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in arr.EnumerateArray())
                Artifacts.Add(new ReleaseArtifact
                {
                    Name = Str(a, "name"),
                    Path = Str(a, "path"),
                    SizeText = Str(a, "size_text"),
                });
        }
        ArtifactsHint = Artifacts.Count == 0
            ? $"还没有 v{CurrentVersion} 的包"
            : $"已有 {Artifacts.Count} 个产物";
        OnPropertyChanged(nameof(HasArtifacts));
        if (SourceOk && Status.StartsWith("先选")) Status = $"已就绪：v{CurrentVersion}，建议下一个版本 v{NextVersion}";
    }

    // ------------------------------------------------------------ 令牌
    [RelayCommand]
    private async Task SaveTokenAsync()
    {
        try
        {
            var v = await _rpc.CallAsync("release.saveToken", new { token = Token }, 20000);
            TokenSet = Bool(v, "token_set");
            Status = TokenSet ? "令牌已加密保存（只存本机）" : "令牌已清空";
        }
        catch (Exception e)
        {
            Status = e.Message;
        }
    }

    // ------------------------------------------------------------ 写版本号
    [RelayCommand]
    private async Task SaveVersionAsync()
    {
        if (!CheckVersion()) return;
        try
        {
            var v = await _rpc.CallAsync("release.saveVersion",
                new { version = NextVersion, build = BuildDate, note = Note }, 30000);
            CurrentVersion = NextVersion;
            NextVersion = Str(v, "suggested_version");
            var written = v.TryGetProperty("written", out var w) && w.ValueKind == JsonValueKind.Array
                ? string.Join("、", w.EnumerateArray().Select(x => x.GetString()))
                : "";
            Status = $"已写入 v{CurrentVersion}" + (written.Length > 0 ? $"（{written}）" : "");
            AppendLog($"== 版本号已写入 v{CurrentVersion} / {BuildDate} ==");
            if (written.Length > 0) AppendLog("   改动文件：" + written);
        }
        catch (Exception e)
        {
            Status = e.Message;
        }
    }

    private bool CheckVersion()
    {
        if (!SourceOk) { Status = SourceError; return false; }
        if (!System.Text.RegularExpressions.Regex.IsMatch(NextVersion.Trim(), @"^\d+\.\d+\.\d+$"))
        {
            Status = "版本号要写成 x.y.z，比如 1.9.7";
            return false;
        }
        return true;
    }

    [RelayCommand]
    private async Task OpenOutputAsync()
    {
        if (OutDir.Length == 0 || !System.IO.Directory.Exists(OutDir))
        {
            Status = "还没有打包产物目录";
            return;
        }
        try { await _rpc.CallAsync("sys.openPath", new { path = OutDir }, 15000); }
        catch (Exception e) { Status = e.Message; }
    }

    // ------------------------------------------------------------ JSON 取值
    private static string Str(JsonElement v, string name)
        => v.ValueKind == JsonValueKind.Object && v.TryGetProperty(name, out var p)
           && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static bool Bool(JsonElement v, string name)
        => v.ValueKind == JsonValueKind.Object && v.TryGetProperty(name, out var p)
           && (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False) && p.GetBoolean();
}

public sealed class ReleaseArtifact
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string Detail => $"{SizeText}";
}
