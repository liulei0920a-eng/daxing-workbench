using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Plugins;

namespace HelloWorker;

public sealed record EchoRequest(string Text);
public sealed record EchoResult(string Echo, string Plugin, bool HasRead, bool HasWrite, string DataDir);
public sealed record WorkRequest(int Steps = 3, string? Label = null, int DelayMs = 0, bool FailAfterDelay = false);

/// <summary>
/// worker 进程示例：实现 IDxWorkerPlugin，只能拿 IPluginWorkerContext。
/// 宿主能力（业务库/网络）必须经 ctx.Host.CallAsync 请求主进程，由主进程按权限校验。
/// </summary>
public sealed class HelloWorkerPlugin : IDxWorkerPlugin
{
    public string Name => "hello-worker";
    public string Version => "1.0.0";
    public string Description => "示例 worker 进程插件";

    public void Register(IPluginWorkerContext ctx)
    {
        ctx.Map.Handle<EchoRequest, EchoResult>("hello-worker.echo", q => new EchoResult(
            q.Text, ctx.PluginName, ctx.HasPermission("business.read"), ctx.HasPermission("business.write"), ctx.DataDir));

        ctx.Map.Handle<EmptyRequest, JsonNode?>("hello-worker.list", _ =>
            ctx.Host.CallAsync("business.list", new JsonObject { ["query"] = "", ["offset"] = 0, ["limit"] = 1 })
                .GetAwaiter().GetResult());

        // 示例仅声明 business.read：调用 business.save 会被主进程拒绝（permission_denied）并写审计
        ctx.Map.Handle<EmptyRequest, JsonNode?>("hello-worker.save", _ =>
            ctx.Host.CallAsync("business.save", new JsonObject { ["code"] = "WORKER-DENIED", ["name"] = "denied" })
                .GetAwaiter().GetResult());

        ctx.Map.Handle<EmptyRequest, JsonNode?>("hello-worker.capabilities", _ => new JsonObject
        {
            ["plugin"] = ctx.PluginName,
            ["read"] = ctx.HasPermission("business.read"),
            ["write"] = ctx.HasPermission("business.write"),
            ["network"] = ctx.HasPermission("network"),
            ["dataDir"] = ctx.DataDir,
        });

        ctx.Map.Handle<WorkRequest, JsonObject>("hello-worker.work", request =>
        {
            if (request.Steps < 1 || request.Steps > 100) throw RpcException.Invalid("steps 必须在 1–100 之间");
            if (request.DelayMs < 0 || request.DelayMs > 120000) throw RpcException.Invalid("delayMs 必须在 0–120000 之间");
            var label = string.IsNullOrWhiteSpace(request.Label) ? "work" : request.Label!.Trim();
            if (label.Length > 24 || !label.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                throw RpcException.Invalid("label 只能使用 1–24 位字母、数字、短横线或下划线");
            var logPath = Path.Combine(ctx.DataDir, $"steps-{label}.log");
            var started = ctx.StartJob("hello-worker-work", job =>
            {
                job.Check();
                File.WriteAllText(logPath, "");
                for (var i = 0; i < request.Steps; i++)
                {
                    job.Check();
                    File.AppendAllText(logPath, $"{i + 1}\n");
                    job.Progress("worker-work", i, request.Steps, $"worker 步骤 {i + 1}");
                    Thread.Sleep(100);
                }
                return new JsonObject { ["completed"] = request.Steps, ["plugin"] = ctx.PluginName };
            });
            // 模拟插件在 StartJob 之后、返回任务句柄之前做耗时工作或抛异常。
            if (request.DelayMs > 0) Thread.Sleep(request.DelayMs);
            if (request.FailAfterDelay) throw new RpcException("internal", "模拟任务句柄返回前失败");
            return started;
        });

        ctx.Map.Handle<EmptyRequest, JsonObject>("hello-worker.crash-after-start", _ =>
        {
            var logPath = Path.Combine(ctx.DataDir, "steps-crash-after-start.log");
            ctx.StartJob("hello-worker-crash-after-start", job =>
            {
                job.Check();
                File.WriteAllText(logPath, "started\n");
                return new JsonObject { ["started"] = true };
            });
            Thread.Sleep(150);
            System.Diagnostics.Process.GetCurrentProcess().Kill();
            return new JsonObject { ["unreachable"] = true };
        });

        // 立即完成的任务：用于回归验证“完成通知早于任务返回也能稳定收到且只收到一次终态”
        ctx.Map.Handle<EmptyRequest, JsonObject>("hello-worker.fast", _ =>
            ctx.StartJob("hello-worker-fast", job =>
            {
                job.Check();
                return new JsonObject { ["ok"] = true, ["plugin"] = ctx.PluginName };
            }));

        ctx.Map.Handle<EmptyRequest, JsonNode?>("hello-worker.crash", _ =>
        {
            // 模拟插件崩溃：直接杀掉当前 worker 子进程，主进程与其它插件不受影响
            System.Diagnostics.Process.GetCurrentProcess().Kill();
            return null;
        });
    }
}