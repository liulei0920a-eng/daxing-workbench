using DxCore.Contracts;
using DxCore.Plugins;
using DxCore.Modules;
using System.Text.Json.Nodes;

namespace HelloDx;

// ---------------------------------------------------------------- DTO
// 请求 / 响应都写成 record：契约层靠反射读构造参数生成文档，
// 也靠它判断「哪些字段必填」（无默认值且不可空 = 必填）。
public sealed record HelloPing(string? Who = null);

public sealed record HelloPong(string Message, string Plugin, string Version, string Dir);

public sealed record EchoRequest(string Text);

public sealed record EchoResult(string Echo, int Length);
public sealed record WorkRequest(int Steps = 3, bool Fail = false);
public sealed record ExampleRow(string Name, string Status);
public sealed record ExampleRows(IReadOnlyList<ExampleRow> Rows);

/// <summary>
/// 最小可用插件：注册两个方法，验证「外部 dll 能被加载、契约能生效、参数能校验」。
///
/// 二开时照这个结构写就行：
///   1. 实现 IDxPlugin；
///   2. Register 里用 ctx.Map.Handle 登记方法（方法名建议 "插件名.动作"）；
///   3. 需要配置就 ConfigSchema.Register 一个节，需要能力就用 ctx.Services.Get&lt;IAiCapability&gt;()。
/// </summary>
public sealed class HelloPlugin : IDxPlugin
{
    public string Name => "hello-dx";

    public string Version => "1.0.0";

    public string Description => "示例插件：验证插件加载与 RPC 注册";

    public void Register(IPluginContext ctx)
    {
        ctx.Log($"开始注册，插件目录 {ctx.PluginDir}");

        // 带可选参数：不传 who 也能调
        ctx.Map.Handle<HelloPing, HelloPong>("hello.ping", q => new HelloPong(
            $"hello {(string.IsNullOrWhiteSpace(q.Who) ? "world" : q.Who)}",
            Name,
            Version,
            ctx.PluginDir));

        ctx.Map.Handle<EmptyRequest, ExampleRows>("hello.rows", _ => new ExampleRows(
            [new ExampleRow("hello-dx", "ready")]));
        ctx.Map.Handle<WorkRequest, JobStartedResponse>("hello.work", request =>
        {
            if (request.Steps < 1 || request.Steps > 100) throw RpcException.Invalid("steps 必须在 1–100 之间");
            var started = ctx.Services.Get<ITaskRunner>().Start("hello-work", job =>
            {
                for (var i = 0; i < request.Steps; i++)
                {
                    job.Check();
                    job.Progress("work", i, request.Steps, $"步骤 {i + 1}");
                    Thread.Sleep(100);
                }
                if (request.Fail) throw new InvalidOperationException("example failure");
                return new JsonObject { ["completed"] = request.Steps };
            });
            return RpcDto.Read<JobStartedResponse>(started);
        });

        // 必填参数：不传 text 会被契约层拦成 invalid_arg，不会进到这里
        ctx.Map.Handle<EchoRequest, EchoResult>("hello.echo", q =>
            new EchoResult(q.Text, q.Text.Length));
    }
}
