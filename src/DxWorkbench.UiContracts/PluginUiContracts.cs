using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;

namespace DxWorkbench.UiContracts;

/// <summary>
/// 原生 UI 插件入口。实现类放在 plugin.json 声明的 uiAssembly 中，
/// 由工作台前端进程加载并调用 <see cref="Register"/>。
/// 注意：UI 插件与宿主同进程运行，属于“完全信任”插件；权限声明只用于
/// 安装前提示和宿主能力门控，不是安全沙箱。
/// </summary>
public interface IPluginUi
{
    string Name { get; }
    string Version { get; }

    /// <summary>注册导航页面。只在这里登记，不要做耗时初始化。</summary>
    void Register(IPluginUiContext ctx);
}

/// <summary>UI 插件能访问的宿主服务。刻意收窄，不暴露 MainWindow / 内部 VM。</summary>
public interface IPluginUiContext
{
    string PluginName { get; }

    /// <summary>只读插件包目录（受 trust 哈希保护，不要往这里写文件）。</summary>
    string PluginDir { get; }

    /// <summary>可写数据目录：DataDir/plugin-data/&lt;name&gt;/ui。</summary>
    string DataDir { get; }

    IPluginNavigation Navigation { get; }
    IPluginDialogs Dialogs { get; }
    IPluginRpc Rpc { get; }
    IPluginTheme Theme { get; }

    void Log(string message);
}

/// <summary>一个自定义 Avalonia 页面。CreateView 在 UI 线程调用。</summary>
public sealed record PluginUiPage(
    string Key,
    string Title,
    string Subtitle,
    string IconPath,
    int Order,
    Func<IPluginUiContext, Control> CreateView,
    Func<Task>? Refresh = null,
    Action? Dispose = null);

public interface IPluginNavigation
{
    /// <summary>注册本插件自己的页面；key 在插件内唯一，页面 key 不能包含冒号。</summary>
    void RegisterPage(PluginUiPage page);

    /// <summary>打开本插件已注册的页面（传 PluginUiPage.Key）。</summary>
    bool Open(string pageKey);
}

public sealed record PluginFileFilter(string Name, string[] Patterns);

public interface IPluginDialogs
{
    Task InfoAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string ok = "确定", string cancel = "取消");

    Task<string?> PromptAsync(string title, string label, string initial = "",
        bool multiline = false, bool password = false);

    Task<string?> PickFileAsync(string title, bool save = false, string? suggestedName = null,
        params PluginFileFilter[] filters);

    Task<string?> PickFolderAsync(string title, string? startAt = null);

    /// <summary>以主窗口为 Owner 模态显示自定义 Window，返回 Window.Close(result) 的结果。</summary>
    Task<T?> ShowDialogAsync<T>(Window dialog);
}

public sealed record PluginJobProgress(string Job, string Phase, double Done, double Total, string Text)
{
    public bool HasTotal => Total > 0;
    public double Percent => Total > 0 ? Math.Clamp(Done / Total * 100, 0, 100) : 0;
}

public interface IPluginRpc
{
    /// <summary>只能调用本插件前缀（&lt;PluginName&gt;.*）的后端 RPC。</summary>
    Task<JsonElement> CallAsync(string method, object? parameters = null,
        int timeoutMs = 30000, CancellationToken ct = default);

    /// <summary>调用本插件注册的长任务 RPC，并接收进度事件。</summary>
    Task<JsonElement> RunJobAsync(string method, object? parameters = null,
        Action<PluginJobProgress>? onProgress = null, CancellationToken ct = default);
}

public interface IPluginTheme
{
    bool IsDark { get; }

    /// <summary>浅色/深色主题切换时触发；回调在 UI 线程。</summary>
    event Action? Changed;

    /// <summary>读取宿主 Tokens.axaml 中的画刷令牌；找不到时返回灰色。</summary>
    IBrush Brush(string tokenKey);

    /// <summary>读取宿主图标资源；找不到时返回 null。</summary>
    Geometry? Icon(string key);
}