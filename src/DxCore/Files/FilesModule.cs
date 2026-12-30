using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Files;

/// <summary>
/// files.* —— 通用文件操作。
///
/// 目前只有 files.migrate：按原目录结构把来源文件夹的文件剪切到目标文件夹，
/// 商品图下载页与产品图管理页共用，前端各自提供入口。
/// dry_run=true 是预览，不改动任何文件。
/// </summary>
public sealed class FilesModule : IDxModule
{
    private readonly ITaskRunner _tasks;

    public FilesModule(ITaskRunner tasks) => _tasks = tasks;

    public string Name => "files";

    public void Register(IRpcMap map)
    {
        map.Handle<FileMigrateRequest, JsonObject>("files.preview",
            r => FileMigrator.Preview(r));
        map.HandleJob<FileMigrateRequest>("files.migrate",
            r => _tasks.Start("files-migrate", job => FileMigrator.Run(r, job)));
    }
}
