using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class GalleryPageViewModel
{
    private void ClearFolderView()
    {
        _imageRequest++;
        _thumbCts?.Cancel();
        SelectedItem = null;
        NoteText = "";
        NoteDirty = false;
        FolderPath = "";
        _all.Clear();
        Items.Clear();
        IsEmpty = false;
        PreviewInfo = "从左边选一个文件夹开始";
    }

    private async Task LoadImagesAsync(string folder)
    {
        var request = ++_imageRequest;
        _thumbCts?.Cancel();
        try
        {
            var res = await Rpc.CallAsync("gallery.images",
                new { folder, recursive = Recursive }, 120000);
            if (request != _imageRequest) return;
            _all.Clear();
            if (res.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    _all.Add(new GalleryItem
                    {
                        Path = Str(it, "path"),
                        Name = Str(it, "name"),
                        Size = Int(it, "size"),
                        Mtime = Dbl(it, "mtime"),
                        Note = Str(it, "note"),
                    });
                }
            }
            ApplyFilter();
        }
        catch (Exception e)
        {
            if (request == _imageRequest) Status = "读取图片失败：" + e.Message;
        }
    }

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        Items.Clear();
        foreach (var item in _all)
        {
            if (q.Length > 0 &&
                !item.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Note.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            Items.Add(item);
        }
        CountText = q.Length > 0
            ? $"{Items.Count} / {_all.Count} 张（已筛选）"
            : $"{_all.Count} 张图片";
        IsEmpty = _all.Count == 0;
        SelectedItem = null;
        Preview = null;
        PreviewInfo = _all.Count == 0 ? "这个文件夹里没有图片" : "在中间点一张图查看";
        _ = LoadThumbsAsync();
    }

    private async Task LoadThumbsAsync()
    {
        _thumbCts?.Cancel();
        var cts = new CancellationTokenSource();
        _thumbCts = cts;
        var queue = Items.Take(1500).ToList();
        var tasks = queue.Select(async item =>
        {
            if (cts.IsCancellationRequested) return;
            var bmp = await Thumbs.LoadAsync(item.Path, ThumbDecodeWidth).ConfigureAwait(false);
            if (bmp is not null && !cts.IsCancellationRequested)
                Ui.OnUi(() => { if (!cts.IsCancellationRequested) item.Thumb = bmp; });
        });
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // 切换文件夹导致的取消，忽略
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnRecursiveChanged(bool value)
    {
        if (SelectedFolder is { Exists: true } folder) _folderLoad = LoadImagesAsync(folder.Path);
    }

    partial void OnSelectedItemChanged(GalleryItem? value)
    {
        foreach (var item in Items) item.IsSelected = ReferenceEquals(item, value);
        Editing = false;   // 换图时编辑区自动收起，免得带着上一张的选中态
        Marks.Clear();
        _previewFull?.Dispose();
        _previewFull = null;
        Preview = null;
        if (value is null) return;
        NoteText = value.Note;
        _suppressNote = true;
        NoteDirty = false;
        _suppressNote = false;
        _ = LoadPreviewAsync(value);
    }

    private async Task LoadPreviewAsync(GalleryItem item)
    {
        try
        {
            var res = await Rpc.CallAsync("gallery.info", new { path = item.Path }, 20000);
            if (!ReferenceEquals(SelectedItem, item)) return;
            PreviewInfo = $"{Int(res, "width")}×{Int(res, "height")} · {Str(res, "format")} · {item.SizeText}";
            var bmp = await Task.Run(() =>
            {
                try
                {
                    using var fs = File.OpenRead(item.Path);
                    return Bitmap.DecodeToWidth(fs, 1400);
                }
                catch
                {
                    return null;
                }
            });
            if (!ReferenceEquals(SelectedItem, item)) { bmp?.Dispose(); return; }
            _previewFull = bmp;
            Preview = bmp;
        }
        catch (Exception e)
        {
            if (ReferenceEquals(SelectedItem, item)) PreviewInfo = "读不到这张图：" + e.Message;
        }
    }

    partial void OnNoteTextChanged(string value)
    {
        if (!_suppressNote) NoteDirty = true;
    }
}
