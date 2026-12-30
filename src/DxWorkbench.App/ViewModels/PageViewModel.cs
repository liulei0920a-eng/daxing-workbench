using CommunityToolkit.Mvvm.ComponentModel;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>
/// 一页的公共部分：懒加载、忙碌标记、统一错误提示。
/// 所有业务调用都走 Rpc，页面不直接碰进程/管道。
/// </summary>
public abstract partial class PageViewModel : ObservableObject, IDisposable
{
    private Task? _loadTask;
    private int _loadGeneration;
    protected PageViewModel(Rpc rpc)
    {
        Rpc = rpc;
    }

    public Rpc Rpc { get; private set; }

    /// <summary>后端重连后会换一个新的 Rpc，各页要跟着换，否则还捏着断掉的那根管道。</summary>
    public void Rebind(Rpc rpc)
    {
        var changed = !ReferenceEquals(Rpc, rpc);
        Rpc = rpc;
        Loaded = false;
        _loadGeneration++;
        _loadTask = null;
        if (changed) OnRpcChanged(rpc);
    }

    protected virtual void OnRpcChanged(Rpc rpc) { }
    public virtual void Dispose() { }

    public string Title { get; protected init; } = "";
    public string Subtitle { get; protected init; } = "";

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _loaded;

    public bool IsImplemented { get; protected init; } = true;

    public Task EnsureLoadedAsync()
    {
        if (Loaded) return Task.CompletedTask;
        if (_loadTask is { IsCompleted: false }) return _loadTask;
        return _loadTask = LoadOnceAsync();
    }

    private async Task LoadOnceAsync()
    {
        var generation = _loadGeneration;
        try
        {
            await LoadCoreAsync();
            if (generation != _loadGeneration) return;
            Loaded = true;
            // 首屏可能赶上后端还没起来，成功之后把上次的失败提示清掉
            if (Status.StartsWith("读取失败")) Status = "";
        }
        catch (Exception e)
        {
            if (generation != _loadGeneration) return;
            // 没加载成功就别标记为已加载：后端刚起来时首屏可能赶上未连接。
            // 首屏失败只写在页脚，不弹窗打扰（用户还能点「重新连接」）。
            Loaded = false;
            Status = "读取失败：" + e.Message;
        }
    }

    public async Task ReloadAsync()
    {
        Loaded = false;
        await EnsureLoadedAsync();
    }

    protected abstract Task LoadCoreAsync();

    protected async Task GuardAsync(Func<Task> action, string busyText = "")
    {
        if (Busy) return;
        Busy = true;
        if (!string.IsNullOrEmpty(busyText)) Status = busyText;
        try
        {
            await action();
        }
        catch (BackendException e) when (e.Code == "cancelled")
        {
            Status = "已取消";
        }
        catch (Exception e)
        {
            await ReportAsync(e);
        }
        finally
        {
            // 动作跑完了就把「正在xxx…」擦掉，否则页面上会一直挂着一句
            // 「正在检查更新…」，看起来像卡死（1.6.7 的反馈问题）。
            if (!string.IsNullOrEmpty(busyText) && Status == busyText) Status = "";
            Busy = false;
        }
    }

    protected async Task ReportAsync(Exception e)
    {
        Status = "失败：" + e.Message;
        await Ui.InfoAsync("操作失败", e.Message);
    }

    protected static string Str(System.Text.Json.JsonElement obj, string name, string fallback = "")
        => obj.ValueKind == System.Text.Json.JsonValueKind.Object &&
           obj.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
            ? v.GetString() ?? fallback
            : fallback;

    protected static bool Bool(System.Text.Json.JsonElement obj, string name, bool fallback = false)
    {
        if (obj.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !obj.TryGetProperty(name, out var v)) return fallback;
        return v.ValueKind switch
        {
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.False => false,
            _ => fallback,
        };
    }

    protected static int Int(System.Text.Json.JsonElement obj, string name, int fallback = 0)
    {
        if (obj.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !obj.TryGetProperty(name, out var v)) return fallback;
        return v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i : fallback;
    }

    protected static double Dbl(System.Text.Json.JsonElement obj, string name, double fallback = 0)
    {
        if (obj.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !obj.TryGetProperty(name, out var v)) return fallback;
        return v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetDouble(out var d)
            ? d : fallback;
    }
}
