using Avalonia.Controls;
using DxWorkbench.App.Services;
using Avalonia.Interactivity;

namespace DxWorkbench.App.Views.Dialogs;

public sealed record PortalAccountEdit(string Label, string Portal, string Username, string Password,
    bool Enabled, string Lang, string Account, string Category);

public partial class PortalAccountDialog : Window
{
    private bool _isNew;
    private bool _passwordSet;

    public PortalAccountDialog()
    {
        InitializeComponent();
    }

    public PortalAccountEdit? Result { get; private set; }

    public static (string? Error, PortalAccountEdit? Edit) Validate(string? label, string? portal, string? username,
        string? password, bool enabled, string? lang, string? account, string? category, bool isNew, bool passwordSet)
    {
        var user = (username ?? "").Trim();
        if (user.Length == 0) return ("后台登录账号不能为空。", null);
        var address = (portal ?? "").Trim();
        if (address.Length == 0) return ("请填写网站会员中心地址（webportal.top 子域名）。", null);
        if (!address.Contains("webportal.top", StringComparison.OrdinalIgnoreCase))
            return ("会员中心地址需为 webportal.top 子域名（HTTPS），例如 账号.webportal.top。", null);
        var pass = password ?? "";
        if ((isNew || !passwordSet) && pass.Length == 0)
            return ("请填写网站后台登录密码，用于自动登录并用 Windows DPAPI 加密保存在本机。", null);
        var normalizedLabel = (label ?? "").Trim();
        return (null, new PortalAccountEdit(
            normalizedLabel.Length == 0 ? user : normalizedLabel,
            address,
            user,
            pass,
            enabled,
            lang == "en" ? "en" : "zh",
            (account ?? "").Trim(),
            (category ?? "").Trim()));
    }

    public static async Task<PortalAccountEdit?> ShowAsync(Window owner, string? label, string? portal,
        string? username, bool enabled, string? lang, string? account, string? category,
        bool isNew, bool passwordSet = false)
    {
        var dlg = new PortalAccountDialog { _isNew = isNew, _passwordSet = passwordSet };
        dlg.HeaderText.Text = UiLanguage.T(isNew ? "添加网站后台账号" : "编辑网站后台账号");
        dlg.LabelBox.Text = label ?? "";
        dlg.PortalBox.Text = portal ?? "";
        dlg.UserBox.Text = username ?? "";
        dlg.LangBox.SelectedIndex = lang == "en" ? 1 : 0;
        dlg.AccountBox.Text = account ?? "";
        dlg.CategoryBox.Text = category ?? "";
        dlg.EnabledBox.IsChecked = enabled;
        dlg.PassBox.Watermark = UiLanguage.T(isNew
            ? "登录密码（用于自动登录，必填）"
            : passwordSet
                ? "已保存密码，留空表示不修改"
                : "还没有密码，请填写登录密码");
        var ok = await dlg.ShowDialog<bool>(owner);
        return ok ? dlg.Result : null;
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var (error, edit) = Validate(LabelBox.Text, PortalBox.Text, UserBox.Text, PassBox.Text,
            EnabledBox.IsChecked == true, LangBox.SelectedIndex == 1 ? "en" : "zh",
            AccountBox.Text, CategoryBox.Text, _isNew, _passwordSet);
        if (error is not null)
        {
            HintText.Text = UiLanguage.T(error);
            HintText.Foreground = Services.ThemeService.Brush("DangerBrush");
            if (error.Contains("密码", StringComparison.Ordinal)) PassBox.Focus();
            else if (error.Contains("账号", StringComparison.Ordinal)) UserBox.Focus();
            else PortalBox.Focus();
            return;
        }
        Result = edit;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}