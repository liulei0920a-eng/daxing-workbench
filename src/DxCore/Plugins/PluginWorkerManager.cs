using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Plugins;

/// <summary>
/// worker 插件主进程管理器：为每个 execution="worker" 插件启动独立 DxCore 子进程，
/// 把插件注册的 RPC 代理到子进程；业务库/HTTP 能力经 broker 回调主进程并按权限校验。
/// 子进程崩溃或超时只影响该插件，后续调用返回清晰错误，不拖垮整个工作台。
/// </summary>
public static class PluginWorkerManager
{
    private const int HeartbeatTimeoutSeconds = 15;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, WorkerClient> Clients = new(StringComparer.Ordinal);
    private static bool _started;

    public static void StartAll(bool allowDev = false)
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
        }
        var root = PluginLoader.PluginsDir();
        if (!Directory.Exists(root)) return;
        foreach (var dir in PluginLoader.PluginDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            InstalledNativeManifest manifest;
            try { manifest = NativePluginStore.ReadInstalledManifest(dir); }
            catch { continue; }
            if (manifest.Execution != "worker") continue;

            var name = Path.GetFileName(dir);
            if (manifest.Name != name)
            {
                Report(manifest.Name, manifest.Version, dir, manifest.Assembly, false, "plugin.json 的 name 与目录不一致", []);
                continue;
            }
            if (!manifest.Enabled)
            {
                Report(manifest.Name, manifest.Version, dir, manifest.Assembly, false, "已禁用", []);
                continue;
            }
            if (!allowDev)
            {
                var trusted = NativePluginStore.LoadTrusted();
                if (!trusted.TryGetValue(name, out var entry))
                {
                    Report(manifest.Name, manifest.Version, dir, manifest.Assembly, false, "未受信任的 worker 插件，需在「工作区 → 导入原生插件」确认安装", []);
                    continue;
                }
                if (entry.Execution != "worker")
                {
                    Report(manifest.Name, manifest.Version, dir, manifest.Assembly, false, "trusted.json 记录的 execution 与清单不一致，需重新导入确认", []);
                    continue;
                }
                if (!NativePluginStore.VerifyTrusted(dir, entry, out var trustError))
                {
                    Report(manifest.Name, manifest.Version, dir, manifest.Assembly, false, "信任校验失败：" + trustError, []);
                    continue;
                }
            }

            WorkerClient? client = null;
            try
            {
                client = new WorkerClient(manifest);
                var ready = client.Start();
                var conflicts = ready.Where(RpcHost.HasMethod).ToList();
                if (conflicts.Count > 0)
                    throw new InvalidOperationException($"方法 {string.Join("、", conflicts)} 与已有方法冲突");
                var methods = new List<string>();
                foreach (var m in ready)
                {
                    var captured = m;
                    RpcHost.Method(m, prm => client.Invoke(captured, prm));
                    methods.Add(m);
                }
                PluginPageRegistry.AddFromManifest(manifest.Name, manifest.Pages);
                client.BeginWatchdog();
                lock (Gate) Clients[name] = client;
                Report(manifest.Name, manifest.Version, dir, manifest.Assembly, true, "", methods);
                Store.Log($"[插件] {manifest.Name} {manifest.Version} worker 已启动（{methods.Count} 个方法，pid={client.Pid}）");
            }
            catch (Exception e)
            {
                client?.Dispose();
                var message = e is AggregateException ae ? ae.InnerException?.Message ?? ae.Message : e.Message;
                Report(manifest.Name, manifest.Version, dir, manifest.Assembly, false, "worker 启动失败：" + message, []);
                Store.Log($"[插件] {manifest.Name} worker 启动失败：{message}");
            }
        }
    }

    private static void Report(string name, string version, string dir, string assembly, bool ok, string error,
        IReadOnlyList<string> methods)
    {
        PluginLoader.AddExternalResult(new PluginInfoDto(name, version, "worker 进程插件", dir, assembly, ok, error, methods));
    }

    public static void Shutdown()
    {
        List<WorkerClient> clients;
        lock (Gate)
        {
            clients = Clients.Values.ToList();
            Clients.Clear();
        }
        foreach (var client in clients) client.Shutdown();
    }

    internal static JsonNode? CallBroker(string plugin, string[] permissions, string action, JsonObject? args)
    {
        args ??= new JsonObject();
        switch (action)
        {
            case "business.lookup":
                Demand(plugin, permissions, "business.read", action);
                var code = args["code"]?.GetValue<string>() ?? "";
                var includeCost = args["includeCost"]?.GetValue<bool>() ?? false;
                try
                {
                    var capability = RequireBusiness();
                    var result = capability.Lookup(code, includeCost);
                    PluginAudit.Write(plugin, action, "ok", $"code={code}");
                    return JsonSerializer.SerializeToNode(result, RpcMap.Out);
                }
                catch (Exception e)
                {
                    PluginAudit.Write(plugin, action, "error", $"code={code}；{e.Message}");
                    throw;
                }
            case "business.list":
                Demand(plugin, permissions, "business.read", action);
                try
                {
                    var query = args.Deserialize<PluginProductQuery>(RpcMap.In) ?? new PluginProductQuery();
                    var capability = RequireBusiness();
                    var result = capability.List(query);
                    PluginAudit.Write(plugin, action, "ok", $"total={result.Total}");
                    return JsonSerializer.SerializeToNode(result, RpcMap.Out);
                }
                catch (Exception e)
                {
                    PluginAudit.Write(plugin, action, "error", e.Message);
                    throw;
                }
            case "business.save":
                Demand(plugin, permissions, "business.write", action);
                try
                {
                    var request = args.Deserialize<PluginProductSave>(RpcMap.In)
                                  ?? throw new ArgumentException("business.save 缺少参数");
                    var capability = RequireBusiness();
                    var result = capability.Save(request);
                    PluginAudit.Write(plugin, action, "ok", $"code={request.Code}；id={result.Id}");
                    return JsonSerializer.SerializeToNode(result, RpcMap.Out);
                }
                catch (Exception e)
                {
                    PluginAudit.Write(plugin, action, "error", e.Message);
                    throw;
                }
            case "http.request":
                Demand(plugin, permissions, "network", action);
                return HttpRequest(plugin, args);
            case "schedule.list":
            case "schedule.get":
            case "schedule.methods":
            case "schedule.create":
            case "schedule.update":
            case "schedule.delete":
            case "schedule.run":
                Demand(plugin, permissions, "automation", action);
                try
                {
                    var result = RpcHost.Call(action, args);
                    PluginAudit.Write(plugin, action, "ok", "");
                    return result;
                }
                catch (Exception e)
                {
                    PluginAudit.Write(plugin, action, "error", e.Message);
                    throw;
                }
            default:
                PluginAudit.Write(plugin, action.Length > 0 ? action : "broker", "error", "不支持的宿主能力");
                throw new RpcException("not_found", $"不支持的宿主能力：{action}");
        }
    }

    private static void Demand(string plugin, string[] permissions, string required, string action)
    {
        if (NativePluginStore.HasPermission(permissions, required)) return;
        PluginAudit.Write(plugin, action, "denied", $"缺少 {required} 权限");
        throw new RpcException("permission_denied", $"插件 {plugin} 未声明 {required} 权限，不能执行 {action}");
    }

    private static IBusinessCapability RequireBusiness()
    {
        if (ModuleHost.Services.TryGet<IBusinessCapability>(out var capability)) return capability;
        throw new RpcException("unavailable", "业务库模块未安装或未启用");
    }

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private static JsonNode? HttpRequest(string plugin, JsonObject args)
    {
        var method = (args["method"]?.GetValue<string>() ?? "GET").Trim().ToUpperInvariant();
        var url = args["url"]?.GetValue<string>() ?? "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("http.request 的 url 必须是 http/https 绝对地址");
        var timeoutMs = args["timeoutMs"]?.GetValue<int>() ?? 30000;
        timeoutMs = Math.Clamp(timeoutMs, 1000, 120000);
        var body = args["body"]?.GetValue<string>();
        using var request = new HttpRequestMessage(new HttpMethod(method), uri);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (args["headers"] is JsonObject headers)
        {
            foreach (var kv in headers)
            {
                var value = kv.Value?.GetValue<string>() ?? "";
                if (request.Headers.TryAddWithoutValidation(kv.Key, value)) continue;
                request.Content?.Headers.TryAddWithoutValidation(kv.Key, value);
            }
        }
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            using var response = Http.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var bytes = ReadLimited(response.Content.ReadAsStream(cts.Token), 1024 * 1024, cts.Token);
            var text = Encoding.UTF8.GetString(bytes);
            PluginAudit.Write(plugin, "http.request", "ok", $"{method} {uri.Host}{(int)response.StatusCode}");
            return new JsonObject
            {
                ["status"] = (int)response.StatusCode,
                ["body"] = text,
            };
        }
        catch (OperationCanceledException)
        {
            PluginAudit.Write(plugin, "http.request", "error", $"{method} {uri.Host} timeout");
            throw new RpcException("timeout", $"HTTP 请求超时（{timeoutMs}ms）");
        }
        catch (Exception e)
        {
            PluginAudit.Write(plugin, "http.request", "error", $"{method} {uri.Host} {e.Message}");
            throw;
        }
    }

    private static byte[] ReadLimited(Stream stream, int limit, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (ms.Length + read > limit) throw new InvalidOperationException("HTTP 响应超过 1MB 上限");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static readonly TimeSpan CancelConfirmTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan InvokeTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReservationTimeout = TimeSpan.FromSeconds(60);
    private const int EarlyEventLimit = 32;
    private static readonly TimeSpan EarlyEventTtl = TimeSpan.FromSeconds(30);

    private sealed record WorkerJobDone(string Status, JsonNode? Result, string? Error);
    private sealed record EarlyProgress(string Phase, double Done, double Total, string Text);
    private sealed class EarlyJobEvent
    {
        public DateTime At { get; set; } = DateTime.UtcNow;
        public EarlyProgress? Progress { get; set; }
        public WorkerJobDone? Done { get; set; }
    }

    private sealed class WorkerJobState
    {
        private readonly object _gate = new();
        private readonly Action<JsonObject> _send;
        private readonly long _ownerInvokeId;
        private Job? _job;
        private (string Phase, double Done, double Total, string Text)? _progress;
        private long _progressVersion;
        private WorkerJobDone? _done;
        private bool _requiresGo;
        private bool _goSent;
        private bool _claimed;
        private bool _revoked;
        private bool _cancelSent;
        private DateTime? _cancelRequestedAt;
        private Timer? _reservationTimer;

        public string Token { get; }
        public string Name { get; }
        public long OwnerInvokeId => _ownerInvokeId;

        public WorkerJobState(string token, string name, Action<JsonObject> send, long ownerInvokeId = 0)
        {
            Token = token;
            Name = name;
            _send = send;
            _ownerInvokeId = ownerInvokeId;
        }

        public void AttachReserved(Job job)
        {
            lock (_gate)
            {
                _job = job;
                _requiresGo = true;
            }
        }

        public Job? GetJob()
        {
            lock (_gate) return _job;
        }

        public bool TryClaim()
        {
            lock (_gate)
            {
                if (_claimed || _revoked || !_requiresGo) return false;
                _claimed = true;
                return true;
            }
        }

        public bool TryRevokeReservation()
        {
            lock (_gate)
            {
                if (_claimed || _revoked || !_requiresGo) return false;
                _revoked = true;
                return true;
            }
        }

        public void MarkRevokedBeforeGo()
        {
            lock (_gate) _revoked = true;
        }

        public void SetReservationTimer(Timer timer)
        {
            var dispose = false;
            lock (_gate)
            {
                if (_revoked || _claimed) dispose = true;
                else _reservationTimer = timer;
            }
            if (dispose) timer.Dispose();
        }

        public void CancelReservationTimer()
        {
            Timer? timer;
            lock (_gate)
            {
                timer = _reservationTimer;
                _reservationTimer = null;
            }
            timer?.Dispose();
        }

        public void Bind(Job job)
        {
            lock (_gate) _job = job;
        }

        public bool BeginGo()
        {
            lock (_gate)
            {
                if (_goSent || _revoked) return false;
                _goSent = true;
                return true;
            }
        }

        public bool GoSent
        {
            get { lock (_gate) return _goSent; }
        }

        public void AddProgress(string phase, double done, double total, string text)
        {
            lock (_gate)
            {
                _progress = (phase, done, total, text);
                _progressVersion++;
            }
        }

        public bool TryNextProgress(ref long delivered,
            out (string Phase, double Done, double Total, string Text) progress)
        {
            lock (_gate)
            {
                if (_progress is null || _progressVersion <= delivered)
                {
                    progress = default;
                    return false;
                }
                progress = _progress.Value;
                delivered = _progressVersion;
                return true;
            }
        }

        public void Complete(WorkerJobDone done)
        {
            lock (_gate)
            {
                if (_done is null) _done = done;
            }
        }

        public bool TryGetDone(out WorkerJobDone done)
        {
            lock (_gate)
            {
                if (_done is not null) { done = _done; return true; }
                done = null!;
                return false;
            }
        }

        public void RequestCancel()
        {
            bool sendCancel = false;
            lock (_gate)
            {
                if (_cancelSent || _revoked) return;
                _cancelSent = true;
                _cancelRequestedAt = DateTime.UtcNow;
                sendCancel = true;
            }
            if (sendCancel)
                _send(new JsonObject { ["type"] = "cancel-job", ["token"] = Token });
        }

        public bool CancelTimedOut(TimeSpan timeout)
        {
            lock (_gate)
                return _cancelRequestedAt is { } started && DateTime.UtcNow - started >= timeout;
        }
    }

    private sealed class WorkerClient : IDisposable
    {
        private const string JobMarker = PluginWorkerHost.JobMarker;
        private readonly InstalledNativeManifest _manifest;
        private readonly string _name;
        private readonly Process _process;
        private readonly StreamWriter _input;
        private readonly object _writeGate = new();
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
        private readonly ConcurrentDictionary<long, byte> _activeInvokes = new();
        private readonly Dictionary<string, WorkerJobState> _jobs = new();
        private readonly Dictionary<long, string> _invokeReservations = new();
        private readonly Dictionary<string, EarlyJobEvent> _earlyEvents = new(StringComparer.Ordinal);
        private readonly HashSet<string> _finishedTokens = new(StringComparer.Ordinal);
        private readonly object _jobsGate = new();
        private readonly TaskCompletionSource<string[]> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _watchCts = new();
        private long _seq;
        private long _lastSeenTicks = DateTime.UtcNow.Ticks;
        private volatile bool _dead;
        private string _deadReason = "";
        private bool _disposed;
        private int _workerJobHandshake;

        public string Name => _name;
        public int Pid => _process.Id;

        public WorkerClient(InstalledNativeManifest manifest)
        {
            _manifest = manifest;
            _name = manifest.Name;
            var (fileName, args) = ResolveHostCommand();
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--mode");
            psi.ArgumentList.Add("plugin-worker");
            psi.ArgumentList.Add("--plugin");
            psi.ArgumentList.Add(_name);
            _process = new Process { StartInfo = psi };
            if (!_process.Start()) throw new InvalidOperationException("无法启动 worker 进程");
            _input = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            _ = Task.Run(ReadStdoutAsync);
            _ = Task.Run(ReadStderrAsync);
        }

        private static (string FileName, List<string> Args) ResolveHostCommand()
        {
            var current = Environment.ProcessPath ?? "";
            if (Path.GetFileName(current).Equals("DxCore.exe", StringComparison.OrdinalIgnoreCase))
                return (current, new List<string>());
            var exe = Path.Combine(AppContext.BaseDirectory, "DxCore.exe");
            if (File.Exists(exe)) return (exe, new List<string>());
            var dll = Path.Combine(AppContext.BaseDirectory, "DxCore.dll");
            if (File.Exists(dll)) return ("dotnet", new List<string> { dll });
            return (current, new List<string>());
        }

        public string[] Start()
        {
            if (!_ready.Task.Wait(TimeSpan.FromSeconds(15)))
            {
                MarkDead("worker 启动超时");
                throw new TimeoutException("worker 启动超时（15 秒）");
            }
            return _ready.Task.GetAwaiter().GetResult();
        }

        public void BeginWatchdog()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_watchCts.IsCancellationRequested)
                    {
                        await Task.Delay(2000, _watchCts.Token).ConfigureAwait(false);
                        if (_dead) return;
                        var elapsed = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastSeenTicks));
                        if (elapsed.TotalSeconds > HeartbeatTimeoutSeconds)
                        {
                            MarkDead($"心跳超时（{elapsed.TotalSeconds:0}s 未响应）");
                            try { _process.Kill(entireProcessTree: true); } catch { }
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) { }
            });
        }

        private async Task ReadStdoutAsync()
        {
            try
            {
                string? line;
                while ((line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    if (line.Length == 0) continue;
                    JsonObject? msg;
                    try { msg = JsonNode.Parse(line) as JsonObject; }
                    catch (JsonException) { Store.Log($"[plugin-worker:{_name}] 非法协议行：{line[..Math.Min(120, line.Length)]}"); continue; }
                    if (msg is null) continue;
                    HandleMessage(msg);
                }
            }
            catch (Exception e)
            {
                if (!_dead) MarkDead("读取 worker 输出失败：" + e.Message);
            }
            if (!_dead) MarkDead("worker 进程已退出");
        }

        private async Task ReadStderrAsync()
        {
            try
            {
                string? line;
                while ((line = await _process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
                    if (!string.IsNullOrWhiteSpace(line)) Store.Log($"[plugin-worker:{_name}] {line}");
            }
            catch { /* 进程已退出 */ }
        }

        private void HandleMessage(JsonObject msg)
        {
            Interlocked.Exchange(ref _lastSeenTicks, DateTime.UtcNow.Ticks);
            var type = msg["type"]?.GetValue<string>() ?? "";
            switch (type)
            {
                case "ready":
                    _workerJobHandshake = msg["jobHandshake"]?.GetValue<int>() ?? 0;
                    var array = msg["methods"] as JsonArray;
                    var methods = array?.Select(v => v?.GetValue<string>() ?? "").Where(m => m.Length > 0).ToArray() ?? [];
                    _ready.TrySetResult(methods);
                    break;
                case "fatal":
                    var fatal = msg["error"]?.GetValue<string>() ?? "worker 启动失败";
                    _ready.TrySetException(new InvalidOperationException(fatal));
                    MarkDead(fatal);
                    break;
                case "disabled":
                    _ready.TrySetException(new InvalidOperationException("插件已禁用"));
                    break;
                case "response":
                    ResolveResponse(msg);
                    break;
                case "broker":
                    _ = Task.Run(() => HandleBrokerAsync(msg));
                    break;
                case "job-request":
                    HandleJobRequest(msg);
                    break;
                case "job-progress":
                    HandleJobProgress(msg);
                    break;
                case "job-done":
                    HandleJobDone(msg);
                    break;
                case "log":
                    var logLine = msg["message"]?.GetValue<string>() ?? "";
                    if (logLine.Length > 0) Store.Log($"[plugin:{_name}] {logLine}");
                    break;
                case "heartbeat":
                    break;
            }
        }

        private void ResolveResponse(JsonObject msg)
        {
            var id = msg["id"]?.GetValue<long>() ?? 0;
            if (!_pending.TryRemove(id, out var tcs)) return;
            if (msg["error"] is JsonObject err)
            {
                tcs.TrySetException(new RpcException(
                    err["code"]?.GetValue<string>() ?? "internal",
                    err["message"]?.GetValue<string>() ?? "插件调用失败",
                    err["detail"]?.GetValue<string>() ?? ""));
            }
            else
            {
                tcs.TrySetResult(msg["result"]?.DeepClone());
            }
        }

        private async Task HandleBrokerAsync(JsonObject msg)
        {
            var id = msg["id"]?.GetValue<long>() ?? 0;
            var action = msg["action"]?.GetValue<string>() ?? "";
            var args = msg["args"] as JsonObject;
            try
            {
                var result = CallBroker(_name, _manifest.Permissions, action, args);
                Send(new JsonObject { ["type"] = "broker-response", ["id"] = id, ["result"] = result?.DeepClone() });
            }
            catch (RpcException e)
            {
                Send(new JsonObject
                {
                    ["type"] = "broker-response", ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = e.Code, ["message"] = e.Message, ["detail"] = e.Detail },
                });
            }
            catch (ArgumentException e)
            {
                Send(new JsonObject
                {
                    ["type"] = "broker-response", ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = "invalid_arg", ["message"] = e.Message, ["detail"] = "" },
                });
            }
            catch (Exception e)
            {
                Send(new JsonObject
                {
                    ["type"] = "broker-response", ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = "internal", ["message"] = $"{e.GetType().Name}: {e.Message}", ["detail"] = "" },
                });
            }
        }

        private void HandleJobRequest(JsonObject msg)
        {
            var requestId = msg["requestId"]?.GetValue<long>() ?? 0;
            var invokeId = msg["invokeId"]?.GetValue<long>() ?? 0;
            var name = msg["name"]?.GetValue<string>()?.Trim() ?? "";

            void Reject(string code, string message) =>
                Send(new JsonObject
                {
                    ["type"] = "job-rejected",
                    ["requestId"] = requestId,
                    ["error"] = new JsonObject { ["code"] = code, ["message"] = message, ["detail"] = "" },
                });

            if (requestId <= 0 || invokeId <= 0 || name.Length == 0 || !_activeInvokes.ContainsKey(invokeId))
            {
                Reject("invalid_arg", "worker 任务请求缺少有效调用或任务名");
                return;
            }
            lock (_jobsGate)
            {
                if (_invokeReservations.ContainsKey(invokeId))
                {
                    Reject("busy", "该调用已登记任务");
                    return;
                }
            }

            var token = $"w{Environment.ProcessId:x}{Guid.NewGuid():N}";
            var state = new WorkerJobState(token, name, Send, invokeId);
            Job reserved;
            try
            {
                // 只预留编号和队列容量，不提交调度：句柄回到原调用前工作线程不能碰任务体。
                reserved = Jobs.Reserve(name, job => RunWorkerJob(state, job));
            }
            catch (RpcException e)
            {
                Reject(e.Code, e.Message);
                return;
            }
            catch (Exception e)
            {
                Reject("internal", e.Message);
                return;
            }

            state.AttachReserved(reserved);
            lock (_jobsGate)
            {
                PruneEarlyLocked();
                _finishedTokens.Remove(token);
                _jobs[token] = state;
                _invokeReservations[invokeId] = token;
            }
            var timer = new Timer(_ => ExpireReservation(invokeId, token), null,
                ReservationTimeout, Timeout.InfiniteTimeSpan);
            state.SetReservationTimer(timer);
            if (_dead)
            {
                ExpireReservation(invokeId, token);
                return;
            }
            Send(new JsonObject
            {
                ["type"] = "job-accepted",
                ["requestId"] = requestId,
                ["token"] = token,
                ["name"] = name,
            });
        }

        private void ExpireReservation(long invokeId, string token)
        {
            WorkerJobState? state = null;
            Job? job = null;
            lock (_jobsGate)
            {
                if (!_invokeReservations.TryGetValue(invokeId, out var expected) || expected != token) return;
                _invokeReservations.Remove(invokeId);
                if (_jobs.TryGetValue(token, out var found) && found.OwnerInvokeId == invokeId && found.TryRevokeReservation())
                {
                    _jobs.Remove(token);
                    state = found;
                    job = found.GetJob();
                    RememberFinishedLocked(token);
                }
            }
            FinishRevokedReservation(state, job);
        }

        private void FinishRevokedReservation(WorkerJobState? state, Job? job)
        {
            if (state is null) return;
            state.CancelReservationTimer();
            if (job is not null) Jobs.RevokeReservation(job);
            Send(new JsonObject { ["type"] = "job-revoke", ["token"] = state.Token });
        }

        private void RememberFinishedLocked(string token)
        {
            _finishedTokens.Add(token);
            if (_finishedTokens.Count > EarlyEventLimit) _finishedTokens.Clear();
        }

        private void HandleStartFailed(WorkerJobState state)
        {
            state.MarkRevokedBeforeGo();
            state.CancelReservationTimer();
            var removed = false;
            lock (_jobsGate)
            {
                if (_jobs.TryGetValue(state.Token, out var current) && ReferenceEquals(current, state))
                {
                    _jobs.Remove(state.Token);
                    removed = true;
                }
                if (_invokeReservations.TryGetValue(state.OwnerInvokeId, out var token) && token == state.Token)
                    _invokeReservations.Remove(state.OwnerInvokeId);
                RememberFinishedLocked(state.Token);
            }
            if (removed) Send(new JsonObject { ["type"] = "job-revoke", ["token"] = state.Token });
        }

        private void PruneEarlyLocked()
        {
            var cutoff = DateTime.UtcNow - EarlyEventTtl;
            foreach (var key in _earlyEvents.Where(kv => kv.Value.At < cutoff).Select(kv => kv.Key).ToList())
                _earlyEvents.Remove(key);
            while (_earlyEvents.Count > EarlyEventLimit)
            {
                var oldest = _earlyEvents.OrderBy(kv => kv.Value.At).First().Key;
                _earlyEvents.Remove(oldest);
            }
            if (_finishedTokens.Count > EarlyEventLimit) _finishedTokens.Clear();
        }

        private EarlyJobEvent EarlyEventLocked(string token)
        {
            if (!_earlyEvents.TryGetValue(token, out var entry))
            {
                entry = new EarlyJobEvent();
                _earlyEvents[token] = entry;
            }
            entry.At = DateTime.UtcNow;
            return entry;
        }

        private void HandleJobProgress(JsonObject msg)
        {
            var token = msg["token"]?.GetValue<string>() ?? "";
            if (token.Length == 0) return;
            var phase = msg["phase"]?.GetValue<string>() ?? "";
            var done = msg["done"]?.GetValue<double>() ?? 0;
            var total = msg["total"]?.GetValue<double>() ?? 0;
            var text = msg["text"]?.GetValue<string>() ?? "";
            lock (_jobsGate)
            {
                PruneEarlyLocked();
                if (_jobs.TryGetValue(token, out var state))
                {
                    state.AddProgress(phase, done, total, text);
                    return;
                }
                if (_finishedTokens.Contains(token)) return;
                EarlyEventLocked(token).Progress = new EarlyProgress(phase, done, total, text);
            }
        }

        private void HandleJobDone(JsonObject msg)
        {
            var token = msg["token"]?.GetValue<string>() ?? "";
            if (token.Length == 0) return;
            var status = msg["status"]?.GetValue<string>() ?? "failed";
            if (status is not ("done" or "cancelled" or "failed")) status = "failed";
            var done = new WorkerJobDone(status, msg["result"]?.DeepClone(), msg["error"]?.GetValue<string>());
            lock (_jobsGate)
            {
                PruneEarlyLocked();
                if (_jobs.TryGetValue(token, out var state))
                {
                    state.Complete(done);
                    return;
                }
                if (_finishedTokens.Contains(token)) return;
                var entry = EarlyEventLocked(token);
                if (entry.Done is null) entry.Done = done;
            }
        }

        public JsonNode? Invoke(string method, JsonObject prm)
        {
            if (_dead) throw new RpcException("plugin_unavailable", $"插件 worker {_name} 不可用：{_deadReason}");
            var id = Interlocked.Increment(ref _seq);
            var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            _activeInvokes[id] = 0;
            var claimed = false;
            try
            {
                Send(new JsonObject { ["type"] = "invoke", ["id"] = id, ["method"] = method, ["params"] = prm.DeepClone() });
                if (!tcs.Task.Wait(InvokeTimeout))
                {
                    _pending.TryRemove(id, out _);
                    throw new RpcException("timeout", $"插件 {_name} 调用 {method} 超时（{InvokeTimeout.TotalSeconds:0} 秒）");
                }
                JsonNode? result;
                try
                {
                    result = tcs.Task.GetAwaiter().GetResult();
                }
                catch (AggregateException ae)
                {
                    var inner = ae.InnerException ?? ae;
                    if (inner is RpcException re) throw re;
                    throw new RpcException("internal", inner.Message);
                }
                if (result is JsonObject obj && obj[JobMarker] is JsonValue tv && tv.TryGetValue<string>(out var token)
                    && token.Length > 0)
                {
                    var jobName = obj["name"]?.GetValue<string>() ?? method;
                    var markerHandshake = obj["handshake"]?.GetValue<int>() ?? 0;
                    var handshake = _workerJobHandshake >= PluginWorkerHost.JobHandshakeVersion
                                    || markerHandshake >= PluginWorkerHost.JobHandshakeVersion;
                    if (handshake)
                    {
                        if (!TryClaimReservedJob(id, token, out var response, out var errorCode, out var error))
                        {
                            RevokeInvocationReservation(id);
                            throw new RpcException(errorCode, error);
                        }
                        claimed = true;
                        return response;
                    }
                    // 只有明确不支持握手的旧 worker 才能进入兼容路径；新协议即使句柄迟到也绝不重建第二个任务。
                    if (HasPendingReservation(id))
                    {
                        RevokeInvocationReservation(id);
                        throw new RpcException("internal", "worker 返回的任务未完成握手，已撤销预留，任务体未启动");
                    }
                    return StartWorkerJobLegacy(token, jobName);
                }
                if (HasPendingReservation(id))
                {
                    RevokeInvocationReservation(id);
                    throw new RpcException("internal", "插件登记了任务但未返回任务句柄，已撤销预留，任务体未启动");
                }
                return result;
            }
            catch (AggregateException ae)
            {
                if (!claimed) RevokeInvocationReservation(id);
                var inner = ae.Flatten().InnerException ?? ae;
                if (inner is RpcException re) throw re;
                throw new RpcException("internal", inner.Message);
            }
            catch (RpcException)
            {
                if (!claimed) RevokeInvocationReservation(id);
                throw;
            }
            catch (Exception e)
            {
                if (!claimed) RevokeInvocationReservation(id);
                throw new RpcException("internal", e.Message);
            }
            finally
            {
                _activeInvokes.TryRemove(id, out _);
            }
        }

        private bool HasPendingReservation(long invokeId)
        {
            lock (_jobsGate) return _invokeReservations.ContainsKey(invokeId);
        }

        private void RevokeInvocationReservation(long invokeId)
        {
            WorkerJobState? state = null;
            Job? job = null;
            lock (_jobsGate)
            {
                if (!_invokeReservations.Remove(invokeId, out var token)) return;
                if (_jobs.TryGetValue(token, out var found) && found.OwnerInvokeId == invokeId && found.TryRevokeReservation())
                {
                    _jobs.Remove(token);
                    state = found;
                    job = found.GetJob();
                    RememberFinishedLocked(token);
                }
            }
            FinishRevokedReservation(state, job);
        }

        private bool TryClaimReservedJob(long invokeId, string token, out JsonObject response,
            out string errorCode, out string error)
        {
            response = null!;
            errorCode = "internal";
            error = "";
            WorkerJobState state;
            Job job;
            lock (_jobsGate)
            {
                if (!_invokeReservations.TryGetValue(invokeId, out var expected))
                {
                    errorCode = "timeout";
                    error = "任务预留已过期或已撤销，任务体未启动";
                    return false;
                }
                if (expected != token)
                {
                    errorCode = "invalid_arg";
                    error = "worker 返回的任务标识与登记不一致，任务体未启动";
                    return false;
                }
                if (!_jobs.TryGetValue(token, out var found) || found.OwnerInvokeId != invokeId)
                {
                    _invokeReservations.Remove(invokeId);
                    errorCode = "timeout";
                    error = "任务预留已失效，任务体未启动";
                    return false;
                }
                if (!found.TryClaim())
                {
                    _invokeReservations.Remove(invokeId);
                    errorCode = "timeout";
                    error = "任务预留已失效，任务体未启动";
                    return false;
                }
                var reserved = found.GetJob();
                if (reserved is null)
                {
                    _invokeReservations.Remove(invokeId);
                    found.MarkRevokedBeforeGo();
                    found.CancelReservationTimer();
                    if (_jobs.TryGetValue(token, out var current) && ReferenceEquals(current, found))
                        _jobs.Remove(token);
                    RememberFinishedLocked(token);
                    errorCode = "internal";
                    error = "任务预留缺少登记记录，任务体未启动";
                    return false;
                }
                _invokeReservations.Remove(invokeId);
                state = found;
                job = reserved;
                response = new JsonObject { ["job"] = job.Id, ["name"] = state.Name };
            }
            state.CancelReservationTimer();
            if (!Jobs.TryActivateReserved(job))
            {
                state.MarkRevokedBeforeGo();
                lock (_jobsGate)
                {
                    if (_jobs.TryGetValue(token, out var current) && ReferenceEquals(current, state))
                        _jobs.Remove(token);
                    RememberFinishedLocked(token);
                }
                state.CancelReservationTimer();
                FinishRevokedReservation(state, null);
                response = null!;
                errorCode = "timeout";
                error = "任务预留已撤销，任务体未启动";
                return false;
            }
            // 取消与响应释放都必须挂在任务真正提交之后、响应返回之前。
            job.OnCancel(state.RequestCancel);
            job.OnStartFailed(() => HandleStartFailed(state));
            Jobs.AttachToRequest(job);
            return true;
        }

        private JsonObject StartWorkerJobLegacy(string token, string name)
        {
            var state = new WorkerJobState(token, name, Send);
            lock (_jobsGate)
            {
                PruneEarlyLocked();
                if (_earlyEvents.TryGetValue(token, out var early))
                {
                    if (early.Progress is { } p) state.AddProgress(p.Phase, p.Done, p.Total, p.Text);
                    if (early.Done is { } d) state.Complete(d);
                    _earlyEvents.Remove(token);
                }
                _finishedTokens.Remove(token);
                _jobs[token] = state;
            }
            try
            {
                var started = Jobs.Start(name, job => RunWorkerJob(state, job));
                var jobId = started["job"]?.GetValue<string>() ?? "";
                Jobs.Find(jobId)?.OnCancel(state.RequestCancel);
                return started;
            }
            catch
            {
                lock (_jobsGate) _jobs.Remove(token);
                throw;
            }
        }

        private JsonNode? RunWorkerJob(WorkerJobState state, Job job)
        {
            try
            {
                state.Bind(job);
                if (job.Stopping)
                    state.RequestCancel();
                else if (state.BeginGo())
                    Send(new JsonObject { ["type"] = "job-go", ["token"] = state.Token });

                long delivered = 0;
                while (true)
                {
                    if (state.TryNextProgress(ref delivered, out var progress))
                        job.Progress(progress.Phase, progress.Done, progress.Total, progress.Text);

                    if (state.TryGetDone(out var done))
                    {
                        if (done.Status == "done") return done.Result;
                        if (done.Status == "cancelled") throw new JobCancelledException();
                        var error = done.Error ?? "worker 任务失败";
                        if (job.Stopping)
                            throw new InvalidOperationException("取消未确认：" + error + "；请先核对副作用，禁止自动重试写操作");
                        if (state.GoSent && error.Contains("worker 已退出", StringComparison.Ordinal))
                            throw new InvalidOperationException(error + "；任务可能已开始执行，请先核对副作用，禁止自动重试写操作");
                        throw new InvalidOperationException(error);
                    }

                    if (job.Stopping)
                    {
                        state.RequestCancel();
                        if (state.CancelTimedOut(CancelConfirmTimeout))
                        {
                            AbortUnresponsiveWorker(job.Id);
                            throw new InvalidOperationException(
                                "取消未确认：worker 未在 5 秒内确认停止，已终止 worker 进程；请先核对副作用，禁止自动重试写操作");
                        }
                    }
                    Thread.Sleep(20);
                }
            }
            finally
            {
                state.CancelReservationTimer();
                lock (_jobsGate)
                {
                    if (_jobs.TryGetValue(state.Token, out var current) && ReferenceEquals(current, state))
                        _jobs.Remove(state.Token);
                    if (_invokeReservations.TryGetValue(state.OwnerInvokeId, out var token) && token == state.Token)
                        _invokeReservations.Remove(state.OwnerInvokeId);
                    RememberFinishedLocked(state.Token);
                }
            }
        }

        private void AbortUnresponsiveWorker(string jobId)
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
            MarkDead($"取消未确认：任务 {jobId} 超时未停止");
        }

        private void Send(JsonObject message)
        {
            if (_dead) return;
            lock (_writeGate)
            {
                try { _input.WriteLine(message.ToJsonString(new JsonSerializerOptions { WriteIndented = false })); }
                catch { /* 进程已退出 */ }
            }
        }

        private void MarkDead(string reason)
        {
            if (_dead) return;
            _dead = true;
            _deadReason = reason;
            _ready.TrySetException(new InvalidOperationException(reason));
            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetException(new RpcException("plugin_crashed", $"插件 worker {_name} 已退出：{reason}"));
            }
            lock (_jobsGate)
            {
                List<(WorkerJobState State, Job? Job)> revoked = new();
                foreach (var (token, state) in _jobs.ToList())
                {
                    if (state.TryRevokeReservation())
                    {
                        _jobs.Remove(token);
                        if (_invokeReservations.TryGetValue(state.OwnerInvokeId, out var reservedToken) && reservedToken == token)
                            _invokeReservations.Remove(state.OwnerInvokeId);
                        state.CancelReservationTimer();
                        revoked.Add((state, state.GetJob()));
                    }
                    else
                    {
                        state.Complete(new WorkerJobDone("failed", null, $"插件 worker 已退出：{reason}"));
                    }
                }
                _earlyEvents.Clear();
                _finishedTokens.Clear();
                foreach (var (_, job) in revoked)
                    if (job is not null) Jobs.RevokeReservation(job);
            }
        }

        public void Shutdown()
        {
            if (!_disposed)
            {
                try { if (!_process.HasExited) Send(new JsonObject { ["type"] = "shutdown" }); } catch { }
                try { _process.WaitForExit(800); } catch { }
            }
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            MarkDead("已关闭");
            _watchCts.Cancel();
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
            try { _input.Dispose(); } catch { }
            try { _process.Dispose(); } catch { }
            _watchCts.Dispose();
        }
    }
}