using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DxWorkbench.App.Services;

public sealed record BackendSpec(string FileName, IReadOnlyList<string> Args, string WorkingDirectory);

public sealed class BackendException : Exception
{
    public BackendException(string code, string message, string? detail = null) : base(message)
    {
        Code = code;
        Detail = detail;
    }

    public string Code { get; }
    public string? Detail { get; }
}

/// <summary>
/// 定位后端。优先级：
///   1. 环境变量 DXB_BACKEND（绝对路径的内核 exe）
///   2. 程序目录下的 DxCore.exe
///   3. 程序目录下的 backend\DxCore.exe（macOS 的 .app 布局）
///   4. 记录的安装位置 / 默认安装位置
///
/// 1.9.18 起不再有 Python 内核：老安装目录里残留的 DailyCheckin.exe 一律不认，
/// 免得升级后界面又把旧内核拉起来跑两套业务。
/// </summary>
public static class BackendLauncher
{
    /// <summary>
    /// 候选后端路径，按优先级排：
    /// DXB_BACKEND → 程序目录的 DxCore.exe → backend\DxCore.exe
    /// → 「记录的安装位置」→ 默认安装位置。
    /// 显式指定内核时只启动该内核。仅在程序目录没有内核时查找安装记录。
    /// </summary>
    public static IReadOnlyList<BackendSpec> Candidates()
    {
        var list = new List<BackendSpec>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // needsInternal：留着给老安装目录用 —— 里面的 _internal 可能是指向别处的联接，
        // 联接坏掉时那个内核起不来，跳过它去试下一个候选。
        void AddExe(string file, string workDir, bool needsInternal = true)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;
            if (needsInternal)
            {
                var internalDir = Path.Combine(workDir, "_internal");
                if (Directory.Exists(internalDir))
                {
                    try
                    {
                        var attr = File.GetAttributes(internalDir);
                        if ((attr & FileAttributes.ReparsePoint) != 0) return;
                    }
                    catch { }
                }
            }
            if (!seen.Add(Path.GetFullPath(file))) return;
            list.Add(new BackendSpec(file, new[] { "--mode", "serve" }, workDir));
        }

        var env = Environment.GetEnvironmentVariable("DXB_BACKEND");
        if (!string.IsNullOrWhiteSpace(env))
        {
            if (!Path.IsPathFullyQualified(env) || !File.Exists(env))
                throw new BackendException("invalid_backend", "DXB_BACKEND 必须指向存在的内核绝对路径");
            AddExe(env, Path.GetDirectoryName(env) ?? AppContext.BaseDirectory, needsInternal: false);
            return list;
        }

        var baseDir = AppContext.BaseDirectory;
        // 可执行文件名按平台取：Windows 带 .exe，macOS/Linux 不带
        var coreName = OperatingSystem.IsWindows() ? "DxCore.exe" : "DxCore";
        // macOS 的 .app 把内核放在 Contents/MacOS/backend/ 下，正好走这条分支
        AddExe(Path.Combine(baseDir, coreName), baseDir, needsInternal: false);
        AddExe(Path.Combine(baseDir, "backend", coreName),
               Path.Combine(baseDir, "backend"), needsInternal: false);

        if (list.Count != 0) return list;

        // 安装记录（%APPDATA%\DailyCheckin\install_dir.txt）与默认安装位置
        foreach (var dir in InstalledDirs())
            AddExe(Path.Combine(dir, coreName), dir, needsInternal: false);

        return list;
    }

    /// <summary>记录的安装位置 + 系统默认安装位置（换过盘的用户两个都要试）。</summary>
    private static IEnumerable<string> InstalledDirs()
    {
        // 跟 StoragePaths 保持同一套根目录：Windows 是 %APPDATA%\DailyCheckin，
        // macOS 是 ~/Library/Application Support/DailyCheckin
        var bootstrap = DailyCheckin.Shared.StoragePaths.Bootstrap;
        string recorded = "";
        try
        {
            var rec = Path.Combine(bootstrap, "install_dir.txt");
            if (File.Exists(rec)) recorded = File.ReadAllText(rec).Trim();
        }
        catch { }
        if (recorded.Length > 0) yield return recorded;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Programs", "DailyCheckin");
    }

    public static BackendSpec Resolve()
    {
        var list = Candidates();
        if (list.Count > 0) return list[0];
        throw new FileNotFoundException(
            "找不到后端：程序目录下没有 DxCore.exe（可能被杀毒软件删了，重装一次即可）。" +
            "可用环境变量 DXB_BACKEND 指定后端路径。");
    }
}

/// <summary>
/// 与 Python 后端之间的 JSONL RPC 客户端。
/// 协议见仓库根目录 protocol.py：一行一条 JSON，stdout 只走协议。
/// </summary>
public sealed class BackendClient : IAsyncDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly object _gate = new();
    private readonly Queue<string> _stderr = new();
    private Process? _process;
    private StreamWriter? _stdin;
    private long _seq;
    private TaskCompletionSource<bool>? _ready;
    private volatile bool _disposed;

    public event Action<string>? StateChanged;
    public event Action<string, JsonElement>? EventReceived;
    public event Action<string>? LogLine;
    public event Action<Exception>? Crashed;

    internal void ReportDiagnostic(string message)
    {
        System.Diagnostics.Trace.TraceError(message);
        PublishLogLine("[RPC] " + message);
    }

    private void PublishLogLine(string line)
    {
        if (LogLine is not { } listeners) return;
        foreach (Action<string> listener in listeners.GetInvocationList())
        {
            try { listener(line); }
            catch (Exception e) { Trace.TraceError("日志回调失败：" + e.Message); }
        }
    }

    public bool IsRunning
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>正在启动/重试中：此时进程退出是正常现象，别在外面再触发一次重连。</summary>
    public bool IsStarting { get; private set; }

    public int Pid
    {
        get
        {
            try { return _process?.Id ?? 0; }
            catch { return 0; }
        }
    }

    public BackendSpec? Spec { get; private set; }

    public string StderrTail
    {
        get { lock (_gate) return string.Join(Environment.NewLine, _stderr); }
    }

    public async Task StartAsync(int readyTimeoutMs = 20000, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsRunning) return;
            IsStarting = true;

            // 刚被更新脚本覆盖完的 exe，第一次启动常被杀毒软件拦一下：
            // 进程能创建但立刻退出，或者干脆「访问被拒绝」创建不了。
            // 实测杀软扫描整包（500MB）能锁好几分钟，所以重试窗口要留够
            // （合计约 9 分钟），不然用户看到的就是「升级后后端起不来」。
            int[] delays = { 2000, 4000, 8000, 15000, 20000, 30000, 45000, 60000,
                             90000, 120000, 150000 };
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await StartOnceAsync(readyTimeoutMs, ct).ConfigureAwait(false);
                    return;
                }
                catch (BackendException e) when (attempt <= delays.Length &&
                                                 (e.Code == "crashed" || e.Code == "start_failed"))
                {
                    KillProcess();
                    var wait = delays[attempt - 1];
                    StateChanged?.Invoke(
                        $"后端启动失败（{e.Message}），{wait / 1000} 秒后重试（{attempt}/{delays.Length}）…");
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            IsStarting = false;
            _lifecycle.Release();
        }
    }

    private async Task StartOnceAsync(int readyTimeoutMs, CancellationToken ct)
    {
        try
        {
            // 候选逐个试：主路径（程序同目录）起不来就换下一个，
            // 换过盘、目录被占用、文件刚被替换的场景下还能自救。
            var candidates = BackendLauncher.Candidates();
            BackendException? last = null;
            foreach (var spec in candidates)
            {
                try
                {
                    await StartWithSpecAsync(spec, readyTimeoutMs, ct).ConfigureAwait(false);
                    return;
                }
                catch (BackendException e) when (e.Code is "crashed" or "start_failed")
                {
                    last = e;
                    KillProcess();
                }
            }
            throw last ?? new BackendException("start_failed", "找不到可用的后端程序");
        }
        catch
        {
            KillProcess();
            throw;
        }
    }

    private async Task StartWithSpecAsync(BackendSpec spec, int readyTimeoutMs, CancellationToken ct)
    {
        try
        {
            Spec = spec;
            var psi = new ProcessStartInfo(spec.FileName)
            {
                WorkingDirectory = spec.WorkingDirectory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                // 控制台默认 GBK，不显式指定 encoding 会让中文日志变乱码；
                // 输出统一走 UTF-8 无 BOM，避免首行带 \ufeff 解析失败
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom,
                StandardInputEncoding = Utf8NoBom,
            };
            foreach (var a in spec.Args) psi.ArgumentList.Add(a);

            // WaitForExit can finish before the old watcher gets scheduled. Detach
            // the previous process and its waiters before publishing a new ready signal.
            lock (_gate)
            {
                if (_process != null)
                {
                    _process = null;
                    _stdin = null;
                    FailAllPending(new BackendException("crashed", "后端进程已更换"));
                }
                _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _stderr.Clear();
            }
            try
            {
                _process = Process.Start(psi)
                           ?? throw new BackendException("start_failed", "后端进程启动失败");
            }
            catch (Exception e) when (e is not BackendException)
            {
                throw new BackendException("start_failed", $"启动后端失败：{e.Message}", e.ToString());
            }
            var process = _process;
            _stdin = process.StandardInput;
            _stdin.AutoFlush = false;

            _ = Task.Run(() => PumpStdoutAsync(process));
            _ = Task.Run(() => PumpStderrAsync(process));
            _ = Task.Run(() => WatchExitAsync(process));

            StateChanged?.Invoke($"后端已启动（pid {Pid}）");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(readyTimeoutMs);
            try
            {
                await _ready.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new BackendException("timeout", $"后端 {readyTimeoutMs / 1000} 秒内未就绪",
                    StderrTail);
            }
        }
        catch
        {
            KillProcess();
            throw;
        }
    }

    public async Task<JsonElement> RequestAsync(string method, object? parameters = null,
        int timeoutMs = 30000, CancellationToken ct = default)
    {
        var stdin = _stdin;
        if (stdin is null || !IsRunning)
            throw new BackendException("not_running", "后端服务未运行");

        var id = Interlocked.Increment(ref _seq);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _pending[id] = tcs;

        var payload = JsonSerializer.Serialize(new { id, method, @params = parameters ?? new { } });
        try
        {
            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(stdin, _stdin) || !IsRunning)
                    throw new BackendException("not_running", "后端连接已变化，请重试");
                await stdin.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);
                await stdin.FlushAsync(ct).ConfigureAwait(false);
            }
            finally { _writeGate.Release(); }
        }
        catch (OperationCanceledException)
        {
            lock (_gate) _pending.Remove(id);
            throw;
        }
        catch (Exception e)
        {
            lock (_gate) _pending.Remove(id);
            throw new BackendException("write_failed", $"写入后端失败：{e.Message}");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            lock (_gate) _pending.Remove(id);
            throw new BackendException("timeout", $"调用 {method} 超时（{timeoutMs / 1000} 秒）");
        }
        catch (OperationCanceledException)
        {
            lock (_gate) _pending.Remove(id);
            throw;
        }
    }

    private async Task PumpStdoutAsync(Process proc)
    {
        try
        {
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (ReferenceEquals(proc, _process)) HandleLine(line);
            }
        }
        catch (Exception e)
        {
            StateChanged?.Invoke($"读取后端输出失败：{e.Message}");
        }
    }

    private async Task PumpStderrAsync(Process proc)
    {
        try
        {
            while (true)
            {
                var line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                lock (_gate)
                {
                    if (!ReferenceEquals(proc, _process)) continue;
                    _stderr.Enqueue(line);
                    while (_stderr.Count > 200) _stderr.Dequeue();
                }
            }
        }
        catch
        {
            // 进程已退出，忽略
        }
    }

    private async Task WatchExitAsync(Process proc)
    {
        try
        {
            await proc.WaitForExitAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }
        lock (_gate)
        {
            if (!ReferenceEquals(proc, _process)) return;
            FailAllPending(new BackendException("crashed", "后端进程已退出", StderrTail));
        }
        if (!_disposed) DumpStderr(SafeExitCode(proc));
        if (_disposed) return;
        StateChanged?.Invoke($"后端进程已退出（code {SafeExitCode(proc)}）");
        Crashed?.Invoke(new BackendException("crashed", "后端进程已退出", StderrTail));
    }

    /// <summary>
    /// 内核异常退出时把 stderr 落到 %APPDATA%\DailyCheckin\backend_stderr.log。
    /// 启动失败（进程秒退、日志里一个字都没有）时，这是唯一能看到原因的地方。
    /// </summary>
    private void DumpStderr(string code)
    {
        try
        {
            var dir = DailyCheckin.Shared.StoragePaths.DataDir();
            Directory.CreateDirectory(dir);
            var tail = StderrTail;
            var where = Spec is null ? "(未解析)" : $"{Spec.FileName}  cwd={Spec.WorkingDirectory}";
            File.AppendAllText(Path.Combine(dir, "backend_stderr.log"),
                $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} exit={code} pid={Pid} ===\n" +
                $"  后端：{where}\n" +
                (string.IsNullOrWhiteSpace(tail) ? "(stderr 为空)\n" : tail + "\n"),
                Encoding.UTF8);
        }
        catch
        {
            // 诊断信息写不进去也不能影响主流程
        }
    }

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(); }
        catch { return "?"; }
    }

    internal void HandleLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        line = line.TrimStart('\uFEFF');     // 某些管道会带 BOM
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            PublishLogLine($"[非协议输出] {line}");
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("event", out var evtEl))
            {
                if (evtEl.ValueKind != JsonValueKind.String) return;
                var name = evtEl.GetString() ?? "";
                var data = root.TryGetProperty("data", out var d) ? d.Clone() : default;
                if (name == "ready") _ready?.TrySetResult(true);
                if (name == "log" && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("line", out var ln))
                {
                    PublishLogLine(ln.ValueKind == JsonValueKind.String ? ln.GetString() ?? "" : ln.ToString());
                }
                if (EventReceived is { } listeners)
                    foreach (Action<string, JsonElement> listener in listeners.GetInvocationList())
                    {
                        try { listener(name, data); }
                        catch (Exception e) { ReportDiagnostic("后端事件回调失败：" + e.Message); }
                    }
                return;
            }

            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt64(out var id)) return;

            TaskCompletionSource<JsonElement>? tcs;
            lock (_gate)
            {
                _pending.TryGetValue(id, out tcs);
                _pending.Remove(id);
            }
            if (tcs is null) return;

            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                var code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "error" : "error";
                var msg = err.TryGetProperty("message", out var m) ? m.ToString() : "";
                var detail = err.TryGetProperty("detail", out var dt) && dt.ValueKind != JsonValueKind.Null ? dt.ToString() : null;
                tcs.TrySetException(new BackendException(code, msg, detail));
                return;
            }

            tcs.TrySetResult(root.TryGetProperty("result", out var res) ? res.Clone() : default);
        }
    }

    private void FailAllPending(Exception e)
    {
        List<TaskCompletionSource<JsonElement>> waiters;
        lock (_gate)
        {
            waiters = _pending.Values.ToList();
            _pending.Clear();
        }
        foreach (var w in waiters) w.TrySetException(e);
        _ready?.TrySetException(e);
    }

    private void KillProcess()
    {
        try
        {
            if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // ignore
        }
        _process = null;
        _stdin = null;
    }

    /// <summary>
    /// 在线更新专用退出：只断开 stdin、等内核自己走，绝不杀进程树。
    /// 替换脚本是内核用 Popen 拉起的子进程，Kill(entireProcessTree) 会连它一起杀，
    /// 结果就是「下载完点了安装，界面退了，文件没换、也没重启」。
    /// 内核侧 rpc_update._install 的 _bye 线程会在 1.2s 后 os._exit(0)，
    /// DxCore 的 sys.shutdown 也会自然收尾；这里等到它退或超时即可。
    /// </summary>
    public void DisposeForUpdate()
    {
        _disposed = true;
        var proc = _process;
        try
        {
            if (IsRunning && _stdin is not null)
            {
                _stdin.WriteLine("{\"id\":0,\"method\":\"sys.shutdown\",\"params\":{}}");
                _stdin.Flush();
                _stdin.Close();
            }
        }
        catch
        {
            // ignore
        }
        try
        {
            // 给内核/桥接内核时间自己退出；不成功也不杀——
            // 替换脚本的 Wait-Release 最多等 180s，会自己处理仍占用文件的进程。
            proc?.WaitForExit(5000);
        }
        catch
        {
            // ignore
        }
        _process = null;
        _stdin = null;
    }

    /// <summary>关窗时用：先礼貌知会（让它写完日志、关浏览器），最多等 800ms，再杀进程树。</summary>
    public void DisposeSync()
    {
        _disposed = true;
        var proc = _process;
        try
        {
            if (IsRunning && _stdin is not null)
            {
                _stdin.WriteLine("{\"id\":0,\"method\":\"sys.shutdown\",\"params\":{}}");
                _stdin.Flush();
                _stdin.Close();
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            if (proc is not null && !proc.WaitForExit(800)) KillProcess();
        }
        catch
        {
            KillProcess();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (IsRunning)
            {
                await RequestAsync("sys.shutdown", null, 1500).ConfigureAwait(false);
            }
        }
        catch
        {
            // 后端可能已经走了
        }

        var proc = _process;
        if (proc is not null)
        {
            try
            {
                if (!proc.WaitForExit(1500)) proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // ignore
            }
        }
        _process = null;
        _stdin = null;
        _lifecycle.Dispose();
    }
}
