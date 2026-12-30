using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using DxWorkbench.App.Views.Dialogs;

namespace DxWorkbench.App.ViewModels;

public sealed record GalleryWorkspaceCard(string Id, string Name, IReadOnlyList<string> Paths)
{
    public string PathCount => $"包含 {Paths.Count} 个文件夹";
    public string PreviewPaths => Paths.Count == 0 ? "尚未添加文件夹"
        : string.Join("\n", Paths.Take(2).Select(FolderName)) + (Paths.Count > 2 ? $"\n另有 {Paths.Count - 2} 个文件夹" : "");
    public string AllPaths => string.Join("\n", Paths);
    public override string ToString() => Name;

    private static string FolderName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}

public partial class GalleryPageViewModel
{
    private sealed record WorkspaceResponse(IReadOnlyList<GalleryWorkspaceCard> Workspaces);
    private bool _replacingWorkspaces;
    private int _treeRequest;
    private int _imageRequest;
    private Task _folderLoad = Task.CompletedTask;

    [ObservableProperty] private IReadOnlyList<GalleryWorkspaceCard> _workspaces = [];
    [ObservableProperty] private GalleryWorkspaceCard? _activeWorkspace;
    [ObservableProperty] private string _workspaceSearch = "";

    public bool HasWorkspace => ActiveWorkspace is not null;
    public bool IsWorkspaceBoard => !HasWorkspace;
    public IReadOnlyList<GalleryWorkspaceCard> VisibleWorkspaces
    {
        get
        {
            var query = WorkspaceSearch.Trim();
            return query.Length == 0 ? Workspaces : Workspaces
                .Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || item.Paths.Any(path => path.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        }
    }
    public bool WorkspaceListEmpty => VisibleWorkspaces.Count == 0;
    public string WorkspaceEmptyText => Workspaces.Count == 0
        ? "新建工作区，把常用的图片文件夹集中在一起。"
        : "没有匹配的工作区。";

    partial void OnWorkspaceSearchChanged(string value) => NotifyWorkspaceFilter();
    partial void OnWorkspacesChanged(IReadOnlyList<GalleryWorkspaceCard> value) => NotifyWorkspaceFilter();

    private void NotifyWorkspaceFilter()
    {
        OnPropertyChanged(nameof(VisibleWorkspaces));
        OnPropertyChanged(nameof(WorkspaceListEmpty));
        OnPropertyChanged(nameof(WorkspaceEmptyText));
    }

    private async Task RefreshWorkspacesAsync()
    {
        var response = await Rpc.CallAsync("gallery.workspaces");
        ApplyWorkspaces(RpcTyped.Parse<WorkspaceResponse>(response).Value.Workspaces);
    }

    private void ApplyWorkspaces(IReadOnlyList<GalleryWorkspaceCard> items)
    {
        var previous = ActiveWorkspace;
        _replacingWorkspaces = true;
        try
        {
            Workspaces = items;
            ActiveWorkspace = items.FirstOrDefault(item => item.Id == previous?.Id);
        }
        finally { _replacingWorkspaces = false; }
        if (previous is not null && ActiveWorkspace is null) ResetWorkspaceView();
    }

    partial void OnActiveWorkspaceChanged(GalleryWorkspaceCard? value)
    {
        OnPropertyChanged(nameof(IsWorkspaceBoard));
        OnPropertyChanged(nameof(HasWorkspace));
        if (_replacingWorkspaces) return;
        ResetWorkspaceView();
        if (value is not null) _ = OpenWorkspaceTreeAsync(value.Id);
    }

    private void ResetWorkspaceView()
    {
        _treeRequest++;
        SelectedFolder = null;
        SelectedRoot = null;
        ClearFolderView();
        Folders.Clear();
        Roots.Clear();
        SearchText = "";
        IsEmpty = false;
        CountText = "";
        Status = "";
        if (PanelMode == GalleryPanelMode.Full) ClosePanel();
    }

    private async Task OpenWorkspaceTreeAsync(string id)
    {
        try { await LoadTreeAsync(); }
        catch (Exception error)
        {
            if (ActiveWorkspace?.Id == id) Status = "读取工作区失败：" + error.Message;
        }
    }

    [RelayCommand]
    private void EnterWorkspace(GalleryWorkspaceCard? item)
    {
        if (!Busy && item is not null) ActiveWorkspace = item;
    }

    [RelayCommand]
    internal void ReturnToWorkspaces()
    {
        if (!Busy) ActiveWorkspace = null;
    }

    [RelayCommand]
    private Task NewWorkspaceAsync() => EditWorkspaceAsync(null);

    [RelayCommand]
    private Task EditWorkspaceAsync(GalleryWorkspaceCard? item) => GuardAsync(async () =>
    {
        if (Ui.Shell is not { IsVisible: true } owner) return;
        var draft = await GalleryWorkspaceDialog.EditAsync(owner, item);
        if (draft is null) return;
        await Rpc.CallAsync("gallery.saveWorkspace", new { workspaceId = item?.Id, draft.Name, draft.Paths });
        await RefreshWorkspacesAsync();
    });

    [RelayCommand]
    private Task DeleteWorkspaceAsync(GalleryWorkspaceCard? item) => GuardAsync(async () =>
    {
        if (item is null || !await Ui.ConfirmAsync("删除工作区",
                $"移除「{item.Name}」及其中登记的路径？磁盘上的图片和文件夹仍会保留。", "删除工作区")) return;
        var response = await Rpc.CallAsync("gallery.deleteWorkspace", new { workspaceId = item.Id });
        ApplyWorkspaces(RpcTyped.Parse<WorkspaceResponse>(response).Value.Workspaces);
    });

    [RelayCommand]
    private Task MoveWorkspaceUpAsync(GalleryWorkspaceCard? item) => MoveWorkspaceAsync(item, -1);

    [RelayCommand]
    private Task MoveWorkspaceDownAsync(GalleryWorkspaceCard? item) => MoveWorkspaceAsync(item, 1);

    private Task MoveWorkspaceAsync(GalleryWorkspaceCard? item, int direction) => GuardAsync(async () =>
    {
        if (item is null) return;
        var response = await Rpc.CallAsync("gallery.moveWorkspace", new { workspaceId = item.Id, direction });
        ApplyWorkspaces(RpcTyped.Parse<WorkspaceResponse>(response).Value.Workspaces);
    });
}
