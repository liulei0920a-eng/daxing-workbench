using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using Avalonia.Media;
using DxWorkbench.App.Views.Dialogs;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxWorkbench.App.ViewModels;

public partial class AccountRow : ObservableObject
{
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private bool _enabled = true;

    /// <summary>本机磁盘里已经存了密文。只有点「保存设置」成功之后才为真。</summary>
    [ObservableProperty] private bool _passwordSet;

    private string _newPassword = "";

    /// <summary>弹窗里新输入的明文密码。只留在内存，为空表示沿用本机已保存的密文。</summary>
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

    /// <summary>密码改过但还没落盘，界面上只能显示「待保存」，不能冒充已保存。</summary>
    public bool HasPendingPassword => _newPassword.Length > 0;

    public string PasswordText => HasPendingPassword
        ? "待保存"
        : PasswordSet ? "已保存" : "未设置";

    public string StateText => Enabled ? "启用" : "停用";

    private static IBrush OnBrush => ThemeService.Brush("SuccessBrush");
    private static IBrush OffBrush => ThemeService.Brush("TextTertiaryBrush");
    public IBrush StateBrush => Enabled ? OnBrush : OffBrush;

    // 待保存用橙色顶出来，避免和「未设置」的灰字混在一起看不出来
    private static IBrush PendingBrush => ThemeService.Brush("WarnBrush");
    private static IBrush SavedBrush => ThemeService.Brush("TextSecondaryBrush");
    private static IBrush EmptyBrush => ThemeService.Brush("TextTertiaryBrush");
    public IBrush PasswordBrush => HasPendingPassword
        ? PendingBrush
        : PasswordSet ? SavedBrush : EmptyBrush;

    public string PasswordTip => HasPendingPassword
        ? "密码已改，还没写入配置。点「保存设置」后才生效。"
        : PasswordSet ? "本机已保存密文（DPAPI 加密）" : "还没有设置密码";

    /// <summary>待保存加粗，扫一眼就能看出哪行还没落盘。</summary>
    public FontWeight PasswordWeight => HasPendingPassword ? FontWeight.SemiBold : FontWeight.Normal;

    partial void OnPasswordSetChanged(bool value) => RefreshPassword();
    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateBrush));
    }

    /// <summary>密码相关的一整组派生属性一起通知，省得漏刷某个。</summary>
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
}

public partial class CheckinPageViewModel : PageViewModel
{
    public ObservableCollection<AccountRow> Accounts { get; } = new();

    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _hourText = "09";
    [ObservableProperty] private string _minuteText = "00";
    [ObservableProperty] private bool _headless = true;
    [ObservableProperty] private string _retryText = "8";
    [ObservableProperty] private bool _startup;
    [ObservableProperty] private AccountRow? _selectedAccount;
    [ObservableProperty] private string _scheduleText = "读取中…";
    [ObservableProperty] private string _todayText = "今天还没有打卡记录";
    [ObservableProperty] private string _accountCountText = "";
    [ObservableProperty] private string _logPath = "";

    /// <summary>验证码识别组件是否能正常初始化。</summary>
    [ObservableProperty] private bool _ocrOk = true;

    /// <summary>后端正在从环境仓库补齐运行组件（保留给未来用；C# 内核目前不会置为 true）。</summary>
    [ObservableProperty] private bool _ocrInstalling;

    public bool HasOcrProblem => !OcrOk;

    public string OcrTitle => OcrInstalling
        ? "验证码识别模型缺失，正在补齐运行组件…"
        : "验证码识别组件不可用";

    public string OcrHint => OcrInstalling
        ? "正在从环境仓库下载运行组件，稍后点右上角「刷新」即可恢复"
        : OperatingSystem.IsMacOS()
            ? "请从最新版 DMG 重新安装大星网络工作台，再打开「每日打卡」。"
            : @"请在安装目录运行 get_env.ps1 修复运行组件，或重新运行安装包。";

    public CheckinPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "每日打卡";
        Subtitle = "定时任务、多账号与验证码重试，跑完自动记录当天状态";
        ThemeService.Changed += RefreshAccountTheme;
    }

    public override void Dispose() => ThemeService.Changed -= RefreshAccountTheme;

    private void RefreshAccountTheme()
    {
        foreach (var row in Accounts)
        {
            row.RefreshPassword();
            row.RefreshTheme();
        }
    }

    protected override async Task LoadCoreAsync()
    {
        var res = await Rpc.CheckinGetAsync();
        Apply(res);
    }

    private void Apply(CheckinGetResponse res)
    {
        var st = res.Settings;
        Enabled = st.Enabled;
        HourText = st.Hour.ToString("00");
        MinuteText = st.Minute.ToString("00");
        Headless = st.Headless;
        RetryText = st.MaxCaptchaRetry.ToString();
        Startup = st.StartupCheckin;

        var keepUser = SelectedAccount?.Username;
        Accounts.Clear();
        foreach (var account in res.Accounts)
            Accounts.Add(new AccountRow { Label = account.Label, Username = account.Username,
                Enabled = account.Enabled, PasswordSet = account.PasswordSet });
        // 重建后把选中行找回来，不然保存完还得重新点一次
        if (!string.IsNullOrEmpty(keepUser))
            SelectedAccount = Accounts.FirstOrDefault(x => x.Username == keepUser);
        AccountCountText = $"{Accounts.Count} 个账号 · {Accounts.Count(x => x.Enabled)} 个启用";

        ScheduleText = res.Schedule;
        LogPath = res.LogPath;
        OcrOk = res.OcrOk;
        OcrInstalling = res.OcrInstalling;

        var state = res.State;
        var date = Str(state, "last_success_date");
        var time = Str(state, "last_success_time");
        var count = Int(state, "last_success_count");
        TodayText = string.IsNullOrEmpty(date)
            ? "还没有成功记录"
            : $"最近成功：{date} {time}（{count} 个账号）";
    }

    partial void OnOcrOkChanged(bool value) => OnPropertyChanged(nameof(HasOcrProblem));

    partial void OnOcrInstallingChanged(bool value)
    {
        OnPropertyChanged(nameof(OcrTitle));
        OnPropertyChanged(nameof(OcrHint));
    }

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
        AccountCountText = $"{Accounts.Count} 个账号 · {Accounts.Count(x => x.Enabled)} 个启用";
        Status = row.HasPendingPassword
            ? "账号已添加，密码待保存 —— 记得点「保存设置」"
            : "账号已添加，记得点「保存设置」";
    }

    [RelayCommand]
    private async Task EditAccountAsync()
    {
        var row = SelectedAccount;
        if (row is null)
        {
            await Ui.InfoAsync("提示", "先选中一个账号");
            return;
        }
        await EditRowAsync(row);
    }

    /// <summary>双击行和「编辑」按钮共用同一条编辑流程。</summary>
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
        // 新密码只进内存：列表里显示「待保存」，点「保存设置」才真正写盘
        if (!string.IsNullOrEmpty(edit.Password)) row.NewPassword = edit.Password;
        SelectedAccount = row;
        AccountCountText = $"{Accounts.Count} 个账号 · {Accounts.Count(x => x.Enabled)} 个启用";
        Status = row.HasPendingPassword
            ? "账号已修改，密码待保存 —— 记得点「保存设置」"
            : "账号已修改，记得点「保存设置」";
    }

    [RelayCommand]
    private async Task DeleteAccountAsync()
    {
        var row = SelectedAccount;
        if (row is null) return;
        if (!await Ui.ConfirmAsync("删除账号", $"删除账号「{row.Label}」？")) return;
        Accounts.Remove(row);
        AccountCountText = $"{Accounts.Count} 个账号 · {Accounts.Count(x => x.Enabled)} 个启用";
        Status = "账号已删除，记得点「保存设置」";
    }

    [RelayCommand]
    private void ToggleAccount()
    {
        var row = SelectedAccount;
        if (row is null) return;
        row.Enabled = !row.Enabled;
        AccountCountText = $"{Accounts.Count} 个账号 · {Accounts.Count(x => x.Enabled)} 个启用";
    }

    [RelayCommand]
    private Task SaveAsync() => GuardAsync(async () =>
    {
        if (Enabled && !Accounts.Any(x => x.Enabled))
        {
            if (!await Ui.ConfirmAsync("确认", "当前没有启用的账号，仍要保存并创建定时任务吗？")) return;
        }

        var payload = new
        {
            settings = new
            {
                enabled = Enabled,
                hour = ParseClamped(HourText, 0, 23, 9),
                minute = ParseClamped(MinuteText, 0, 59, 0),
                headless = Headless,
                max_captcha_retry = ParseClamped(RetryText, 1, 30, 8),
                startup_checkin = Startup,
            },
            accounts = Accounts.Select(a => new
            {
                label = a.Label,
                username = a.Username,
                enabled = a.Enabled,
                password = a.NewPassword,
            }).ToArray(),
        };

        var res = Parse<CheckinGetResponse>(await Rpc.CallAsync("checkin.save", payload, 180000))
            ?? throw new InvalidDataException("打卡设置响应为空");
        // Apply 会按后端返回值重建整个列表：密码列跟着变成真实状态（已保存 / 未设置），
        // 内存里的明文也随之丢弃，不需要再手工清 NewPassword。
        Apply(res);
        var msg = res.Message ?? "";
        var scheduleOk = res.Ok ?? true;
        Status = scheduleOk ? "已保存：" + msg : "设置已保存，但定时任务创建失败：" + msg;
        await Ui.InfoAsync(scheduleOk ? "已保存" : "定时任务创建失败",
            $"打卡设置已保存。\n{msg}");
    }, "正在保存…");

    [RelayCommand]
    private Task TestAsync() => GuardAsync(async () =>
    {
        if (!Accounts.Any(x => x.Enabled))
        {
            await Ui.InfoAsync("提示", "请先添加并启用至少一个账号");
            return;
        }
        Status = "正在打卡（会打开浏览器）…";
        var result = await Rpc.RunJobAsync("checkin.run", new { headless = false },
            p => Ui.OnUi(() => Status = FmtProgress(p)), null, 1800000);
        var summary = Str(result, "summary");
        Status = $"测试完成：{Int(result, "ok")}/{Int(result, "total")} 成功";
        await Ui.InfoAsync("测试完成", summary.Length > 0 ? summary : "没有执行任何账号");
        await ReloadAsync();
    }, "正在打卡…");

    private static int ParseClamped(string text, int lo, int hi, int fallback)
        => int.TryParse((text ?? "").Trim(), out var v) ? Math.Clamp(v, lo, hi) : fallback;

    private static string FmtProgress(JobProgress p)
        => string.IsNullOrEmpty(p.Text) ? "正在打卡…" : p.Text;

    [RelayCommand]
    private async Task OpenLogAsync()
    {
        try
        {
            if (string.IsNullOrEmpty(LogPath)) return;
            await Rpc.CallAsync("sys.openPath", new { path = LogPath }, 8000);
        }
        catch (Exception e)
        {
            await Ui.InfoAsync("打开失败", e.Message);
        }
    }

}
