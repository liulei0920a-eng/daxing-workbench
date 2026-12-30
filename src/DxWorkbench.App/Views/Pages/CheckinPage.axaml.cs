using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class CheckinPage : UserControl
{
    public CheckinPage() => InitializeComponent();

    /// <summary>双击账号行直接弹编辑窗（和右侧「编辑」按钮同一条流程）。</summary>
    private async void OnAccountDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not CheckinPageViewModel vm) return;
        var row = FindRow(e.Source as Visual);
        if (row is null) return;          // 双击落在列表空白处不弹
        e.Handled = true;
        vm.SelectedAccount = row;
        await vm.EditRowAsync(row);
    }

    private static AccountRow? FindRow(Visual? v)
    {
        while (v is not null)
        {
            if (v is Control { DataContext: AccountRow row }) return row;
            v = v.GetVisualParent();
        }
        return null;
    }
}
