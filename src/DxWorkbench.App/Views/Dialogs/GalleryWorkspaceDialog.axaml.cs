using Avalonia.Controls;
using Avalonia.Interactivity;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Dialogs;

public partial class GalleryWorkspaceDialog : Window
{
    public sealed record Draft(string Name, string[] Paths);

    public GalleryWorkspaceDialog() => InitializeComponent();

    public static Task<Draft?> EditAsync(Window owner, GalleryWorkspaceCard? item)
    {
        var dialog = new GalleryWorkspaceDialog();
        dialog.Heading.Text = dialog.Title = UiLanguage.T(item is null ? "新建工作区" : "编辑工作区");
        dialog.NameBox.Text = item?.Name ?? "";
        dialog.PathsBox.Text = item is null ? "" : string.Join(Environment.NewLine, item.Paths);
        return dialog.ShowDialog<Draft?>(owner);
    }

    private string[] Paths() => (PathsBox.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim().Trim('"')).Where(line => line.Length > 0).ToArray();

    private async void OnPickFolder(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (await Ui.PickFolderAsync(this, "选择工作区文件夹") is { } folder)
                PathsBox.Text = string.Join(Environment.NewLine, Paths().Append(folder).Distinct());
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private void OnSave(object? sender, RoutedEventArgs args)
    {
        var name = NameBox.Text?.Trim() ?? "";
        var paths = Paths();
        if (name.Length == 0) { ShowError("请输入工作区名称"); NameBox.Focus(); return; }
        if (paths.Any(path => !Path.IsPathFullyQualified(path)))
        { ShowError("每行请输入一个完整的文件夹路径"); PathsBox.Focus(); return; }
        Close(new Draft(name, paths));
    }

    private void ShowError(string message) { ErrorText.Text = UiLanguage.T(message); ErrorText.IsVisible = true; }
    private void OnCancel(object? sender, RoutedEventArgs args) => Close(null);
}
