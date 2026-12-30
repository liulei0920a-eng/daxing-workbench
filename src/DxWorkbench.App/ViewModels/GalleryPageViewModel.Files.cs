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
    // ------------------------------------------------------------ 文件夹 / 导入
    [RelayCommand]
    private Task AddRootAsync() => GuardAsync(async () =>
    {
        if (ActiveWorkspace is not { } workspace) return;
        var dir = await Ui.PickFolderAsync("添加工作区文件夹");
        if (dir is null) return;
        await Rpc.CallAsync("gallery.addRoot", new { path = dir, workspaceId = workspace.Id }, 30000);
        await RefreshWorkspacesAsync();
        await LoadTreeAsync(dir);
        Status = "已添加：" + dir;
    });

    /// <summary>把来源文件夹的文件按原结构剪切进当前打开的文件夹，用于换电脑后的数据转移。</summary>
    [RelayCommand]
    private Task MigrateAsync() => GuardAsync(async () =>
    {
        var result = await FileMigrateUi.RunAsync(Rpc, FolderPath, "产品图管理");
        if (result.Length > 0)
        {
            Status = result;
            await LoadTreeAsync(FolderPath);
        }
    }, "正在迁移文件…");

    [RelayCommand]
    private Task RemoveRootAsync() => GuardAsync(async () =>
    {
        var node = SelectedFolder;
        if (node is null || ActiveWorkspace is not { } workspace) return;
        var root = node.IsRoot ? node : Roots.FirstOrDefault(folder => folder.Path == node.RootPath);
        if (root is null) return;
        if (!await Ui.ConfirmAsync("移除文件夹",
                $"从管理列表移除：\n{root.Path}\n\n仅移除管理入口，不会删除或移动任何文件。")) return;
        await Rpc.CallAsync("gallery.removeRoot", new { path = root.Path, workspaceId = workspace.Id }, 30000);
        await RefreshWorkspacesAsync();
        await LoadTreeAsync();
        Status = "已移除：" + root.Name;
    });

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (string.IsNullOrEmpty(FolderPath)) return;
        try { await Rpc.CallAsync("sys.openPath", new { path = FolderPath }, 10000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task RefreshTreeAsync()
    {
        await LoadTreeAsync();
        Status = "已刷新";
    }

    [RelayCommand]
    private Task ImportImagesAsync() => GuardAsync(async () =>
    {
        if (SelectedFolder is null)
        {
            await Ui.InfoAsync("提示", "先在左侧选择一个文件夹");
            return;
        }
        var files = await Ui.PickFilesAsync("导入产品图片（可多选）",
            ("图片", new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif" }));
        if (files is null || files.Count == 0) return;
        var r = await Rpc.CallAsync("gallery.import",
            new { folder = SelectedFolder.Path, paths = files }, 300000);
        await LoadTreeAsync(SelectedFolder.Path);
        Status = $"已导入 {Int(r, "ok")} 张";
    });

    [RelayCommand]
    private Task ImportFolderAsync() => GuardAsync(async () =>
    {
        if (SelectedFolder is null)
        {
            await Ui.InfoAsync("提示", "先在左侧选择一个文件夹");
            return;
        }
        var src = await Ui.PickFolderAsync("选择要导入的图片文件夹");
        if (src is null) return;
        if (!await Ui.ConfirmAsync("导入确认",
                $"把该文件夹里的图片复制到：\n{SelectedFolder.Path}\n\n只复制，不会移动或删除源文件。")) return;
        var r = await Rpc.CallAsync("gallery.importFolder",
            new { folder = SelectedFolder.Path, source = src }, 300000);
        await LoadTreeAsync(SelectedFolder.Path);
        Status = $"已导入 {Int(r, "ok")} / {Int(r, "total")} 张";
    });

    // ------------------------------------------------------------ 单张操作
    [RelayCommand]
    private async Task OpenImageAsync()
    {
        var item = SelectedItem;
        if (item is null) return;
        try { await Rpc.CallAsync("sys.openPath", new { path = item.Path }, 10000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task RevealAsync()
    {
        var item = SelectedItem;
        if (item is null) return;
        try { await Rpc.CallAsync("sys.reveal", new { path = item.Path }, 10000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task CopyImageAsync()
    {
        var item = SelectedItem;
        if (item is null) return;
        try
        {
            await Rpc.CallAsync("gallery.copy", new { path = item.Path }, 30000);
            Status = "已复制到剪贴板，Ctrl+V 可直接粘贴";
        }
        catch (Exception e) { await Ui.InfoAsync("复制失败", e.Message); }
    }

    [RelayCommand]
    private Task SaveAsAsync() => GuardAsync(async () =>
    {
        var item = SelectedItem;
        if (item is null) return;
        var dest = await Ui.PickFileAsync("另存为", true, item.Name,
            ("图片", new[] { "*" + Path.GetExtension(item.Name) }));
        if (dest is null) return;
        await Rpc.CallAsync("gallery.saveAs", new { path = item.Path, dest }, 60000);
        Status = "已另存为：" + dest;
    });

    [RelayCommand]
    private Task RenameAsync() => GuardAsync(async () =>
    {
        var item = SelectedItem;
        if (item is null) return;
        var cur = Path.GetFileNameWithoutExtension(item.Name);
        var name = await Ui.PromptAsync("重命名", "新文件名（不用写扩展名）", cur);
        if (string.IsNullOrWhiteSpace(name) || name == cur) return;
        var res = await Rpc.CallAsync("gallery.rename", new { path = item.Path, name }, 30000);
        var newPath = Str(res, "path");
        await LoadTreeAsync(SelectedFolder?.Path);
        var moved = _all.FirstOrDefault(x => x.Path == newPath);
        if (moved is not null)
        {
            var idx = Items.IndexOf(moved);
            Items.Remove(moved);
            Items.Insert(Math.Clamp(idx, 0, Items.Count), moved);
            SelectedItem = moved;
        }
        Status = "已重命名：" + Str(res, "name");
    });

    [RelayCommand]
    private Task DeleteAsync() => GuardAsync(async () =>
    {
        var item = SelectedItem;
        if (item is null) return;
        var extra = item.HasNote ? "\n\n这张图有备注，会一并清除。" : "";
        if (!await Ui.ConfirmAsync("删除确认",
                $"将这张图片移入 Windows 回收站：\n{item.Name}\n\n位置：{item.Folder}\n\n移入回收站后可以还原。{extra}")) return;
        await Rpc.CallAsync("gallery.delete", new { paths = new[] { item.Path } }, 60000);
        _all.Remove(item);
        Items.Remove(item);
        SelectedItem = null;
        CountText = $"{_all.Count} 张图片";
        Status = "已移入回收站";
    });

    [RelayCommand]
    private async Task InfoAsync()
    {
        var item = SelectedItem;
        if (item is null) return;
        try
        {
            var res = await Rpc.CallAsync("gallery.info", new { path = item.Path }, 20000);
            var text = $"""
                文件名：{Str(res, "name")}
                尺寸：{Int(res, "width")} × {Int(res, "height")}（{Str(res, "format")}）
                大小：{item.SizeText}
                位置：{Str(res, "folder")}
                备注：{(string.IsNullOrEmpty(Str(res, "note")) ? "（无）" : Str(res, "note"))}
                """;
            await Ui.InfoAsync("图片属性", text);
        }
        catch (Exception e) { await Ui.InfoAsync("读取失败", e.Message); }
    }

    [RelayCommand]
    private async Task SaveNoteAsync()
    {
        var item = SelectedItem;
        if (item is null) return;
        try
        {
            await Rpc.CallAsync("gallery.note", new { path = item.Path, text = NoteText }, 20000);
            item.Note = NoteText.Trim();
            NoteDirty = false;
            Status = "备注已保存";
        }
        catch (Exception e) { await Ui.InfoAsync("保存失败", e.Message); }
    }

    /// <summary>右键菜单里的「备注…」：弹框写，写完直接存。</summary>
    [RelayCommand]
    private Task NoteDialogAsync() => GuardAsync(async () =>
    {
        var item = SelectedItem;
        if (item is null) return;
        var text = await Ui.PromptAsync("备注",
            $"给「{item.Name}」写一句备注（留空即清除）", item.Note, multiline: true);
        if (text is null) return;
        var note = text.Trim();
        await Rpc.CallAsync("gallery.note", new { path = item.Path, text = note }, 20000);
        item.Note = note;
        _suppressNote = true;
        NoteText = note;
        NoteDirty = false;
        _suppressNote = false;
        Status = note.Length > 0 ? "备注已保存" : "备注已清除";
    });
}
