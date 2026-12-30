using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace DxWorkbench.App.Views.Dialogs;

public partial class PromptDialog : Window
{
    public PromptDialog()
    {
        InitializeComponent();
        Opened += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            { e.Handled = true; Confirm(); }
        }, RoutingStrategies.Tunnel);
    }
    public string? Result { get; private set; }

    public void Configure(string title, string label, string initial, bool multiline, bool password)
    {
        Title = title;
        HeaderText.Text = title;
        LabelText.Text = label;
        InputBox.Text = initial;
        InputBox.PasswordChar = password ? '●' : '\0';
        InputBox.AcceptsReturn = multiline;
        InputBox.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        InputBox.Height = multiline ? 140 : double.NaN;
        ConfirmAction.IsDefault = !multiline;
    }
    private void Confirm() { Result = InputBox.Text ?? ""; Close(Result); }
    private void OnConfirm(object? sender, RoutedEventArgs e) => Confirm();
    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
