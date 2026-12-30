using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DxWorkbench.App.Views.Dialogs;

public partial class MessageDialog : Window
{
    public MessageDialog() => InitializeComponent();
    public bool Confirmed { get; private set; }

    public void Configure(string title, string message, string confirm = "知道了", string? cancel = null)
    {
        Title = title;
        HeaderText.Text = title;
        MessageText.Text = message;
        ConfirmAction.Content = confirm;
        CancelAction.Content = cancel ?? "取消";
        CancelAction.IsVisible = cancel is not null;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) { Confirmed = true; Close(true); }
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
