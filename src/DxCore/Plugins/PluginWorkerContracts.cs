using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Plugins;

/// <summary>
/// 独立 worker 进程插件契约（plugin.json 中 execution="worker"）。
/// 插件只拿到 RPC 注册口、专属目录与宿主能力代理，拿不到 ModuleHost.Services / DxServices；
/// 插件崩溃只影响自身进程，宿主负责重启提示、权限校验与审计。
/// </summary>
public interface IDxWorkerPlugin
{
    string Name { get; }
    string Version { get; }
    string Description => "";
    void Register(IPluginWorkerContext ctx);
}

public interface IPluginWorkerContext
{
    /// <summary>RPC 注册口；方法名必须以 "&lt;插件名&gt;." 开头，由宿主转发到主进程。</summary>
    IRpcMap Map { get; }

    /// <summary>宿主能力代理：business.lookup/list/save、http.request 等，全部走主进程权限校验。</summary>
    IPluginHostBroker Host { get; }

    string PluginName { get; }

    /// <summary>插件自己的目录，放资源文件用（只读语义）。</summary>
    string PluginDir { get; }

    /// <summary>插件专属数据目录（&lt;数据目录&gt;/plugin-data/&lt;插件名&gt;/worker），可读写。</summary>
    string DataDir { get; }

    bool HasPermission(string permission);

    /// <summary>写日志（转发到主进程 app.log，带 [plugin-worker:名字] 前缀）。</summary>
    void Log(string message);

    /// <summary>
    /// 启动一个可观察进度/可取消的后台长任务，返回内部任务句柄哨兵对象。
    /// 该方法应作为 RPC 处理函数的返回值直接返回；主进程会先登记任务并确认接纳，再通知 worker 开始执行。
    /// 主进程会把它转换成标准 JobStartedResponse 并推送 job.* 事件。
    /// </summary>
    JsonObject StartJob(string name, Func<PluginWorkerJob, JsonNode?> work);
}

/// <summary>宿主能力代理。所有调用由主进程按插件已确认权限逐项校验并写入 plugin-audit.jsonl。</summary>
public interface IPluginHostBroker
{
    /// <summary>
    /// 支持的 action：
    ///   business.lookup {code, includeCost}
    ///   business.list {query, offset, limit}
    ///   business.save {code, name, archived, id, expectedRevision}
    ///   http.request {method, url, headers, body, timeoutMs}
    /// 失败抛 <see cref="RpcException"/>（如 permission_denied / permission_not_declared / invalid_arg）。
    /// </summary>
    Task<JsonNode?> CallAsync(string action, JsonNode? arguments = null, CancellationToken cancellationToken = default);
}

/// <summary>worker 长任务上下文：进度自动转成主进程 job.progress，Check() 感知取消。</summary>
public sealed class PluginWorkerJob
{
    private readonly Action<string, double, double, string> _progress;
    private readonly Func<bool> _cancelled;

    internal PluginWorkerJob(Action<string, double, double, string> progress, Func<bool> cancelled)
    {
        _progress = progress;
        _cancelled = cancelled;
    }

    public bool IsCancelled => _cancelled();

    /// <summary>
    /// 检查取消并抛 JobCancelledException。每次写文件、写业务库或发起有副作用的请求前都必须先调用；
    /// 取消不是异步强杀，只有循环退出后主进程才收到“已取消”确认。
    /// </summary>
    public void Check()
    {
        if (_cancelled()) throw new JobCancelledException();
    }

    public void Progress(string phase = "", double done = 0, double total = 0, string text = "")
        => _progress(phase, done, total, text);

    public void Status(string text) => Progress(text: text);
}