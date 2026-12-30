using System.Text.Json;
using System.Text.RegularExpressions;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Library;

public sealed class LibraryModule(IConfigStore config, ITaskRunner tasks) : IDxModule
{
    private LocalLibrary Library => new(config.AppDir);
    public string Name => "library";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, LibraryInfo>("library.info", _ => Info());
        RegisterLocalMethods(map, "library", "list");
        // 兼容仍调用旧名称的脚本，仅登记纯本地操作。
        RegisterLocalMethods(map, "cloud", "library");
    }

    private void RegisterLocalMethods(IRpcMap map, string prefix, string list)
    {
        map.Handle<LibrarySearchRequest, LibraryList>(prefix + "." + list, r => Library.List(r.Query, r.Kind));
        map.Handle<LibraryIdRequest, LocalDocumentView>(prefix + ".document", r => Library.Get(r.Id));
        map.Handle<LibrarySaveDocumentRequest, LibraryItem>(prefix + ".saveDocument", r => Library.Save(r.Id, r.Title, r.Body, r.Platform));
        map.Handle<LibrarySaveAssetRequest, LibraryItem>(prefix + ".saveAssetNote", r => Library.SaveAsset(r.Id, r.Title, r.Note));
        map.Handle<LibraryPathRequest, LibraryItem>(prefix + ".importAttachment", r => Library.AddAttachment(r.Path));
        map.Handle<LibraryAddImageRequest, LibraryItem>(prefix + ".addImage", r => Library.AddLocalImage(r.Path, r.Title, r.Note));
        map.Handle<LibraryPathRequest, LibraryItem>(prefix + ".importMarkdown", r => ImportMarkdown(r.Path));
        map.HandleJob<LibraryPathRequest>(prefix + ".exportLibrary", r => tasks.Start("library-export", j =>
        {
            j.Check();
            var path = Library.Export(r.Path);
            return JsonSerializer.SerializeToNode(new LibraryOperationResult(true, "已导出：" + path), LocalLibrary.Json);
        }));
        map.HandleJob<LibraryPathRequest>(prefix + ".importLibrary", r => tasks.Start("library-import", j =>
        {
            j.Check();
            return JsonSerializer.SerializeToNode(Library.Import(r.Path), LocalLibrary.Json);
        }));
    }

    private LibraryInfo Info()
    {
        var rows = Library.List().Items;
        return new(Library.Root, rows.Count(x => x.Kind == "document"), rows.Count(x => x.Kind == "asset"));
    }

    private LibraryItem ImportMarkdown(string path)
    {
        path=Path.GetFullPath(path);if(!File.Exists(path)||!path.EndsWith(".md",StringComparison.OrdinalIgnoreCase)||new FileInfo(path).Length>2*1024*1024)throw new ArgumentException("请选择不超过 2 MB 的 Markdown");
        var body=File.ReadAllText(path);var match=Regex.Match(body,@"(?m)^#\s+(.+)$");return Library.Save(null,match.Success?match.Groups[1].Value:Path.GetFileNameWithoutExtension(path),body,path.Contains("mac",StringComparison.OrdinalIgnoreCase)?"macOS":"Windows");
    }
}
