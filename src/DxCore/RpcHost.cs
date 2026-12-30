using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using DxCore.Capabilities;
using DxCore.Checkin;
using DxCore.Contracts;
using DxCore.Domains;
using DxCore.Modules;

namespace DxCore;

/// <summary>
/// 后端服务：给 Avalonia 界面提供 JSONL/stdio RPC。
/// </summary>
[SupportedOSPlatform("windows")]
public static class RpcHost
{
    private static readonly ConcurrentDictionary<string, Func<JsonObject, JsonNode?>> Handlers = new();
    private static readonly Channel<string> Queue = Channel.CreateUnbounded<string>();
    private static readonly object WriteGate = new();
    private static readonly ManualResetEventSlim Stopping = new(false);

    private static StreamWriter? _out;
    private static Thread? _worker;

    /// <summary>
    /// 把一个函数登记成 RPC 方法。
    /// 老写法（无 DTO）会以 typed=false 记进契约清单，见 Contracts/RpcSchema.cs；
    /// 新代码请用 <see cref="RpcContracts.Map"/> 的 Handle&lt;TReq,TRes&gt;。
    /// </summary>
    public static void Method(string name, Func<JsonObject, JsonNode?> fn)
    {
        if (!Handlers.TryAdd(name, fn)) throw new InvalidOperationException($"RPC 方法重复注册：{name}");
        RpcContracts.Track(name, null, null);
    }

    public static bool HasMethod(string name) => Handlers.ContainsKey(name);

    public static IReadOnlyCollection<string> MethodNames => Handlers.Keys.ToArray();

    /// <summary>
    /// 直接调用一次 RPC，不经过协议流。给 CLI（--mode call）和工具用：
    /// 分发、DTO 绑定、校验、错误类型全部与 serve 共用同一份 Handlers，
    /// 只是结果直接返回而不写给前端。调用方负责 BeginRequest/ReleasePending 配对。
    /// </summary>
    public static JsonNode? Call(string name, JsonObject prm)
    {
        Market.NativeTools.Demand(name);
        if (!Handlers.TryGetValue(name, out var fn))
            throw new RpcException(Protocol.ErrorCode.UnknownMethod, $"未知方法：{name}");
        return fn(prm);
    }

    public static void Emit(string name, JsonNode? data)
    {
        var w = _out;
        if (w is null) return;
        lock (WriteGate)
        {
            try { w.WriteLine(Protocol.EventMessage(name, data)); }
            catch { /* 前端已关闭，丢弃即可 */ }
        }
    }

    private static void Write(string line)
    {
        var w = _out;
        if (w is null) return;
        lock (WriteGate)
        {
            try { w.WriteLine(line); }
            catch { /* 前端已关闭，丢弃即可 */ }
        }
    }

    /// <summary>
    /// 打开协议流。stdout 只走协议；所有诊断输出（含 Console.WriteLine）改走 stderr，
    /// 否则日志会污染协议流让前端解析失败。
    /// </summary>
    private static void OpenProtocolStream(Stream stdout)
    {
        _out = Protocol.OpenProtocolWriter(stdout);
        RedirectConsoleToStderr();
    }

    /// <summary>把 Console.Out 改指 stderr，避免日志污染 stdout 上的结构化输出。</summary>
    private static void RedirectConsoleToStderr()
    {
        var errWriter = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false))
        {
            AutoFlush = true,
        };
        Console.SetOut(errWriter);
    }

    private static void HandleOne(string line)
    {
        long? rid = null;
        Jobs.BeginRequest();
        try
        {
            JsonNode? parsed;
            try
            {
                parsed = Protocol.Parse(line);
            }
            catch (Exception e)
            {
                Write(Protocol.Error(rid, Protocol.ErrorCode.BadRequest, $"不是合法的 JSON：{e.Message}"));
                return;
            }

            if (parsed is not JsonObject msg)
            {
                Write(Protocol.Error(rid, Protocol.ErrorCode.BadRequest, "消息必须是 JSON 对象"));
                return;
            }

            if (msg["id"] is JsonValue idv && idv.TryGetValue<long>(out var id)) rid = id;

            if (msg["method"] is not JsonValue methodValue ||
                !methodValue.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name))
            {
                Write(Protocol.Error(rid, Protocol.ErrorCode.BadRequest, "method 必须是非空字符串"));
                return;
            }
            if (msg["params"] is not null && msg["params"] is not JsonObject)
            {
                Write(Protocol.Error(rid, Protocol.ErrorCode.BadRequest, "params 必须是 JSON 对象"));
                return;
            }
            var prm = msg["params"] as JsonObject ?? new JsonObject();
            Market.NativeTools.Demand(name);
            if (!Handlers.TryGetValue(name, out var fn))
            {
                Write(Protocol.Error(rid, Protocol.ErrorCode.UnknownMethod, $"未知方法：{name}"));
                return;
            }

            var result = fn(prm);
            Write(Protocol.Response(rid, result));
        }
        catch (RpcException e)
        {
            // 契约方法主动抛的结构化错误：code 原样带给前端，前端按 code 分支
            Write(Protocol.Error(rid, e.Code, e.Message, e.Detail));
            Store.Log($"[rpc] {e.Code}: {e.Message}");
        }
        catch (ArgumentException e)
        {
            Write(Protocol.Error(rid, Protocol.ErrorCode.InvalidArg, e.Message));
        }
        catch (Exception e)
        {
            Write(Protocol.Error(rid, Protocol.ErrorCode.Internal,
                $"{e.GetType().Name}: {e.Message}", e.ToString()[..Math.Min(1500, e.ToString().Length)]));
            Store.Log($"[serve] {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            // 响应已经写出去了，这时候再让 job 线程开始干活，进度/结果事件才不会
            // 抢在 job id 前面到达前端（那会让前端一直等一个已经结束的任务）。
            Jobs.ReleasePending();
        }
    }

    private static void WorkerLoop()
    {
        var reader = Queue.Reader;
        while (true)
        {
            string line;
            try
            {
                if (!reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult()) return;
                if (!reader.TryRead(out line!)) continue;
            }
            catch (ChannelClosedException) { return; }
            catch (Exception) { return; }

            if (line is null) return;
            HandleOne(line);
        }
    }

    private static string? ArgValue(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == key) return args[i + 1];
        }
        return null;
    }

    /// <summary>
    /// 通用 RPC CLI。输出一律是带 ok 标记的 JSON，方便 agent 直接读：
    ///   成功 {"ok":true,"result":...}   退出码 0
    ///   失败 {"ok":false,"error":{"code","message","detail"}}  退出码 1/2
    /// --params 传 JSON 对象；值以 @ 开头时从文件读，避免长参数在 shell 里转义。
    /// </summary>
    private static int RunCall(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        // 插件加载等日志会走 Console.WriteLine，先把它改指 stderr，
        // stdout 只留给 JSON，agent 才能直接 json.loads 不需要剥日志。
        RedirectConsoleToStderr();
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
        {
            AutoFlush = true,
        };
        var method = ArgValue(args, "--method");
        var rawParams = ArgValue(args, "--params");

        int Fail(string code, string message, string detail = "")
        {
            stdout.WriteLine(new JsonObject
            {
                ["ok"] = false,
                ["error"] = new JsonObject
                {
                    ["code"] = code, ["message"] = message, ["detail"] = detail,
                },
            }.ToJsonString(Protocol.Indented));
            return code == Protocol.ErrorCode.BadRequest ? 2 : 1;
        }

        if (string.IsNullOrWhiteSpace(method))
            return Fail(Protocol.ErrorCode.BadRequest, "缺少 --method <name>");

        JsonObject prm;
        try
        {
            var text = string.IsNullOrWhiteSpace(rawParams) ? "{}" : rawParams;
            if (text.StartsWith('@'))
            {
                var path = text[1..];
                if (!File.Exists(path))
                    return Fail(Protocol.ErrorCode.BadRequest, $"参数文件不存在：{path}");
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            var parsed = Protocol.Parse(text);
            if (parsed is not JsonObject obj)
                return Fail(Protocol.ErrorCode.BadRequest, "params 必须是 JSON 对象");
            prm = obj;
        }
        catch (Exception e)
        {
            return Fail(Protocol.ErrorCode.BadRequest, $"params 不是合法 JSON：{e.Message}");
        }

        DomainRegistry.RegisterAll();
        try
        {
            if (!RpcHost.HasMethod(method)) return Fail(Protocol.ErrorCode.UnknownMethod, $"未知方法：{method}");
            Jobs.BeginRequest();
            var result = RpcHost.Call(method, prm);
            // A CLI process must remain alive until its background job has a terminal result.
            if (result is JsonObject started && started["job"] is JsonValue jid && jid.TryGetValue<string>(out var jobId)
                && Jobs.Find(jobId) is { } job)
            {
                Jobs.ReleasePending();
                var budget = int.TryParse(ArgValue(args, "--timeout-ms"), out var ms) && ms > 0 ? ms : 600000;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (job.Snapshot().Status is "queued" or "running")
                {
                    if (timer.ElapsedMilliseconds >= budget) { job.Cancel(); return Fail("timeout", "任务超时，已请求取消"); }
                    Thread.Sleep(50);
                }
                var state = job.Snapshot();
                if (state.Status != "done") return Fail(state.Status == "cancelled" ? "cancelled" : "job_failed", state.Error ?? "任务未完成");
                result = state.Result;
            }
            stdout.WriteLine(new JsonObject
            {
                ["ok"] = true,
                ["method"] = method,
                ["result"] = result,
            }.ToJsonString(Protocol.Indented));
            return 0;
        }
        catch (RpcException e)
        {
            return Fail(e.Code, e.Message, e.Detail);
        }
        catch (ArgumentException e)
        {
            return Fail(Protocol.ErrorCode.InvalidArg, e.Message);
        }
        catch (Exception e)
        {
            return Fail(Protocol.ErrorCode.Internal, $"{e.GetType().Name}: {e.Message}", e.ToString());
        }
        finally
        {
            Jobs.ReleasePending();
            DomainRegistry.Shutdown();
        }
    }

    /// <summary>
    /// 打印容器里装了哪些能力、哪些模块，以及契约化进度。
    /// 排查「加了能力但模块拿不到」这类问题时，比启动整包看日志快得多。
    /// </summary>
    private static int CapabilityReport()
    {
        DomainRegistry.RegisterAll();

        var capabilities = new JsonObject
        {
            ["browser"] = ModuleHost.Services.Has<IBrowserCapability>(),
            ["image"] = ModuleHost.Services.Has<IImageCapability>(),
            ["ai"] = ModuleHost.Services.Has<IAiCapability>(),
        };

        var modules = new JsonArray();
        foreach (var module in ModuleHost.All)
        {
            modules.Add(new JsonObject
            {
                ["name"] = module.Name,
                ["type"] = module.GetType().Name,
                ["order"] = module.Order,
            });
        }

        var report = new JsonObject
        {
            ["protocol"] = Protocol.ProtocolVersion,
            ["version"] = AppInfo.AppVersion,
            ["capabilities"] = capabilities,
            ["ai_key"] = ModuleHost.Services.Get<IAiCapability>().HasKey,
            ["modules"] = modules,
            ["rpc"] = MethodNames.Count,
            ["typed"] = RpcContracts.TypedCount(),
        };

        Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine(report.ToJsonString(Protocol.Indented));
        return 0;
    }

    /// <summary>
    /// 进程级异常兜底：未捕获异常至少留一条带堆栈的日志。
    /// 后台任务异常默认会在终结器线程上重抛并带走整个进程，这里观察掉。
    /// </summary>
    private static void InstallCrashGuard()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                Store.Log($"[FATAL] 未捕获异常（terminating={e.IsTerminating}）：{e.ExceptionObject}");
            }
            catch { /* 兜底本身不能再抛 */ }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { Store.Log($"[FATAL] 未观察的任务异常：{e.Exception}"); } catch { }
            e.SetObserved();
        };
    }

    internal interface ICheckinEntry { int Run(bool force); int SelfTest(); }
    private static ICheckinEntry CheckinEntry()=> (ICheckinEntry)Activator.CreateInstance(
        Market.NativePackage.Resolve("checkin","DxCore.Checkin.CheckinEntry"))!;

    public static int Main(string[] args)
    {
        var mode = ArgValue(args, "--mode") ?? "serve";

        // CLI 模式（schema / caps / plugins / selftest）会往 stdout 打中文，
        // Windows 控制台默认 GBK，这里统一成 UTF-8；serve 模式的协议流走原始流，
        // 不受 Console 编码影响，设置失败也无所谓。
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { /* 无控制台 */ }

        // 独立 worker 插件进程：只加载单个 execution=worker 插件，经 JSONL IPC 与主进程通信
        if (mode == "plugin-worker") return Plugins.PluginWorkerHost.Run(args);

        // 纯逻辑自检：不需要协议流，也不碰配置
        if (mode == "version")
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { version = AppInfo.AppVersion,
                build = AppInfo.AppBuild, env = AppInfo.EnvVersionDefault, protocol = Protocol.ProtocolVersion }));
            return 0;
        }
        if (mode == "selftest" && !Market.NativeTools.Bundled) return 2;
        if (mode == "selftest") return CheckinEntry().SelfTest();

        // 进程级兜底：内核是前端的子进程，崩了前端只看到协议流断掉，
        // 没有堆栈就只能靠猜，所以至少把异常落进 app.log。
        InstallCrashGuard();

        // 契约清单：给工具（tools/gen_api_doc.py）和 CI 用，不开协议流、不起任务线程
        if (mode == "schema")
        {
            var module = ArgValue(args, "--module");
            DomainRegistry.RegisterAll();
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine(RpcSchema.BuildJson(module, verbose: true).ToJsonString(Protocol.Indented));
            return 0;
        }

        // 能力自检：确认容器装配正确（二开新增能力后跑一下，比启动整包快）
        if (mode == "caps") return CapabilityReport();

        // 通用 CLI：DxCore.exe --mode call --method <name> [--params <json|@file>]
        // 不启协议流、不开界面，直接复用 Handlers 调一次并打印 JSON。agent 靠它
        // 就能纯命令行驱动全部 RPC，不需要截图、也不需要另写 C# 客户端。
        if (mode == "call") return RunCall(args);

        // 插件自检：不开界面也能看插件有没有加载成功、注册了哪些方法
        if (mode == "plugins")
        {
            DomainRegistry.RegisterAll();
            Console.OutputEncoding = new UTF8Encoding(false);
            var list = Plugins.PluginLoader.Loaded;
            Console.WriteLine($"插件目录：{Plugins.PluginLoader.PluginsDir()}");
            Console.WriteLine($"已发现 {list.Count} 个，失败 {list.Count(p => !p.Ok)} 个");
            foreach (var p in list)
            {
                Console.WriteLine(p.Ok
                    ? $"  [OK]   {p.Name} {p.Version}  ({p.Methods.Count} 方法) {string.Join(", ", p.Methods)}"
                    : $"  [FAIL] {p.Name}  {p.Error}");
            }
            return list.Any(p => !p.Ok) ? 1 : 0;
        }

        if (mode == "checkin" && !Market.MarketStore.Current.Enabled("ai")) return 0;
        if (mode == "checkin")
        {
            Market.NativePackage.Bootstrap("checkin");
            var runner=CheckinEntry();
            Market.NativePackage.Healthy();
            return runner.Run(args.Contains("--force"));
        }

        // 导出替换脚本：给构建期守卫用（tools/build.py 检查纯 ASCII + PowerShell 语法）。
        // 导出的就是线上真正会跑的那一份，不再维护第二份 Python 模板。
        if (mode == "applyscript")
        {
            var outPath = ArgValue(args, "--out");
            if (string.IsNullOrWhiteSpace(outPath))
            {
                Console.Error.WriteLine("--mode applyscript 需要 --out <文件路径>");
                return 2;
            }
            try
            {
                Update.ApplyService.DumpScript(outPath);
                Console.WriteLine(outPath);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"导出替换脚本失败：{e.Message}");
                return 1;
            }
        }

        if (mode != "serve")
        {
            Console.Error.WriteLine($"不支持的运行模式：{mode}");
            return 2;
        }

        // stdout 被征用作协议通道：先拿到原始流，再把 Console.Out 改到 stderr。
        var stdout = Console.OpenStandardOutput();
        OpenProtocolStream(stdout);

        Store.AddLogListener(ln => Emit(Protocol.Event.Log, new JsonObject { ["line"] = ln }));

        // 先落一条日志：升级后第一次启动可能因为杀毒扫描整包而慢到几十秒，
        // 界面那边会超时放弃；至少日志里能看出「进程已经起来了，只是在加载」。
        var pid = Environment.ProcessId;
        Store.Log($"=== 后端服务启动 pid={pid} v{AppInfo.AppVersion}（加载依赖…）===");

        DomainRegistry.RegisterAll();

        _worker = new Thread(WorkerLoop) { Name = "rpc-core", IsBackground = true };
        _worker.Start();

        Store.Log($"=== 后端就绪 pid={pid} v{AppInfo.AppVersion} ===");

        Emit(Protocol.Event.Ready, new JsonObject
        {
            ["protocol"] = Protocol.ProtocolVersion,
            ["version"] = AppInfo.AppVersion,
            ["build"] = AppInfo.AppBuild,
            ["pid"] = pid,
        });

        // 读循环放后台线程：stdin.ReadLine() 是阻塞的，收到 sys.shutdown 时
        // 主线程必须能立刻醒过来收尾（否则前端「关窗即退出」会等满超时）。
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var reader = new Thread(() => ReadLoop(stdin)) { Name = "rpc-stdin", IsBackground = true };
        reader.Start();

        // 两个退出条件：前端发 sys.shutdown，或前端关了 stdin（读线程读到 null）。
        Stopping.Wait();

        Queue.Writer.TryComplete();
        try { _worker?.Join(2000); } catch { /* ignore */ }
        DomainRegistry.Shutdown();
        Store.Log("=== 后端服务退出 ===");
        return 0;
    }

    private static void ReadLoop(StreamReader stdin)
    {
        try
        {
            while (true)
            {
                var line = stdin.ReadLine();
                if (line is null) break;          // 前端关了 stdin
                line = line.Trim().TrimStart('\uFEFF');
                if (line.Length == 0) continue;
                Queue.Writer.TryWrite(line);
            }
        }
        catch (Exception e)
        {
            Store.Log($"[serve] 读循环异常：{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            Stopping.Set();
        }
    }

    public static void RequestStop() => Stopping.Set();
}
