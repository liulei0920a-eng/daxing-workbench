namespace DxWorkbench.App.Services;

/// <summary>
/// 轻量的页面跳转信号。主窗口订阅、其他页面发一条 key 即可，
/// 不需要页面之间互相持有引用，也不依赖消息框架。
/// </summary>
public static class PageNav
{
    public static event Action<string>? Requested;

    public static void Go(string key) => Requested?.Invoke(key);
}
