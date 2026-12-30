using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Gallery;

// ---------------------------------------------------------------- 请求契约
// 字段名即前端 JSON 参数名（大小写不敏感）；可选字段给默认值 = 老界面不传也能跑。

/// <summary>gallery.setUi：thumb 是缩略图边长（px），null 表示这次不改。</summary>
public sealed record GallerySetUiRequest(double? Thumb);

/// <summary>gallery.addRoot / removeRoot：path 是要管理的文件夹绝对路径。</summary>
public sealed record GalleryRootRequest(string Path, string? WorkspaceId = null);

/// <summary>gallery.images：recursive 为 null 时只看当前层。</summary>
public sealed record GalleryImagesRequest(string Folder, bool? Recursive);

/// <summary>gallery.note：text 传空串等于清空这条备注。</summary>
public sealed record GalleryNoteRequest(string Path, string? Text);

/// <summary>gallery.rename：name 不带扩展名时沿用原扩展名。</summary>
public sealed record GalleryRenameRequest(string Path, string Name);

/// <summary>gallery.delete：paths 全部移入回收站，不做物理删除。</summary>
public sealed record GalleryDeleteRequest(string?[]? Paths);

/// <summary>gallery.copy / info：path 是单张图片的绝对路径。</summary>
public sealed record GalleryPathRequest(string Path);

/// <summary>gallery.saveAs：dest 是完整目标路径，同名文件覆盖。</summary>
public sealed record GallerySaveAsRequest(string Path, string Dest);

/// <summary>gallery.import：folder 是目标文件夹，paths 是要拷进来的文件。</summary>
public sealed record GalleryImportRequest(string Folder, string?[]? Paths);

/// <summary>gallery.importFolder：source 整个文件夹（只看第一层）拷进 folder。</summary>
public sealed record GalleryImportFolderRequest(string Folder, string Source);

/// <summary>gallery.setAi：model / size 传 null 表示这次不改；size 传空串回落 800x800。</summary>
public sealed record GallerySetAiRequest(string? Model, string? Size);

/// <summary>
/// gallery.* —— 产品图管理（两端都注册）。
///
/// 界面在 Avalonia 里渲染，内核只留「扫描、复制、回收站」这些容易出错又已经调通的活，
/// 界面只传路径。坐标约定：前端把标记点换算成「相对图片的 0~1 比例」再传过来，
/// 内核乘回像素，跟界面缩放比例完全解耦。
///
/// 分工：
///   * <see cref="GalleryConfig"/>  —— roots / notes / ui / ai 的读写与落盘；
///   * <see cref="GalleryScan"/>    —— 目录树、图片清单、批量导入；
///   * <see cref="GalleryFileOps"/> —— 改名、回收站、剪贴板、另存、属性；
///   * <see cref="GalleryAiEdit"/>  —— 标记图 + AI 修图长任务。
/// </summary>
public sealed class GalleryModule : IDxModule
{
    private readonly GalleryConfig _cfg;
    private readonly GalleryWorkspaces _workspaces;
    private readonly IConfigStore _config;
    private readonly ITaskRunner _tasks;

    public GalleryModule(IConfigStore config, ITaskRunner tasks)
    {
        _config = config;
        _cfg = new GalleryConfig(config);
        _workspaces = new GalleryWorkspaces(config);
        _tasks = tasks;
    }

    public string Name => "gallery";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, JsonObject>("gallery.get", _ => _cfg.View());
        map.Handle<GallerySetUiRequest, JsonObject>("gallery.setUi", r => _cfg.SetThumb(r.Thumb));
        map.Handle<GalleryTreeRequest, JsonObject>("gallery.tree", r => GalleryScan.Tree(_workspaces.Paths(r.WorkspaceId)));
        map.Handle<EmptyRequest, GalleryWorkspaceList>("gallery.workspaces", _ => _workspaces.List());
        map.Handle<GalleryWorkspaceSaveRequest, GalleryWorkspace>("gallery.saveWorkspace", _workspaces.Save);
        map.Handle<GalleryWorkspaceRequest, GalleryWorkspaceList>("gallery.deleteWorkspace", r => _workspaces.Delete(r.WorkspaceId));
        map.Handle<GalleryWorkspaceMoveRequest, GalleryWorkspaceList>("gallery.moveWorkspace",
            r => _workspaces.Move(r.WorkspaceId, r.Direction));

        map.Handle<GalleryRootRequest, JsonObject>("gallery.addRoot", AddRoot);
        map.Handle<GalleryRootRequest, JsonObject>("gallery.removeRoot", r => new JsonObject
        {
            ["ok"] = true,
            ["roots"] = System.Text.Json.JsonSerializer.SerializeToNode(_workspaces.RemovePath(r.WorkspaceId, r.Path)),
        });

        map.Handle<GalleryImagesRequest, JsonObject>("gallery.images",
            r => GalleryScan.Images(r.Folder, r.Recursive ?? false, _cfg.Notes()));

        map.Handle<GalleryNoteRequest, JsonObject>("gallery.note", r => _cfg.SetNote(r.Path, (r.Text ?? "").Trim()));
        map.Handle<GalleryRenameRequest, JsonObject>("gallery.rename", Rename);
        map.Handle<GalleryDeleteRequest, JsonObject>("gallery.delete", Delete);

        map.Handle<GalleryPathRequest, JsonObject>("gallery.copy", r => GalleryFileOps.Copy(r.Path));
        map.Handle<GallerySaveAsRequest, JsonObject>("gallery.saveAs", r => GalleryFileOps.SaveAs(r.Path, r.Dest));
        map.Handle<GalleryPathRequest, JsonObject>("gallery.info", r => GalleryFileOps.Info(r.Path, _cfg.Notes()));

        map.Handle<GalleryImportRequest, JsonObject>("gallery.import", Import);
        map.Handle<GalleryImportFolderRequest, JsonObject>("gallery.importFolder",
            r => GalleryScan.ImportFolder(r.Folder, r.Source));

        map.Handle<GallerySetAiRequest, JsonObject>("gallery.setAi", r => _cfg.SetAi(r.Model, r.Size));

        // 参数错误同步挡掉，别让界面等一个注定失败的长任务；模型/尺寸允许回落到 gallery.ai 配置。
        map.HandleJob<GalleryAiEditRequest>("gallery.aiEdit", r =>
        {
            var path = (r.Path ?? "").Trim();
            if (path.Length == 0) throw new ArgumentException("缺少 path");
            if (!File.Exists(path)) throw new ArgumentException($"文件不存在：{path}");
            if (string.IsNullOrWhiteSpace(r.Prompt))
                throw new ArgumentException("先写清楚要改成什么（例如：把价格改成 9.9 元，背景换成纯白）");
            return _tasks.Start("gallery-ai", job => GalleryAiEdit.Run(r, job, _config));
        });
    }

    /// <summary>登记管理文件夹。已登记过不报错，回 duplicated=true 让界面提示一句。</summary>
    private JsonObject AddRoot(GalleryRootRequest req)
    {
        return new JsonObject { ["ok"] = true, ["duplicated"] = !_workspaces.AddPath(req.WorkspaceId, req.Path) };
    }

    /// <summary>改名成功才挪备注 —— 文件没动，备注也不该动。</summary>
    private JsonObject Rename(GalleryRenameRequest req)
    {
        var (result, from, to) = GalleryFileOps.Rename(req.Path, req.Name.Trim());
        if (!string.Equals(from, to, StringComparison.Ordinal)) _cfg.MoveNote(from, to);
        return result;
    }

    /// <summary>进回收站成功后清备注；失败时异常已经抛出去了，配置保持原样。</summary>
    private JsonObject Delete(GalleryDeleteRequest req)
    {
        var paths = Clean(req.Paths);
        if (paths.Count == 0) throw new ArgumentException("没有选中图片");

        var result = GalleryFileOps.Delete(paths);
        _cfg.DropNotes(paths);
        return result;
    }

    private JsonObject Import(GalleryImportRequest req)
    {
        var files = Clean(req.Paths);
        if (files.Count == 0) throw new ArgumentException("没有选择文件");
        return GalleryScan.Import(req.Folder, files);
    }

    /// <summary>前端数组里混进 null / 空串是常事（多选对话框取消后会给个空位），统一滤掉。</summary>
    private static List<string> Clean(IEnumerable<string?>? items)
    {
        var list = new List<string>();
        if (items is null) return list;
        foreach (var s in items)
            if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
        return list;
    }
}
