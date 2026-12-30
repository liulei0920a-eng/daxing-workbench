using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxWorkbench.App.ViewModels;

/// <summary>关于与更新：版本信息、检查/下载/安装、缓存与路径。</summary>
public partial class AboutPageViewModel : PageViewModel
{
    [RelayCommand] private void OpenLocalLibrary()=>PageNav.Go("docs");
    [ObservableProperty] private string _version = "v—";
    [ObservableProperty] private string _build = "";
    [ObservableProperty] private string _describe = "";
    [ObservableProperty] private bool _frozen;
    [ObservableProperty] private string _installDir = "";
    [ObservableProperty] private string _repo = "";
    [ObservableProperty] private string _token = "";
    [ObservableProperty] private bool _tokenSet;
    [ObservableProperty] private bool _autoCheck = true;
    [ObservableProperty] private string _skippedVersion = "";
    [ObservableProperty] private string _cacheText = "—";
    [ObservableProperty] private string _releaseUrl = "";

    [ObservableProperty] private string _updateStatus = "还没有检查更新";
    [ObservableProperty] private string _stagedText = "没有已下载的新版本";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _lastCheck = "";
    [ObservableProperty] private double _updateProgress;
    [ObservableProperty] private bool _updateProgressIndeterminate;
    [ObservableProperty] private bool _showUpdateProgress;

    [ObservableProperty] private string _logPath = "";
    [ObservableProperty] private string _dataDir = "";
    [ObservableProperty] private string _configPath = "";

    // 环境独立更新
    [ObservableProperty] private string _envLocal = "—";
    [ObservableProperty] private string _envLatest = "未检测";
    [ObservableProperty] private string _envStatus = "环境与代码分开更新";
    [ObservableProperty] private string _envProgress = "";
    [ObservableProperty] private string _envHint = "";
    [ObservableProperty] private bool _envCanInstall;

    /// <summary>非 macOS（Windows）才显示「运行环境（高级）」面板：Mac 环境随包内置，无独立更新。</summary>
    public bool IsNotMac => !OperatingSystem.IsMacOS();

    [ObservableProperty] private bool _includeSecrets;
    [ObservableProperty] private bool _fixImportPaths = true;
    [ObservableProperty] private string _importSummary = "导入旧电脑的账号、下载设置与 AI 连接；导出可保存为备份。";
    [ObservableProperty] private string _importWarnings = "";
    [ObservableProperty] private string _importFileName = "尚未选择文件";
    [ObservableProperty] private string _editableDataDir = "";
    [ObservableProperty] private string _cacheDir = "";
    [ObservableProperty] private string _storageStatus = "";
    [ObservableProperty] private string _storageSizeText = "";
    [ObservableProperty] private bool _hasImportFile;
    public bool HasImportWarnings => ImportWarnings.Length > 0;
    public bool HasStorageStatus => StorageStatus.Length > 0;
    partial void OnImportWarningsChanged(string value) => OnPropertyChanged(nameof(HasImportWarnings));
    partial void OnStorageStatusChanged(string value) => OnPropertyChanged(nameof(HasStorageStatus));
    private string _importPath = "";

    /// <summary>storage.info / storage.move / storage.clearCache 的视图统一走生成的 DTO。</summary>
    private void ApplyStorage(StorageInfoResponse value)
    {
        DataDir = value.DataDir ?? "";
        EditableDataDir = DataDir;
        CacheDir = value.CacheDir ?? "";
        ConfigPath = value.ConfigPath ?? "";
        LogPath = value.LogPath ?? "";
        StorageSizeText = $"数据 {HumanSize(value.DataBytes ?? 0)} · 缓存 {HumanSize(value.CacheBytes ?? 0)}";
        CacheText = HumanSize(value.CacheBytes ?? 0);
    }

    [RelayCommand]
    private Task ChooseImportAsync() => GuardAsync(async () =>
    {
        var path = await Ui.PickFileAsync("选择工作台配置", false, null, ("配置文件", new[] { "*.json" }));
        if (string.IsNullOrWhiteSpace(path)) return;
        var preview = await Rpc.CallAsync("config.previewImport", new { path });
        _importPath = path;
        ImportFileName = System.IO.Path.GetFileName(path);
        HasImportFile = true;
        ImportSummary = $"{Int(preview, "accounts")} 个打卡账号 · {Int(preview, "keywords")} 个下载关键词"
            + (Bool(preview, "includes_secrets") ? " · 包含密码与密钥" : " · 不含密码与密钥");
        var warnings = new List<string>();
        if (Int(preview, "missing_passwords") > 0)
            warnings.Add($"{Int(preview, "missing_passwords")} 个打卡账号未附带密码，将保留本机已有密码。");
        if (preview.TryGetProperty("warnings", out var list))
            foreach (var item in list.EnumerateArray()) warnings.Add(item.GetString() ?? "");
        ImportWarnings = string.Join("\n", warnings);
        Status = "已读取配置预览，点击「导入此配置」生效";
    }, "正在读取配置…");

    [RelayCommand]
    private Task ImportConfigAsync() => GuardAsync(async () =>
    {
        if (_importPath.Length == 0) { Status = "请先选择配置文件"; return; }
        var result = await Rpc.CallAsync("config.import", new { path = _importPath, fix_paths = FixImportPaths }, 180000);
        Status = Bool(result, "schedule_ok", true)
            ? "配置已导入，原有配置已备份，其他页面会自动刷新"
            : "配置已导入，但定时任务未创建：" + Str(result, "schedule_message");
        await ReloadAsync();
    }, "正在导入配置…");

    [RelayCommand]
    private Task ExportConfigAsync() => GuardAsync(async () =>
    {
        var path = await Ui.PickFileAsync("导出工作台配置", true,
            $"大星网络工作台-配置-{DateTime.Now:yyyyMMdd-HHmm}.json", ("配置文件", new[] { "*.json" }));
        if (string.IsNullOrWhiteSpace(path)) return;
        await Rpc.CallAsync("config.export", new { path, includeSecrets = IncludeSecrets }, 60000);
        Status = "配置已导出：" + path;
    }, "正在导出配置…");

    [RelayCommand]
    private async Task ChooseDataDirAsync()
    {
        var path = await Ui.PickFolderAsync("选择新的数据目录", EditableDataDir);
        if (path is not null) EditableDataDir = path;
    }

    [RelayCommand]
    private async Task ChooseCacheDirAsync()
    {
        var path = await Ui.PickFolderAsync("选择新的缓存目录", CacheDir);
        if (path is not null) CacheDir = path;
    }

    [RelayCommand]
    private Task MoveStorageAsync() => GuardAsync(async () =>
    {
        StorageStatus = "正在迁移并校验文件…";
        var value = await Rpc.RunJobAsync("storage.move", new { data_dir = EditableDataDir, cache_dir = CacheDir },
            p => Ui.OnUi(() => StorageStatus = p.Text), null, 600000);
        ApplyStorage(RpcGenerated.Parse<StorageInfoResponse>(value) ?? new());
        StorageStatus = Str(value, "message");
        await ReloadAsync();
        Status = "存储位置已保存";
    }, "正在迁移存储…");

    [RelayCommand]
    private Task ClearManagedCacheAsync() => GuardAsync(async () =>
    {
        var value = await Rpc.CallAsync("storage.clearCache", null, 180000);
        ApplyStorage(RpcGenerated.Parse<StorageInfoResponse>(value) ?? new());
        StorageStatus = "缓存已清理，释放 " + HumanSize(Dbl(value, "freed"));
    }, "正在清理缓存…");

    private string _stagePath = "";
    private string _stagedVersion = "";
    private string _newVersion = "";
    private Rpc? _updateRpc;
    private Action<string, System.Text.Json.JsonElement>? _updateSubscription;

    public string TokenHint => TokenSet ? "已保存令牌（留空表示不修改）" : "已内置只读令牌，一般无需填写";
    public bool HasSkipped => SkippedVersion.Length > 0;

    /// <summary>空文本块在卡片里会留一行空白，用可见性把它收掉。</summary>
    public bool HasStagedText => StagedText.Length > 0;
    public bool HasProgressText => ProgressText.Length > 0;
    public bool HasEnvProgress => EnvProgress.Length > 0;

    partial void OnStagedTextChanged(string value) => OnPropertyChanged(nameof(HasStagedText));
    partial void OnProgressTextChanged(string value) => OnPropertyChanged(nameof(HasProgressText));
    partial void OnEnvProgressChanged(string value) => OnPropertyChanged(nameof(HasEnvProgress));

    partial void OnSkippedVersionChanged(string value) => OnPropertyChanged(nameof(HasSkipped));
    public bool CanInstall => _stagePath.Length > 0;

    private void SetUpdateProgress(double percent, bool indeterminate, bool visible = true)
    {
        UpdateProgress = Math.Clamp(percent, 0, 100);
        UpdateProgressIndeterminate = indeterminate;
        ShowUpdateProgress = visible;
    }

    public AboutPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "关于与更新";
        Subtitle = "配置备份、存储位置与版本更新";
        Release = new ReleasePanelViewModel(rpc);
        SubscribeUpdate(rpc);
    }

    protected override void OnRpcChanged(Rpc rpc)
    {
        Release.Rebind(rpc);
        SubscribeUpdate(rpc);
    }

    private void SubscribeUpdate(Rpc rpc)
    {
        Dispose();
        _updateRpc = rpc;
        _updateSubscription = (name, data) =>
        {
            if (!ReferenceEquals(Rpc, rpc) || Str(data, "name") != "update-download") return;
            Ui.OnUi(() =>
            {
                if (!ReferenceEquals(Rpc, rpc)) return;
                if (name == "job.progress")
                {
                    UpdateStatus = "正在下载或校验…";
                    var done = Dbl(data, "done");
                    var total = Dbl(data, "total");
                    var phase = Str(data, "phase");
                    ProgressText = total > 0 ? $"{Str(data, "text")} {done:0}/{total:0}（{Math.Clamp(done / total * 100, 0, 100):0}%）" : phase == "download" ? $"{Str(data, "text")} 已下载 {HumanSize(done)}" : Str(data, "text");
                    SetUpdateProgress(total > 0 ? done / total * 100 : 0, total <= 0);
                }
                else if (name == "job.done" && data.TryGetProperty("result", out var result)) FinishDownload(result);
                else if (name == "job.failed") FinishDownloadFailure("下载失败：" + Str(data, "message"));
                else if (name == "job.cancelled") FinishDownloadFailure("下载已取消");
            });
        };
        rpc.Event += _updateSubscription;
    }

    public override void Dispose()
    {
        if (_updateRpc is not null && _updateSubscription is not null) _updateRpc.Event -= _updateSubscription;
    }

    private void FinishDownload(System.Text.Json.JsonElement result)
    {
        _stagePath = Str(result, "stage");
        _stagedVersion = _stagePath.Length > 0 ? Str(result, "version") : "";
        if (!System.IO.File.Exists(_stagePath) && !System.IO.Directory.Exists(_stagePath)) _stagePath = "";
        if (_stagePath.Length == 0) _stagedVersion = "";
        StagedText = _stagePath.Length > 0 ? $"已下载 v{Str(result, "version")}，可以安装" : "更新包尚未就绪";
        OnPropertyChanged(nameof(CanInstall));
        UpdateStatus = _stagePath.Length > 0 ? "下载和校验完成，可以安装并重启" : "更新包尚未就绪";
        ProgressText = _stagePath.Length > 0 ? "校验完成" : "";
        SetUpdateProgress(_stagePath.Length > 0 ? 100 : 0, false, _stagePath.Length > 0);
    }

    private void FinishDownloadFailure(string message)
    {
        _stagePath = "";
        _stagedVersion = "";
        StagedText = "";
        ProgressText = "";
        UpdateStatus = message;
        OnPropertyChanged(nameof(CanInstall));
        SetUpdateProgress(0, false, false);
    }

    private async Task RestoreUpdateAsync()
    {
        try
        {
            var state = await Rpc.CallAsync("update.state");
            if (!state.TryGetProperty("download", out var download) || download.ValueKind != System.Text.Json.JsonValueKind.Object) return;
            var status = Str(download, "status");
            if (status == "done" && download.TryGetProperty("result", out var result)) FinishDownload(result);
            else if (status == "failed") FinishDownloadFailure("下载失败：" + Str(download, "error"));
            else if (status == "cancelled") FinishDownloadFailure("下载已取消");
            else if (status is "running" or "queued")
            {
                _stagePath = "";
                OnPropertyChanged(nameof(CanInstall));
                UpdateStatus = status == "queued" ? "更新任务等待执行…" : "正在下载或校验…";
                ProgressText = Str(download, "text");
                SetUpdateProgress(0, true);
            }
        }
        catch (BackendException e) when (e.Code == "unknown_method") { }
    }

    /// <summary>「提交发布」页签（开发机上的打包与上传）。</summary>
    public ReleasePanelViewModel Release { get; }
    [ObservableProperty] private bool _hasBusinessPlugin=true;
    [ObservableProperty] private bool _hasReleasePlugin=true;
    [ObservableProperty] private bool _hasLibraryPlugin=true;
    [ObservableProperty] private int _settingsIndex;
    partial void OnHasReleasePluginChanged(bool value){if(!value&&SettingsIndex==5)SettingsIndex=0;}
    partial void OnHasBusinessPluginChanged(bool value){if(!value&&SettingsIndex==4)SettingsIndex=0;}

    protected override async Task LoadCoreAsync()
    {
        Apply(await Rpc.UpdateInfoAsync(20000));
        await RestoreUpdateAsync();
        ApplyStorage(await Rpc.StorageInfoAsync());
        if(HasBusinessPlugin) await LoadBusinessAsync();
        try { ApplyEnv(await Rpc.UpdateEnvInfoAsync(20000)); }
        catch { /* 老内核没有环境接口：保持默认展示，不影响代码更新 */ }
        try { if(HasReleasePlugin) await Release.EnsureLoadedAsync(Rpc); }
        catch { /* 发版面板是开发工具，读不到不影响设置页本身 */ }
        LoadMenuSettings();
    }

    /// <summary>update.envInfo 的视图；缺字段按空值处理，和原来的 Str/Bool/Dbl 容错一致。</summary>
    private void ApplyEnv(UpdateEnvInfoResponse res)
    {
        var local = res.Local ?? "";
        EnvLocal = string.IsNullOrEmpty(local) ? "未知（老安装）" : local;
        var require = res.Required ?? "";
        EnvHint = string.IsNullOrEmpty(require) ? ""
            : $"当前代码要求环境 {require}；环境包较大，只有依赖有更新时才需要重装。";
        var cache = res.Cache;
        if (cache is not null)
        {
            var ver = cache.Version ?? "";
            var newer = cache.Newer ?? false;
            if (!string.IsNullOrEmpty(ver))
            {
                EnvLatest = ver + (newer ? "（有更新）" : "（已是最新）");
                EnvStatus = newer ? $"发现新环境 {ver}" : $"环境已是最新 {ver}";
                EnvCanInstall = newer || !string.IsNullOrEmpty(cache.Staged ?? "");
                var size = cache.Size ?? 0;
                if (size > 0) EnvHint = $"新环境包约 {HumanSize(size)}；{EnvHint}";
            }
        }
    }

    /// <summary>update.info / update.save 的视图；字段缺失时用 ? 默认值保持原容错语义。</summary>
    private void Apply(UpdateInfoResponse res)
    {
        Version = "v" + (res.Version ?? "");
        Build = res.Build ?? "";
        Describe = res.Describe ?? "";
        Frozen = res.Frozen ?? false;
        InstallDir = res.InstallDir ?? "";
        ReleaseUrl = res.ReleaseUrl ?? "";
        Repo = res.Repo ?? "";
        TokenSet = res.TokenSet ?? false;
        Token = "";
        OnPropertyChanged(nameof(TokenHint));
        AutoCheck = res.AutoCheck ?? true;
        SkippedVersion = res.SkippedVersion ?? "";
        CacheText = HumanSize(res.CacheBytes ?? 0);
        LogPath = res.LogPath ?? "";
        DataDir = res.DataDir ?? "";
        ConfigPath = res.ConfigPath ?? "";

        var staged = res.Staged;
        _stagePath = staged?.Path ?? "";
        _stagedVersion = _stagePath.Length > 0 ? staged?.Version ?? "" : "";
        if (_stagePath.Length > 0 && !System.IO.File.Exists(_stagePath) && !System.IO.Directory.Exists(_stagePath))
        {
            _stagePath = "";
            _stagedVersion = "";
        }
        StagedText = _stagePath.Length > 0
            ? $"已下载 v{staged?.Version ?? ""}，可以安装"
            : "没有已下载的新版本";
        if (_stagePath.Length > 0)
        {
            if (ProgressText.Length == 0) ProgressText = "校验完成";
            SetUpdateProgress(100, false);
        }
        else
        {
            SetUpdateProgress(0, false, false);
        }
        OnPropertyChanged(nameof(CanInstall));
    }

    // 更新三步的 RPC 入口：抽成 virtual 便于界面回归测试用假数据验证顺序与状态流转。
    protected virtual Task<System.Text.Json.JsonElement> RunUpdateCheckJobAsync(bool force, Action<JobProgress>? onProgress, int timeoutMs)
        => Rpc.RunJobAsync("update.check", new { force }, onProgress, null, timeoutMs);

    protected virtual Task<System.Text.Json.JsonElement> RunUpdateDownloadJobAsync(Action<JobProgress>? onProgress, int timeoutMs)
        => Rpc.RunJobAsync("update.download", null, onProgress, null, timeoutMs);

    protected virtual Task RunUpdateInstallAsync(string stage)
        => Rpc.CallAsync("update.install", new { stage }, 60000);

    private static string HumanSize(double bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB" };
        var i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return $"{bytes:0.#} {units[i]}";
    }

    /// <summary>
    /// 启动时的静默检查：不弹窗，只把结果写到页面上（状态栏由主窗口接管）。
    /// 返回新版本号；已是最新或失败返回空串。尊重「跳过此版本」。
    /// </summary>
    public async Task<string> SilentCheckAsync()
    {
        try
        {
            // 先把设置读回来：AutoCheck 只有 update.info 里才有，不读就不知道用户关没关
            Apply(await Rpc.UpdateInfoAsync(20000));
            if (!AutoCheck) return "";
            var res = await Rpc.RunJobAsync("update.check", new { force = false }, null, null, 60000);
            if (Bool(res, "newer") && !Bool(res, "skipped"))
            {
                _newVersion = Str(res, "version");
                UpdateStatus = $"发现新版本 v{_newVersion}（当前 v{Str(res, "current")}）";
                LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（发现 v{_newVersion}）";
                OnPropertyChanged(nameof(CanInstall));
                return _newVersion;
            }
            _newVersion = "";
            UpdateStatus = Str(res, "message", "已是最新版本");
            LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（已是最新版本）";
            return "";
        }
        catch (Exception e)
        {
            UpdateStatus = "自动检查失败：" + e.Message;
            LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（失败）";
            return "";
        }
    }

    [RelayCommand]
    private async Task OpenInstallDirAsync()
    {
        if (InstallDir.Length == 0) return;
        try
        {
            await Rpc.CallAsync("sys.openPath", new { path = InstallDir }, 15000);
        }
        catch (Exception e)
        {
            await Ui.InfoAsync("打不开安装目录", e.Message);
        }
    }

    [RelayCommand]
    private Task SaveAsync() => GuardAsync(async () =>
    {
        var res = await Rpc.CallAsync("update.save", new
        {
            repo = Repo.Trim(),
            token = Token,
            auto_check = AutoCheck,
        }, 30000);
        Apply(RpcGenerated.Parse<UpdateInfoResponse>(res) ?? new());
        Status = "更新设置已保存";
    }, "正在保存…");

    [RelayCommand]
    private Task CheckAsync() => GuardAsync(async () =>
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        UpdateStatus = "正在检查更新…";
        ProgressText = "";
        LastCheck = "上次检查：正在检查…";
        SetUpdateProgress(0, true);

        // 网络慢的时候得让用户看见「还在动」，否则一秒都没变化的界面就像死掉了
        var ticker = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        ticker.Tick += (_, _) =>
        {
            var s = (int)sw.Elapsed.TotalSeconds;
            if (s >= 3) UpdateStatus = $"正在检查更新…（已等待 {s} 秒）";
        };
        ticker.Start();
        try
        {
            var res = await RunUpdateCheckJobAsync(true,
                p => Ui.OnUi(() =>
                {
                    if (!string.IsNullOrEmpty(p.Text)) ProgressText = p.Text;
                }), 90000);

            // 弹窗期间事件循环还在跑，计时器必须停掉，否则它会把结果文字又刷回
            // 「正在检查更新…（已等待 N 秒）」
            ticker.Stop();
            var elapsed = sw.Elapsed.TotalSeconds;
            if (Bool(res, "newer"))
            {
                _newVersion = Str(res, "version");
                UpdateStatus = $"发现新版本 v{_newVersion}（当前 v{Str(res, "current")}）";
                LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（发现 v{_newVersion}）";
                var notes = Str(res, "notes");
                var size = HumanSize(Dbl(res, "size"));
                ProgressText = size;
                if (_stagePath.Length == 0) SetUpdateProgress(0, false, false);
                await Ui.UpdateAvailableAsync(_newVersion, Str(res, "current"), size,
                    notes.Length > 4000 ? notes[..4000] + "…" : notes);
            }
            else
            {
                _newVersion = "";
                var ver = Str(res, "version", Version.TrimStart('v', 'V'));
                var msg = Str(res, "message", $"已是最新版本 v{ver}");
                UpdateStatus = msg;
                ProgressText = $"检查用时 {elapsed:0.0} 秒";
                LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（已是最新版本）";
                if (_stagePath.Length == 0) SetUpdateProgress(0, false, false);
                // 没有新版本时以前什么都不弹，用户以为按钮没反应——这里必须给个明确回复
                await Ui.InfoAsync("检查更新", $"{msg}。\n检查用时 {elapsed:0.0} 秒。");
            }
        }
        finally
        {
            ticker.Stop();
            if (UpdateStatus.StartsWith("正在检查更新")) UpdateStatus = "检查未完成，请重试";
            if (UpdateProgressIndeterminate) SetUpdateProgress(_stagePath.Length > 0 ? 100 : 0, false, _stagePath.Length > 0);
        }
    }, "正在检查更新…");

    /// <summary>一键更新：检查 → 下载并校验 → 安装并重启；任何一步失败即停，已完成的步骤状态保留。</summary>
    [RelayCommand]
    private Task OneClickUpdateAsync() => GuardAsync(async () =>
    {
        // 1/3 检查更新（强制执行，不受「跳过此版本」影响）
        var sw = System.Diagnostics.Stopwatch.StartNew();
        UpdateStatus = "一键更新 1/3：正在检查更新…";
        ProgressText = "";
        LastCheck = "上次检查：正在检查…";
        SetUpdateProgress(0, true);
        var ticker = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        ticker.Tick += (_, _) =>
        {
            var s = (int)sw.Elapsed.TotalSeconds;
            if (s >= 3 && UpdateStatus.StartsWith("一键更新 1/3")) UpdateStatus = $"一键更新 1/3：正在检查更新…（已等待 {s} 秒）";
        };
        ticker.Start();
        System.Text.Json.JsonElement check;
        try
        {
            check = await RunUpdateCheckJobAsync(true,
                p => Ui.OnUi(() =>
                {
                    if (!string.IsNullOrEmpty(p.Text)) ProgressText = p.Text;
                }), 90000);
        }
        catch (Exception e)
        {
            UpdateStatus = "检查失败：" + e.Message;
            SetUpdateProgress(_stagePath.Length > 0 ? 100 : 0, false, _stagePath.Length > 0);
            throw;
        }
        finally
        {
            ticker.Stop();
        }
        var elapsed = sw.Elapsed.TotalSeconds;
        if (!Bool(check, "newer"))
        {
            _newVersion = "";
            var ver = Str(check, "version", Version.TrimStart('v', 'V'));
            var msg = Str(check, "message", $"已是最新版本 v{ver}");
            UpdateStatus = msg;
            ProgressText = $"检查用时 {elapsed:0.0} 秒";
            LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（已是最新版本）";
            SetUpdateProgress(_stagePath.Length > 0 ? 100 : 0, false, _stagePath.Length > 0);
            await Ui.InfoAsync("一键更新", $"{msg}。\n检查用时 {elapsed:0.0} 秒，无需下载或安装。");
            return;
        }

        _newVersion = Str(check, "version");
        var current = Str(check, "current");
        UpdateStatus = $"发现新版本 v{_newVersion}（当前 v{current}）";
        LastCheck = $"上次检查：{DateTime.Now:HH:mm:ss}（发现 v{_newVersion}）";
        ProgressText = HumanSize(Dbl(check, "size"));
        OnPropertyChanged(nameof(CanInstall));

        // 2/3 下载并校验；如果本地已经缓存了同版本更新包就跳过下载
        if (_stagePath.Length == 0 || _stagedVersion != _newVersion)
        {
            _stagePath = "";
            _stagedVersion = "";
            OnPropertyChanged(nameof(CanInstall));
            StagedText = "";
            UpdateStatus = $"一键更新 2/3：正在下载 v{_newVersion}…";
            ProgressText = "正在连接下载源…";
            SetUpdateProgress(0, true);
            try
            {
                var res = await RunUpdateDownloadJobAsync(
                    p => Ui.OnUi(() =>
                    {
                        ProgressText = p.HasTotal
                            ? $"{p.Text} {p.Done:0}/{p.Total:0}（{p.Percent:0}%）"
                            : p.Phase == "download" ? $"{p.Text} 已下载 {HumanSize(p.Done)}" : p.Text;
                        SetUpdateProgress(p.HasTotal ? p.Percent : 0, !p.HasTotal);
                    }), 3600000);
                FinishDownload(res);
                CacheText = HumanSize(Dbl(res, "cache_bytes"));
                if (_stagePath.Length == 0) throw new InvalidOperationException("更新包尚未就绪");
            }
            catch (Exception e)
            {
                FinishDownloadFailure(e is OperationCanceledException or BackendException { Code: "cancelled" }
                    ? "下载已取消" : "下载失败：" + e.Message);
                throw;
            }
        }
        else
        {
            ProgressText = "更新包已下载并校验完成";
            SetUpdateProgress(100, false);
        }

        // 3/3 安装并重启（一键流程不再弹确认框）
        UpdateStatus = $"一键更新 3/3：正在安装 v{_newVersion} 并重启…";
        ProgressText = "正在准备安装，替换期间会显示安装状态栏…";
        SetUpdateProgress(0, true);
        try
        {
            await RunUpdateInstallAsync(_stagePath);
            UpdateStatus = "已启动替换脚本，程序即将退出，完成后会自动重启";
            ProgressText = "正在替换文件，完成后会自动重启";
        }
        catch (Exception e)
        {
            UpdateStatus = "安装失败：" + e.Message;
            SetUpdateProgress(100, false);
            throw;
        }
    }, "正在一键更新…");

    [RelayCommand]
    private Task DownloadAsync() => GuardAsync(async () =>
    {
        if (_newVersion.Length == 0)
        {
            await Ui.InfoAsync("提示", "先点「检查更新」，确认有新版本再下载");
            return;
        }
        _stagePath = "";
        _stagedVersion = "";
        OnPropertyChanged(nameof(CanInstall));
        StagedText = "";
        UpdateStatus = "正在下载…";
        ProgressText = "正在连接下载源…";
        SetUpdateProgress(0, true);
        try
        {
            var res = await RunUpdateDownloadJobAsync(
                p => Ui.OnUi(() =>
                {
                    ProgressText = p.HasTotal
                        ? $"{p.Text} {p.Done:0}/{p.Total:0}（{p.Percent:0}%）"
                        : p.Phase == "download" ? $"{p.Text} 已下载 {HumanSize(p.Done)}" : p.Text;
                    SetUpdateProgress(p.HasTotal ? p.Percent : 0, !p.HasTotal);
                }), 3600000);

            FinishDownload(res);
            CacheText = HumanSize(Dbl(res, "cache_bytes"));
        }
        catch (Exception e)
        {
            FinishDownloadFailure(e is OperationCanceledException or BackendException { Code: "cancelled" }
                ? "下载已取消" : "下载失败：" + e.Message);
            throw;
        }
    }, "正在下载…");

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (Busy) return;
        if (_stagePath.Length == 0)
        {
            await Ui.InfoAsync("提示", "先下载更新，再安装");
            return;
        }
        if (!await Ui.ConfirmAsync("安装更新", "安装后程序会退出并自动替换文件，是否继续？", "开始安装"))
            return;
        await GuardAsync(async () =>
        {
            try
            {
                UpdateStatus = "正在安装更新…";
                ProgressText = "正在准备安装，替换期间会显示安装状态栏…";
                SetUpdateProgress(0, true);
                await RunUpdateInstallAsync(_stagePath);
                UpdateStatus = "已启动替换脚本，程序即将退出";
                ProgressText = "正在替换文件，完成后会自动重启";
            }
            catch
            {
                SetUpdateProgress(0, false, false);
                throw;
            }
        }, "正在安装…");
    }

    [RelayCommand]
    private Task SkipAsync() => GuardAsync(async () =>
    {
        if (_newVersion.Length == 0)
        {
            await Ui.InfoAsync("提示", "先检查更新，确认要跳过哪个版本");
            return;
        }
        await Rpc.CallAsync("update.skip", new { version = _newVersion }, 20000);
        SkippedVersion = _newVersion;
        UpdateStatus = $"已跳过 v{_newVersion}";
    }, "正在处理…");

    [RelayCommand]
    private Task ClearCacheAsync() => GuardAsync(async () =>
    {
        if (!await Ui.ConfirmAsync("清理下载缓存", "删除已下载的更新包（不影响已安装的程序），继续？", "清理"))
            return;
        var res = await Rpc.CallAsync("update.clearCache", null, 120000);
        CacheText = HumanSize(Dbl(res, "cache_bytes"));
        UpdateStatus = $"缓存已清理，释放 {HumanSize(Dbl(res, "freed"))}";
    }, "正在清理…");

    [RelayCommand]
    private async Task OpenReleaseAsync()
    {
        try { await Rpc.CallAsync("update.openRelease", null, 15000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task OpenTokenPageAsync()
    {
        try { await Rpc.CallAsync("update.openTokenPage", null, 15000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task OpenPathAsync(string? which)
    {
        var path = which switch
        {
            "log" => LogPath,
            "config" => ConfigPath,
            _ => DataDir,
        };
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var dir = System.IO.Path.HasExtension(path) ? System.IO.Path.GetDirectoryName(path)! : path;
            await Rpc.CallAsync("sys.openPath", new { path = dir }, 15000);
        }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task RefreshAsync() => await ReloadAsync();

    [RelayCommand]
    private Task EnvCheckAsync() => GuardAsync(async () =>
    {
        EnvStatus = "正在检测环境…";
        EnvProgress = "";
        var res = await Rpc.RunJobAsync("update.envCheck", new { force = true },
            p => Ui.OnUi(() => { if (!string.IsNullOrEmpty(p.Text)) EnvProgress = p.Text; }),
            null, 90000);
        ApplyEnv(await Rpc.UpdateEnvInfoAsync(20000));
        var newer = Bool(res, "newer");
        EnvLatest = Str(res, "version") + (newer ? "（有更新）" : "（已是最新）");
        EnvStatus = Str(res, "message", EnvStatus);
        EnvCanInstall = newer || !string.IsNullOrEmpty(Str(res, "staged"));
        var size = Dbl(res, "size");
        if (size > 0) EnvProgress = $"环境包大小约 {HumanSize(size)}";
        await Ui.InfoAsync("检测环境更新",
            $"{EnvStatus}\n本机：{Str(res, "local", EnvLocal)}\n" +
            (size > 0 ? $"新环境包约 {HumanSize(size)}\n" : ""));
    }, "正在检测环境…");

    [RelayCommand]
    private Task EnvInstallAsync() => GuardAsync(async () =>
    {
        if (!await Ui.ConfirmAsync("安装环境更新",
            "将下载最新环境包并替换运行环境，程序会退出并自动重启（代码不变）。是否继续？",
            "开始更新"))
            return;
        EnvStatus = "正在下载环境包…";
        EnvProgress = "准备下载…";
        // 下载 → 安装两步：下载是 job，安装会触发重启
        var dl = await Rpc.RunJobAsync("update.envDownload", null,
            p => Ui.OnUi(() =>
            {
                EnvProgress = p.HasTotal
                    ? $"{p.Text} {p.Done:0}/{p.Total:0}（{p.Percent:0}%）"
                    : p.Text;
            }), null, 3600000);
        EnvStatus = "环境包已就绪，正在替换…";
        await Rpc.CallAsync("update.envInstall", new { stage = Str(dl, "stage") }, 60000);
        EnvStatus = "已启动环境替换，程序即将重启";
        EnvProgress = "";
    }, "正在更新环境…");

    /// <summary>跳到「开发文档」页。用消息而非直接引用主窗口，页面之间保持解耦。</summary>
    [RelayCommand]
    private void OpenDocs()
    {
        PageNav.Go("docs");
    }
}
