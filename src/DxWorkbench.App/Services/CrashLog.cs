using System.Text;

namespace DxWorkbench.App.Services;

/// <summary>
/// 前端崩溃兜底。
///
/// 界面进程和内核共用同一份 app.log（同一行格式，只多一个 [UI] 标记），
/// 这样用户说「它自己没了」的时候，只有一个地方要翻。
/// 前端不引用 DxCore，所以路径自己拼，不能调 Store.Log。
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new();

    private static string LogPath()
    {
        var dir = DailyCheckin.Shared.StoragePaths.DataDir();
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "app.log");
    }

    public static void Write(string msg)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [UI] {msg}\n";
            lock (Gate) File.AppendAllText(LogPath(), line, new UTF8Encoding(false));
        }
        catch { /* 日志写不进去不能影响退出流程 */ }
    }

    /// <summary>
    /// 必须早于 Avalonia 初始化调用：启动阶段（XAML 解析、后端拉起）崩掉同样要留痕。
    /// </summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write($"[FATAL] 未捕获异常（terminating={e.IsTerminating}）：{e.ExceptionObject}");

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write($"[FATAL] 未观察的任务异常：{e.Exception}");
            e.SetObserved();
        };
    }
}
