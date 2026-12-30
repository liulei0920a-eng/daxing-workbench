using Microsoft.Playwright;

namespace DxCore;

/// <summary>
/// 浏览器自动化底座：与 Python 侧一样走 channel="msedge"（系统已装的 Edge），
/// 不下载 Playwright 自带浏览器 —— 这是环境包能压到 240MB 的关键。
/// </summary>
public static class Browser
{
    private static IPlaywright? _pw;
    private static readonly SemaphoreSlim InitGate = new(1, 1);

    /// <summary>Playwright 实例（进程内单例，首次创建要 1~2 秒）。</summary>
    public static async Task<IPlaywright> GetAsync()
    {
        if (_pw is not null) return _pw;
        await InitGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The single-file build has no loose Microsoft.Playwright.dll for the
            // library's assembly lookup. Ship its matching JS driver with the code;
            // reuse Node from the existing Python environment without duplicating it.
            // Windows 的驱动叫 node.exe，macOS/Linux 上叫 node（同一个二进制，不带扩展名）。
            var root = AppContext.BaseDirectory;
            var cli = Path.Combine(root, ".playwright", "package", "cli.js");
            var node = Path.Combine(root, "_internal", "playwright", "driver",
                OperatingSystem.IsWindows() ? "node.exe" : "node");
            if (File.Exists(cli) && File.Exists(node))
            {
                Environment.SetEnvironmentVariable("PLAYWRIGHT_DRIVER_SEARCH_PATH", root);
                Environment.SetEnvironmentVariable("PLAYWRIGHT_NODEJS_PATH", node);
            }
            // 找不到随包的驱动就什么都不设，让 Playwright 走自己的默认查找
            // （self-contained 发布会把驱动放进 .playwright/，macOS 上就是这条路）
            return _pw ??= await Playwright.CreateAsync().ConfigureAwait(false);
        }
        finally
        {
            InitGate.Release();
        }
    }

    /// <summary>
    /// 用哪个浏览器。Windows 一直用系统 Edge（不用额外下载浏览器，登录态也跟
    /// 用户平时的 Edge 隔离）。macOS 默认不带 Edge：装了就用 Edge（行为跟 Windows
    /// 一致），没装就退回 Playwright 自带的 Chromium——那台机器得先跑一次
    /// `playwright install chromium`，否则启动会报找不到可执行文件。
    /// </summary>
    private static string? PickChannel()
    {
        if (OperatingSystem.IsWindows()) return "msedge";
        var candidates = new[]
        {
            "/Applications/Microsoft Edge.app",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Applications", "Microsoft Edge.app"),
        };
        foreach (var dir in candidates)
            if (Directory.Exists(dir)) return "msedge";
        return null;
    }

    /// <summary>
    /// 持久化上下文（登录态留在 profile 目录里，下次免登录）。
    /// 对应 Python 侧 launch_persistent_context(user_data_dir=..., channel="msedge")。
    /// </summary>
    public static async Task<IBrowserContext> LaunchPersistentAsync(
        string userDataDir, bool headless = true, int? viewportWidth = null, int? viewportHeight = null,
        bool acceptDownloads = false)
    {
        var pw = await GetAsync().ConfigureAwait(false);
        Directory.CreateDirectory(userDataDir);
        var options = new BrowserTypeLaunchPersistentContextOptions
        {
            Channel = PickChannel(),
            Headless = headless,
            AcceptDownloads = acceptDownloads,
            Locale = "zh-CN",
            Args = new[]
            {
                "--disable-blink-features=AutomationControlled",
                "--no-first-run",
                "--no-default-browser-check",
            },
        };
        if (viewportWidth is > 0 && viewportHeight is > 0)
        {
            options.ViewportSize = new ViewportSize { Width = viewportWidth.Value, Height = viewportHeight.Value };
        }
        return await pw.Chromium.LaunchPersistentContextAsync(userDataDir, options).ConfigureAwait(false);
    }

    public static void Shutdown()
    {
        try { _pw?.Dispose(); } catch { /* 进程已在退出 */ }
        _pw = null;
    }
}
