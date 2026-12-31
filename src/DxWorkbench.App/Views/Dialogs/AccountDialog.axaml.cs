using Avalonia.Controls;
using DxWorkbench.App.Services;
using Avalonia.Interactivity;

namespace DxWorkbench.App.Views.Dialogs;

public sealed record AccountEdit(string Label, string Username, string Password, bool Enabled);

public partial class AccountDialog : Window
{
    public AccountDialog()
    {
        InitializeComponent();
    }

    public AccountEdit? Result { get; private set; }

    public static async Task<AccountEdit?> ShowAsync(Window owner, string? label,
        string? username, bool enabled, bool isNew, bool passwordSet = false)
    {
        var dlg = new AccountDialog();
        dlg.HeaderText.Text = UiLanguage.T(isNew ? "添加账号" : "编辑账号");
        dlg.LabelBox.Text = label ?? "";
        dlg.UserBox.Text = username ?? "";
        dlg.EnabledBox.IsChecked = enabled;
        if (isNew)
            dlg.PassBox.Watermark = UiLanguage.T("登录密码（可留空，之后再填）");
        else
            dlg.PassBox.Watermark = UiLanguage.T(passwordSet
                ? "已保存密码，留空表示不修改"
                : "还没有密码，留空表示暂不设置");

        var ok = await dlg.ShowDialog<bool>(owner);
        return ok ? dlg.Result : null;
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var username = (UserBox.Text ?? "").Trim();
        if (username.Length == 0)
        {
            HintText.Text = UiLanguage.T("账号不能为空，请填写手机号或邮箱。");
            HintText.Foreground = Services.ThemeService.Brush("DangerBrush");
            UserBox.Focus();
            return;
        }
        var label = (LabelBox.Text ?? "").Trim();
        Result = new AccountEdit(label.Length == 0 ? username : label,
            username, PassBox.Text ?? "", EnabledBox.IsChecked == true);
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
