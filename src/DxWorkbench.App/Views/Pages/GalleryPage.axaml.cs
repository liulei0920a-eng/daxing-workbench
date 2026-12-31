using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class GalleryPage : UserControl
{
    private GalleryPageViewModel? _vm;
    private bool? _compactBrowse;

    // 两个右键菜单在代码里搭：菜单项直接调 ViewModel 的命令，
    // 不依赖 ContextMenu 的 DataContext（它跟的是被右击的那张图，不是页面）。
    private readonly ContextMenu _itemMenu = new();
    private readonly ContextMenu _blankMenu = new();

    public GalleryPage()
    {
        BuildMenus();
        Resources["ItemMenu"] = _itemMenu;
        Resources["BlankMenu"] = _blankMenu;
        InitializeComponent();
        BrowseGrid.SizeChanged += (_, _) => ApplyBrowseLayout();
        if (ColSplitter is not null)
        {
            ColSplitter.Cursor = new Cursor(StandardCursorType.SizeWestEast);
            ColSplitter.DragCompleted += (_, _) => SyncPanelWidth();
        }
        DataContextChanged += (_, _) => Bind();
        UiLanguage.Instance.PropertyChanged += (_, _) => RefreshMenuHeaders();
    }

    private void RefreshMenuHeaders()
    {
        foreach (var menu in new[] { _itemMenu, _blankMenu })
            foreach (var item in menu.Items.OfType<MenuItem>())
                if (item.Tag is string header)
                    item.Header = header == "AI 设计" ? AiMenuHeader() : UiLanguage.T(header);
    }

    private void ApplyBrowseLayout()
    {
        var compact = BrowseGrid.Bounds.Width < 580;
        if (_compactBrowse == compact) return;
        _compactBrowse = compact;
        // Opening AI design must leave the browser usable: stack the folder tree above thumbnails.
        BrowseGrid.RowDefinitions[0].Height = compact ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        BrowseGrid.RowDefinitions[1].Height = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        FolderPane.Height = compact ? 140 : double.NaN;
        Grid.SetColumnSpan(FolderPane, compact ? 2 : 1);
        Grid.SetRow(ThumbnailPane, compact ? 1 : 0);
        Grid.SetColumn(ThumbnailPane, compact ? 0 : 1);
        Grid.SetColumnSpan(ThumbnailPane, compact ? 2 : 1);
        ThumbnailPane.Margin = compact ? new Thickness(0, 8, 0, 0) : default;
    }

    private void BuildMenus()
    {
        // 第一项就是「AI 设计」：侧栏默认收起，这里是把修图面板拉出来的入口，
        // 加星号、加粗、强调底色，让它一眼能看见（菜单在弹层里，控件级样式不生效，这里直接设）。
        var ai = Menu("AI 设计", vm => vm.OpenAiPanelCommand);
        ai.Header = AiMenuHeader();
        _itemMenu.Items.Add(ai);
        _itemMenu.Items.Add(new Separator());

        _itemMenu.Items.Add(Menu("打开原图", vm => vm.OpenImageCommand));
        _itemMenu.Items.Add(Menu("另存为…", vm => vm.SaveAsCommand));
        _itemMenu.Items.Add(Menu("重命名…", vm => vm.RenameCommand));
        _itemMenu.Items.Add(Menu("复制图片", vm => vm.CopyImageCommand));
        _itemMenu.Items.Add(Menu("在文件夹中显示", vm => vm.RevealCommand));
        _itemMenu.Items.Add(new Separator());
        _itemMenu.Items.Add(Menu("备注…", vm => vm.NoteDialogCommand));
        _itemMenu.Items.Add(Menu("图片属性…", vm => vm.InfoCommand));
        _itemMenu.Items.Add(Menu("导入图片…", vm => vm.ImportImagesCommand));
        _itemMenu.Items.Add(Menu("导入文件夹…", vm => vm.ImportFolderCommand));
        _itemMenu.Items.Add(new Separator());
        _itemMenu.Items.Add(Menu("删除（回收站）", vm => vm.DeleteCommand));

        _blankMenu.Items.Add(Menu("导入图片…", vm => vm.ImportImagesCommand));
        _blankMenu.Items.Add(Menu("导入文件夹…", vm => vm.ImportFolderCommand));
        _blankMenu.Items.Add(new Separator());
        _blankMenu.Items.Add(Menu("刷新", vm => vm.RefreshTreeCommand));
    }

    private MenuItem Menu(string header, Func<GalleryPageViewModel, ICommand> pick)
    {
        var item = new MenuItem { Header = UiLanguage.T(header), Tag = header };
        item.Click += (_, _) =>
        {
            if (_vm is null) return;
            var cmd = pick(_vm);
            if (cmd.CanExecute(null)) cmd.Execute(null);
        };
        return item;
    }

    /// <summary>菜单第一项使用动态主题资源，切换浅深色后仍保持正确对比。</summary>
    private static Control AiMenuHeader()
    {
        var star = new TextBlock { Text = "✦", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = UiLanguage.T("AI 设计"), FontWeight = FontWeight.SemiBold };
        label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextOnAccentBrush"));
        star.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextOnAccentBrush"));
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(star);
        panel.Children.Add(label);
        var pill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 6),
            Child = panel,
        };
        pill.Bind(Border.BackgroundProperty, new DynamicResourceExtension("AccentSolidBrush"));
        return pill;
    }

    private void Bind()
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as GalleryPageViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVmChanged;
        ApplyTool();
        ApplyZoom();
        ApplyPanel();
        ApplyEdit();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GalleryPageViewModel.ToolIndex)
            or nameof(GalleryPageViewModel.ColorIndex))
            ApplyTool();
        else if (e.PropertyName is nameof(GalleryPageViewModel.ThumbSize))
            ApplyZoom();
        else if (e.PropertyName is nameof(GalleryPageViewModel.PanelMode)
            or nameof(GalleryPageViewModel.PanelWidth))
            ApplyPanel();
        else if (e.PropertyName is nameof(GalleryPageViewModel.Editing)
            or nameof(GalleryPageViewModel.Preview))
            ApplyEdit();
    }

    /// <summary>编辑区开关：关掉时顺手清掉选中态，鼠标形状跟着变（编辑时十字，平时箭头）。</summary>
    private void ApplyEdit()
    {
        if (_vm is null || AiCanvas is null) return;
        if (!_vm.Editing) AiCanvas.ClearSelection();
        if (CanvasHost is not null)
            CanvasHost.Cursor = _vm.Editing
                ? new Cursor(StandardCursorType.Cross)
                : new Cursor(StandardCursorType.Arrow);
    }

    /// <summary>
    /// 侧栏四种宽度：标准（可拖拽）/ 加宽 / 全屏（左侧浏览收起）/ 收起（整块不占位，从右键菜单打开）。
    /// 用列宽而不是控件宽度，GridSplitter 拖动才不会打架。
    /// </summary>
    private void ApplyPanel()
    {
        if (_vm is null || RootGrid is null || RootGrid.ColumnDefinitions.Count < 3) return;
        // 列定义拿不到命名字段，按索引取：0=左侧浏览，1=中缝，2=AI 设计
        var left = RootGrid.ColumnDefinitions[0];
        var panel = RootGrid.ColumnDefinitions[2];
        var mode = _vm.PanelMode;
        ColSplitter.IsVisible = mode is GalleryPanelMode.Normal or GalleryPanelMode.Wide;
        switch (mode)
        {
            case GalleryPanelMode.Collapsed:
                left.Width = new GridLength(1, GridUnitType.Star);
                panel.Width = new GridLength(0);
                break;
            case GalleryPanelMode.Full:
                left.Width = new GridLength(0);
                panel.Width = new GridLength(1, GridUnitType.Star);
                break;
            case GalleryPanelMode.Wide:
                // 按比例而不是固定像素：固定 760 在 1296 宽的窗口里会把左侧浏览挤没
                left.Width = new GridLength(1, GridUnitType.Star);
                panel.Width = new GridLength(1, GridUnitType.Star);
                break;
            default:
                left.Width = new GridLength(1, GridUnitType.Star);
                panel.Width = new GridLength(Math.Clamp(_vm.PanelWidth,
                    GalleryPageViewModel.MinPanelWidth, GalleryPageViewModel.MaxPanelWidth));
                break;
        }
    }

    /// <summary>拖完中缝把实际宽度记回 ViewModel（下次进页面还是这个宽度）。</summary>
    private void SyncPanelWidth()
    {
        if (_vm is null || RootGrid is null || RootGrid.ColumnDefinitions.Count < 3) return;
        if (_vm.PanelMode is not (GalleryPanelMode.Normal or GalleryPanelMode.Wide)) return;
        var width = RootGrid.ColumnDefinitions[2].ActualWidth;
        if (width < GalleryPageViewModel.MinPanelWidth - 40) return;
        _vm.PanelWidth = width;
        if (_vm.PanelMode != GalleryPanelMode.Normal) _vm.PanelMode = GalleryPanelMode.Normal;
        ApplyPanel();
    }

    private void ApplyTool()
    {
        if (_vm is null || AiCanvas is null) return;
        AiCanvas.Tool = _vm.ToolKey;
        AiCanvas.MarkColor = _vm.CurrentColor;
    }

    /// <summary>缩略图缩放：只改布局的最小格子尺寸，不重新解码图片。</summary>
    private void ApplyZoom()
    {
        if (_vm is null) return;
        if (ThumbRepeater?.Layout is not UniformGridLayout layout) return;
        layout.MinItemWidth = _vm.ThumbSize;
        layout.MinItemHeight = _vm.ThumbHeight;
    }

    private void OnItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: GalleryItem item } || _vm is null) return;
        _vm.SelectedItem = item;

        // 双击直接打开原图；右键会在同一次按下里选中，然后由 ContextMenu 接管
        if (e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && _vm.OpenImageCommand.CanExecute(null))
            _vm.OpenImageCommand.Execute(null);
    }

    /// <summary>Ctrl + 滚轮缩放缩略图（不带 Ctrl 时照常滚动列表）。</summary>
    private void OnThumbWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        var step = e.Delta.Y > 0 ? 16 : -16;
        _vm.ThumbSize = Math.Clamp(_vm.ThumbSize + step,
            GalleryPageViewModel.MinThumb, GalleryPageViewModel.MaxThumb);
        e.Handled = true;
    }

    // 标记画布外面这层透明 Border 负责接住指针：坐标换算成画布坐标后交给画布，
    // 指针捕获也挂在 Border 上，鼠标拖到画布外面时笔画/拖动不会中断。
    private void OnCanvasPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!AiCanvas.BeginInteraction(e.GetPosition(AiCanvas), _vm?.Editing ?? false)) return;
        e.Pointer.Capture(CanvasHost);
        e.Handled = true;
    }

    private void OnCanvasMoved(object? sender, PointerEventArgs e)
        => AiCanvas.ExtendInteraction(e.GetPosition(AiCanvas));

    private void OnCanvasReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        AiCanvas.EndInteraction();
    }

    /// <summary>工具条上的垃圾桶：先删选中的那一个，没选中就整批清空。</summary>
    private void OnDeleteSelected(object? sender, RoutedEventArgs e)
    {
        if (AiCanvas is not null && AiCanvas.DeleteSelected()) return;
        if (_vm?.ClearMarksCommand.CanExecute(null) == true) _vm.ClearMarksCommand.Execute(null);
    }
}
