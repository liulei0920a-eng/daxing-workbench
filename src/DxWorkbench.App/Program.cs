using Avalonia;
using DxWorkbench.App.Services;

namespace DxWorkbench.App;

internal static class Program
{
    // 托盘程序双开会出现两个图标、两套日志监听，更新时还可能两个进程同时跑替换脚本。
    // 第二个实例只负责把已有窗口翻出来，然后自己退出。
    private const string MutexName = @"Local\DxWorkbench-SingleInstance";
    private const string ActivateEventName = @"Local\DxWorkbench-Activate";

    /// <summary>必须活到进程退出，被回收就等于放弃单实例。</summary>
    private static Mutex? _singleInstance;

    // Avalonia 要求 STA；不要在这里做任何耗时初始化，窗口逻辑放 App.
    [STAThread]
    public static void Main(string[] args)
    {
        // 无头界面探针：起后端 → 逐页加载 → 导出 JSON → 退出。
        // 必须最先分流，不能碰单实例锁/窗口/托盘，也不进 Avalonia 生命周期。
        if (args.Contains("--version-json"))
        {
            var metadata = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { version = metadata["DxVersion"], build = metadata["DxBuild"] }));
            return;
        }
        // 开发 Skill 自动更新：无头导出当前安装包内嵌的 Skill ZIP，不进入单实例锁或 Avalonia 生命周期。
        // 必须早于单实例判断，否则工作台已打开时更新脚本会被当成二次启动。
        var exportPath = OptionValue(args, "--export-plugin-dev-skill");
        if (exportPath != null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exportPath) || exportPath.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("缺少导出路径，用法：DxWorkbench --export-plugin-dev-skill <目标.zip>");
                var fullPath = Path.GetFullPath(exportPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                PluginDevSkill.SaveAsync(fullPath, true, args.Contains("--include-local-paths")).GetAwaiter().GetResult();
                Console.WriteLine("exported: " + fullPath);
                return;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("导出插件开发 Skill 失败：" + ex.Message);
                Environment.ExitCode = 1;
                return;
            }
        }
        if (args.Contains("--probe"))
            Environment.Exit(UiProbe.Run(args));

        // 界面自测要能起第二个实例（tools/ui_session.py 会带这个参数）
        var allowMulti = args.Contains("--allow-multi");

        // 命名的 EventWaitHandle 只有 Windows 支持（macOS 上直接抛 PlatformNotSupported），
        // 所以「叫醒已有窗口」只在 Windows 做；macOS 靠 Dock 保证只有一个前台实例。
        // 这里必须直接写 OperatingSystem.IsWindows()，存成变量分析器就不认平台守卫了。
        if (!allowMulti && OperatingSystem.IsWindows())
        {
            if (!TryBecomePrimary())
            {
                SignalExisting();   // 已有实例：让它把窗口翻出来
                return;
            }
        }

        // 启动阶段崩掉也要留痕，所以早于 Avalonia 初始化
        CrashLog.Install();
        if (!allowMulti && OperatingSystem.IsWindows())
        {
            App.ActivateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// 抢单实例锁。命名 Mutex 在 Unix 上也支持，所以这里不需要按平台分支。
    /// 抢不到就返回 false，由调用方去通知已有实例。
    /// </summary>
    private static bool TryBecomePrimary()
    {
        var mutex = new Mutex(true, MutexName, out var isFirst);
        if (isFirst)
        {
            _singleInstance = mutex;
            return true;
        }

        mutex.Dispose();
        return false;
    }

    /// <summary>叫醒已有实例。通知不到也无所谓，反正它已经在跑了。</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void SignalExisting()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var ev))
            {
                ev.Set();
                ev.Dispose();
            }
        }
        catch { /* 权限/句柄问题都不该让第二次双击变成报错 */ }
    }

    private static string? OptionValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name)
                return i + 1 < args.Length ? args[i + 1] : "";
            if (args[i].StartsWith(name + "=", StringComparison.Ordinal))
                return args[i][(name.Length + 1)..];
        }
        return null;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
