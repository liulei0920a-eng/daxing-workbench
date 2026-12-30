using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Views.Pages;

public partial class AiPage : UserControl
{
    private AiPageViewModel? _vm;

    public AiPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind();
        AddHandler(KeyDownEvent, OnKeyDownTunnel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void Bind()
    {
        if (_vm is not null) _vm.Messages.CollectionChanged -= OnMessagesChanged;
        _vm = DataContext as AiPageViewModel;
        if (_vm is null) return;
        _vm.Messages.CollectionChanged += OnMessagesChanged;
    }

    // 输入框里 Ctrl+Enter 直接发送（和界面上的提示一致）
    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (!ChatInputBox.IsKeyboardFocusWithin || _vm?.Busy == true) return;
        if (e.Key != Key.Enter) return;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (_vm?.SendCommand.CanExecute(null) != true) return;
        _vm.SendCommand.Execute(null);
        e.Handled = true;
    }

    // 流式回答会不断加长最后一条，滚到底才看得到最新内容
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => Dispatcher.UIThread.Post(ScrollToEnd, DispatcherPriority.Background);

    private void ScrollToEnd()
    {
        if (_vm is null || _vm.Messages.Count == 0) return;
        ChatList.ScrollIntoView(_vm.Messages[^1]);
    }

    private void OpenTemplateFile_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MediaFile file } && DataContext is AiPageViewModel vm)
            vm.OpenResultCommand.Execute(file);
    }
}
