using System.Text.Json.Nodes;

namespace DxCore.Capabilities;

/// <summary>
/// 浏览器能力：常驻的持久化浏览器（登录态留在 profile 里），串行执行页面操作。
///
/// 能力层只负责「生命周期 + 拿到原语会话」，不再认识任何业务（兑换码 / 订单 /
/// 数卡）。业务代码拿 <see cref="Session"/> 返回的 <see cref="IBrowserSession"/>
/// 自己组合原语，以后新增浏览器任务不用改这个接口。
/// </summary>
public interface IBrowserCapability
{
    bool IsOpen { get; }

    Task<JsonObject> OpenAsync(string url);
    Task<JsonObject> StatusAsync();
    Task CloseAsync();

    /// <summary>进程退出时收尾（不抛错）。</summary>
    void Shutdown();

    /// <summary>拿到与业务无关的浏览器原语；不会立刻启动浏览器。</summary>
    IBrowserSession Session();
}

#if !DX_MINIMAL
/// <summary>
/// 默认实现：持有唯一一个 <see cref="ToolboxSession"/>，首次使用时才真正启动浏览器。
/// 锁只保护「创建 / 丢弃会话」这一小段，页面操作本身由会话内部的信号量串行化。
/// </summary>
internal sealed class BrowserCapability : IBrowserCapability
{
    private readonly object _gate = new();
    private ToolboxSession? _session;
    private IBrowserSession? _bridge;

    public bool IsOpen
    {
        get { lock (_gate) return _session?.Opened == true; }
    }

    public IBrowserSession Session()
    {
        lock (_gate) return _bridge ??= new BrowserSession(_session ??= new ToolboxSession());
    }

    private ToolboxSession SessionCore()
    {
        lock (_gate) return _session ??= new ToolboxSession();
    }

    public Task<JsonObject> OpenAsync(string url) => SessionCore().OpenAsync(url);
    public Task<JsonObject> StatusAsync() => SessionCore().StatusAsync();
    public Task CloseAsync() => SessionCore().CloseAsync();

    public void Shutdown()
    {
        ToolboxSession? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
            _bridge = null;
        }
        session?.Shutdown();
    }
}

#endif
