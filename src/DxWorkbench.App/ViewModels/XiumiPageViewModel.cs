using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using DxWorkbench.App.Views.Dialogs;

namespace DxWorkbench.App.ViewModels;

public partial class PortalAccountRow : ObservableObject
{
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _portal = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _passwordSet;
    [ObservableProperty] private string _lang = "zh";
    [ObservableProperty] private string _targetAccount = "";
    [ObservableProperty] private string _category = "";

    private string _newPassword = "";

    public string NewPassword
    {
        get => _newPassword;
        set
        {
            var v = value ?? "";
            if (_newPassword == v) return;
            _newPassword = v;
            RefreshPassword();
        }
    }

    public bool HasPendingPassword => _newPassword.Length > 0;
    public string PasswordText => HasPendingPassword ? "待保存" : PasswordSet ? "已保存" : "未设置";
    public string StateText => Enabled ? "启用" : "停用";
    public string LangText => Lang == "en" ? "English（en）" : "中文（zh）";
    public string PortalText => Portal.Length > 0 ? Portal : "（留空）";
    public string TargetAccountText => TargetAccount.Length > 0 ? TargetAccount : "（未设置）";
    public string CategoryText => Category.Length > 0 ? Category : "（未设置）";

    private static IBrush OnBrush => ThemeService.Brush("SuccessBrush");
    private static IBrush OffBrush => ThemeService.Brush("TextTertiaryBrush");
    private static IBrush PendingBrush => ThemeService.Brush("WarnBrush");
    private static IBrush SavedBrush => ThemeService.Brush("TextSecondaryBrush");
    private static IBrush EmptyBrush => ThemeService.Brush("TextTertiaryBrush");
    public IBrush StateBrush => Enabled ? OnBrush : OffBrush;
    public IBrush PasswordBrush => HasPendingPassword ? PendingBrush : PasswordSet ? SavedBrush : EmptyBrush;
    public string PasswordTip => HasPendingPassword
        ? "密码已改，还没写入配置。点「保存设置」后才生效。"
        : PasswordSet ? "本机已保存密文（DPAPI 加密）" : "还没有设置密码";
    public FontWeight PasswordWeight => HasPendingPassword ? FontWeight.SemiBold : FontWeight.Normal;

    partial void OnPasswordSetChanged(bool value) => RefreshPassword();
    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateBrush));
    }
    partial void OnLangChanged(string value) => OnPropertyChanged(nameof(LangText));
    partial void OnPortalChanged(string value) => OnPropertyChanged(nameof(PortalText));
    partial void OnTargetAccountChanged(string value) => OnPropertyChanged(nameof(TargetAccountText));
    partial void OnCategoryChanged(string value) => OnPropertyChanged(nameof(CategoryText));

    public void RefreshTheme() => OnPropertyChanged(nameof(StateBrush));

    public void RefreshPassword()
    {
        OnPropertyChanged(nameof(NewPassword));
        OnPropertyChanged(nameof(HasPendingPassword));
        OnPropertyChanged(nameof(PasswordText));
        OnPropertyChanged(nameof(PasswordBrush));
        OnPropertyChanged(nameof(PasswordWeight));
        OnPropertyChanged(nameof(PasswordTip));
    }

    public string Key => Portal.Trim().ToLowerInvariant() + "|" + Username.Trim().ToLowerInvariant() + "|" + Label.Trim().ToLowerInvariant();
}

public partial class XiumiPageViewModel : PageViewModel
{
    public sealed record ArticleRow(string Title, string Url);
    private string _lastAccountUsername = "";
    private string _lastPortalKey = "";

    private static readonly HashSet<string> XiumiActions = new(StringComparer.Ordinal)
    {
        "openXiumi", "search", "openArticle", "locateBlock", "prepareSync", "verifySync",
    };
    private static readonly HashSet<string> PortalActions = new(StringComparer.Ordinal)
    {
        "openPortal", "loginPortal", "openNews", "prepareImport", "confirmImport", "verifyImport", "prepareCategory",
    };

    [ObservableProperty] private bool _headless;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _titleInWebsite = "";
    [ObservableProperty] private string _block = "";
    [ObservableProperty] private ArticleRow? _selectedArticle;
    [ObservableProperty] private AccountRow? _selectedAccount;
    [ObservableProperty] private PortalAccountRow? _selectedPortalAccount;
    [ObservableProperty] private string _accountCountText = "";
    [ObservableProperty] private string _portalAccountCountText = "";
    [ObservableProperty] private string _workflowStatus = "先保存秀米账号密码，再点击「登录并读取图文」；验证码和公众号发送仍需在浏览器人工确认。";
    public ObservableCollection<ArticleRow> Articles { get; } = new();
    public ObservableCollection<AccountRow> Accounts { get; } = new();
    public ObservableCollection<PortalAccountRow> PortalAccounts { get; } = new();
    public bool HasArticles => Articles.Count > 0;
    public bool HasAccounts => Accounts.Count > 0;
    public bool HasPortalAccounts => PortalAccounts.Count > 0;
    public string PortalSelectionText
    {
        get
        {
            var account = SelectedPortalAccount;
            if (account is null) return "未选择网站后台账号";
            var target = account.TargetAccount.Length > 0 ? account.TargetAccount : "未设置公众号";
            var category = account.Category.Length > 0 ? account.Category : "未设置分类";
            return $"当前网站后台：{account.Label} · {account.LangText} · 公众号：{target} · 分类：{category}";
        }
    }

    public XiumiPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "图文同步";
        Subtitle = "秀米图文 · 微信公众号 · 网站文章管理";
        Articles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasArticles));
        Accounts.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasAccounts));
        PortalAccounts.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPortalAccounts));
    }

    protected override async Task LoadCoreAsync()
    {
        var data = await Rpc.CallAsync("xiumi.get");
        ApplySettings(data);
    }

    private void ApplySettings(JsonElement data)
    {
        Headless = Bool(data, "headless");

        var keepUser = SelectedAccount?.Username;
        Accounts.Clear();
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("accounts", out var list) &&
            list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
                Accounts.Add(new AccountRow
                {
                    Label = Str(item, "label"),
                    Username = Str(item, "username"),
                    Enabled = Bool(item, "enabled", true),
                    PasswordSet = Bool(item, "passwordSet"),
                });
        }
        if (!string.IsNullOrEmpty(keepUser))
            SelectedAccount = Accounts.FirstOrDefault(a => a.Username == keepUser);
        if (SelectedAccount is null)
            SelectedAccount = Accounts.FirstOrDefault(a => a.Enabled && a.PasswordSet) ?? Accounts.FirstOrDefault();
        RefreshAccountCount();

        var keepPortalKey = SelectedPortalAccount?.Key;
        PortalAccounts.Clear();
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("portalAccounts", out var portalList) &&
            portalList.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in portalList.EnumerateArray())
            {
                var username = Str(item, "username");
                if (username.Length == 0) continue;
                PortalAccounts.Add(new PortalAccountRow
                {
                    Label = Str(item, "label"),
                    Portal = Str(item, "portal"),
                    Username = username,
                    Enabled = Bool(item, "enabled", true),
                    PasswordSet = Bool(item, "passwordSet"),
                    Lang = Str(item, "lang") == "en" ? "en" : "zh",
                    TargetAccount = Str(item, "account"),
                    Category = Str(item, "category"),
                });
            }
        }
        else if (data.ValueKind == JsonValueKind.Object)
        {
            var legacyUser = Str(data, "portalUsername").Trim();
            var legacyPortal = Str(data, "portal").Trim();
            if (legacyUser.Length > 0 || legacyPortal.Length > 0)
            {
                PortalAccounts.Add(new PortalAccountRow
                {
                    Label = legacyUser.Length > 0 ? legacyUser : "默认网站",
                    Portal = legacyPortal,
                    Username = legacyUser,
                    Enabled = true,
                    PasswordSet = Bool(data, "portalPasswordSet"),
                    Lang = Str(data, "portalLang") == "en" ? "en" : "zh",
                    TargetAccount = Str(data, "account"),
                    Category = Str(data, "category"),
                });
            }
        }
        if (!string.IsNullOrEmpty(keepPortalKey))
            SelectedPortalAccount = PortalAccounts.FirstOrDefault(a => a.Key == keepPortalKey);
        if (SelectedPortalAccount is null)
            SelectedPortalAccount = PortalAccounts.FirstOrDefault(a => a.Enabled && a.PasswordSet) ?? PortalAccounts.FirstOrDefault();
        RefreshPortalAccountCount();
        _lastPortalKey = SelectedPortalAccount?.Key ?? "";
    }

    private void RefreshAccountCount()
        => AccountCountText = $"{Accounts.Count} 个账号 · {Accounts.Count(x => x.Enabled)} 个启用";

    private void RefreshPortalAccountCount()
        => PortalAccountCountText = $"{PortalAccounts.Count} 个账号 · {PortalAccounts.Count(x => x.Enabled)} 个启用";

    partial void OnSelectedAccountChanged(AccountRow? value)
    {
        if (value is null) return;
        var previous = _lastAccountUsername;
        _lastAccountUsername = value.Username;
        if (previous.Length == 0 || previous.Equals(value.Username, StringComparison.OrdinalIgnoreCase)) return;
        Articles.Clear();
        SelectedArticle = null;
        WorkflowStatus = $"已切换到秀米账号「{value.Label}」，请重新点击「登录并读取图文」。";
    }

    partial void OnSelectedPortalAccountChanged(PortalAccountRow? value)
    {
        OnPropertyChanged(nameof(PortalSelectionText));
        if (value is null) return;
        var previous = _lastPortalKey;
        _lastPortalKey = value.Key;
        if (previous.Length == 0 || previous == value.Key) return;
        WorkflowStatus = $"已切换到网站后台账号「{value.Label}」，请重新登录网站后台并准备导入。";
    }

    partial void OnSelectedArticleChanged(ArticleRow? value)
    {
        // 单独保留网站标题输入，卡片可能附带状态或描述。
        if (value is not null)
            TitleInWebsite = value.Title.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
    }

    [RelayCommand]
    private Task SaveSettingsAsync() => GuardAsync(async () =>
    {
        var payload = new
        {
            headless = Headless,
            accounts = Accounts.Select(a => new
            {
                label = a.Label,
                username = a.Username,
                enabled = a.Enabled,
                password = a.NewPassword,
            }).ToArray(),
            portalAccounts = PortalAccounts.Select(a => new
            {
                label = a.Label,
                portal = a.Portal,
                username = a.Username,
                enabled = a.Enabled,
                password = a.NewPassword,
                lang = a.Lang,
                account = a.TargetAccount,
                category = a.Category,
            }).ToArray(),
        };
        var result = await Rpc.CallAsync("xiumi.save", payload, 60000);
        ApplySettings(result);
        WorkflowStatus = "已保存图文同步设置；秀米账号与网站后台账号密码已按账号分别加密保存。";
    }, "正在保存…");

    [RelayCommand]
    private Task ExportSettingsAsync() => GuardAsync(async () =>
    {
        var path = await Ui.PickFileAsync("导出图文同步设置", true,
            $"图文同步设置-{DateTime.Now:yyyyMMdd-HHmm}.json", ("图文同步设置", new[] { "*.json" }));
        if (string.IsNullOrWhiteSpace(path)) return;
        var includeSecrets = await Ui.ConfirmAsync("导出图文同步设置",
            "导出文件是否包含秀米账号和网站后台账号的密码？\n\n包含密码：以明文写入 JSON，便于换电脑后直接恢复，请妥善保管文件。\n不含密码：只导出账号、语言、公众号与分类，导入时相同账号沿用本机已保存的密码。",
            "包含密码", "不含密码");
        var result = await Rpc.CallAsync("xiumi.export", new { path, includeSecrets }, 60000);
        var savedPath = Str(result, "path", path);
        var accounts = Int(result, "accounts");
        var portals = Int(result, "portalAccounts");
        WorkflowStatus = includeSecrets
            ? $"已导出 {accounts} 个秀米账号、{portals} 个网站后台账号（含明文密码）：{savedPath}"
            : $"已导出 {accounts} 个秀米账号、{portals} 个网站后台账号（不含密码）：{savedPath}";
    }, "正在导出设置…");

    [RelayCommand]
    private Task ImportSettingsAsync() => GuardAsync(async () =>
    {
        var path = await Ui.PickFileAsync("选择图文同步设置文件", false, null, ("图文同步设置", new[] { "*.json" }));
        if (string.IsNullOrWhiteSpace(path)) return;
        var preview = await Rpc.CallAsync("xiumi.previewImport", new { path });
        var accounts = Int(preview, "accounts");
        var portals = Int(preview, "portalAccounts");
        var includesSecrets = Bool(preview, "includesSecrets");
        var exportedAt = Str(preview, "exportedAt");
        var lines = new List<string>
        {
            $"文件：{Path.GetFileName(path)}",
            exportedAt.Length > 0 ? $"导出时间：{exportedAt}" : "导出时间：未记录",
            $"包含 {accounts} 个秀米账号、{portals} 个网站后台账号",
            includesSecrets ? "文件包含账号密码" : "文件不含账号密码",
        };
        if (preview.TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array)
        {
            var notes = warnings.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString())
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToArray();
            if (notes.Length > 0)
            {
                lines.Add("");
                lines.AddRange(notes!);
            }
        }
        lines.Add("");
        lines.Add("导入会覆盖当前图文同步设置（账号、密码、语言、公众号与分类）。");
        if (!await Ui.ConfirmAsync("导入图文同步设置", string.Join("\n", lines), "覆盖导入")) return;
        var result = await Rpc.CallAsync("xiumi.import", new { path }, 60000);
        ApplySettings(result);
        WorkflowStatus = Str(result, "message", $"已导入 {accounts} 个秀米账号、{portals} 个网站后台账号。");
    }, "正在导入设置…");

    [RelayCommand]
    private async Task AddAccountAsync()
    {
        var owner = Ui.Shell;
        if (owner is null) return;
        var edit = await AccountDialog.ShowAsync(owner, "", "", true, true);
        if (edit is null) return;
        var row = new AccountRow
        {
            Label = edit.Label, Username = edit.Username,
            Enabled = edit.Enabled, NewPassword = edit.Password,
        };
        Accounts.Add(row);
        SelectedAccount = row;
        RefreshAccountCount();
        WorkflowStatus = row.HasPendingPassword
            ? "秀米账号已添加，密码待保存 —— 记得点「保存设置」"
            : "秀米账号已添加，记得点「保存设置」";
    }

    [RelayCommand]
    private async Task EditAccountAsync()
    {
        var row = SelectedAccount;
        if (row is null)
        {
            await Ui.InfoAsync("提示", "先选中一个秀米账号");
            return;
        }
        await EditRowAsync(row);
    }

    public async Task EditRowAsync(AccountRow row)
    {
        var owner = Ui.Shell;
        if (owner is null || row is null) return;
        var edit = await AccountDialog.ShowAsync(owner, row.Label, row.Username, row.Enabled,
            false, row.PasswordSet);
        if (edit is null) return;
        row.Label = edit.Label;
        row.Username = edit.Username;
        row.Enabled = edit.Enabled;
        if (!string.IsNullOrEmpty(edit.Password)) row.NewPassword = edit.Password;
        SelectedAccount = row;
        RefreshAccountCount();
        WorkflowStatus = row.HasPendingPassword
            ? "秀米账号已修改，密码待保存 —— 记得点「保存设置」"
            : "秀米账号已修改，记得点「保存设置」";
    }

    [RelayCommand]
    private async Task DeleteAccountAsync()
    {
        var row = SelectedAccount;
        if (row is null) return;
        if (!await Ui.ConfirmAsync("删除秀米账号", $"删除秀米账号「{row.Label}」？保存设置后生效。")) return;
        Accounts.Remove(row);
        RefreshAccountCount();
        WorkflowStatus = "秀米账号已删除，记得点「保存设置」";
    }

    [RelayCommand]
    private void ToggleAccount()
    {
        var row = SelectedAccount;
        if (row is null) return;
        row.Enabled = !row.Enabled;
        RefreshAccountCount();
    }

    [RelayCommand]
    private async Task AddPortalAccountAsync()
    {
        var owner = Ui.Shell;
        if (owner is null) return;
        var edit = await PortalAccountDialog.ShowAsync(owner, "", "", "", true, "zh", "", "", true);
        if (edit is null) return;
        if (PortalDuplicate(edit.Portal, edit.Username, edit.Label, null))
        {
            await Ui.InfoAsync("提示", "已存在相同的网站后台账号（会员中心地址、登录账号与备注都相同）。");
            return;
        }
        var row = new PortalAccountRow
        {
            Label = edit.Label, Portal = edit.Portal, Username = edit.Username, Enabled = edit.Enabled,
            Lang = edit.Lang, TargetAccount = edit.Account, Category = edit.Category,
            NewPassword = edit.Password,
        };
        PortalAccounts.Add(row);
        SelectedPortalAccount = row;
        RefreshPortalAccountCount();
        WorkflowStatus = row.HasPendingPassword
            ? "网站后台账号已添加，密码待保存 —— 记得点「保存设置」"
            : "网站后台账号已添加，记得点「保存设置」";
    }

    [RelayCommand]
    private async Task EditPortalAccountAsync()
    {
        var row = SelectedPortalAccount;
        if (row is null)
        {
            await Ui.InfoAsync("提示", "先选中一个网站后台账号");
            return;
        }
        await EditPortalRowAsync(row);
    }

    public async Task EditPortalRowAsync(PortalAccountRow row)
    {
        var owner = Ui.Shell;
        if (owner is null || row is null) return;
        var edit = await PortalAccountDialog.ShowAsync(owner, row.Label, row.Portal, row.Username,
            row.Enabled, row.Lang, row.TargetAccount, row.Category, false, row.PasswordSet);
        if (edit is null) return;
        if (PortalDuplicate(edit.Portal, edit.Username, edit.Label, row))
        {
            await Ui.InfoAsync("提示", "已存在相同的网站后台账号（会员中心地址、登录账号与备注都相同）。");
            return;
        }
        row.Label = edit.Label;
        row.Portal = edit.Portal;
        row.Username = edit.Username;
        row.Enabled = edit.Enabled;
        row.Lang = edit.Lang;
        row.TargetAccount = edit.Account;
        row.Category = edit.Category;
        if (!string.IsNullOrEmpty(edit.Password)) row.NewPassword = edit.Password;
        SelectedPortalAccount = row;
        OnPropertyChanged(nameof(PortalSelectionText));
        RefreshPortalAccountCount();
        WorkflowStatus = row.HasPendingPassword
            ? "网站后台账号已修改，密码待保存 —— 记得点「保存设置」"
            : "网站后台账号已修改，记得点「保存设置」";
    }

    [RelayCommand]
    private async Task DeletePortalAccountAsync()
    {
        var row = SelectedPortalAccount;
        if (row is null) return;
        if (!await Ui.ConfirmAsync("删除网站后台账号", $"删除网站后台账号「{row.Label}」？保存设置后生效。")) return;
        PortalAccounts.Remove(row);
        SelectedPortalAccount = PortalAccounts.FirstOrDefault(a => a.Enabled && a.PasswordSet) ?? PortalAccounts.FirstOrDefault();
        RefreshPortalAccountCount();
        WorkflowStatus = "网站后台账号已删除，记得点「保存设置」";
    }

    [RelayCommand]
    private void TogglePortalAccount()
    {
        var row = SelectedPortalAccount;
        if (row is null) return;
        row.Enabled = !row.Enabled;
        RefreshPortalAccountCount();
    }

    [RelayCommand]
    private void DuplicatePortalAccount()
    {
        var source = SelectedPortalAccount;
        if (source is null) return;
        var label = UniquePortalCopyLabel(source);
        var row = new PortalAccountRow
        {
            Label = label,
            Portal = source.Portal,
            Username = source.Username,
            Enabled = source.Enabled,
            PasswordSet = source.PasswordSet,
            Lang = source.Lang,
            TargetAccount = source.TargetAccount,
            Category = source.Category,
            NewPassword = source.NewPassword,
        };
        var index = PortalAccounts.IndexOf(source);
        if (index >= 0) PortalAccounts.Insert(index + 1, row);
        else PortalAccounts.Add(row);
        SelectedPortalAccount = row;
        RefreshPortalAccountCount();
        OnPropertyChanged(nameof(PortalSelectionText));
        WorkflowStatus = $"已复制网站后台账号「{source.Label}」为「{label}」，点「保存设置」后生效";
    }

    private string UniquePortalCopyLabel(PortalAccountRow source)
    {
        var baseLabel = EffectivePortalLabel(source.Label, source.Username);
        var portalKey = NormalizePortalKey(source.Portal);
        var username = source.Username.Trim();
        var candidate = $"{baseLabel} 副本";
        var n = 2;
        while (PortalAccounts.Any(a => NormalizePortalKey(a.Portal) == portalKey &&
                   a.Username.Trim().Equals(username, StringComparison.OrdinalIgnoreCase) &&
                   EffectivePortalLabel(a.Label, a.Username).Equals(candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{baseLabel} 副本 {n++}";
        return candidate;
    }

    private bool PortalDuplicate(string portal, string username, string label, PortalAccountRow? except)
    {
        var normalizedLabel = EffectivePortalLabel(label, username);
        return PortalAccounts.Any(a => !ReferenceEquals(a, except) &&
            NormalizePortalKey(a.Portal) == NormalizePortalKey(portal) &&
            a.Username.Trim().Equals(username.Trim(), StringComparison.OrdinalIgnoreCase) &&
            EffectivePortalLabel(a.Label, a.Username).Equals(normalizedLabel, StringComparison.OrdinalIgnoreCase));
    }

    private static string EffectivePortalLabel(string label, string username)
    {
        var text = label.Trim();
        return text.Length > 0 ? text : username.Trim();
    }

    private static string NormalizePortalKey(string portal)
    {
        var value = portal.Trim().ToLowerInvariant();
        if (value.Length == 0) return "";
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : value;
    }

    [RelayCommand]
    private Task RunAsync(string action) => GuardAsync(async () =>
    {
        if (string.IsNullOrEmpty(action)) return;
        if (XiumiActions.Contains(action) && Accounts.Count > 0 && SelectedAccount is null)
        {
            await Ui.InfoAsync("提示", "先选中一个秀米账号，再操作秀米图文。");
            return;
        }
        if (PortalActions.Contains(action) && PortalAccounts.Count > 0 && SelectedPortalAccount is null)
        {
            await Ui.InfoAsync("提示", "先选中一个网站后台账号，再操作网站后台。");
            return;
        }
        var portalAccount = SelectedPortalAccount;
        var portal = portalAccount?.Portal ?? "";
        var portalLoginAccount = portalAccount?.Username ?? "";
        var account = portalAccount?.TargetAccount ?? "";
        var category = portalAccount?.Category ?? "";
        var langText = portalAccount?.LangText ?? "中文（zh）";
        if (action == "loginPortal" && portalAccount is not null)
        {
            if (string.IsNullOrWhiteSpace(portalAccount.Portal))
            {
                WorkflowStatus = $"网站后台账号「{portalAccount.Label}」还没有填写会员中心地址，请先编辑账号并保存设置。";
                await Ui.InfoAsync("先填写网站会员中心地址", $"网站后台账号「{portalAccount.Label}」还没有填写会员中心地址。\n\n请点「编辑后台账号」填写 webportal.top 会员中心地址并「保存设置」，再点「登录网站后台」。");
                return;
            }
            if (!portalAccount.HasPendingPassword && !portalAccount.PasswordSet)
            {
                WorkflowStatus = $"网站后台账号「{portalAccount.Label}」还没有保存登录密码，请先编辑账号填写密码并保存设置。";
                await Ui.InfoAsync("先填写网站后台登录密码", $"网站后台账号「{portalAccount.Label}」还没有保存登录密码，所以无法自动填写账号密码登录后台。\n\n请点「编辑后台账号」填写后台登录密码，再点「保存设置」，然后重新点「登录网站后台」。");
                return;
            }
        }
        if (action == "confirmImport" && !await Ui.ConfirmAsync("确认网站导入",
            $"请核对浏览器中选中的文章、网站和语言版本。\n网站后台账号：{portalAccount?.Label ?? "未选择"}\n语言版本：{langText}\n公众号：{account}\n文章：{TitleInWebsite}\n分类：{(string.IsNullOrWhiteSpace(category) ? "浏览器当前选择" : category)}", "确认导入")) return;
        if (action == "search")
        {
            Articles.Clear();
            SelectedArticle = null;
        }
        WorkflowStatus = "正在操作浏览器，请稍候…";
        try
        {
            var result = await Rpc.RunJobAsync("xiumi.run", new
            {
                action, query = Query, articleUrl = SelectedArticle?.Url, account,
                portal, title = TitleInWebsite, category, block = Block,
                loginAccount = SelectedAccount?.Username ?? "",
                portalLoginAccount, portalLoginLabel = portalAccount?.Label ?? "",
            }, timeoutMs: 180000);
            WorkflowStatus = Str(result, "message", "操作完成，请查看浏览器。");
            if (action == "search" && result.TryGetProperty("articles", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                Articles.Clear();
                foreach (var row in list.EnumerateArray()) Articles.Add(new ArticleRow(Str(row, "title"), Str(row, "url")));
                SelectedArticle = Articles.Count == 1 ? Articles[0] : null;
            }
        }
        catch
        {
            WorkflowStatus = "操作未完成，请查看错误提示和浏览器状态。";
            throw;
        }
    }, "图文浏览器正在处理…");
}