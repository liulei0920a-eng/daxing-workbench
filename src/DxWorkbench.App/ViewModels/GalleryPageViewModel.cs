using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>AI 修图侧栏状态：标准 / 加宽 / 全屏（收起左侧浏览）/ 收起成窄条。</summary>
public enum GalleryPanelMode { Normal, Wide, Full, Collapsed }

public partial class GalleryPageViewModel : PageViewModel
{
    /// <summary>侧栏状态与宽度在页面之间来回切换时保留（导航重建视图不丢）。默认收起，不占地方。</summary>
    [ObservableProperty] private bool _hasBatchPlugin=true;
    [ObservableProperty] private bool _hasLibraryPlugin=true;
    private static GalleryPanelMode _savedPanelMode = GalleryPanelMode.Collapsed;
    private static double _savedPanelWidth = DefaultPanelWidth;

    public const double DefaultPanelWidth = 440;
    public const double MinPanelWidth = 360;
    public const double MaxPanelWidth = 900;

    public static readonly string[] AiSizes =
    {
        "原图尺寸", "800x800", "1024x1024", "1024x1536", "1536x1024",
        "768x768", "512x512", "1280x720", "720x1280",
    };

    // 缩略图缩放范围（像素宽）。缩略图统一按 320 解码，缩放时只改布局不重新解码。
    public const double MinThumb = 80;
    public const double MaxThumb = 360;
    public const double DefaultThumb = 128;
    private const int ThumbDecodeWidth = 320;

    private readonly List<GalleryItem> _all = new();
    private CancellationTokenSource? _thumbCts;
    private CancellationTokenSource? _uiSaveCts;
    private Bitmap? _previewFull;
    private bool _suppressNote;
    private bool _suppressRoot;
    private bool _suppressUiSave;
    private string? _aiJob;

    public ObservableCollection<GalleryFolderNode> Folders { get; } = new();
    public ObservableCollection<GalleryFolderNode> Roots { get; } = new();
    public ObservableCollection<GalleryItem> Items { get; } = new();
    public ObservableCollection<MarkShape> Marks { get; } = new();
    public ObservableCollection<string> AiModels { get; } = new();

    [ObservableProperty] private GalleryFolderNode? _selectedFolder;
    [ObservableProperty] private GalleryFolderNode? _selectedRoot;
    [ObservableProperty] private GalleryItem? _selectedItem;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _recursive;
    [ObservableProperty] private string _folderPath = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private Bitmap? _preview;
    [ObservableProperty] private string _previewInfo = "从左边选一个文件夹开始";
    [ObservableProperty] private string _noteText = "";
    [ObservableProperty] private bool _noteDirty;

    /// <summary>标记编辑区是否打开（默认关，点画布右下角的小铅笔打开）。</summary>
    [ObservableProperty] private bool _editing;

    [ObservableProperty] private int _toolIndex;
    [ObservableProperty] private int _colorIndex;
    [ObservableProperty] private bool _isToolRect = true;
    [ObservableProperty] private bool _isToolCircle;
    [ObservableProperty] private bool _isToolBrush;
    [ObservableProperty] private bool _isToolArrow;
    [ObservableProperty] private double _thumbSize = DefaultThumb;
    [ObservableProperty] private string _aiModel = "";
    [ObservableProperty] private string _aiSize = "800x800";
    [ObservableProperty] private string _promptText = "";
    [ObservableProperty] private string _aiStatus = "";
    [ObservableProperty] private bool _aiKeySet;
    [ObservableProperty] private bool _aiRunning;

    [ObservableProperty] private GalleryPanelMode _panelMode = _savedPanelMode;
    [ObservableProperty] private double _panelWidth = _savedPanelWidth;

    public bool IsPanelCollapsed => PanelMode == GalleryPanelMode.Collapsed;
    public bool IsPanelFull => PanelMode == GalleryPanelMode.Full;
    public bool IsPanelWide => PanelMode == GalleryPanelMode.Wide;

    /// <summary>收起时整块侧栏不渲染（连窄条把手也不留），从右键菜单的「AI 设计」打开。</summary>
    public bool IsPanelOpen => PanelMode != GalleryPanelMode.Collapsed;

    /// <summary>全屏修图时左侧浏览区整体不渲染（只把列宽设 0 仍会漏出一条残影）。</summary>
    public bool IsBrowseVisible => PanelMode != GalleryPanelMode.Full;

    public string PanelCollapseTip => "收起 AI 设计";
    public string PanelWideTip => IsPanelWide ? "恢复标准宽度" : "加宽侧栏";
    public string PanelFullTip => IsPanelFull ? "退出全屏" : "全屏修图";

    /// <summary>画布上的浮层（尺寸标签、右下角铅笔入口）只在有图、且不在编辑时显示。</summary>
    public bool ShowCanvasChrome => !Editing && Preview is not null;

    partial void OnEditingChanged(bool value) => OnPropertyChanged(nameof(ShowCanvasChrome));

    partial void OnPreviewChanged(Bitmap? value)
    {
        if (value is null && Editing) Editing = false;
        OnPropertyChanged(nameof(ShowCanvasChrome));
    }

    [RelayCommand]
    private void EnterEdit() => Editing = true;

    /// <summary>编辑区右上角的叉号：关掉编辑区，标记保留原样。</summary>
    [RelayCommand]
    private void ExitEdit() => Editing = false;

    /// <summary>面板标题栏的叉号：整块 AI 设计收起来（从右键菜单的「AI 设计」再打开）。</summary>
    [RelayCommand]
    private void ClosePanel()
    {
        Editing = false;
        PanelMode = GalleryPanelMode.Collapsed;
    }

    partial void OnPanelModeChanged(GalleryPanelMode value)
    {
        _savedPanelMode = value;
        OnPropertyChanged(nameof(IsPanelCollapsed));
        OnPropertyChanged(nameof(IsPanelFull));
        OnPropertyChanged(nameof(IsPanelWide));
        OnPropertyChanged(nameof(IsPanelOpen));
        OnPropertyChanged(nameof(IsBrowseVisible));
        OnPropertyChanged(nameof(PanelCollapseTip));
        OnPropertyChanged(nameof(PanelWideTip));
        OnPropertyChanged(nameof(PanelFullTip));
    }

    partial void OnPanelWidthChanged(double value) => _savedPanelWidth = value;

    [RelayCommand]
    private void TogglePanelCollapsed() =>
        PanelMode = IsPanelCollapsed ? GalleryPanelMode.Normal : GalleryPanelMode.Collapsed;

    /// <summary>右键菜单第一项「AI 设计」：把收起的侧栏打开，用当前选中的图直接改。</summary>
    [RelayCommand]
    private void OpenAiPanel()
    {
        if (PanelMode == GalleryPanelMode.Collapsed) PanelMode = GalleryPanelMode.Normal;
    }

    [RelayCommand]
    private void TogglePanelWide() =>
        PanelMode = IsPanelWide ? GalleryPanelMode.Normal : GalleryPanelMode.Wide;

    [RelayCommand]
    private void TogglePanelFull() =>
        PanelMode = IsPanelFull ? GalleryPanelMode.Normal : GalleryPanelMode.Full;

    public string[] SizeOptions => AiSizes;

    private static readonly Color[] MarkColors =
    {
        Color.Parse("#FF2D55"), Color.Parse("#FFCC00"),
        Color.Parse("#1F7BFF"), Color.Parse("#12B886"),
    };

    public string ToolKey => ToolIndex switch { 1 => "circle", 2 => "arrow", 3 => "brush", _ => "rect" };
    public Color CurrentColor => MarkColors[Math.Clamp(ColorIndex, 0, MarkColors.Length - 1)];

    /// <summary>工具条上的圆点选中态（配 Classes.sel 用）。</summary>
    public bool IsColor0 => ColorIndex == 0;
    public bool IsColor1 => ColorIndex == 1;
    public bool IsColor2 => ColorIndex == 2;
    public bool IsColor3 => ColorIndex == 3;

    /// <summary>缩略图格子高度：图片区 + 两行文字。</summary>
    public double ThumbHeight => Math.Round(ThumbSize * 1.26);

    /// <summary>缩放控件中间显示的数值（像素）。</summary>
    public string ThumbSizeText => ((int)Math.Round(ThumbSize)).ToString();

    partial void OnToolIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ToolKey));
        IsToolRect = value == 0;
        IsToolCircle = value == 1;
        IsToolArrow = value == 2;
        IsToolBrush = value == 3;
    }

    partial void OnColorIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CurrentColor));
        OnPropertyChanged(nameof(IsColor0));
        OnPropertyChanged(nameof(IsColor1));
        OnPropertyChanged(nameof(IsColor2));
        OnPropertyChanged(nameof(IsColor3));
    }

    partial void OnIsToolRectChanged(bool value) { if (value && ToolIndex != 0) ToolIndex = 0; }
    partial void OnIsToolCircleChanged(bool value) { if (value && ToolIndex != 1) ToolIndex = 1; }
    partial void OnIsToolArrowChanged(bool value) { if (value && ToolIndex != 2) ToolIndex = 2; }
    partial void OnIsToolBrushChanged(bool value) { if (value && ToolIndex != 3) ToolIndex = 3; }

    /// <summary>工具条上的图标按钮直接按 key 选工具（rect / circle / arrow / brush）。</summary>
    [RelayCommand]
    private void SelectTool(string? key) => ToolIndex = key switch
    {
        "circle" => 1,
        "arrow" => 2,
        "brush" => 3,
        _ => 0,
    };

    [RelayCommand]
    private void SelectColor(string? index) =>
        ColorIndex = int.TryParse(index, out var i) ? Math.Clamp(i, 0, MarkColors.Length - 1) : 0;

    partial void OnThumbSizeChanged(double value)
    {
        OnPropertyChanged(nameof(ThumbHeight));
        OnPropertyChanged(nameof(ThumbSizeText));
        if (!_suppressUiSave) QueueSaveUi();
    }

    public GalleryPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "产品图管理";
        Subtitle = "按工作区整理图片文件夹，集中浏览、批处理和修图";
    }

    protected override async Task LoadCoreAsync()
    {
        var res = await Rpc.CallAsync("gallery.get");
        AiKeySet = Bool(res, "ai_key_set");
        if (res.TryGetProperty("ai", out var ai))
        {
            AiModel = Str(ai, "model");
            AiSize = Str(ai, "size", "800x800");
        }
        AiModels.Clear();
        if (res.TryGetProperty("image_models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var m in arr.EnumerateArray())
            {
                var name = m.GetString();
                if (!string.IsNullOrEmpty(name)) AiModels.Add(name);
            }

        // 缩略图大小是界面偏好，后端可能还是老版本没有这个字段，忽略即可
        if (res.TryGetProperty("ui", out var ui) && ui.ValueKind == JsonValueKind.Object)
        {
            var t = Dbl(ui, "thumb", DefaultThumb);
            if (t >= MinThumb && t <= MaxThumb)
            {
                _suppressUiSave = true;
                ThumbSize = t;
                _suppressUiSave = false;
            }
        }

        await RefreshWorkspacesAsync();
        if (HasWorkspace) await LoadTreeAsync();
    }

    private async Task LoadTreeAsync(string? selectPath = null)
    {
        if (ActiveWorkspace is not { } workspace) return;
        var request = ++_treeRequest;
        var res = await Rpc.CallAsync("gallery.tree", new { workspaceId = workspace.Id }, 60000);
        if (request != _treeRequest || ActiveWorkspace?.Id != workspace.Id) return;
        var keep = selectPath ?? SelectedFolder?.Path;
        SelectedFolder = null;
        SelectedRoot = null;
        Folders.Clear();
        Roots.Clear();
        if (!res.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Array)
            return;

        foreach (var root in roots.EnumerateArray())
        {
            var rootPath = Str(root, "path");
            var rootNode = new GalleryFolderNode
            {
                Path = rootPath,
                Name = Str(root, "name"),
                Count = Int(root, "count"),
                IsRoot = true,
                Exists = Bool(root, "exists"),
                RootPath = rootPath,
                Depth = 0,
            };
            Folders.Add(rootNode);
            Roots.Add(rootNode);
            if (root.TryGetProperty("children", out var kids) && kids.ValueKind == JsonValueKind.Array)
            {
                foreach (var kid in kids.EnumerateArray())
                {
                    Folders.Add(new GalleryFolderNode
                    {
                        Path = Str(kid, "path"),
                        Name = Str(kid, "name"),
                        Count = Int(kid, "count"),
                        RootPath = rootPath,
                        Depth = 1,
                    });
                }
            }
        }

        var target = Folders.FirstOrDefault(folder => folder.Exists && folder.Path == keep)
                     ?? Folders.FirstOrDefault(folder => folder.Exists && folder.Count > 0)
                     ?? Folders.FirstOrDefault(folder => folder.Exists)
                     ?? Folders.FirstOrDefault();
        SelectedFolder = target;
        if (target is null)
        {
            CountText = "工作区尚未添加文件夹";
            PreviewInfo = "点击「添加文件夹」开始";
        }
        await _folderLoad;
    }

    partial void OnSelectedFolderChanged(GalleryFolderNode? value)
    {
        ClearFolderView();
        _folderLoad = Task.CompletedTask;
        if (value is null) return;
        FolderPath = value.Path;

        _suppressRoot = true;
        SelectedRoot = value.IsRoot ? value : Roots.FirstOrDefault(root => root.Path == value.RootPath);
        _suppressRoot = false;

        CountText = value.Exists ? "正在读取图片…" : "此文件夹暂不可用";
        if (value.Exists) _folderLoad = LoadImagesAsync(value.Path);
    }

    partial void OnSelectedRootChanged(GalleryFolderNode? value)
    {
        if (_suppressRoot || value is null) return;
        if (!ReferenceEquals(SelectedFolder, value)) SelectedFolder = value;
    }

    // ------------------------------------------------------------ 缩略图缩放
    [RelayCommand]
    private void ZoomIn() => ThumbSize = Math.Clamp(ThumbSize + 24, MinThumb, MaxThumb);

    [RelayCommand]
    private void ZoomOut() => ThumbSize = Math.Clamp(ThumbSize - 24, MinThumb, MaxThumb);

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    /// <summary>缩放是拖动滑块触发的，合并一下再写配置，避免每帧都打一次后端。</summary>
    private void QueueSaveUi()
    {
        _uiSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _uiSaveCts = cts;
        var size = (int)Math.Round(ThumbSize);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(700, cts.Token).ConfigureAwait(false);
                await Rpc.CallAsync("gallery.setUi", new { thumb = size }, 8000).ConfigureAwait(false);
            }
            catch
            {
                // 老版本后端没有这个方法 / 正在切换文件夹，缩放偏好不持久化也不影响使用
            }
        });
    }


}
