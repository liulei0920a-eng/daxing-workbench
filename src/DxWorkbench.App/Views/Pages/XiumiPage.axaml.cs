using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class XiumiPage : UserControl
{
    private PortalAccountRow? _contextPortalRow;

    public XiumiPage()
    {
        InitializeComponent();
        // 隧道阶段捕获右键：ListBoxItem 会先处理并标记 PointerPressed，普通冒泡处理器收不到事件，
        // 导致右键菜单点「复制后台账号」时拿不到当前行、看起来没反应。
        AddHandler(PointerPressedEvent, OnPortalAccountPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>双击秀米账号行直接弹编辑窗（和右侧「编辑」按钮同一条流程）。</summary>
    private async void OnAccountDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not XiumiPageViewModel vm) return;
        var row = FindRow(e.Source as Visual);
        if (row is null) return;
        e.Handled = true;
        vm.SelectedAccount = row;
        await vm.EditRowAsync(row);
    }

    /// <summary>双击网站后台账号行直接弹编辑窗（和右侧「编辑后台账号」同一条流程）。</summary>
    private async void OnPortalAccountDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not XiumiPageViewModel vm) return;
        var row = FindPortalRow(e.Source as Visual);
        if (row is null) return;
        e.Handled = true;
        vm.SelectedPortalAccount = row;
        await vm.EditPortalRowAsync(row);
    }

    private void OnPortalAccountPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        _contextPortalRow = FindPortalRow(e.Source as Visual);
        if (_contextPortalRow is not null && DataContext is XiumiPageViewModel vm)
            vm.SelectedPortalAccount = _contextPortalRow;
    }

    private void OnDuplicatePortalAccountClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not XiumiPageViewModel vm) return;
        var row = _contextPortalRow ?? vm.SelectedPortalAccount;
        if (row is null) return;
        vm.SelectedPortalAccount = row;
        vm.DuplicatePortalAccountCommand.Execute(null);
    }

    private async void OnEditPortalAccountClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not XiumiPageViewModel vm) return;
        var row = _contextPortalRow ?? vm.SelectedPortalAccount;
        if (row is null) return;
        vm.SelectedPortalAccount = row;
        await vm.EditPortalRowAsync(row);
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

    private static PortalAccountRow? FindPortalRow(Visual? v)
    {
        while (v is not null)
        {
            if (v is Control { DataContext: PortalAccountRow row }) return row;
            v = v.GetVisualParent();
        }
        return null;
    }
}