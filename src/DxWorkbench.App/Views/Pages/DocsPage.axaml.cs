using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Controls;
using Avalonia.Threading;
using System.ComponentModel;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class DocsPage : UserControl
{
    public DocsPage()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Hook();
        DetachedFromVisualTree += (_, _) => { if(_vm is not null)_vm.PropertyChanged-=OnVmChanged;_vm=null; };
        DataContextChanged += (_,_) => Hook();
        MarkdownReader.DocumentLink += target => {
            if (DataContext is not DocsPageViewModel vm) return;
            var id = target.Split('#')[0];
            var match = vm.Docs.FirstOrDefault(x => x.Id == id || Path.GetFileName(x.Path).Equals(Path.GetFileName(id), StringComparison.OrdinalIgnoreCase));
            if (match is not null) vm.SelectedDoc = match; else vm.Status = "关联文档尚未本地化";
        };
    }


    private async void SelectImport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DocsPageViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try { var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "选择 Markdown、图片或离线资料包", AllowMultiple = false }); if (files.Count > 0) vm.LocalFileInput = files[0].TryGetLocalPath() ?? ""; }
        catch (Exception ex) { vm.Status = "选择文件失败：" + ex.Message; }
    }
    private async void SelectExport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DocsPageViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try { var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "保存离线资料包", SuggestedFileName = "工作台资料-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip", DefaultExtension = "zip" }); if (file is not null) vm.ArchivePath = file.TryGetLocalPath() ?? ""; }
        catch (Exception ex) { vm.Status = "选择保存位置失败：" + ex.Message; }
    }

    private DocsPageViewModel? _vm;

    private void Hook()
    {
        if (DataContext is not DocsPageViewModel vm || ReferenceEquals(vm, _vm)) return;
        if(_vm is not null)_vm.PropertyChanged-=OnVmChanged;
        _vm = vm;
        vm.PropertyChanged += OnVmChanged;
    }
    private void OnVmChanged(object? sender,PropertyChangedEventArgs e)
    { if(e.PropertyName is "MatchIndex" or "Content")Dispatcher.UIThread.Post(ScrollToHit); }

    /// <summary>按命中的字符位置估算行号，滚动到那一行附近。</summary>
    private void ScrollToHit()
    {
        if (_vm is null || BodyScroll is null) return;
        var (start, _) = _vm.CurrentHit();
        if (start < 0) return;
        var line = CountLines(_vm.Content, start);
        // 等宽 12.5px 的行高约 18px；减 3 行让命中位置出现在视口上方
        BodyScroll.Offset = BodyScroll.Offset.WithY(Math.Max(0, (line - 3) * 18));
    }

    private static int CountLines(string text, int at)
    {
        var n = 1;
        for (var i = 0; i < at && i < text.Length; i++)
            if (text[i] == '\n') n++;
        return n;
    }
}
