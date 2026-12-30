using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;
public partial class GalleryPageViewModel
{
    [RelayCommand] private void OpenLocalLibrary() => PageNav.Go("docs#assets");

    [RelayCommand] private Task AddSelectedToLibraryAsync() => GuardAsync(async () =>
    {
        var item = SelectedItem ?? throw new InvalidOperationException("请先选择一张本机图片");
        await Rpc.LibraryAddImageAsync(item.Path, note: item.HasNote ? item.Note : null);
        Status = "图片已添加到本地资料库";
    });
}
