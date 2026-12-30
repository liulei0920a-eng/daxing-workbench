using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Storage;

/// <summary>storage.move：data_dir / cache_dir 都是完整绝对路径，必须为空目录。</summary>
public sealed record StorageMoveRequest(string? DataDir, string? CacheDir);

/// <summary>
/// storage.* —— 数据目录与缓存目录的查看、迁移、清理（两端都注册）。
///
/// 迁移是长任务（跨盘复制 + 逐文件校验），走 <see cref="ITaskRunner"/>；
/// 同一时刻只允许一次迁移，闸门放在这里，具体复制在 <see cref="StorageMigrator"/>。
/// </summary>
public sealed class StorageModule : IDxModule
{
    private readonly ITaskRunner _tasks;
    private int _moving;

    public StorageModule(ITaskRunner tasks) => _tasks = tasks;

    public string Name => "storage";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, StorageInfoResponse>("storage.info", _ => StorageMigrator.Info());
        map.HandleJob<StorageMoveRequest>("storage.move", Move);
        map.Handle<EmptyRequest, JsonObject>("storage.clearCache", _ => ClearCache());
    }

    /// <summary>
    /// 起迁移任务。两道闸门：还有别的任务在跑（会读写配置）、已有迁移在跑。
    /// 闸门用 Interlocked 而不是 lock —— 失败要立刻抛给前端，不能阻塞排队。
    /// </summary>
    private JsonObject Move(StorageMoveRequest req)
    {
        if (Jobs.HasRunningExcept("storage"))
            throw new ArgumentException("请先等待当前任务结束，再修改存储位置");
        if (Interlocked.CompareExchange(ref _moving, 1, 0) != 0)
            throw new ArgumentException("存储迁移正在运行，请稍候");

        try
        {
            return _tasks.Start("storage", job =>
            {
                try { job.Check(); return StorageMigrator.Move(req.DataDir ?? "", req.CacheDir ?? "", job); }
                finally { Volatile.Write(ref _moving, 0); }
            });
        }
        catch
        {
            Volatile.Write(ref _moving, 0);
            throw;
        }
    }

    /// <summary>清缓存。迁移中或任务运行中都不允许 —— 删的可能正是别人正在写的目录。</summary>
    private JsonObject ClearCache()
    {
        if (Volatile.Read(ref _moving) != 0 || Jobs.HasRunningExcept("storage"))
            throw new ArgumentException("任务运行中，暂时不能清理缓存");
        return StorageMigrator.ClearCache();
    }
}
