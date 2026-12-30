using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class GalleryPageViewModel
{
    [RelayCommand]
    private void OpenBatch()
    {
        if (FolderPath.Length > 0) ImageBatchPageViewModel.QueueSource(FolderPath);
        PageNav.Go("imagebatch");
    }
}
