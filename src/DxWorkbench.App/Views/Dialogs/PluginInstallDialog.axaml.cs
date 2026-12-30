using DxWorkbench.App.Services;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DxWorkbench.App.Views.Dialogs;

/// <summary>安装向导展示所需的插件摘要信息。</summary>
public sealed record PluginInstallInfo(
    string Name,
    string Id,
    string Version,
    string Author,
    string Description,
    string Source,
    string Category,
    string Action,
    string Summary,
    string Digest,
    bool RestartRequired = false,
    bool LocalNative = false,
    bool RequiresApiKey = false,
    bool HasApiKey = false)
{
    public bool IsNative => Action == "native";

    public string MetaText => $"{Source} · v{Version} · {Category}";

    public string PermissionText => LocalNative
        ? "原生插件，权限与工作台相同"
        : IsNative
            ? "官方原生功能，权限与工作台相同"
            : Action switch
            {
                "text.check" or "text.count" => "仅处理你主动输入或粘贴的文本",
                "images.inspect" => "只读所选图片的文件名和尺寸",
                "form.calculate" => "仅处理表单输入与本地计算",
                "numbers.input" => "仅处理录入的本地数字和业务数据",
                _ => "仅执行清单声明的受限动作",
            };

    public string BenefitText => IsNative
        ? "安装后将在工作区和插件市场出现入口，可固定到侧栏或设为默认启动页。"
        : "安装后将在工作区和插件市场出现入口，可随时停用或卸载，使用记录保存在本机。";

    public string NoteText => LocalNative
        ? "本地原生插件拥有与工作台相同的权限，请确认代码来源可信；安装后需重启工作台生效。"
        : IsNative
            ? "官方原生模块，拥有与工作台相同的权限；卸载会移除入口和授权，业务数据与设置保留。"
            : "插件不能自行联网，也不能访问未授权的文件或系统资源；卸载会移除入口和授权，业务数据保留。";
}

/// <summary>AI 安装向导第 2 步的模型候选与默认值。</summary>
public sealed record PluginAiModels(
    IReadOnlyList<string> Text,
    IReadOnlyList<string> Image,
    IReadOnlyList<string> Video,
    string? DefaultText = null,
    string? DefaultImage = null,
    string? DefaultVideo = null,
    string? Warning = null);

/// <summary>AI 安装向导第 2 步选出的默认模型。</summary>
public sealed record PluginAiSelection(string TextModel, string ImageModel, string VideoModel);

/// <summary>
/// 插件安装向导：第 1 步注册并配置 API Key（需要 Key 的插件）/ 了解插件，
/// 第 2 步为 AI 应用选择默认模型（其他插件核对来源与权限），第 3 步执行安装并反馈结果。
/// </summary>
public partial class PluginInstallDialog : Window
{
    public const string RegisterUrl = "https://best.lk888.ai";
    public const string KeyPageUrl = "https://best.lk888.ai/api/console/keys";

    private PluginInstallInfo? _info;
    private Func<string?, PluginAiSelection?, Task>? _install;
    private Func<string?, Task<PluginAiModels>>? _loadModels;
    private string? _apiKey;
    private bool _busy;
    private bool _modelsLoading;
    private string? _modelsKey;
    private string? _modelError;
    private string? _modelsWarning;
    private PluginAiModels? _models;
    private int _modelLoadSeq;

    public int Step { get; private set; } = 1;
    public bool Installed { get; private set; }
    public string? ErrorMessage { get; private set; }
    internal Task? ModelsLoadTask { get; private set; }

    public PluginInstallDialog()
    {
        InitializeComponent();
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Closed += (_, _) => _modelLoadSeq++;
    }

    public void Configure(
        PluginInstallInfo info,
        Func<string?, PluginAiSelection?, Task> install,
        Func<string?, Task<PluginAiModels>>? loadModels = null)
    {
        _info = info ?? throw new ArgumentNullException(nameof(info));
        _install = install ?? throw new ArgumentNullException(nameof(install));
        _loadModels = loadModels;
        _apiKey = null;
        _models = null;
        _modelsKey = null;
        _modelError = null;
        _modelsWarning = null;
        _modelsLoading = false;
        _modelLoadSeq++;
        ModelsLoadTask = null;
        Title = UiLanguage.T("安装插件");
        IntroName.Text = UiLanguage.T(info.Name);
        IntroMeta.Text = UiLanguage.T(info.MetaText);
        IntroDescription.Text = UiLanguage.T(string.IsNullOrWhiteSpace(info.Description) ? "暂无描述" : info.Description);
        IntroBenefit.Text = UiLanguage.T(info.BenefitText);
        IntroNote.Text = UiLanguage.T(info.NoteText);
        ApiKeyName.Text = UiLanguage.T(info.Name);
        ApiKeyMeta.Text = UiLanguage.T(info.MetaText);
        ApiKeyDescription.Text = UiLanguage.T(string.IsNullOrWhiteSpace(info.Description) ? "暂无描述" : info.Description);
        ApiKeyInput.Text = "";
        ApiKeyError.IsVisible = false;
        ApiKeyHint.Text = UiLanguage.T(info.HasApiKey
            ? "已检测到本机保存的 API Key，可直接下一步；填写新 Key 会覆盖原来的 Key。"
            : "注册后在控制台创建 API Key，复制并粘贴到这里。");
        ModelsName.Text = UiLanguage.T(info.Name);
        ModelsMeta.Text = UiLanguage.T(info.MetaText);
        ResetModelBoxes();
        ConfirmName.Text = UiLanguage.T(info.Name);
        ConfirmVersion.Text = "v" + info.Version;
        ConfirmSource.Text = UiLanguage.T(info.Source);
        ConfirmPermission.Text = UiLanguage.T(info.PermissionText);
        ConfirmSummary.Text = UiLanguage.T(string.IsNullOrWhiteSpace(info.Summary) ? info.Description : info.Summary);
        ConfirmNote.Text = info.RequiresApiKey
            ? (UiLanguage.Instance.English ? "Your API key will be saved for AI tools.\n" : "安装时会先保存 API Key 并自动配置到「AI 应用」。\n") + UiLanguage.T(info.NoteText)
            : UiLanguage.T(info.NoteText);
        DoneTitle.Text = UiLanguage.Instance.English ? $"{UiLanguage.T(info.Name)} installed" : $"「{info.Name}」已安装";
        DoneText.Text = UiLanguage.T(info.RestartRequired ? "安装完成，请重启工作台后生效。" : "插件已启用，可在工作区或插件市场打开。");
        ShowStep();
    }

    private void ShowStep()
    {
        var info = _info;
        if (info is null) return;
        var failed = Step == 3 && !Installed && !string.IsNullOrEmpty(ErrorMessage);
        var apiStep = Step == 1 && info.RequiresApiKey;
        var modelStep = Step == 2 && info.RequiresApiKey;
        HeaderText.Text = UiLanguage.T(apiStep ? "注册并填写 API Key" : modelStep ? "选择默认模型" : Step switch
        {
            1 => "安装插件",
            2 => "确认安装",
            _ => Installed ? "安装完成" : failed ? "安装失败" : "正在安装",
        });
        SubtitleText.Text = UiLanguage.T(apiStep ? "第 1 步，共 3 步 · 注册账号并填写 API Key" : modelStep ? "第 2 步，共 3 步 · 选择文本、图片、视频默认模型" : Step switch
        {
            1 => "第 1 步，共 3 步 · 了解插件功能与权限",
            2 => "第 2 步，共 3 步 · 核对安装说明后开始",
            _ => Installed ? "第 3 步，共 3 步 · 安装完成" : failed ? "第 3 步，共 3 步 · 可返回检查或重试" : "第 3 步，共 3 步 · 正在处理",
        });
        StepBadgeText.Text = UiLanguage.Instance.English ? $"Step {Step} / 3" : $"步骤 {Step} / 3";
        IntroPanel.IsVisible = Step == 1 && !info.RequiresApiKey;
        ApiKeyPanel.IsVisible = apiStep;
        ModelsPanel.IsVisible = modelStep;
        ConfirmPanel.IsVisible = Step == 2 && !info.RequiresApiKey;
        ProgressPanel.IsVisible = Step == 3 && !Installed;
        DonePanel.IsVisible = Installed;

        var loading = modelStep && _modelsLoading;
        var error = modelStep && !_modelsLoading && !string.IsNullOrEmpty(_modelError);
        var hasModels = modelStep && !_modelsLoading && !error && _models is not null;
        ModelsLoadingBox.IsVisible = loading;
        ModelsErrorBox.IsVisible = error;
        ModelsErrorText.Text = _modelError ?? "";
        ReloadModelsButton.IsEnabled = !_modelsLoading && !_busy;
        ModelsWarningBox.IsVisible = hasModels && !string.IsNullOrWhiteSpace(_modelsWarning);
        ModelsWarningText.Text = _modelsWarning ?? "";
        ModelsGrid.IsVisible = hasModels;
        ModelsGrid.IsEnabled = hasModels && !_busy && !_modelsLoading;

        ProgressText.IsVisible = !failed;
        ProgressText.Text = UiLanguage.T("正在核验并安装插件，请稍候…");
        InstallProgress.IsVisible = !failed;
        ErrorBox.IsVisible = failed;
        ErrorText.Text = ErrorMessage ?? "";
        CancelButton.IsVisible = !Installed && !(Step == 3 && !failed);
        CancelButton.Content = UiLanguage.T(Step == 3 ? "关闭" : "取消");
        CancelButton.IsEnabled = !_busy;
        BackButton.IsVisible = Step == 2 || (failed && !_busy);
        BackButton.Content = UiLanguage.T(Step == 2 ? "上一步" : "返回");
        BackButton.IsEnabled = !_busy;
        NextButton.IsVisible = !(Step == 3 && !Installed && !failed);
        NextButton.Content = UiLanguage.T(Step switch
        {
            1 => "下一步",
            2 => "开始安装",
            _ => Installed ? "完成" : "重试",
        });
        UpdateNextButton();
        StepBar1.Opacity = 1;
        StepBar2.Opacity = Step >= 2 ? 1 : 0.25;
        StepBar3.Opacity = Step >= 3 ? 1 : 0.25;
    }

    private void UpdateNextButton()
    {
        if (NextButton is null) return;
        var enabled = !_busy;
        if (Step == 1 && _info?.RequiresApiKey == true) enabled &= CanProceedWithApiKey();
        if (Step == 2 && _info?.RequiresApiKey == true) enabled &= CanInstallModels();
        NextButton.IsEnabled = enabled;
    }

    private bool CanProceedWithApiKey()
        => !string.IsNullOrWhiteSpace(ApiKeyInput.Text) || _info?.HasApiKey == true;

    private bool CanInstallModels()
        => _models is not null && !_modelsLoading && string.IsNullOrEmpty(_modelError) && BuildSelection() is not null;

    private PluginAiSelection? BuildSelection()
    {
        var text = TextModelBox.SelectedItem as string;
        var image = ImageModelBox.SelectedItem as string;
        var video = VideoModelBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(image) || string.IsNullOrWhiteSpace(video))
            return null;
        return new PluginAiSelection(text, image, video);
    }

    internal Task LoadModelsAsync()
    {
        _modelsKey = _apiKey;
        _models = null;
        _modelError = null;
        _modelsWarning = null;
        _modelsLoading = true;
        ResetModelBoxes();
        var seq = ++_modelLoadSeq;
        ShowStep();
        ModelsLoadTask = LoadModelsCoreAsync(seq, _apiKey);
        return ModelsLoadTask;
    }

    private async Task LoadModelsCoreAsync(int seq, string? key)
    {
        try
        {
            if (_loadModels is null) throw new InvalidOperationException("未配置模型列表服务。");
            var loaded = await _loadModels(key);
            if (seq != _modelLoadSeq) return;
            _models = loaded;
            _modelsWarning = loaded.Warning;
            PopulateModelBoxes(loaded);
        }
        catch (Exception ex)
        {
            if (seq != _modelLoadSeq) return;
            _models = null;
            _modelError = ex.Message;
        }
        finally
        {
            if (seq == _modelLoadSeq)
            {
                _modelsLoading = false;
                ShowStep();
            }
        }
    }

    private void PopulateModelBoxes(PluginAiModels models)
    {
        TextModelBox.ItemsSource = models.Text;
        ImageModelBox.ItemsSource = models.Image;
        VideoModelBox.ItemsSource = models.Video;
        SelectModel(TextModelBox, models.Text, models.DefaultText);
        SelectModel(ImageModelBox, models.Image, models.DefaultImage);
        SelectModel(VideoModelBox, models.Video, models.DefaultVideo);
    }

    private static void SelectModel(ComboBox box, IReadOnlyList<string> options, string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && options.Contains(preferred))
        {
            box.SelectedItem = preferred;
            return;
        }
        box.SelectedItem = options.Count > 0 ? options[0] : null;
    }

    private void ResetModelBoxes()
    {
        TextModelBox.ItemsSource = null;
        ImageModelBox.ItemsSource = null;
        VideoModelBox.ItemsSource = null;
        TextModelBox.SelectedItem = null;
        ImageModelBox.SelectedItem = null;
        VideoModelBox.SelectedItem = null;
    }

    private void OnApiKeyChanged(object? sender, TextChangedEventArgs e)
    {
        _apiKey = ApiKeyInput.Text?.Trim();
        if (ApiKeyError is not null && _apiKey is { Length: > 0 })
            ApiKeyError.IsVisible = false;
        UpdateNextButton();
    }

    private void OnModelSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Step == 2 && _info?.RequiresApiKey == true) UpdateNextButton();
    }

    internal void GoNext()
    {
        if (Step == 1)
        {
            if (_info?.RequiresApiKey == true)
            {
                var key = (ApiKeyInput.Text ?? "").Trim();
                if (key.Length == 0 && !_info.HasApiKey)
                {
                    ApiKeyError.IsVisible = true;
                    NextButton.IsEnabled = false;
                    return;
                }
                var changed = _modelsKey != key;
                _apiKey = key;
                Step = 2;
                if (changed || (_models is null && !_modelsLoading))
                    _ = LoadModelsAsync();
                else
                    ShowStep();
                return;
            }
            Step = 2;
            ShowStep();
            return;
        }
        if (Step == 2)
        {
            if (_info?.RequiresApiKey == true && !CanInstallModels()) return;
            _ = InstallAsync();
            return;
        }
        if (Installed)
        {
            Close(true);
            return;
        }
        if (!_busy) _ = InstallAsync();
    }

    internal void GoBack()
    {
        if (_busy || Installed) return;
        if (Step == 2)
        {
            _modelLoadSeq++;
            _modelsLoading = false;
            Step = 1;
            ShowStep();
        }
        else if (Step == 3)
        {
            ErrorMessage = null;
            Step = 2;
            ShowStep();
        }
    }

    internal async Task InstallAsync()
    {
        if (_busy || _install is null || _info is null || Step == 1) return;
        PluginAiSelection? selection = null;
        if (_info.RequiresApiKey)
        {
            if (_models is null || _modelsLoading || !string.IsNullOrEmpty(_modelError)) return;
            selection = BuildSelection();
            if (selection is null) return;
        }
        _busy = true;
        Installed = false;
        ErrorMessage = null;
        Step = 3;
        ShowStep();
        try
        {
            await _install(_apiKey, selection);
            Installed = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            _busy = false;
            ShowStep();
        }
    }

    private void OnNext(object? sender, RoutedEventArgs e) => GoNext();
    private void OnBack(object? sender, RoutedEventArgs e) => GoBack();
    private void OnRegister(object? sender, RoutedEventArgs e) => OpenUrl(RegisterUrl);
    private void OnOpenKeyPage(object? sender, RoutedEventArgs e) => OpenUrl(KeyPageUrl);
    private void OnReloadModels(object? sender, RoutedEventArgs e)
    {
        if (_modelsLoading || _busy) return;
        _ = LoadModelsAsync();
    }
    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            ApiKeyError.Text = $"无法打开浏览器，请手动访问：{url}";
            ApiKeyError.IsVisible = true;
        }
    }
    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        if (!_busy) Close(false);
    }
}