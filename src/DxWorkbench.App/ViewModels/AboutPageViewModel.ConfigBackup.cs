using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class AboutPageViewModel
{
    public sealed record DatabaseBackupChoice(string Id, string CreatedAt, string Device, string Platform, string Version, int Bytes)
    {
        public string Label
        {
            get
            {
                var time = DateTimeOffset.TryParse(CreatedAt, out var date) ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : CreatedAt;
                return $"{time} · {Device} · {Platform} · v{Version}";
            }
        }
    }

    public ObservableCollection<DatabaseBackupChoice> DatabaseBackups { get; } = new();
    [ObservableProperty] private DatabaseBackupChoice? _selectedDatabaseBackup;
    [ObservableProperty] private string _configBackupPassword = "";
    [ObservableProperty] private bool _fixBackupPaths = true;
    [ObservableProperty] private string _configBackupStatus = "尚未读取数据库备份";
    [ObservableProperty] private bool _hasPreviousBackups;
    [ObservableProperty] private bool _hasNextBackups;
    [ObservableProperty] private bool _backupPlugins;
    [ObservableProperty] private bool _backupLayout;
    [ObservableProperty] private bool _backupRecords;
    private const int BackupPageSize = 50;
    private int _backupOffset;

    private async Task LoadDatabaseBackupsAsync(int offset = 0, string? preferId = null)
    {
        var result = await Rpc.RunJobAsync("business.configBackups", new { offset, limit = BackupPageSize });
        var items = result.GetProperty("items").Deserialize<DatabaseBackupChoice[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        var total = result.GetProperty("total").GetInt32();
        var previous = preferId ?? SelectedDatabaseBackup?.Id;
        DatabaseBackups.Clear();
        foreach (var item in items) DatabaseBackups.Add(item);
        SelectedDatabaseBackup = items.FirstOrDefault(i => i.Id == previous) ?? items.FirstOrDefault();
        _backupOffset = offset;
        HasPreviousBackups = offset > 0;
        HasNextBackups = offset + items.Length < total;
        ConfigBackupStatus = total == 0 ? "数据库中尚无配置备份" :
            $"共 {total} 份备份 · 当前第 {offset + 1}–{offset + items.Length} 份";
    }

    [RelayCommand] private Task RefreshDatabaseBackupsAsync() => GuardAsync(() => LoadDatabaseBackupsAsync(), "读取数据库配置备份…");
    [RelayCommand] private Task PreviousDatabaseBackupsAsync() => GuardAsync(() => LoadDatabaseBackupsAsync(Math.Max(0, _backupOffset - BackupPageSize)));
    [RelayCommand] private Task NextDatabaseBackupsAsync() => GuardAsync(() => LoadDatabaseBackupsAsync(_backupOffset + BackupPageSize));

    private string NeedBackupPassword()
    {
        if (ConfigBackupPassword.Length < 8 || string.IsNullOrWhiteSpace(ConfigBackupPassword))
            throw new ArgumentException("请输入至少 8 个字符的独立备份密码");
        return ConfigBackupPassword;
    }

    [RelayCommand] private Task UploadDatabaseConfigAsync() => GuardAsync(async () =>
    {
        var password = NeedBackupPassword();
        if (!await Ui.ConfirmAsync("上传加密配置", "将完整配置、账号密码、API 密钥、发布令牌、主题、提示词和勾选的插件内容在本机加密后保存到已配置的数据库。请记住独立备份密码，换电脑恢复时需要使用它。")) return;
        var result = await Rpc.RunJobAsync("business.backupConfig", new { password, plugins=BackupPlugins,layout=BackupLayout,records=BackupRecords },
            onProgress: p => Ui.OnUi(() => ConfigBackupStatus = p.Text));
        ConfigBackupPassword = "";
        var id = result.GetProperty("id").GetString();
        ConfigBackupStatus = "配置已加密上传";
        try { await LoadDatabaseBackupsAsync(0, id); }
        catch { ConfigBackupStatus = "配置已加密上传，请刷新备份列表"; }
    }, "正在上传配置备份…");

    [RelayCommand] private Task RestoreDatabaseConfigAsync() => GuardAsync(async () =>
    {
        var backup = SelectedDatabaseBackup ?? throw new InvalidOperationException("请先刷新并选择一份数据库配置备份");
        var request = new { id = backup.Id, password = NeedBackupPassword(), fixPaths = FixBackupPaths,plugins=BackupPlugins,layout=BackupLayout,records=BackupRecords };
        var preview = await Rpc.RunJobAsync("business.previewConfigBackup", request,
            onProgress: p => Ui.OnUi(() => ConfigBackupStatus = p.Text));
        var warnings = preview.GetProperty("warnings").EnumerateArray().Select(x => x.GetString() ?? "").ToList();
        var summary = $"{backup.Label}\n\n{preview.GetProperty("accounts").GetInt32()} 个打卡账号 · {preview.GetProperty("keywords").GetInt32()} 个下载关键词 · {preview.GetProperty("workspaces").GetInt32()} 个图库工作区 · {preview.GetProperty("promptFiles").GetInt32()} 个提示词文件";
        if (warnings.Count > 0) summary += "\n\n" + string.Join("\n", warnings.Take(8));
        summary += "\n\n恢复前会备份本机当前配置，原有数据库连接继续有效。确认恢复？";
        if (!await Ui.ConfirmAsync("确认恢复配置", summary)) return;
        var result = await Rpc.RunJobAsync("business.restoreConfig", request,
            onProgress: p => Ui.OnUi(() => ConfigBackupStatus = p.Text));
        ConfigBackupPassword = "";
        ThemeService.Reload();
        await ReloadAsync();
        ConfigBackupStatus = result.GetProperty("scheduleOk").GetBoolean() ? "配置恢复成功，已备份本机原配置" :
            "配置已恢复，计划任务需检查：" + result.GetProperty("scheduleMessage").GetString();
        if(BackupPlugins||BackupLayout)ConfigBackupStatus+="。请重启工作台加载菜单，个人插件需手动启用。";
        else if(BackupRecords)ConfigBackupStatus+="。已补回缺失的记录和预设，本机已有数据未覆盖。";
        Status = ConfigBackupStatus;
    }, "正在读取加密配置…");
}
