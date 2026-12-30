using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace DxWorkbench.App.Services;

/// <summary>
/// 界面小工具：消息框、输入框、文件/文件夹选择。
/// 消息和输入对话框使用共享 XAML 样式，保持和主界面同一套配色与字体。
/// </summary>
public static class Ui
{
    public static Window? Shell { get; set; }

    public static Task InfoAsync(string title, string message) => ShowAsync(title, message, "知道了", null);

    public static async Task UpdateAvailableAsync(string version, string current, string size, string? notes)
    {
        var dialog = new DxWorkbench.App.Views.Dialogs.UpdateDialog();
        dialog.Configure(version, current, size, notes);
        if (Shell is { IsVisible: true } owner)
        {
            await dialog.ShowDialog<bool>(owner);
            return;
        }
        var closed = new TaskCompletionSource<bool>();
        dialog.Closed += (_, _) => closed.TrySetResult(dialog.Confirmed);
        dialog.Show();
        await closed.Task;
    }

    public static Task<bool> ConfirmAsync(string title, string message,
        string ok = "确定", string cancel = "取消") => ShowAsync(title, message, ok, cancel);

    public static async Task<bool> InstallPluginAsync(
        DxWorkbench.App.Views.Dialogs.PluginInstallInfo info,
        Func<string?, DxWorkbench.App.Views.Dialogs.PluginAiSelection?, Task> install,
        Func<string?, Task<DxWorkbench.App.Views.Dialogs.PluginAiModels>>? loadModels = null)
    {
        var dialog = new DxWorkbench.App.Views.Dialogs.PluginInstallDialog();
        dialog.Configure(info, install, loadModels);
        if (Shell is { IsVisible: true } owner) return await dialog.ShowDialog<bool>(owner);
        var closed = new TaskCompletionSource<bool>();
        dialog.Closed += (_, _) => closed.TrySetResult(dialog.Installed);
        dialog.Show();
        return await closed.Task;
    }

    private static async Task<bool> ShowAsync(string title, string message, string ok, string? cancel)
    {
        var dialog = new DxWorkbench.App.Views.Dialogs.MessageDialog();
        dialog.Configure(UiLanguage.T(title), UiLanguage.T(message), UiLanguage.T(ok), cancel == null ? null : UiLanguage.T(cancel));
        if (Shell is { IsVisible: true } owner) return await dialog.ShowDialog<bool>(owner);
        var closed = new TaskCompletionSource<bool>();
        dialog.Closed += (_, _) => closed.TrySetResult(dialog.Confirmed);
        dialog.Show();
        return await closed.Task;
    }

    public static async Task<string?> PromptAsync(string title, string label,
        string initial = "", bool multiline = false, bool password = false)
    {
        var dialog = new DxWorkbench.App.Views.Dialogs.PromptDialog();
        dialog.Configure(UiLanguage.T(title), UiLanguage.T(label), initial, multiline, password);
        if (Shell is { IsVisible: true } owner) return await dialog.ShowDialog<string?>(owner);
        var closed = new TaskCompletionSource<string?>();
        dialog.Closed += (_, _) => closed.TrySetResult(dialog.Result);
        dialog.Show();
        return await closed.Task;
    }

    public static async Task<string?> PickFileAsync(string title, bool save = false,
        string? suggestedName = null, params (string Name, string[] Patterns)[] filters)
    {
        var top = Shell;
        if (top is null) return null;
        var sp = top.StorageProvider;

        var types = new List<FilePickerFileType>();
        foreach (var (name, patterns) in filters)
            types.Add(new FilePickerFileType(name) { Patterns = patterns });

        if (save)
        {
            var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = UiLanguage.T(title),
                SuggestedFileName = suggestedName,
                FileTypeChoices = types.Count > 0 ? types : null,
                DefaultExtension = Path.GetExtension(suggestedName)?.TrimStart('.') is { Length: > 0 } ext ? ext : "json",
                ShowOverwritePrompt = true,
            });
            return file?.TryGetLocalPath();
        }

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiLanguage.T(title),
            AllowMultiple = false,
            FileTypeFilter = types.Count > 0 ? types : null,
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>多选文件。返回 null 表示取消。</summary>
    public static Task<List<string>?> PickFilesAsync(string title,
        params (string Name, string[] Patterns)[] filters)
        => PickFilesAsync(Shell, title, filters);

    public static async Task<List<string>?> PickFilesAsync(Window? owner, string title,
        params (string Name, string[] Patterns)[] filters)
    {
        var top = owner ?? Shell;
        if (top is null) return null;
        var sp = top.StorageProvider;

        var types = new List<FilePickerFileType>();
        foreach (var (name, patterns) in filters)
            types.Add(new FilePickerFileType(name) { Patterns = patterns });

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiLanguage.T(title),
            AllowMultiple = true,
            FileTypeFilter = types.Count > 0 ? types : null,
        });
        if (files.Count == 0) return null;
        var outList = new List<string>();
        foreach (var f in files)
        {
            var p = f.TryGetLocalPath();
            if (!string.IsNullOrEmpty(p)) outList.Add(p);
        }
        return outList.Count > 0 ? outList : null;
    }

    public static Task<string?> PickFolderAsync(string title, string? startAt = null)
        => PickFolderAsync(Shell, title, startAt);

    public static async Task<string?> PickFolderAsync(Window? owner, string title, string? startAt = null)
    {
        var top = owner ?? Shell;
        if (top is null) return null;
        IStorageFolder? start = null;
        if (!string.IsNullOrWhiteSpace(startAt) && Directory.Exists(startAt))
        {
            try { start = await top.StorageProvider.TryGetFolderFromPathAsync(startAt); }
            catch { start = null; }
        }
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = UiLanguage.T(title),
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
