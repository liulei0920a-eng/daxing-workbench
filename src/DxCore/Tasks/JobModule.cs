using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Tasks;

/// <summary>job.cancel：job 是 start 返回的作业号（jXXXX）。</summary>
public sealed record JobCancelRequest(string? Job);

/// <summary>
/// job.* —— 长任务中心的取消与清单（两端都注册）。
///
/// 任务的启动在各业务模块（ai-chat / shop-run / storage …），
/// 这里只提供「看现在有哪些任务在跑」和「让某个任务停下」。
/// </summary>
public sealed class JobModule : IDxModule
{
    public string Name => "job";

    public void Register(IRpcMap map)
    {
        map.Handle<JobCancelRequest, JobCancelledResponse>("job.cancel", r =>
        {
            var jid = r.Job ?? "";
            if (!Jobs.Cancel(jid)) throw new ArgumentException($"没有这个任务：{jid}");
            return new JobCancelledResponse(true, jid);
        });

        map.Handle<EmptyRequest, JobListResponse>("job.list", _ => RpcDto.Read<JobListResponse>(Jobs.List()));
    }
}
