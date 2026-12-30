using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxWorkbench.App.ViewModels;

public partial class ChatMessage : ObservableObject
{
    [ObservableProperty] private string _text = "";
    public bool IsUser { get; init; }
    public bool IsAssistant => !IsUser;
    public string Who => IsUser ? "我" : "AI";
}

public partial class MediaFile : ObservableObject
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Dir => System.IO.Path.GetDirectoryName(Path) ?? "";
}

/// <summary>提示词模板里的一个输入变量。</summary>
public sealed partial class PromptVariableVm : ObservableObject
{
    public PromptVariableVm(string name, string label, string value, bool required)
    {
        Name = name;
        Label = label;
        Required = required;
        _value = value;
    }

    public string Name { get; }
    public string Label { get; }
    public bool Required { get; }
    public string LabelDisplay => Required ? Label + " *" : Label;
    public string Watermark => Required ? $"请输入{Label}" : $"{Label}（可选）";

    [ObservableProperty] private string _value;
}

/// <summary>模板编辑器里的一个变量行；跟运行时的 PromptVariableVm 分开，编辑不影响已选模板的输入值。</summary>
public sealed partial class PromptTemplateVariableEditVm : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _default = "";
    [ObservableProperty] private bool _required;
}

/// <summary>ai.prompt.list 返回的一条模板摘要。</summary>
public sealed class PromptTemplateVm
{
    public PromptTemplateVm(string id, string name, string description, string kind, string model,
        IReadOnlyList<PromptVariableVm> variables)
    {
        Id = id;
        Name = name;
        Description = description;
        Kind = kind;
        Model = model;
        Variables = variables;
    }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public string Kind { get; }
    public string Model { get; }
    public IReadOnlyList<PromptVariableVm> Variables { get; }

    public string KindLabel => Kind switch
    {
        "chat" => "对话",
        "image" => "图片",
        "video" => "视频",
        "audio" => "语音",
        _ => Kind,
    };

    public string ModelLabel => string.IsNullOrWhiteSpace(Model) ? "使用默认模型" : Model;
    public bool HasDescription => Description.Length > 0;
    public bool HasVariables => Variables.Count > 0;
    public bool HasSummary => HasDescription || !string.IsNullOrWhiteSpace(Model);
}

/// <summary>AI 应用：对话（流式）、出图、视频、语音、提示词模板，外加模型与余额。</summary>
public partial class AiPageViewModel : PageViewModel
{
    [ObservableProperty] private string _baseUrl = "";
    [ObservableProperty] private string _key = "";
    [ObservableProperty] private bool _keySet;
    [ObservableProperty] private string _outputDir = "";
    [ObservableProperty] private string _systemPrompt = "";
    [ObservableProperty] private string _temperatureText = "0.7";
    [ObservableProperty] private string _balanceText = "还没查过余额";

    [ObservableProperty] private string _chatModel = "";
    [ObservableProperty] private string _imageModel = "";
    [ObservableProperty] private string _videoModel = "";
    [ObservableProperty] private string _audioModel = "";

    [ObservableProperty] private string _chatInput = "";
    [ObservableProperty] private string _chatStatus = "";
    [ObservableProperty] private bool _chatting;

    [ObservableProperty] private string _imagePrompt = "";
    [ObservableProperty] private string _imageSize = "";
    [ObservableProperty] private string _imageCountText = "1";
    [ObservableProperty] private string _imageRef = "";
    [ObservableProperty] private string _imageStatus = "";

    [ObservableProperty] private string _videoPrompt = "";
    [ObservableProperty] private string _videoDurationText = "";
    [ObservableProperty] private string _videoResolution = "";
    [ObservableProperty] private string _videoRef = "";
    [ObservableProperty] private string _videoStatus = "";

    [ObservableProperty] private string _audioText = "";
    [ObservableProperty] private string _audioVoice = "";
    [ObservableProperty] private string _audioFormat = "";
    [ObservableProperty] private string _audioRef = "";
    [ObservableProperty] private string _audioStatus = "";

    [ObservableProperty] private string _modelSummary = "还没有拉取模型列表";

    [ObservableProperty] private PromptTemplateVm? _selectedTemplate;
    [ObservableProperty] private string _templateStatus = "";
    [ObservableProperty] private string _templateResultText = "";
    [ObservableProperty] private string _templateResultMeta = "";

    [ObservableProperty] private bool _isTemplateEditorOpen;
    [ObservableProperty] private string _templateEditorTitle = "";
    [ObservableProperty] private string _templateEditId = "";
    [ObservableProperty] private string _templateEditName = "";
    [ObservableProperty] private string _templateEditDescription = "";
    [ObservableProperty] private string _templateEditKind = "chat";
    [ObservableProperty] private string _templateEditModel = "";
    [ObservableProperty] private string _templateEditTemperature = "";
    [ObservableProperty] private string _templateEditSystem = "";
    [ObservableProperty] private string _templateEditPrompt = "";
    [ObservableProperty] private string _templateEditOutput = "";
    [ObservableProperty] private string _templateEditError = "";

    public ObservableCollection<ChatMessage> Messages { get; } = new();
    public ObservableCollection<string> ChatModels { get; } = new();
    public ObservableCollection<string> ImageModels { get; } = new();
    public ObservableCollection<string> VideoModels { get; } = new();
    public ObservableCollection<string> AudioModels { get; } = new();
    public ObservableCollection<MediaFile> Results { get; } = new();
    public ObservableCollection<PromptTemplateVm> Templates { get; } = new();
    public ObservableCollection<MediaFile> TemplateFiles { get; } = new();
    public ObservableCollection<PromptTemplateVariableEditVm> TemplateEditVariables { get; } = new();
    public IReadOnlyList<string> TemplateKinds { get; } = new[] { "chat", "image", "video", "audio" };

    public string KeyHint => KeySet
        ? "已保存 Key（留空表示不修改）"
        : "还没有保存 API Key";

    public bool HasMessages => Messages.Count > 0;
    public bool NoTemplates => Templates.Count == 0;
    public bool HasTemplateSelection => SelectedTemplate is not null;
    public bool HasSelectedTemplateDescription => SelectedTemplate?.HasDescription == true;
    public bool HasSelectedTemplateVariables => SelectedTemplate?.HasVariables == true;
    public bool NoSelectedTemplateVariables => SelectedTemplate is not null && !HasSelectedTemplateVariables;
    public bool HasTemplateResultText => TemplateResultText.Length > 0;
    public bool HasTemplateFiles => TemplateFiles.Count > 0;
    public bool HasTemplateResult => HasTemplateResultText || HasTemplateFiles;
    public bool HasTemplateEditError => TemplateEditError.Length > 0;
    public bool HasTemplateEditVariables => TemplateEditVariables.Count > 0;
    public bool NoTemplateEditVariables => TemplateEditVariables.Count == 0;
    public bool ShowTemplateEmpty => !IsTemplateEditorOpen && !HasTemplateSelection;
    public bool ShowTemplateDetails => !IsTemplateEditorOpen && HasTemplateSelection;
    public bool ShowTemplateEditor => IsTemplateEditorOpen;

    public AiPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "AI 应用";
        Subtitle = "对话、出图、视频、语音、提示词模板与每日打卡";
        Checkin = new CheckinPageViewModel(rpc);
        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMessages));
        Templates.CollectionChanged += (_, _) => OnPropertyChanged(nameof(NoTemplates));
        TemplateEditVariables.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasTemplateEditVariables));
            OnPropertyChanged(nameof(NoTemplateEditVariables));
        };
        TemplateFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasTemplateFiles));
            OnPropertyChanged(nameof(HasTemplateResult));
        };
    }

    protected virtual Task<JsonElement> CallRpcCoreAsync(string method, object? parameters, int timeoutMs)
        => Rpc.CallAsync(method, parameters, timeoutMs);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName != nameof(Busy)) return;
        RefreshTemplatesCommand.NotifyCanExecuteChanged();
        NewTemplateCommand.NotifyCanExecuteChanged();
        LoadTemplateCommand.NotifyCanExecuteChanged();
        SaveTemplateCommand.NotifyCanExecuteChanged();
        AddTemplateVariableCommand.NotifyCanExecuteChanged();
        RemoveTemplateVariableCommand.NotifyCanExecuteChanged();
        CancelTemplateEditCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsTemplateEditorOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowTemplateEmpty));
        OnPropertyChanged(nameof(ShowTemplateDetails));
        OnPropertyChanged(nameof(ShowTemplateEditor));
        SaveTemplateCommand.NotifyCanExecuteChanged();
    }

    partial void OnTemplateEditErrorChanged(string value)
        => OnPropertyChanged(nameof(HasTemplateEditError));

    partial void OnSelectedTemplateChanged(PromptTemplateVm? value)
    {
        TemplateStatus = "";
        TemplateResultText = "";
        TemplateResultMeta = "";
        TemplateFiles.Clear();
        OnPropertyChanged(nameof(HasTemplateSelection));
        OnPropertyChanged(nameof(HasSelectedTemplateDescription));
        OnPropertyChanged(nameof(HasSelectedTemplateVariables));
        OnPropertyChanged(nameof(NoSelectedTemplateVariables));
        OnPropertyChanged(nameof(ShowTemplateEmpty));
        OnPropertyChanged(nameof(ShowTemplateDetails));
        LoadTemplateCommand.NotifyCanExecuteChanged();
    }

    partial void OnTemplateResultTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasTemplateResultText));
        OnPropertyChanged(nameof(HasTemplateResult));
    }

    public CheckinPageViewModel Checkin { get; }

    protected override async Task LoadCoreAsync()
    {
        Apply(await Rpc.AiGetAsync(20000));
        await LoadTemplatesAsync();
        if (!Checkin.Loaded) await Checkin.EnsureLoadedAsync();
    }

    /// <summary>ai.get / ai.save 的视图统一走生成的 DTO；缺字段保持原来的默认值。</summary>
    internal void Apply(AiGetResponse res)
    {
        BaseUrl = res.Base ?? "";
        KeySet = res.KeySet ?? false;
        Key = "";
        OnPropertyChanged(nameof(KeyHint));
        OutputDir = res.OutputDir ?? "";
        SystemPrompt = res.SystemPrompt ?? "";
        TemperatureText = (res.Temperature ?? 0.7).ToString("0.0");
        var bal = res.BalanceText ?? "";
        if (bal.Length > 0) BalanceText = bal;

        ApplyModels(res.Models, res.ChatModel ?? "", res.ImageModel ?? "", res.VideoModel ?? "", res.AudioModel ?? "");
    }

    private void ApplyModels(IReadOnlyList<AiGetResponseModelsItemValue>? models,
        string? selectChat = null, string? selectImage = null, string? selectVideo = null, string? selectAudio = null)
    {
        var chat = (selectChat ?? ChatModel ?? "").Trim();
        var image = (selectImage ?? ImageModel ?? "").Trim();
        var video = (selectVideo ?? VideoModel ?? "").Trim();
        var audio = (selectAudio ?? AudioModel ?? "").Trim();

        // 绑定到 ComboBox 的 SelectedItem 会随 ItemsSource.Clear() 被清空；
        // 先摘掉旧选择，等列表填好后再恢复，避免下拉框显示空白或把已保存的模型写回空值。
        ChatModel = "";
        ImageModel = "";
        VideoModel = "";
        AudioModel = "";

        ChatModels.Clear();
        ImageModels.Clear();
        VideoModels.Clear();
        AudioModels.Clear();
        if (models is not null)
        {
            foreach (var m in models)
            {
                var name = m.Name ?? "";
                if (name.Length == 0) continue;
                switch (m.Kind ?? "")
                {
                    case "image": ImageModels.Add(name); break;
                    case "video": VideoModels.Add(name); break;
                    case "audio": AudioModels.Add(name); break;
                    default: ChatModels.Add(name); break;
                }
            }
        }
        if (chat.Length > 0 && !ChatModels.Contains(chat)) ChatModels.Add(chat);
        if (image.Length > 0 && !ImageModels.Contains(image)) ImageModels.Add(image);
        if (video.Length > 0 && !VideoModels.Contains(video)) VideoModels.Add(video);
        if (audio.Length > 0 && !AudioModels.Contains(audio)) AudioModels.Add(audio);

        ChatModel = chat;
        ImageModel = image;
        VideoModel = video;
        AudioModel = audio;

        ModelSummary = ChatModels.Count + ImageModels.Count + VideoModels.Count + AudioModels.Count > 0
            ? $"对话 {ChatModels.Count} · 出图 {ImageModels.Count} · 视频 {VideoModels.Count} · 语音 {AudioModels.Count}"
            : "还没有拉取模型列表，点「保存并测试」或「刷新模型」";
    }

    // ------------------------------------------------------------ 提示词模板
    private async Task<bool> LoadTemplatesAsync(string? selectId = null, bool updateStatus = true)
    {
        try
        {
            var json = await CallRpcCoreAsync("ai.prompt.list", new { }, 15000);
            Ui.OnUi(() =>
            {
                ApplyPromptTemplates(json, selectId);
                if (updateStatus)
                    TemplateStatus = Templates.Count > 0 ? $"共 {Templates.Count} 个模板" : "还没有提示词模板";
            });
            return true;
        }
        catch (Exception e)
        {
            Ui.OnUi(() => TemplateStatus = "模板读取失败：" + e.Message);
            return false;
        }
    }

    internal void ApplyPromptTemplates(JsonElement json, string? selectId = null)
    {
        var keepId = selectId ?? SelectedTemplate?.Id ?? "";
        var parsed = ParsePromptTemplates(json);
        Templates.Clear();
        foreach (var t in parsed) Templates.Add(t);
        SelectedTemplate = Templates.FirstOrDefault(t => t.Id == keepId) ?? Templates.FirstOrDefault();
        OnPropertyChanged(nameof(HasTemplateSelection));
        OnPropertyChanged(nameof(ShowTemplateEmpty));
        OnPropertyChanged(nameof(ShowTemplateDetails));
        LoadTemplateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(NoTemplates));
    }

    internal static List<PromptTemplateVm> ParsePromptTemplates(JsonElement json)
    {
        var list = new List<PromptTemplateVm>();
        if (json.ValueKind != JsonValueKind.Object ||
            !json.TryGetProperty("templates", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var id = Str(e, "id").Trim();
            if (id.Length == 0) continue;
            var name = Str(e, "name").Trim();
            if (name.Length == 0) name = id;
            var description = Str(e, "description");
            var kind = Str(e, "kind", "chat").Trim().ToLowerInvariant();
            if (kind.Length == 0) kind = "chat";
            var model = Str(e, "model").Trim();

            var variables = new List<PromptVariableVm>();
            if (e.TryGetProperty("variables", out var vars) && vars.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in vars.EnumerateArray())
                {
                    if (v.ValueKind != JsonValueKind.Object) continue;
                    var varName = Str(v, "name").Trim();
                    if (varName.Length == 0) continue;
                    var label = Str(v, "label").Trim();
                    if (label.Length == 0) label = varName;
                    variables.Add(new PromptVariableVm(varName, label, Str(v, "default"), Bool(v, "required")));
                }
            }
            list.Add(new PromptTemplateVm(id, name, description, kind, model, variables));
        }
        return list;
    }

    private bool CanEditTemplate() => !Busy;
    private bool CanReadTemplate() => !Busy && SelectedTemplate is not null;
    private bool CanSaveTemplate() => !Busy && IsTemplateEditorOpen;

    [RelayCommand(CanExecute = nameof(CanEditTemplate))]
    private void NewTemplate()
    {
        if (Busy) return;
        TemplateEditorTitle = "新建模板";
        TemplateEditId = "";
        TemplateEditName = "";
        TemplateEditDescription = "";
        TemplateEditKind = "chat";
        TemplateEditModel = "";
        TemplateEditTemperature = "";
        TemplateEditSystem = "";
        TemplateEditPrompt = "";
        TemplateEditOutput = "";
        TemplateEditVariables.Clear();
        TemplateEditError = "";
        TemplateStatus = "";
        IsTemplateEditorOpen = true;
    }

    [RelayCommand(CanExecute = nameof(CanReadTemplate))]
    private Task LoadTemplateAsync() => GuardAsync(async () =>
    {
        var template = SelectedTemplate;
        if (template is null)
        {
            TemplateStatus = "先选择一个模板";
            return;
        }
        TemplateEditError = "";
        try
        {
            var detail = await CallRpcCoreAsync("ai.prompt.get",
                new AiPromptGetRequest { Id = template.Id }, 15000);
            if (detail.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("模板内容为空");
            Ui.OnUi(() =>
            {
                ApplyTemplateDetail(detail);
                TemplateStatus = "";
                Status = $"已读取模板：{template.Id}";
            });
        }
        catch (Exception e)
        {
            Ui.OnUi(() =>
            {
                IsTemplateEditorOpen = false;
                TemplateEditError = "";
                TemplateStatus = "读取模板失败：" + e.Message;
                Status = TemplateStatus;
            });
        }
    }, "正在读取模板…");

    internal void ApplyTemplateDetail(JsonElement json)
    {
        var id = Str(json, "id").Trim();
        var name = Str(json, "name").Trim();
        TemplateEditId = id;
        TemplateEditName = name;
        TemplateEditDescription = Str(json, "description");
        var kind = Str(json, "kind", "chat").Trim().ToLowerInvariant();
        TemplateEditKind = TemplateKinds.Contains(kind) ? kind : "chat";
        TemplateEditModel = Str(json, "model").Trim();
        var temperature = "";
        if (json.TryGetProperty("temperature", out var tempNode) &&
            tempNode.ValueKind == JsonValueKind.Number && tempNode.TryGetDouble(out var tempValue))
            temperature = tempValue.ToString(CultureInfo.InvariantCulture);
        TemplateEditTemperature = temperature;
        TemplateEditSystem = Str(json, "system");
        TemplateEditPrompt = Str(json, "prompt");
        TemplateEditOutput = Str(json, "output").Trim();
        TemplateEditVariables.Clear();
        if (json.TryGetProperty("variables", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in arr.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.Object) continue;
                TemplateEditVariables.Add(new PromptTemplateVariableEditVm
                {
                    Name = Str(v, "name").Trim(),
                    Label = Str(v, "label").Trim(),
                    Default = Str(v, "default"),
                    Required = Bool(v, "required"),
                });
            }
        }
        TemplateEditError = "";
        TemplateEditorTitle = "编辑模板 · " + (name.Length > 0 ? name : id);
        IsTemplateEditorOpen = true;
    }

    [RelayCommand(CanExecute = nameof(CanEditTemplate))]
    private void AddTemplateVariable()
    {
        if (Busy || !IsTemplateEditorOpen) return;
        TemplateEditVariables.Add(new PromptTemplateVariableEditVm());
        TemplateEditError = "";
    }

    [RelayCommand(CanExecute = nameof(CanEditTemplate))]
    private void RemoveTemplateVariable(PromptTemplateVariableEditVm? item)
    {
        if (Busy || item is null) return;
        TemplateEditVariables.Remove(item);
        TemplateEditError = "";
    }

    [RelayCommand(CanExecute = nameof(CanEditTemplate))]
    private void CancelTemplateEdit()
    {
        if (Busy) return;
        IsTemplateEditorOpen = false;
        TemplateEditError = "";
        TemplateEditorTitle = "";
        TemplateStatus = "";
        Status = "";
    }

    internal static bool IsUnsafeTemplateOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        if (Path.IsPathRooted(output) || output.StartsWith('/') || output.StartsWith('\\') ||
            (output.Length >= 2 && char.IsLetter(output[0]) && output[1] == ':'))
            return true;
        return output.Split('/', '\\').Any(part => part == "..");
    }

    internal JsonObject? BuildTemplatePayload(out string error)
    {
        var errors = new List<string>();
        var id = TemplateEditId.Trim();
        var name = TemplateEditName.Trim();
        var prompt = TemplateEditPrompt;
        if (id.Length == 0) errors.Add("模板 ID 不能为空");
        if (name.Length == 0) errors.Add("模板名称不能为空");
        if (string.IsNullOrWhiteSpace(prompt)) errors.Add("提示词不能为空");

        var kind = TemplateEditKind.Trim().ToLowerInvariant();
        if (kind is not ("chat" or "image" or "video" or "audio"))
            errors.Add("类型仅支持 chat / image / video / audio");

        double? temperature = null;
        var tempText = TemplateEditTemperature.Trim();
        if (tempText.Length > 0)
        {
            if (double.TryParse(tempText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value))
                temperature = value;
            else
                errors.Add("温度必须是有效数字（留空表示默认）");
        }

        var output = TemplateEditOutput.Trim();
        if (IsUnsafeTemplateOutput(output))
            errors.Add("输出子目录不能是绝对路径，也不能包含 ..");

        var variables = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < TemplateEditVariables.Count; i++)
        {
            var row = TemplateEditVariables[i];
            var varName = row.Name.Trim();
            if (varName.Length == 0)
            {
                errors.Add($"第 {i + 1} 个变量缺少变量名");
                continue;
            }
            if (!seen.Add(varName))
            {
                errors.Add($"变量名重复：{varName}");
                continue;
            }
            variables.Add(new JsonObject
            {
                ["name"] = varName,
                ["label"] = row.Label.Trim(),
                ["default"] = row.Default,
                ["required"] = row.Required,
            });
        }

        if (errors.Count > 0)
        {
            error = string.Join("\n", errors);
            return null;
        }

        error = "";
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["description"] = TemplateEditDescription,
            ["kind"] = kind,
            ["model"] = TemplateEditModel.Trim(),
            ["temperature"] = temperature is null ? null : JsonValue.Create(temperature.Value),
            ["system"] = TemplateEditSystem,
            ["prompt"] = prompt,
            ["variables"] = variables,
            ["output"] = output,
        };
    }

    [RelayCommand(CanExecute = nameof(CanSaveTemplate))]
    private Task SaveTemplateAsync() => GuardAsync(async () =>
    {
        var payload = BuildTemplatePayload(out var validationError);
        if (payload is null)
        {
            TemplateEditError = validationError;
            TemplateStatus = "模板校验未通过";
            Status = "模板校验未通过";
            return;
        }
        TemplateEditError = "";
        var requestedId = payload["id"]!.GetValue<string>();
        try
        {
            var saved = await CallRpcCoreAsync("ai.prompt.save",
                new AiPromptSaveRequest { Template = JsonSerializer.SerializeToElement(payload) }, 30000);
            var savedId = Str(saved, "id", requestedId).Trim();
            if (savedId.Length == 0) savedId = requestedId;
            if (!await LoadTemplatesAsync(savedId, updateStatus: false))
            {
                Ui.OnUi(() =>
                {
                    TemplateEditError = $"模板「{savedId}」已保存，但刷新列表失败，请点击「刷新」重试。";
                    TemplateStatus = "保存成功，刷新失败";
                    Status = TemplateStatus;
                });
                return;
            }
            Ui.OnUi(() =>
            {
                SelectedTemplate = Templates.FirstOrDefault(t => t.Id == savedId) ?? SelectedTemplate;
                IsTemplateEditorOpen = false;
                TemplateEditError = "";
                TemplateEditorTitle = "";
                var msg = $"模板已保存：{savedId}";
                TemplateStatus = msg;
                Status = msg;
            });
        }
        catch (Exception e)
        {
            Ui.OnUi(() =>
            {
                TemplateEditError = "保存模板失败：" + e.Message;
                TemplateStatus = "保存失败";
                Status = TemplateStatus;
            });
        }
    }, "正在保存模板…");

    [RelayCommand(CanExecute = nameof(CanEditTemplate))]
    private Task RefreshTemplatesAsync() => GuardAsync(async () =>
    {
        var ok = await LoadTemplatesAsync();
        Status = ok
            ? (Templates.Count > 0 ? $"共 {Templates.Count} 个模板" : "还没有提示词模板")
            : TemplateStatus;
    }, "正在刷新模板…");

    [RelayCommand]
    private Task RunTemplateAsync() => GuardAsync(async () =>
    {
        var template = SelectedTemplate;
        if (template is null)
        {
            TemplateStatus = "先选择一个模板";
            return;
        }
        foreach (var v in template.Variables)
        {
            if (v.Required && string.IsNullOrWhiteSpace(v.Value))
            {
                TemplateStatus = $"请填写必填变量：{v.Label}";
                return;
            }
        }

        var variables = template.Variables.ToDictionary(v => v.Name, v => v.Value ?? "",
            StringComparer.OrdinalIgnoreCase);
        Ui.OnUi(() =>
        {
            TemplateResultText = "";
            TemplateResultMeta = "";
            TemplateFiles.Clear();
            TemplateStatus = "正在运行模板…";
        });

        var payload = new
        {
            id = template.Id,
            variables,
            output_dir = OutputDir.Trim(),
        };
        try
        {
            var res = await Rpc.RunJobAsync("ai.prompt.run", payload,
                p =>
                {
                    if (string.IsNullOrEmpty(p.Phase) && string.IsNullOrEmpty(p.Text)) return;
                    var detail = string.IsNullOrEmpty(p.Phase)
                        ? p.Text
                        : string.IsNullOrEmpty(p.Text) ? p.Phase : $"{p.Phase} · {p.Text}";
                    Ui.OnUi(() => TemplateStatus = detail);
                },
                delta => Ui.OnUi(() => TemplateResultText += delta),
                30 * 60 * 1000);

            var text = Str(res, "text");
            var files = new List<MediaFile>();
            if (res.ValueKind == JsonValueKind.Object &&
                res.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in arr.EnumerateArray())
                {
                    var path = f.ValueKind == JsonValueKind.String ? f.GetString() ?? "" : "";
                    if (path.Length > 0) files.Add(new MediaFile { Path = path });
                }
            }

            Ui.OnUi(() =>
            {
                if (text.Length > 0) TemplateResultText = text;
                foreach (var f in files)
                {
                    TemplateFiles.Add(f);
                    Results.Insert(0, f);
                }
                var usage = Str(res, "usage_text");
                var msg = files.Count > 0
                    ? $"完成：生成 {files.Count} 个文件"
                    : usage.Length > 0 ? "完成 · " + usage : "完成";
                TemplateResultMeta = msg;
                TemplateStatus = msg;
                Status = msg;
            });
        }
        catch (Exception e)
        {
            Ui.OnUi(() => TemplateStatus = e is BackendException { Code: "cancelled" } ? "已取消" : "运行失败：" + e.Message);
            throw;
        }
    }, "正在运行模板…");

    private void Progress(JobProgress p) => Ui.OnUi(() =>
    {
        if (string.IsNullOrEmpty(p.Text)) return;
        ChatStatus = p.Text;
        ImageStatus = p.Text;
        VideoStatus = p.Text;
        AudioStatus = p.Text;
    });

    // ------------------------------------------------------------ 设置
    private object SettingsPayload() => new
    {
        @base = BaseUrl.Trim(),
        key = Key,
        output_dir = OutputDir.Trim(),
        system_prompt = SystemPrompt,
        temperature = double.TryParse(TemperatureText, out var t) ? Math.Clamp(t, 0, 2) : 0.7,
        chat_model = ChatModel,
        image_model = ImageModel,
        video_model = VideoModel,
        audio_model = AudioModel,
    };

    [RelayCommand]
    private Task SaveAsync() => GuardAsync(async () =>
    {
        // 请求体沿用 SettingsPayload()，避免改动既有 snake_case 字段的兼容行为；
        // 响应改成生成的强类型 DTO。
        Apply(RpcGenerated.Parse<AiGetResponse>(
            await Rpc.CallAsync("ai.save", SettingsPayload(), 30000)) ?? new());
        Status = "AI 设置已保存";
    }, "正在保存…");

    [RelayCommand]
    private Task TestAsync() => GuardAsync(async () =>
    {
        await Rpc.CallAsync("ai.save", SettingsPayload(), 30000);
        Status = "正在连接接口…";
        var res = await Rpc.RunJobAsync("ai.test", null, Progress, null, 180000);
        BalanceText = Str(res, "balance", BalanceText);
        await ReloadAsync();
        Status = $"连接成功：拿到 {Int(res, "models")} 个模型";
        await Ui.InfoAsync("连接成功", $"{Status}\n\n{BalanceText}");
    }, "正在连接接口…");

    [RelayCommand]
    private Task RefreshModelsAsync() => GuardAsync(async () =>
    {
        await Rpc.RunJobAsync("ai.models", new { }, p => Ui.OnUi(() => Status = p.Text), null, 180000);
        // Refresh only the choices: preserve the user's unsaved connection, keys and model selections.
        ApplyModels((await Rpc.AiGetAsync(20000)).Models);
        Status = "模型列表已刷新";
    }, "正在刷新模型…");

    [RelayCommand]
    private Task BalanceAsync() => GuardAsync(async () =>
    {
        var res = await Rpc.RunJobAsync("ai.balance", null, Progress, null, 120000);
        BalanceText = Str(res, "text", "余额未知");
        Status = "余额已更新";
    }, "正在查余额…");

    [RelayCommand]
    private Task CapabilitiesAsync() => GuardAsync(async () =>
    {
        var res = await Rpc.RunJobAsync("ai.capabilities", null, Progress, null, 120000);
        var md = Str(res, "markdown");
        await Ui.InfoAsync("平台能力", md.Length > 0 ? md : "平台没有返回说明");
    }, "正在拉取平台能力…");

    [RelayCommand]
    private Task BrowseOutputAsync() => GuardAsync(async () =>
    {
        var dir = await Ui.PickFolderAsync("选择生成结果保存目录", OutputDir);
        if (dir is not null) OutputDir = dir;
    });

    // 媒体生成各支的参考文件：图片/走 image 字段，视频走 image 字段，语音走 audio 字段。
    [RelayCommand]
    private Task PickImageRefAsync() => GuardAsync(async () =>
    {
        var f = await Ui.PickFileAsync("选择参考图片", false, null,
            ("图片", new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp" }));
        if (f is not null) ImageRef = f;
    });

    [RelayCommand]
    private Task PickVideoRefAsync() => GuardAsync(async () =>
    {
        var f = await Ui.PickFileAsync("选择视频参考文件", false, null,
            ("图片", new[] { "*.png", "*.jpg", "*.jpeg", "*.webp" }),
            ("视频", new[] { "*.mp4", "*.webm", "*.mov" }));
        if (f is not null) VideoRef = f;
    });

    [RelayCommand]
    private Task PickAudioRefAsync() => GuardAsync(async () =>
    {
        var f = await Ui.PickFileAsync("选择参考音频", false, null,
            ("音频", new[] { "*.mp3", "*.wav", "*.m4a", "*.ogg", "*.flac" }));
        if (f is not null) AudioRef = f;
    });

    [RelayCommand]
    private async Task OpenOutputAsync()
    {
        try { await Rpc.CallAsync("ai.openDir", new { path = OutputDir }, 15000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task OpenResultAsync(MediaFile? file)
    {
        if (file is null) return;
        try { await Rpc.CallAsync("ai.openResult", new { path = file.Path }, 15000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    // ------------------------------------------------------------ 对话
    [RelayCommand]
    private Task SendAsync() => GuardAsync(async () =>
    {
        var text = ChatInput.Trim();
        if (text.Length == 0) return;
        if (ChatModel.Length == 0)
        {
            await Ui.InfoAsync("提示", "先在「模型与余额」里选一个对话模型（可以先点「保存并测试」拉列表）");
            return;
        }

        Messages.Add(new ChatMessage { Text = text, IsUser = true });
        ChatInput = "";
        var reply = new ChatMessage { Text = "" };
        Messages.Add(reply);
        Chatting = true;
        ChatStatus = "正在等待回复…";

        try
        {
            var payload = new
            {
                model = ChatModel,
                temperature = double.TryParse(TemperatureText, out var t) ? Math.Clamp(t, 0, 2) : 0.7,
                messages = Messages.Where(m => m.Text.Length > 0).Select(m => new
                {
                    role = m.IsUser ? "user" : "assistant",
                    content = m.Text,
                }).ToArray(),
            };

            var res = await Rpc.RunJobAsync("ai.chat", payload,
                p => Ui.OnUi(() => { if (!string.IsNullOrEmpty(p.Text)) ChatStatus = p.Text; }),
                delta => Ui.OnUi(() => { if (Chatting) reply.Text += delta; }), 600000);

            Chatting = false;
            var content = Str(res, "content");
            if (content.Length > 0) reply.Text = content;
            var usage = Str(res, "usage_text");
            ChatStatus = usage.Length > 0 ? "完成 · " + usage : "完成";
        }
        finally
        {
            Chatting = false;
        }
    }, "正在对话…");

    [RelayCommand]
    private void ClearChat()
    {
        if (Busy) return;
        Messages.Clear();
        ChatStatus = "已清空";
    }

    // ------------------------------------------------------------ 生成
    private Task GenerateAsync(object payload, string statusTarget)
        => GuardAsync(async () =>
        {
            var res = await Rpc.RunJobAsync("ai.generate", payload, p => Ui.OnUi(() =>
            {
                if (statusTarget == "image") ImageStatus = p.Text;
                else if (statusTarget == "video") VideoStatus = p.Text;
                else AudioStatus = p.Text;
            }), null, 30 * 60 * 1000);
            var files = new List<MediaFile>();
            if (res.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var f in arr.EnumerateArray())
                    files.Add(new MediaFile { Path = f.GetString() ?? "" });

            Ui.OnUi(() =>
            {
                foreach (var f in files) Results.Insert(0, f);
                var msg = files.Count > 0 ? $"生成完成：{files.Count} 个文件" : "任务完成但没有文件";
                if (statusTarget == "image") ImageStatus = msg;
                else if (statusTarget == "video") VideoStatus = msg;
                else AudioStatus = msg;
                Status = msg;
            });
        }, "正在生成…");

    [RelayCommand]
    private async Task GenerateImageAsync()
    {
        if (ImageModel.Length == 0)
        {
            await Ui.InfoAsync("提示", "先选一个出图模型（点「保存并测试」可以拉取模型列表）");
            return;
        }
        var payload = new
        {
            kind = "image",
            model = ImageModel,
            prompt = ImagePrompt,
            size = ImageSize,
            n = int.TryParse(ImageCountText, out var n) ? Math.Clamp(n, 1, 4) : 1,
            @ref = ImageRef,
            output_dir = OutputDir.Trim(),
        };
        await GenerateAsync(payload, "image");
    }

    [RelayCommand]
    private async Task GenerateVideoAsync()
    {
        if (VideoModel.Length == 0)
        {
            await Ui.InfoAsync("提示", "先选一个视频模型");
            return;
        }
        // 内核按数字接 duration；界面上是文本框，解析不了就当没填（后端会用自己的默认时长）
        var duration = double.TryParse(VideoDurationText, out var dur) ? dur : (double?)null;
        var payload = new
        {
            kind = "video",
            model = VideoModel,
            prompt = VideoPrompt,
            duration,
            resolution = VideoResolution,
            @ref = VideoRef,
            output_dir = OutputDir.Trim(),
        };
        await GenerateAsync(payload, "video");
    }

    [RelayCommand]
    private async Task GenerateAudioAsync()
    {
        if (AudioModel.Length == 0)
        {
            await Ui.InfoAsync("提示", "先选一个语音模型");
            return;
        }
        var payload = new
        {
            kind = "audio",
            model = AudioModel,
            text = AudioText,
            voice = AudioVoice,
            format = AudioFormat,
            @ref = AudioRef,
            output_dir = OutputDir.Trim(),
        };
        await GenerateAsync(payload, "audio");
    }

    [RelayCommand]
    private Task FeedbackAsync() => GuardAsync(async () =>
    {
        var question = await Ui.PromptAsync("提交反馈", "遇到的问题 / 想要的功能", "");
        if (string.IsNullOrWhiteSpace(question)) return;
        await Rpc.RunJobAsync("ai.feedback", new { kind = "other", question,
            context = $"前端：Avalonia；模型：{ChatModel}" }, Progress, null, 120000);
        await Ui.InfoAsync("已提交", "反馈已提交给聚合AI。");
    }, "正在提交…");

}
