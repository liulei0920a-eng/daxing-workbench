using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Tasks;

// 与前端约定的 task.* typed 契约。字段顺序与 JSON camelCase 顺序一致。
public sealed record TaskJobRequest(string? Job);
public sealed record TaskCancelRequest(string? Job);
public sealed record TaskOk(bool Ok);
public sealed record TaskClearResult(int Cleared);
public sealed record UpdateStateResponse(JobSnapshot? Download, JobSnapshot? Environment);

/// <summary>task.list 的单行：job,name,stopping,age,module,kind,status。</summary>
public sealed record TaskListItem(
    string Job,
    string Name,
    bool Stopping,
    double Age,
    string Module,
    string Kind,
    string Status);

public sealed record TaskListResult(IReadOnlyList<TaskListItem> Jobs);

/// <summary>task.history 的单行直接复用 Jobs 的历史记录，字段完全对齐。</summary>
public sealed record TaskHistoryResult(IReadOnlyList<JobHistoryEntry> Jobs);

/// <summary>
/// task.* —— 任务中心的只读视图与取消入口。
/// 不碰 job.* 的既有语义；启动仍在各业务模块，统一在 Jobs.Start 上记历史。
/// </summary>
public sealed class TaskModule : IDxModule
{
    public string Name => "task";

    public void Register(IRpcMap map)
    {
        map.Handle<TaskJobRequest, JobSnapshot>("task.snapshot", r =>
        {
            var job = Jobs.Find(r.Job ?? "");
            if (job is not null) return job.Snapshot();
            var history = Jobs.History(r.Job ?? "") ?? throw RpcException.NotFound("任务");
            return new JobSnapshot(history.Job, history.Name, history.Status, "", 0, 0, "",
                history.Result?.DeepClone(), history.Error);
        });
        map.Handle<EmptyRequest, UpdateStateResponse>("update.state", _ => new UpdateStateResponse(
            Latest("update-download"), Latest("env-download")));

        map.Handle<EmptyRequest, TaskListResult>("task.list", _ => new TaskListResult(
            Jobs.Snapshot()
                .Where(j => j.Snapshot().Status is "running" or "queued")
                .OrderByDescending(j => j.Created)
                .Select(j => new TaskListItem(
                    j.Id,
                    j.Name,
                    j.Stopping,
                    Math.Round((DateTimeOffset.UtcNow - j.Created).TotalSeconds, 1),
                    ModuleOf(j.Name),
                    KindOf(j.Name),
                    Jobs.StatusOf(j.Id)))
                .ToList()));

        map.Handle<EmptyRequest, TaskHistoryResult>("task.history", _ => new TaskHistoryResult(Jobs.History()));

        map.Handle<EmptyRequest, TaskClearResult>("task.clear", _ => new TaskClearResult(Jobs.ClearHistory()));

        map.Handle<TaskCancelRequest, TaskOk>("task.cancel", r =>
        {
            var jid = (r.Job ?? "").Trim();
            if (jid.Length == 0) throw RpcException.Invalid("缺少必填参数：job");
            return new TaskOk(Jobs.Cancel(jid));
        });

        map.Handle<TaskJobRequest, JobHistoryEntry>("task.detail", r =>
        {
            var jid = (r.Job ?? "").Trim();
            if (jid.Length == 0) throw RpcException.Invalid("缺少必填参数：job");
            var done = Jobs.History(jid);
            if (done is not null) return done;
            var job = Jobs.Find(jid);
            if (job is null) throw RpcException.NotFound($"任务 {jid}");
            // 还没结束的任务没有历史记录，用运行中快照补齐同一份结构。
            return new JobHistoryEntry(job.Id, job.Name, Jobs.StatusOf(jid), job.Created, null, null, null);
        });
    }

    private static JobSnapshot? Latest(string name)
        => Jobs.Snapshot().Where(j => j.Name == name).OrderByDescending(j => j.Created)
            .Select(j => j.Snapshot()).FirstOrDefault();

    /// <summary>"ai-chat" → module=ai；"checkin" → module=checkin。</summary>
    private static string ModuleOf(string name)
    {
        var i = name.IndexOf('-');
        return i > 0 ? name[..i] : name;
    }

    /// <summary>"ai-chat" → kind=chat；"checkin" → kind=""。</summary>
    private static string KindOf(string name)
    {
        var i = name.IndexOf('-');
        return i > 0 && i + 1 < name.Length ? name[(i + 1)..] : "";
    }
}
