using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Plugins;

/// <summary>
/// 独立 worker 进程入口：DxCore.exe --mode plugin-worker --plugin &lt;name&gt;。
/// 只加载一个 worker 插件，stdin/stdout 走 JSONL IPC；不启动完整 DomainRegistry，
/// 不注入 ModuleHost.Services / DxServices，宿主能力只能经 broker 请求主进程。
/// </summary>
public static class PluginWorkerHost
{
    public const string JobMarker = "__workerJob";
    public const int JobHandshakeVersion = 2;

    private static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly object WriteGate = new();
    private static StreamWriter? _out;
    private static readonly AsyncLocal<long> CurrentInvokeId = new();

    private static void Send(JsonObject message)
    {
        lock (WriteGate)
        {
            try { _out?.WriteLine(message.ToJsonString(WireJson)); }
            catch { /* 主进程已断开 */ }
        }
    }

    private static string? ArgValue(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == key) return args[i + 1];
        return null;
    }

    private static bool DevMode()
        => Environment.GetEnvironmentVariable("DXB_DEV_PLUGINS") == "1"
           && Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST") == "1"
           && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DXB_DATA_DIR"));

    public static int Run(string[] args)
    {
        var pluginName = ArgValue(args, "--plugin")?.Trim() ?? "";
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        // stdout 只留给 IPC，重定向任何 Console 输出到 stderr，避免污染协议流
        var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(stderr);
        _out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        if (pluginName.Length == 0)
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = "plugin-worker 缺少 --plugin <name>" });
            return 2;
        }

        var dir = Path.Combine(PluginLoader.PluginsDir(), pluginName);
        if (!Directory.Exists(dir))
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = $"插件目录不存在：{dir}" });
            return 1;
        }

        InstalledNativeManifest manifest;
        try
        {
            manifest = NativePluginStore.ReadInstalledManifest(dir);
        }
        catch (Exception e)
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = $"读取 plugin.json 失败：{e.Message}" });
            return 1;
        }

        if (manifest.Name != pluginName)
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = "plugin.json 的 name 与插件目录不一致" });
            return 1;
        }
        if (manifest.Execution != "worker")
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = "该插件未声明 execution=worker" });
            return 1;
        }
        if (!manifest.Enabled)
        {
            Send(new JsonObject { ["type"] = "disabled", ["plugin"] = pluginName });
            return 0;
        }

        var permissions = manifest.Permissions;
        var allowDev = DevMode();
        if (!allowDev)
        {
            var trusted = NativePluginStore.LoadTrusted();
            if (!trusted.TryGetValue(pluginName, out var entry))
            {
                Send(new JsonObject { ["type"] = "fatal", ["error"] = "未受信任的 worker 插件，需在「导入原生插件」确认安装" });
                return 1;
            }
            if (entry.Execution != "worker")
            {
                Send(new JsonObject { ["type"] = "fatal", ["error"] = "trusted.json 记录的 execution 与清单不一致" });
                return 1;
            }
            if (!NativePluginStore.VerifyTrusted(dir, entry, out var trustError))
            {
                Send(new JsonObject { ["type"] = "fatal", ["error"] = "信任校验失败：" + trustError });
                return 1;
            }
            permissions = entry.Permissions;
        }

        var dll = Path.Combine(dir, manifest.Assembly);
        if (!File.Exists(dll))
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = $"缺少入口程序集：{manifest.Assembly}" });
            return 1;
        }

        IDxWorkerPlugin plugin;
        try
        {
            var alc = new WorkerLoadContext(dll);
            var asm = alc.LoadFromAssemblyPath(dll);
            var type = asm.GetTypes().FirstOrDefault(t => t is { IsAbstract: false, IsInterface: false }
                                                          && typeof(IDxWorkerPlugin).IsAssignableFrom(t));
            if (type is null)
            {
                Send(new JsonObject { ["type"] = "fatal", ["error"] = "程序集没有实现 IDxWorkerPlugin 的类型" });
                return 1;
            }
            plugin = (IDxWorkerPlugin)Activator.CreateInstance(type)!;
        }
        catch (Exception e)
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = $"加载 worker 程序集失败：{e.GetType().Name}: {e.Message}" });
            return 1;
        }

        if (plugin.Name != pluginName)
        {
            Send(new JsonObject { ["type"] = "fatal", ["error"] = $"插件 Name（{plugin.Name}）与包名（{pluginName}）不一致" });
            return 1;
        }

        var dataDir = Path.Combine(Store.AppDir(), "plugin-data", pluginName, "worker");
        try { Directory.CreateDirectory(dataDir); } catch { /* 由插件使用处报错 */ }
        var runtime = new WorkerRuntime(pluginName);
        var ctx = new WorkerContext(pluginName, dir, dataDir, permissions, runtime);

        try
        {
            plugin.Register(ctx);
        }
        catch (Exception e)
        {
            Send(new JsonObject
            {
                ["type"] = "fatal",
                ["error"] = $"插件 Register 异常：{e.GetType().Name}: {e.Message}",
            });
            return 1;
        }

        Send(new JsonObject
        {
            ["type"] = "ready",
            ["plugin"] = pluginName,
            ["version"] = manifest.Version,
            ["jobHandshake"] = JobHandshakeVersion,
            ["methods"] = new JsonArray(ctx.Methods.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()),
            ["permissions"] = new JsonArray(permissions.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
        });

        using var heartbeat = new Timer(_ => Send(new JsonObject { ["type"] = "heartbeat" }), null,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));

        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        try
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonObject? msg;
                try { msg = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { continue; }
                if (msg is null) continue;
                var type = msg["type"]?.GetValue<string>();
                switch (type)
                {
                    case "invoke":
                        HandleInvoke(msg);
                        break;
                    case "cancel-job":
                        runtime.Cancel(msg["token"]?.GetValue<string>() ?? "");
                        break;
                    case "job-revoke":
                        runtime.Revoke(msg["token"]?.GetValue<string>() ?? "");
                        break;
                    case "job-go":
                        runtime.Go(msg["token"]?.GetValue<string>() ?? "");
                        break;
                    case "job-accepted":
                    case "job-rejected":
                        runtime.CompleteStart(msg);
                        break;
                    case "broker-response":
                        ctx.CompleteBroker(msg);
                        break;
                    case "shutdown":
                        runtime.CancelAll();
                        return 0;
                }
            }
        }
        catch (Exception e)
        {
            Store.Log($"[plugin-worker:{pluginName}] 读取 stdin 失败：{e.Message}");
        }
        finally
        {
            runtime.CancelAll();
        }
        return 0;
    }

    private static void HandleInvoke(JsonObject msg)
    {
        var id = msg["id"]?.GetValue<long>() ?? 0;
        var method = msg["method"]?.GetValue<string>() ?? "";
        var prm = msg["params"] as JsonObject ?? new JsonObject();
        // 每个调用独立线程执行：异步处理器等待 broker 响应时，主循环仍要继续读 stdin
        _ = Task.Run(() =>
        {
            CurrentInvokeId.Value = id;
            try
            {
                if (!RpcHost.HasMethod(method))
                {
                    Send(new JsonObject
                    {
                        ["type"] = "response", ["id"] = id,
                        ["error"] = new JsonObject { ["code"] = Protocol.ErrorCode.UnknownMethod, ["message"] = $"未知方法：{method}", ["detail"] = "" },
                    });
                    return;
                }
                var result = RpcHost.Call(method, prm);
                Send(new JsonObject
                {
                    ["type"] = "response", ["id"] = id,
                    ["result"] = result?.DeepClone(),
                });
            }
            catch (RpcException e)
            {
                Send(Error(id, e.Code, e.Message, e.Detail));
            }
            catch (ArgumentException e)
            {
                Send(Error(id, Protocol.ErrorCode.InvalidArg, e.Message, ""));
            }
            catch (Exception e)
            {
                Send(Error(id, Protocol.ErrorCode.Internal, $"{e.GetType().Name}: {e.Message}", e.ToString()));
            }
            finally
            {
                CurrentInvokeId.Value = 0;
            }
        });
    }

    private static JsonObject Error(long id, string code, string message, string detail) => new()
    {
        ["type"] = "response", ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = code, ["message"] = message,
            ["detail"] = detail.Length > 1500 ? detail[..1500] : detail,
        },
    };

    private sealed class WorkerLoadContext : AssemblyLoadContext
    {
        private readonly string _dir;
        public WorkerLoadContext(string mainAssembly) : base("worker:" + Path.GetFileNameWithoutExtension(mainAssembly), isCollectible: false)
        {
            _dir = Path.GetDirectoryName(mainAssembly)!;
        }

        protected override Assembly? Load(AssemblyName name)
        {
            // 宿主共享程序集一律回落 Default；插件自带依赖从插件目录找
            if (name.Name is "DxRuntime" or "DxCore" || name.Name?.StartsWith("System", StringComparison.Ordinal) == true
                || name.Name?.StartsWith("Microsoft", StringComparison.Ordinal) == true)
                return null;
            if (name.Name is { Length: > 0 } n)
            {
                var cand = Path.Combine(_dir, n + ".dll");
                if (File.Exists(cand)) return LoadFromAssemblyPath(cand);
            }
            return null;
        }
    }

    private sealed class WorkerGuardedMap : IRpcMap
    {
        private readonly IRpcMap _inner;
        private readonly string _prefix;
        public List<string> Names { get; } = new();
        public WorkerGuardedMap(IRpcMap inner, string pluginName)
        {
            _inner = inner;
            _prefix = pluginName + ".";
        }

        public void Handle<TReq, TRes>(string name, Func<TReq, TRes> handler) where TReq : class
        { Claim(name); _inner.Handle(name, handler); }

        public void Handle<TReq, TRes>(string name, Func<TReq, RpcContext, TRes> handler) where TReq : class
        { Claim(name); _inner.Handle(name, handler); }

        public void HandleAsync<TReq, TRes>(string name, Func<TReq, RpcContext, CancellationToken, Task<TRes>> handler) where TReq : class
        { Claim(name); _inner.HandleAsync(name, handler); }

        private void Claim(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || !name.StartsWith(_prefix, StringComparison.Ordinal))
                throw new ArgumentException($"worker 插件方法名必须以 {_prefix} 开头：{name}");
            if (RpcHost.HasMethod(name) || Names.Contains(name))
                throw new InvalidOperationException($"方法 {name} 已存在");
            Names.Add(name);
        }
    }

    private sealed class WorkerRuntime
    {
        private readonly string _plugin;
        private readonly ConcurrentDictionary<string, WorkerJobState> _jobs = new();
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _startRequests = new();
        private long _requestSeq;

        public WorkerRuntime(string plugin) => _plugin = plugin;

        public JsonObject StartJob(string name, Func<PluginWorkerJob, JsonNode?> work)
        {
            var invokeId = CurrentInvokeId.Value;
            if (invokeId <= 0)
                throw new RpcException("invalid_arg", "worker 任务必须在 RPC 处理函数里启动");
            var requestId = Interlocked.Increment(ref _requestSeq);
            var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _startRequests[requestId] = tcs;
            Send(new JsonObject
            {
                ["type"] = "job-request",
                ["requestId"] = requestId,
                ["invokeId"] = invokeId,
                ["name"] = name,
            });
            if (!tcs.Task.Wait(TimeSpan.FromSeconds(15)))
            {
                _startRequests.TryRemove(requestId, out _);
                throw new RpcException("timeout", "等待宿主登记任务超时（15 秒）");
            }
            var reply = tcs.Task.GetAwaiter().GetResult();
            if (reply["error"] is JsonObject err)
                throw new RpcException(
                    err["code"]?.GetValue<string>() ?? "internal",
                    err["message"]?.GetValue<string>() ?? "宿主拒绝登记任务",
                    err["detail"]?.GetValue<string>() ?? "");
            var token = reply["token"]?.GetValue<string>() ?? "";
            if (token.Length == 0)
                throw new RpcException("internal", "宿主未返回任务标识");
            var state = new WorkerJobState(token, work, this);
            if (!_jobs.TryAdd(token, state))
                throw new RpcException("internal", "任务标识重复");
            return new JsonObject
            {
                [JobMarker] = token,
                ["name"] = name,
                ["handshake"] = JobHandshakeVersion,
            };
        }

        public void CompleteStart(JsonObject msg)
        {
            var id = msg["requestId"]?.GetValue<long>() ?? 0;
            if (id > 0 && _startRequests.TryRemove(id, out var tcs))
                tcs.TrySetResult((JsonObject)msg.DeepClone());
        }

        public void Go(string token)
        {
            if (_jobs.TryGetValue(token, out var state)) state.Start();
        }

        public void Cancel(string token)
        {
            if (_jobs.TryGetValue(token, out var state)) state.Cancel();
        }

        public void Revoke(string token)
        {
            if (_jobs.TryRemove(token, out var state)) state.Revoke();
        }

        public void CancelAll()
        {
            foreach (var kv in _jobs) kv.Value.Cancel();
        }

        public void RemoveJob(string token) => _jobs.TryRemove(token, out _);

        public void Progress(string token, string phase, double done, double total, string text)
            => Send(new JsonObject
            {
                ["type"] = "job-progress", ["token"] = token, ["phase"] = phase,
                ["done"] = done, ["total"] = total, ["text"] = text,
            });

        public void Done(string token, string status, JsonNode? result = null, string? error = null, string? detail = null)
        {
            var msg = new JsonObject { ["type"] = "job-done", ["token"] = token, ["status"] = status };
            if (result is not null) msg["result"] = result.DeepClone();
            if (error is not null) msg["error"] = error;
            if (detail is not null) msg["detail"] = detail;
            Send(msg);
        }

        private sealed class WorkerJobState
        {
            private readonly object _gate = new();
            private readonly string _token;
            private readonly Func<PluginWorkerJob, JsonNode?> _work;
            private readonly WorkerRuntime _runtime;
            private readonly CancellationTokenSource _cts = new();
            private bool _started;
            private bool _finished;

            public WorkerJobState(string token, Func<PluginWorkerJob, JsonNode?> work, WorkerRuntime runtime)
            {
                _token = token;
                _work = work;
                _runtime = runtime;
            }

            public void Start()
            {
                lock (_gate)
                {
                    if (_started || _finished) return;
                    _started = true;
                }
                _ = Task.Run(Run);
            }

            public void Cancel()
            {
                var finishNow = false;
                lock (_gate)
                {
                    if (_finished) return;
                    try { _cts.Cancel(); } catch { }
                    if (!_started)
                    {
                        _finished = true;
                        finishNow = true;
                    }
                }
                if (!finishNow) return;
                _runtime.RemoveJob(_token);
                _runtime.Done(_token, "cancelled");
                _cts.Dispose();
            }

            /// <summary>宿主撤销尚未返回句柄的任务预留：不执行任务体，也不发送完成事件。</summary>
            public void Revoke()
            {
                var finishNow = false;
                lock (_gate)
                {
                    if (_finished) return;
                    try { _cts.Cancel(); } catch { }
                    if (!_started)
                    {
                        _finished = true;
                        finishNow = true;
                    }
                }
                if (finishNow) _cts.Dispose();
            }

            private void Run()
            {
                var job = new PluginWorkerJob(
                    (phase, done, total, text) =>
                    {
                        lock (_gate) { if (_finished) return; }
                        _runtime.Progress(_token, phase, done, total, text);
                    },
                    () => _cts.IsCancellationRequested);
                try
                {
                    var result = _work(job);
                    job.Check();
                    if (Finish()) _runtime.Done(_token, "done", result: result);
                }
                catch (JobCancelledException)
                {
                    if (Finish()) _runtime.Done(_token, "cancelled");
                }
                catch (Exception e)
                {
                    if (Finish())
                        _runtime.Done(_token, "failed",
                            error: $"{e.GetType().Name}: {e.Message}",
                            detail: e.ToString().Length > 1500 ? e.ToString()[..1500] : e.ToString());
                }
                finally
                {
                    _runtime.RemoveJob(_token);
                    _cts.Dispose();
                }
            }

            private bool Finish()
            {
                lock (_gate)
                {
                    if (_finished) return false;
                    _finished = true;
                    return true;
                }
            }
        }
    }

    private sealed class WorkerContext : IPluginWorkerContext
    {
        private readonly string _pluginName;
        private readonly string _dir;
        private readonly string _dataDir;
        private readonly string[] _permissions;
        private readonly WorkerRuntime _runtime;
        private readonly WorkerGuardedMap _map;
        private readonly WorkerBroker _broker;

        public WorkerContext(string pluginName, string dir, string dataDir, string[] permissions, WorkerRuntime runtime)
        {
            _pluginName = pluginName;
            _dir = dir;
            _dataDir = dataDir;
            _permissions = permissions;
            _runtime = runtime;
            _map = new WorkerGuardedMap(new RpcMap(), pluginName);
            _broker = new WorkerBroker();
        }

        public IRpcMap Map => _map;
        public IPluginHostBroker Host => _broker;
        public string PluginName => _pluginName;
        public string PluginDir => _dir;
        public string DataDir => _dataDir;
        public List<string> Methods => _map.Names;
        public bool HasPermission(string permission) => NativePluginStore.HasPermission(_permissions, permission);

        public void Log(string message)
            => Send(new JsonObject { ["type"] = "log", ["message"] = message });

        public JsonObject StartJob(string name, Func<PluginWorkerJob, JsonNode?> work)
            => _runtime.StartJob(name, work);

        public void CompleteBroker(JsonObject msg) => _broker.Complete(msg);
    }

    private sealed class WorkerBroker : IPluginHostBroker
    {
        private long _seq;
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();

        public async Task<JsonNode?> CallAsync(string action, JsonNode? arguments = null, CancellationToken cancellationToken = default)
        {
            var id = Interlocked.Increment(ref _seq);
            var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            Send(new JsonObject
            {
                ["type"] = "broker", ["id"] = id, ["action"] = action,
                ["args"] = arguments?.DeepClone(),
            });
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                return await tcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new RpcException("timeout", $"宿主能力 {action} 调用超时或已取消");
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        public void Complete(JsonObject msg)
        {
            var id = msg["id"]?.GetValue<long>() ?? 0;
            if (!_pending.TryRemove(id, out var tcs)) return;
            if (msg["error"] is JsonObject err)
            {
                tcs.TrySetException(new RpcException(
                    err["code"]?.GetValue<string>() ?? "internal",
                    err["message"]?.GetValue<string>() ?? "宿主能力调用失败",
                    err["detail"]?.GetValue<string>() ?? ""));
            }
            else
            {
                tcs.TrySetResult(msg["result"]?.DeepClone());
            }
        }
    }
}