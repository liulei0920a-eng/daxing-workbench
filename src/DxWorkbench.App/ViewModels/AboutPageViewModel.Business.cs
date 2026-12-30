using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class AboutPageViewModel
{
    public string[] BusinessTlsModes { get; } = ["校验证书（推荐）", "仅加密连接", "关闭 TLS（可信内网）"];

    [ObservableProperty] private string _businessHost = "";
    [ObservableProperty] private string _businessPort = "3306";
    [ObservableProperty] private string _businessDatabase = "";
    [ObservableProperty] private string _businessUsername = "";
    [ObservableProperty] private string _businessPassword = "";
    [ObservableProperty] private string _businessPasswordHint = "输入数据库密码";
    [ObservableProperty] private string _businessTls = "校验证书（推荐）";
    [ObservableProperty] private string _businessStatus = "本地独立使用";
    [ObservableProperty] private string _businessLocalPath = "";
    [ObservableProperty] private string _businessCounts = "";
    [ObservableProperty] private string _businessLastSync = "尚未同步";
    public sealed record ConflictChoice(string Entity, string Id, string LocalToken, string RemoteToken);
    [ObservableProperty] private ConflictChoice? _businessConflict;
    public bool HasBusinessConflict => BusinessConflict is not null;
    partial void OnBusinessConflictChanged(ConflictChoice? value) => OnPropertyChanged(nameof(HasBusinessConflict));

    public sealed record BusinessLocalDataRow(
        string Key, string Title, string Detail, string Status, bool CanSave, bool Sensitive = false)
    {
        public string SaveLabel => Sensitive ? "脱敏保存" : "保存";
    }

    public System.Collections.ObjectModel.ObservableCollection<BusinessLocalDataRow> BusinessLocalDataRows { get; } = new();
    [ObservableProperty] private string _businessLocalDataSummary = "正在读取本地数据结构…";
    [ObservableProperty] private string _businessLocalDataStatus = "";
    public bool HasBusinessLocalDataStatus => BusinessLocalDataStatus.Length > 0;
    partial void OnBusinessLocalDataStatusChanged(string value) => OnPropertyChanged(nameof(HasBusinessLocalDataStatus));

    private async Task LoadBusinessAsync()
    {
        try
        {
            var result = await Rpc.BusinessGetAsync();
            BusinessHost = result.Host;
            BusinessPort = result.Port.ToString();
            BusinessDatabase = result.Database;
            BusinessUsername = result.Username;
            BusinessPassword = "";
            BusinessPasswordHint = result.PasswordSet ? "已保存密码（留空保留）" : "输入数据库密码";
            BusinessTls = result.Tls switch { "require" => BusinessTlsModes[1], "disable" => BusinessTlsModes[2], _ => BusinessTlsModes[0] };
            BusinessLocalPath = result.LocalPath;
            BusinessLastSync = string.IsNullOrEmpty(result.LastSync) ? "尚未同步" : "最近同步 " + DateTimeOffset.Parse(result.LastSync).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            BusinessStatus = result.PasswordSet ? "远程连接已配置，可手动同步" : "本地独立使用";
            BusinessConflict = null;
            await LoadBusinessLocalDataAsync();
            BusinessCounts = $"本地 {result.LocalRecords} 条业务记录 · 本地数据结构 {BusinessLocalDataRows.Count} 项 · 待同步 {result.Pending} 条";
        }
        catch
        {
            BusinessStatus = "暂时无法读取业务数据库设置";
        }
    }

    private async Task LoadBusinessLocalDataAsync()
    {
        try
        {
            var list = await Rpc.CallAsync("business.localData");
            BusinessLocalDataRows.Clear();
            var saved = Int(list, "saved");
            var pending = Int(list, "pending");
            if (list.TryGetProperty("items", out var items) && items.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var key = Str(item, "key");
                    var title = Str(item, "title");
                    var category = Str(item, "category");
                    var countText = Str(item, "countText");
                    var exists = Bool(item, "exists");
                    var isSaved = Bool(item, "saved");
                    var upToDate = Bool(item, "upToDate");
                    var error = Str(item, "error");
                    var sensitive = Bool(item, "sensitive");
                    var preview = Str(item, "preview");
                    var status = !exists ? "暂无数据" : error.Length > 0 ? "读取失败"
                        : isSaved ? (upToDate ? "已保存到数据库" : "数据库版本较旧") : "未保存到数据库";
                    var detail = (category.Length > 0 ? category + " · " : "") + countText
                        + (preview.Length > 0 ? " · " + preview : "")
                        + (error.Length > 0 ? " · " + error : "");
                    BusinessLocalDataRows.Add(new(key, title, detail, status, exists && error.Length == 0, sensitive));
                }
            }
            BusinessLocalDataSummary = Str(list, "summary", $"共 {BusinessLocalDataRows.Count} 项本地数据结构 · 已保存 {saved} 项 · 待同步 {pending} 条");
        }
        catch (Exception e)
        {
            BusinessLocalDataRows.Clear();
            BusinessLocalDataSummary = "本地数据结构读取失败：" + e.Message;
        }
    }

    [RelayCommand] private Task SaveAllLocalDataAsync() => SaveLocalDataCoreAsync(null, false);
    [RelayCommand] private Task SaveLocalDataAsync(BusinessLocalDataRow? row) => row is null ? Task.CompletedTask : SaveLocalDataCoreAsync(row.Key, row.Sensitive);

    private Task SaveLocalDataCoreAsync(string? key, bool sensitive) => GuardAsync(async () =>
    {
        if (sensitive)
        {
            if (!await Ui.ConfirmAsync("保存敏感数据", "该数据结构包含凭据、运行状态或插件信任信息。保存时会自动把密码、令牌、密钥等字段脱敏为 ***，插件安装状态、本机路径等信息仍会保存。确定要继续吗？")) return;
        }
        BusinessLocalDataStatus = "正在保存到业务数据库…";
        var payload = sensitive ? (object)new { key, allowSensitive = true } : new { key };
        var result = await Rpc.CallAsync("business.saveLocalData", payload);
        await LoadBusinessAsync();
        BusinessLocalDataStatus = Str(result, "message", "已保存到业务数据库");
        Status = BusinessLocalDataStatus;
    }, "正在保存到数据库…");

    [RelayCommand] private Task SaveBusinessAsync() => GuardAsync(async () =>
    {
        if (!int.TryParse(BusinessPort, out var port)) throw new ArgumentException("请输入有效端口");
        var tls = BusinessTls == BusinessTlsModes[1] ? "require" : BusinessTls == BusinessTlsModes[2] ? "disable" : "verify";
        if (tls == "disable" && !await Ui.ConfirmAsync("关闭数据库连接加密", "请确认数据库位于你信任的内网或本机，连接将不使用 TLS。")) return;
        await Rpc.BusinessConfigureAsync(BusinessHost, port, BusinessDatabase, BusinessUsername, tls,
            string.IsNullOrEmpty(BusinessPassword) ? null : BusinessPassword);
        await LoadBusinessAsync();
    });

    [RelayCommand] private Task TestBusinessAsync() => GuardAsync(async () =>
    {
        BusinessStatus = "正在验证已保存的数据库连接…";
        try
        {
            var result = await Rpc.RunJobAsync("business.test", onProgress: p => Ui.OnUi(() => BusinessStatus = p.Text));
            BusinessStatus = result.GetProperty("message").GetString() ?? "连接成功";
        }
        catch (Exception e)
        {
            BusinessStatus = "连接失败：" + e.Message;
            throw;
        }
    });

    [RelayCommand] private Task SyncBusinessAsync() => GuardAsync(async () =>
    {
        if (!await Ui.ConfirmAsync("同步业务数据", "将同步本机与已配置数据库的业务记录。首次同步会创建 dxb_ 开头的业务数据表；遇到冲突会跳过冲突记录并保留双方记录，其余记录继续同步。")) return;
        try
        {
            var result = await Rpc.RunJobAsync("business.sync", onProgress: p => Ui.OnUi(() => BusinessStatus = p.Text));
            await LoadBusinessAsync();
            BusinessStatus = result.GetProperty("message").GetString() ?? "同步完成";
            if (result.TryGetProperty("conflicts", out var conflicts) && conflicts.GetArrayLength() > 0)
            {
                BusinessStatus += "\n" + string.Join("\n", conflicts.EnumerateArray().Take(10).Select(c =>
                    $"{c.GetProperty("entity").GetString()} / {c.GetProperty("id").GetString()} · {c.GetProperty("reason").GetString()}"));
                foreach (var conflict in conflicts.EnumerateArray())
                {
                    if (conflict.GetProperty("reason").GetString() != "本地和服务器均已修改") continue;
                    BusinessConflict = new(conflict.GetProperty("entity").GetString()!, conflict.GetProperty("id").GetString()!,
                        conflict.GetProperty("localToken").GetString()!, conflict.GetProperty("remoteToken").GetString()!);
                    BusinessStatus += "\n可选择第一条两端同时修改的记录版本，记录 ID：" + BusinessConflict.Id;
                    break;
                }
            }
        }
        catch (Exception e)
        {
            BusinessStatus = "同步失败：" + e.Message;
            throw;
        }
    });

    [RelayCommand] private Task KeepLocalBusinessAsync() => ResolveBusinessAsync("local");
    [RelayCommand] private Task KeepRemoteBusinessAsync() => ResolveBusinessAsync("remote");

    private Task ResolveBusinessAsync(string choice) => GuardAsync(async () =>
    {
        var conflict = BusinessConflict;
        if (conflict is null) return;
        var version = choice == "local" ? "本机" : "服务器";
        if (!await Ui.ConfirmAsync("确认处理冲突", $"记录 {conflict.Id} 将保留{version}版本，另一版本会保存到本地冲突备份。确认继续？")) return;
        var result = await Rpc.RunJobAsync("business.resolveConflict", new
        {
            entity = conflict.Entity, id = conflict.Id, localToken = conflict.LocalToken, remoteToken = conflict.RemoteToken, choice
        });
        await LoadBusinessAsync();
        BusinessStatus = result.GetProperty("message").GetString() ?? "冲突已处理";
    });

    [RelayCommand] private Task DisconnectBusinessAsync() => GuardAsync(async () =>
    {
        await Rpc.BusinessDisconnectAsync();
        await LoadBusinessAsync();
    });

    [RelayCommand] private Task DetachBusinessAsync() => GuardAsync(async () =>
    {
        if (!await Ui.ConfirmAsync("解除原同步关系", "所有本地业务记录都会保留，并重新标记为待同步。下次连接数据库时将重新核对记录。仅在需要切换数据库实例时使用。")) return;
        await Rpc.BusinessDetachAsync();
        await LoadBusinessAsync();
    });
}
