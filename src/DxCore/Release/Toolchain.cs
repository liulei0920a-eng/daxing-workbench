using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Release;

/// <summary>
/// 外部工具的探测与执行：python / makensis / git，以及把它们的输出实时推给界面的三种跑法。
///
/// 这一层是纯技术细节，和「发版业务」无关。之所以单独一个文件，是因为里面每个
/// 奇怪写法（cmd 重定向、20 秒心跳、LANG=C）都对应一个踩过的坑，注释必须贴着代码。
/// </summary>
internal static class Toolchain
{
    // ---------------------------------------------------------------- 探测
    public static (string Path, string Note) FindPython(string src)
    {
        var candidates = new List<string>();
        if (ProjectSource.IsWindows)
        {
            candidates.Add(Path.Combine(src, ".venv", "Scripts", "python.exe"));
            candidates.Add(@"D:\DxBuild\.venv\Scripts\python.exe");
        }
        else
        {
            candidates.Add(Path.Combine(src, ".venv", "bin", "python3"));
        }
        foreach (var c in candidates)
            if (File.Exists(c)) return (c, "项目虚拟环境");

        var name = ProjectSource.IsWindows ? "python.exe" : "python3";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), name);
                if (File.Exists(p)) return (p, "系统 PATH");
            }
            catch { }
        }
        return ("", "没找到 Python；打包脚本跑不起来，请先装 Python 或指定虚拟环境");
    }

    public static string FindNsis(JsonObject rel)
    {
        var saved = ProjectSource.Str(rel, "nsis");
        if (saved.Length > 0 && File.Exists(saved)) return saved;
        if (ProjectSource.IsWindows)
        {
            foreach (var p in new[] { @"D:\DxBuild\nsis311\makensis.exe", @"C:\Program Files (x86)\NSIS\makensis.exe" })
                if (File.Exists(p)) return p;
        }
        var name = ProjectSource.IsWindows ? "makensis.exe" : "makensis";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), name);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return "";
    }

    public static string FindArchives(JsonObject rel)
    {
        var saved = ProjectSource.Str(rel, "archives");
        if (saved.Length > 0 && Directory.Exists(saved)) return saved;
        if (ProjectSource.IsWindows && Directory.Exists(@"D:\DxBuild_rel\env_downloads")) return @"D:\DxBuild_rel\env_downloads";
        return "";
    }

    private static string? _gitExe;

    /// <summary>
    /// 查找系统 Git 及常见安装位置。桌面启动的进程可能没有终端的 PATH，
    /// Windows 开发机也可能只安装了 WorkBuddy 自带的 PortableGit。
    /// </summary>
    public static string GitExe()
    {
        if (!string.IsNullOrEmpty(_gitExe) && File.Exists(_gitExe)) return _gitExe;

        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            var d = dir.Trim().Trim('"');
            if (d.Length > 0 && !dirs.Contains(d)) dirs.Add(d);
        }

        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            Add(d);
        if (ProjectSource.IsWindows)
        {
            Add(@"C:\Program Files\Git\cmd");
            Add(@"C:\Program Files\Git\bin");
            Add(@"C:\Program Files (x86)\Git\cmd");
            Add(@"C:\Program Files (x86)\Git\bin");
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Git", "cmd"));

            var versions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".workbuddy", "binaries", "PortableGit", "versions");
            try
            {
                if (Directory.Exists(versions))
                    foreach (var v in Directory.GetDirectories(versions).OrderByDescending(x => x))
                    {
                        Add(Path.Combine(v, "cmd"));
                        Add(Path.Combine(v, "mingw64", "bin"));
                    }
            }
            catch { }
        }
        else
        {
            // Finder 启动的 App 不一定继承终端配置中的 Homebrew PATH。
            Add("/opt/homebrew/bin");
            Add("/usr/local/bin");
            Add("/usr/bin");
        }

        var name = ProjectSource.IsWindows ? "git.exe" : "git";
        foreach (var d in dirs)
        {
            try
            {
                var exe = Path.Combine(d, name);
                if (!File.Exists(exe)) continue;
                Environment.SetEnvironmentVariable("PATH",
                    d + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
                return _gitExe = exe;
            }
            catch { }
        }
        return "";
    }

    // ---------------------------------------------------------------- 短命令
    /// <summary>
    /// 跑一条短命令并返回标准输出。Windows 使用文件重定向，避免 PortableGit
    /// 子进程继承管道句柄造成阻塞。macOS 直接执行 Git，并行读取两个输出流。
    /// </summary>
    public static string RunCapture(string exe, string[] args, string cwd) =>
        ProjectSource.IsWindows ? RunCaptureViaLog(exe, args, cwd) : RunCaptureViaPipe(exe, args, cwd);

    private static void SetGitEnvironment(ProcessStartInfo psi)
    {
        psi.Environment["LANG"] = "C";
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
    }

    private static string SafeGitOutput(string line) =>
        Regex.Replace(line, @"(https?://)[^/\s@]+@", "$1***@", RegexOptions.IgnoreCase);

    private static void CheckExit(Process proc, string exe, string error)
    {
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(exe)} 退出码 {proc.ExitCode}：{SafeGitOutput(error.Trim())}");
    }

    private static string RunCaptureViaLog(string exe, string[] args, string cwd)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"dxcap-{Guid.NewGuid():N}.txt");
        var errorPath = tmp + ".err";
        try
        {
            var inner = Quote(exe) + " " + string.Join(" ", args.Select(Quote)) +
                        " > \"" + tmp + "\" 2> \"" + errorPath + "\"";
            var psi = new ProcessStartInfo("cmd.exe")
            {
                WorkingDirectory = cwd,
                Arguments = "/s /c \"" + inner + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
            };
            SetGitEnvironment(psi);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 Git");
            proc.StandardInput.Close();
            if (!proc.WaitForExit(20000))
            {
                try { proc.Kill(true); } catch { }
                throw new TimeoutException("Git 读取源码状态超过 20 秒");
            }
            CheckExit(proc, exe, File.Exists(errorPath) ? File.ReadAllText(errorPath) : "");
            return File.Exists(tmp) ? File.ReadAllText(tmp).Trim() : "";
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            try { if (File.Exists(errorPath)) File.Delete(errorPath); } catch { }
        }
    }

    private static string RunCaptureViaPipe(string exe, string[] args, string cwd)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        SetGitEnvironment(psi);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 Git");
        proc.StandardInput.Close();
        var output = proc.StandardOutput.ReadToEndAsync();
        var error = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(20000) || !Task.WaitAll([output, error], 2000))
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            throw new TimeoutException("Git 读取源码状态超过 20 秒");
        }
        CheckExit(proc, exe, error.Result);
        return output.Result.Trim();
    }

    // ---------------------------------------------------------------- 长任务
    public static void RunSync(string exe, string[] args, string cwd, Job job,
        int timeoutSec, Dictionary<string, string>? env = null)
    {
        if (ProjectSource.IsWindows) RunSyncViaLog(exe, args, cwd, job, timeoutSec, env);
        else RunSyncViaPipe(exe, args, cwd, job, timeoutSec, env);
    }

    /// <summary>
    /// Windows：cmd 重定向到日志文件，增量读文件推给界面。
    ///
    /// 特意**不走** RedirectStandardOutput 管道：内核自己是单文件自解包程序，
    /// 它拉起的孙进程（venv 里的 python.exe 还会再把真正的解释器拉一次）往继承来的匿名管道
    /// 写第一个字节就会永久阻塞——实测界面停在「1/3」、子进程 CPU 0、零行输出，打包永远不动。
    /// 改成让 cmd 把 stdout/stderr 重定向进日志文件，我们再增量读文件：文件句柄不受管道缓冲区
    /// 那套继承规则影响，顺带还能留一份完整构建日志给用户排查。
    /// </summary>
    private static void RunSyncViaLog(string exe, string[] args, string cwd, Job job,
        int timeoutSec, Dictionary<string, string>? env)
    {
        var logPath = NewLogPath(exe);
        var inner = Quote(exe) + " " + string.Join(" ", args.Select(Quote)) +
                    " > \"" + logPath + "\" 2>&1";
        var psi = new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = cwd,
            Arguments = "/s /c \"" + inner + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,   // 别让它继承 RPC 的 stdin
        };
        if (env is not null)
            foreach (var (k, v) in env) psi.Environment[k] = v;

        var tail = new Queue<string>();
        var carry = new MemoryStream();
        long offset = 0;

        void Emit(string line)
        {
            if (line.Length == 0) return;
            if (Path.GetFileNameWithoutExtension(exe).Equals("git", StringComparison.OrdinalIgnoreCase))
                line = SafeGitOutput(line);
            tail.Enqueue(line);
            while (tail.Count > 40) tail.Dequeue();
            job.Progress(text: line);
        }

        // 只按整行切：半个中文字符跨两次读也不会被解坏
        void Drain()
        {
            try
            {
                if (!File.Exists(logPath)) return;
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length <= offset) return;
                var buf = new byte[fs.Length - offset];
                fs.Seek(offset, SeekOrigin.Begin);
                var read = fs.Read(buf, 0, buf.Length);
                offset += read;
                carry.Write(buf, 0, read);
            }
            catch (IOException) { return; }

            var bytes = carry.ToArray();
            var start = 0;
            for (var i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] != (byte)'\n') continue;
                var line = Encoding.UTF8.GetString(bytes, start, i - start).TrimEnd('\r');
                start = i + 1;
                Emit(line);
            }
            carry.SetLength(0);
            if (start < bytes.Length) carry.Write(bytes, start, bytes.Length - start);
        }

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
            proc.StandardInput.Close();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"启动 {Path.GetFileName(exe)} 失败：{ex.Message}");
        }

        var started = DateTime.UtcNow;
        var deadline = started.AddSeconds(timeoutSec);
        try
        {
            var beat = started;
            while (!proc.WaitForExit(400))
            {
                job.Check();
                Drain();
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException($"{Path.GetFileName(exe)} 超过 {timeoutSec} 秒没结束");
                // 长时间没输出也要让界面知道还活着，否则看着像卡死
                if ((DateTime.UtcNow - beat).TotalSeconds >= 20)
                {
                    beat = DateTime.UtcNow;
                    job.Status($"……仍在运行（{(int)(DateTime.UtcNow - started).TotalSeconds} 秒）");
                }
            }
        }
        catch
        {
            // 取消/超时都要把整棵进程树收掉，否则 dotnet / pyinstaller 会变孤儿继续跑
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            throw;
        }
        proc.WaitForExit();
        Thread.Sleep(150);   // 等最后几行落盘
        Drain();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(
                $"{Path.GetFileName(exe)} 退出码 {proc.ExitCode}\n{string.Join("\n", tail)}\n（完整日志：{logPath}）");
    }

    /// <summary>非 Windows：直接读管道，逐行推给前端。</summary>
    private static void RunSyncViaPipe(string exe, string[] args, string cwd, Job job,
        int timeoutSec, Dictionary<string, string>? env)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null)
            foreach (var (k, v) in env) psi.Environment[k] = v;

        var tail = new Queue<string>();
        void OnLine(string? line)
        {
            if (line is null) return;
            if (Path.GetFileNameWithoutExtension(exe).Equals("git", StringComparison.OrdinalIgnoreCase))
                line = SafeGitOutput(line);
            lock (tail)
            {
                tail.Enqueue(line);
                while (tail.Count > 40) tail.Dequeue();
                job.Progress(text: line);
            }
        }

        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => OnLine(e.Data);
        proc.ErrorDataReceived += (_, e) => OnLine(e.Data);
        try
        {
            proc.Start();
            proc.StandardInput.Close();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"启动 {Path.GetFileName(exe)} 失败：{ex.Message}");
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        try
        {
            while (!proc.WaitForExit(500))
            {
                job.Check();
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException($"{Path.GetFileName(exe)} 超过 {timeoutSec} 秒没结束");
            }
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            throw;
        }
        proc.WaitForExit();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(
                $"{Path.GetFileName(exe)} 退出码 {proc.ExitCode}\n{string.Join("\n", tail)}");
    }

    /// <summary>本次运行的构建日志（%TEMP%\DxRelease，只留最近 10 份）。</summary>
    private static string NewLogPath(string exe)
    {
        var dir = Path.Combine(Path.GetTempPath(), "DxRelease");
        try
        {
            Directory.CreateDirectory(dir);
            var old = new DirectoryInfo(dir).GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTime).Skip(9);
            foreach (var f in old) { try { f.Delete(); } catch { } }
        }
        catch { }
        var tag = Path.GetFileNameWithoutExtension(exe);
        return Path.Combine(dir, $"{tag}-{DateTime.Now:MMdd-HHmmss}.log");
    }

    /// <summary>cmd 用的参数引用：只有带空格/特殊符号才加引号。</summary>
    public static string Quote(string s)
        => s.Length > 0 && s.IndexOfAny(new[] { ' ', '"', '&', '|', '<', '>' }) < 0
            ? s
            : "\"" + s.Replace("\"", "\\\"") + "\"";
}
