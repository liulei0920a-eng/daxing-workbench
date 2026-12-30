using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Plugins;

namespace MyWorker;

public sealed record EchoRequest(string Text);
public sealed record EchoResult(string Echo, string Plugin);

/// <summary>
/// worker 进程最小模板：实现 IDxWorkerPlugin，在独立子进程中运行。
/// 需要宿主业务库/HTTP 能力时调用 ctx.Host.CallAsync（主进程按 permissions 校验并审计）。
/// 长任务用 ctx.StartJob 并直接返回，返回句柄前不要做耗时操作（宿主确认句柄后才会发 job-go）；
/// 每次写文件/写业务库/调用 Host.CallAsync 前都要先 job.Check()，主进程收到取消确认后才报告 cancelled；插件崩溃只影响自身 worker 进程。
/// </summary>
public sealed class MyWorkerPlugin : IDxWorkerPlugin
{
    public string Name => "my-worker-tool";
    public string Version => "1.0.0";
    public string Description => "我的独立进程原生插件";

    public void Register(IPluginWorkerContext ctx)
    {
        ctx.Map.Handle<EchoRequest, EchoResult>("my-worker-tool.echo", q =>
            new EchoResult(q.Text, ctx.PluginName));

        ctx.Map.Handle<EmptyRequest, JsonObject>("my-worker-tool.work", _ =>
            ctx.StartJob("my-worker-work", job =>
            {
                for (var i = 0; i < 3; i++)
                {
                    job.Check();
                    job.Progress("work", i, 3, $"步骤 {i + 1}");
                    Thread.Sleep(100);
                }
                return new JsonObject { ["completed"] = 3 };
            }));
    }
}