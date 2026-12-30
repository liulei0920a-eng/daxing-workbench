using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Checkin;

/// <summary>
/// Windows 计划任务管理。与 Python 侧 scheduler.py 一一对应：
/// 优先用 Task Scheduler cmdlet，失败再退回 schtasks；所有子进程都不弹控制台窗口。
/// </summary>
public static class Scheduler
{
    /// <summary>测试模式：只走内存模拟，绝不碰系统的计划任务。两侧内核都认这个变量。</summary>
    private static bool TestMode => Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST") == "1";

    private const string TaskFolder = "\\DailyCheckin\\";
    private const string TaskName = "DailyCheckin";

    private static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>
    /// 跑一段 PowerShell。不能让输出走管道：serve 模式下 cmdlet 会留下仍持有管道写端的
    /// 子进程，读 EOF 会卡到连接断开。改为让 PowerShell 自己把全部流写进临时文件。
    /// </summary>
    private static (int Code, string Out, string Err) RunPowerShell(string script)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dxcore-ps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var outPath = Path.Combine(dir, "out.txt");
        // *> 把成功/错误/警告/详细/调试全部重定向，stdout 保持干净（协议流不能被污染）。
        var wrapped = "& { " + script + " } *> " + PsQuote(outPath);
        var psi = new ProcessStartInfo("powershell")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(wrapped);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (-1, "", "无法启动 powershell");
            var exited = p.WaitForExit(45000);
            if (!exited)
            {
                try { p.Kill(entireProcessTree: true); } catch { /* 已退 */ }
                return (-1, "", "powershell 超时 45 秒");
            }
            var text = File.Exists(outPath) ? File.ReadAllText(outPath, Encoding.UTF8) : "";
            return (p.ExitCode, text, "");
        }
        catch (Exception e)
        {
            Store.Log($"powershell 启动失败：{e.GetType().Name}: {e.Message}");
            return (-1, "", $"{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* 临时文件清不掉不影响主流程 */ }
        }
    }

    private static (int Code, string Out, string Err) RunSchtasks(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            var started = Process.Start(psi);
            if (started is null) return (-1, "", "无法启动 schtasks");
            using var p = started;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20000))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* 已退 */ }
                return (-1, "", "schtasks 超时");
            }
            return (p.ExitCode, stdout.Result, stderr.Result);
        }
        catch (Exception e)
        {
            return (-1, "", $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>计划任务要执行的命令行。与 Python 侧 executable_invocation 对齐。</summary>
    private static (string Exe, string Args) ExecutableInvocation()
    {
        var exe = Environment.ProcessPath ?? "DxCore.exe";
        // 源码调试时 Environment.ProcessPath 是 dotnet.exe，此时补上 dll 路径。
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.Combine(AppContext.BaseDirectory, "DxCore.dll");
            if (File.Exists(dll)) return (exe, $"\"{dll}\" --mode checkin");
        }
        return (exe, "--mode checkin");
    }

    private static string DeleteViaPs()
    {
        var ps =
            "$ErrorActionPreference='Stop';" +
            $" $t = Get-ScheduledTask -TaskPath {PsQuote(TaskFolder)}" +
            $" -TaskName {PsQuote(TaskName)} -ErrorAction SilentlyContinue;" +
            " if ($t) { Unregister-ScheduledTask -TaskName $t.TaskName" +
            " -TaskPath $t.TaskPath -Confirm:$false | Out-Null; Write-Output 'DELETED' }" +
            " else { Write-Output 'ABSENT' }";
        var r = RunPowerShell(ps);
        var outText = (r.Out ?? "").Trim();
        if (outText.Contains("DELETED")) return "DELETED";
        if (outText.Contains("ABSENT")) return "ABSENT";
        return $"rc={r.Code} out={outText[..Math.Min(200, outText.Length)]} err={r.Err.Trim()[..Math.Min(300, r.Err.Trim().Length)]}";
    }

    public static bool DeleteTask()
    {
        if (!OperatingSystem.IsWindows()) return LaunchdDelete();
        if (TestMode) return true;
        var res = DeleteViaPs();
        if (res is "DELETED" or "ABSENT")
        {
            Store.Log($"delete_task: {res}");
            return true;
        }
        Store.Log($"delete_task: PowerShell 失败 {res}");
        try
        {
            var r = RunSchtasks("/Delete", "/TN", TaskFolder + TaskName, "/F");
            var text = r.Out + r.Err;
            var ok = r.Code == 0 || text.Contains("找不到") ||
                     text.Contains("ERROR: The system cannot find");
            Store.Log($"delete_task fallback: rc={r.Code} ok={ok}");
            return ok;
        }
        catch (Exception e)
        {
            Store.Log($"delete_task fallback 不可用：{e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>创建/更新计划任务，返回 (成功, 摘要)。</summary>
    public static (bool Ok, string Message) CreateTask(JsonNode? cfg)
    {
        if (!Market.MarketStore.Current.Enabled("ai")) return (true, "AI 应用未启用");
        if (!OperatingSystem.IsWindows()) return LaunchdCreate(cfg);
        var o = cfg as JsonObject ?? new JsonObject();
        DeleteTask();
        var enabled = !o.TryGetPropertyValue("enabled", out var en) || ReadBool(en, true);
        if (!enabled) return (true, "已禁用，未创建计划任务");

        var hour = Clamp(ReadInt(o["hour"], 9), 0, 23);
        var minute = Clamp(ReadInt(o["minute"], 0), 0, 59);
        var timeStr = $"{hour:00}:{minute:00}";
        var startup = !o.TryGetPropertyValue("startup_checkin", out var su) || ReadBool(su, true);

        if (TestMode)
        {
            var mock = $"每天 {timeStr} 自动打卡";
            if (startup) mock += "；开机登录后 2 分钟自动补打卡";
            return (true, mock + "（测试模式）");
        }

        var (exe, args) = ExecutableInvocation();

        var logonTrigger = startup
            ? " $logon = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME;" +
              " try { $logon.Delay = 'PT2M' } catch { };" +
              " $triggers += $logon;"
            : "";

        var ps =
            "$ErrorActionPreference='Stop';" +
            $" $action = New-ScheduledTaskAction -Execute {PsQuote(exe)} -Argument {PsQuote(args)};" +
            $" $daily = New-ScheduledTaskTrigger -Daily -At {PsQuote(timeStr)};" +
            " $triggers = @($daily);" + logonTrigger +
            " $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries" +
            "   -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew;" +
            $" Register-ScheduledTask -TaskName {PsQuote(TaskName)} -TaskPath {PsQuote(TaskFolder)}" +
            "   -Action $action -Trigger $triggers -Settings $settings -Force | Out-Null;" +
            " Write-Output 'CREATED'";
        var r = RunPowerShell(ps);
        var outText = (r.Out ?? "").Trim();
        if (outText.Contains("CREATED"))
        {
            var summary = $"每天 {timeStr} 自动打卡";
            if (startup) summary += "；开机登录后 2 分钟自动补打卡";
            Store.Log($"create_task: CREATED at {timeStr} (logon={startup}) -> {exe}");
            return (true, summary);
        }

        var err = $"rc={r.Code} out={outText[..Math.Min(200, outText.Length)]} err={r.Err.Trim()[..Math.Min(400, r.Err.Trim().Length)]}";
        Store.Log($"create_task: PowerShell 注册失败 {err}");
        try
        {
            var r2 = RunSchtasks("/Create", "/TN", TaskFolder + TaskName,
                "/TR", $"\"{exe}\" {args}", "/SC", "DAILY", "/ST", timeStr, "/F");
            if (r2.Code == 0) return (true, $"每天 {timeStr} 自动打卡（schtasks）");
            var tail = ((r2.Out ?? "") + (r2.Err ?? "")).Trim();
            err += $" | fallback rc={r2.Code} {tail[..Math.Min(200, tail.Length)]}";
        }
        catch (Exception e)
        {
            err += $" | fallback 不可用：{e.GetType().Name}: {e.Message}";
        }
        var msg = $"创建计划任务失败：{err}";
        Store.Log(msg);
        return (false, msg);
    }

    /// <summary>
    /// 启动自检：1.9.18 起没有 Python 内核，安装器会把老的 DailyCheckin.exe 删掉，
    /// 但老版本建的计划任务还指着它 —— 到点只会启动失败（0x80070002），界面上一点提示都没有。
    /// 这里查一次：任务在、目标文件没了（或指的不是当前这个 exe），就按现有配置重建。
    /// 返回 true 表示动过计划任务。
    /// </summary>
    public static bool EnsureTaskTarget(JsonObject cfg)
    {
        if (!OperatingSystem.IsWindows() || TestMode) return false;
        try
        {
            var enabled = !cfg.TryGetPropertyValue("enabled", out var en) || ReadBool(en, true);
            if (!enabled) return false;

            var ps =
                "$t = Get-ScheduledTask -TaskPath " + PsQuote(TaskFolder) +
                " -TaskName " + PsQuote(TaskName) + " -ErrorAction SilentlyContinue;" +
                " if (-not $t) { Write-Output 'TASK=NONE' }" +
                " else { $e = ($t.Actions | Select-Object -First 1).Execute; Write-Output ('TASK=' + $e) }";
            var r = RunPowerShell(ps);
            var text = (r.Out ?? "").Trim();
            var line = text.Split('\n')[0].Trim();
            if (!line.StartsWith("TASK=", StringComparison.Ordinal)) return false;

            var target = line[5..].Trim().Trim('"');
            // 没任务 = 用户没启用过，别替他建；有任务才管。
            if (target.Length == 0 || target.Equals("NONE", StringComparison.OrdinalIgnoreCase)) return false;

            var (exe, _) = ExecutableInvocation();
            var same = string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe),
                                     StringComparison.OrdinalIgnoreCase);
            if (same && File.Exists(target)) return false;

            var why = File.Exists(target) ? "指向的是另一个程序" : "目标程序已不存在";
            var (ok, msg) = CreateTask(cfg);
            Store.Log($"task-target: 计划任务原来执行 {target}（{why}），已按当前程序重建 → {ok} {msg}");
            return ok;
        }
        catch (Exception e)
        {
            Store.Log($"task-target: 自检跳过 {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    public static string TaskStatus()
    {
        if (!OperatingSystem.IsWindows()) return LaunchdStatus();
        if (TestMode) return "STATE=MISSING";
        var ps =
            "$ErrorActionPreference='SilentlyContinue';" +
            $" $t = Get-ScheduledTask -TaskPath {PsQuote(TaskFolder)}" +
            $" -TaskName {PsQuote(TaskName)} -ErrorAction SilentlyContinue;" +
            " if ($t) { $i = Get-ScheduledTaskInfo -TaskName $t.TaskName -TaskPath $t.TaskPath;" +
            "   Write-Output ('STATE=' + $t.State + ' LASTRUN=' + $i.LastRunTime + ' RESULT=' + $i.LastTaskResult) }" +
            " else { Write-Output 'STATE=MISSING' }";
        var r = RunPowerShell(ps);
        var text = (r.Out ?? "").Trim();
        return text.Length > 0 ? text : "STATE=UNKNOWN";
    }

    /// <summary>把 STATE=... LASTRUN=... RESULT=... 转成界面上的一句中文。</summary>
    public static string ScheduleText(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0) return "未知";
        var m = Regex.Match(raw, @"STATE=(\S+)");
        var state = m.Success ? m.Groups[1].Value : raw;
        var text = "计划任务" + (state switch
        {
            "Ready" => "已就绪",
            "Running" => "正在运行",
            "Disabled" => "已禁用",
            "Queued" => "排队中",
            "Unknown" => "未知",
            "MISSING" => "未创建",
            _ => state,
        });
        var last = Regex.Match(raw, @"LASTRUN=([0-9/: ]+)");
        if (last.Success)
        {
            var value = last.Groups[1].Value.Trim();
            // PowerShell 给的是本地短日期（11/30/1999 00:00:00）：计划任务「从未运行」时
            // LastRunTime 是 1999-11-30。所以不能只看开头是不是 1999 —— 那个判断永远不成立，
            // 界面上会出现「上次运行 11/30/1999」。
            var never = value.Length == 0
                        || value.Contains("1999") || value.Contains("1899") || value.Contains("1601");
            text += never ? " · 从未运行" : $" · 上次运行 {value}";
        }
        var res = Regex.Match(raw, @"RESULT=(-?\d+)");
        if (res.Success && res.Groups[1].Value is not ("0" or "267008" or "267011"))
            text += $" · 上次返回码 {res.Groups[1].Value}";
        return text;
    }

    // ============================================================ macOS: launchd
    // 一个 LaunchAgent 就能表达「每天几点 + 登录后补跑一次」，不需要 admin 权限，
    // 也不用 LaunchDaemon。往 ~/Library/LaunchAgents 里放 plist 再 load 即可。

    private const string MacLabel = "com.daxing.dailycheckin";

    private static string LaunchAgentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", MacLabel + ".plist");

    private static (int Code, string Out) RunLaunchctl(params string[] args)
    {
        var psi = new ProcessStartInfo("/bin/launchctl")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (-1, "无法启动 launchctl");
            var task = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20000))
            {
                try { p.Kill(true); } catch { /* 已退 */ }
                return (-1, "launchctl 超时 20 秒");
            }
            var text = (task.GetAwaiter().GetResult() ?? "") + (err.GetAwaiter().GetResult() ?? "");
            return (p.ExitCode, text);
        }
        catch (Exception e)
        {
            Store.Log($"launchctl 启动失败：{e.GetType().Name}: {e.Message}");
            return (-1, $"{e.GetType().Name}: {e.Message}");
        }
    }

    private static string XmlEscape(string s) => s
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>把 "--mode checkin" 或 "\"a b\" --mode checkin" 拆成独立的 plist 参数项。</summary>
    private static IEnumerable<string> SplitArgs(string raw)
    {
        foreach (Match m in Regex.Matches(raw, "\"([^\"]*)\"|(\\S+)"))
            yield return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
    }

    private static bool LaunchdDelete()
    {
        if (TestMode) return true;
        var path = LaunchAgentPath;
        // unload 对没加载过的 job 会返回非 0，忽略即可——「本来就没有」也算删除成功
        RunLaunchctl("unload", "-w", path);
        try
        {
            if (File.Exists(path)) File.Delete(path);
            Store.Log("delete_task(launchd): ok");
            return true;
        }
        catch (Exception e)
        {
            Store.Log($"delete_task(launchd) 失败：{e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    private static (bool Ok, string Message) LaunchdCreate(JsonNode? cfg)
    {
        var o = cfg as JsonObject ?? new JsonObject();
        LaunchdDelete();

        var enabled = !o.TryGetPropertyValue("enabled", out var en) || ReadBool(en, true);
        if (!enabled) return (true, "已禁用，未创建计划任务");

        var hour = Clamp(ReadInt(o["hour"], 9), 0, 23);
        var minute = Clamp(ReadInt(o["minute"], 0), 0, 59);
        var timeStr = $"{hour:00}:{minute:00}";
        var startup = !o.TryGetPropertyValue("startup_checkin", out var su) || ReadBool(su, true);

        if (TestMode)
        {
            var mock = $"每天 {timeStr} 自动打卡";
            if (startup) mock += "；登录后自动补打卡";
            return (true, mock + "（测试模式）");
        }

        var (exe, args) = ExecutableInvocation();
        var argXml = new StringBuilder();
        argXml.Append($"        <string>{XmlEscape(exe)}</string>\n");
        foreach (var a in SplitArgs(args))
            argXml.Append($"        <string>{XmlEscape(a)}</string>\n");

        var log = Path.Combine(Store.AppDir(), "launchd.log");
        var plist =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" " +
            "\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
            "<plist version=\"1.0\">\n" +
            "<dict>\n" +
            $"    <key>Label</key>\n    <string>{MacLabel}</string>\n" +
            "    <key>ProgramArguments</key>\n    <array>\n" +
            argXml +
            "    </array>\n" +
            "    <key>StartCalendarInterval</key>\n" +
            "    <dict>\n" +
            $"        <key>Hour</key><integer>{hour}</integer>\n" +
            $"        <key>Minute</key><integer>{minute}</integer>\n" +
            "    </dict>\n" +
            // RunAtLoad 只在 launchd 载入这个 job 时触发一次，语义上最接近
            // Windows 的「登录后 2 分钟补打卡」（Mac 上进程总随登录启动）
            $"    <key>RunAtLoad</key>\n    <{(startup ? "true" : "false")}/>\n" +
            "    <key>StandardOutPath</key>\n" +
            $"    <string>{XmlEscape(log)}</string>\n" +
            "    <key>StandardErrorPath</key>\n" +
            $"    <string>{XmlEscape(log)}</string>\n" +
            "</dict>\n</plist>\n";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LaunchAgentPath)!);
            File.WriteAllText(LaunchAgentPath, plist, new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            return (false, $"写 LaunchAgent 失败：{e.GetType().Name}: {e.Message}");
        }

        var (code, output) = RunLaunchctl("load", "-w", LaunchAgentPath);
        if (code != 0)
        {
            Store.Log($"launchctl load rc={code} {output}");
            var detail = output.Trim();
            if (detail.Length > 200) detail = detail[..200];
            return (false, $"注册 launchd 失败（{code}）：{detail}");
        }

        var msg = $"每天 {timeStr} 自动打卡（launchd）";
        if (startup) msg += "；登录后自动补打卡";
        Store.Log($"create_task(launchd): {msg} → {LaunchAgentPath}");
        return (true, msg);
    }

    private static string LaunchdStatus()
    {
        if (TestMode) return "STATE=MISSING";
        if (!File.Exists(LaunchAgentPath)) return "STATE=MISSING";
        var (code, _) = RunLaunchctl("list", MacLabel);
        return code == 0 ? "STATE=Ready" : "STATE=Disabled";
    }

    private static bool ReadBool(JsonNode? n, bool fallback)
    {
        if (n is null) return fallback;
        if (n is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        return fallback;
    }

    private static int ReadInt(JsonNode? n, int fallback)
    {
        if (n is null) return fallback;
        if (n is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<double>(out var d)) return (int)d;
        }
        return fallback;
    }

    private static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));
}
