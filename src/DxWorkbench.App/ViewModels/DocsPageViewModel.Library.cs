using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;
public partial class DocsPageViewModel
{
    [ObservableProperty] private string _libraryDir = "";
    [ObservableProperty] private string _rawMarkdown = "";
    [ObservableProperty] private string _editorTitle = "";
    [ObservableProperty] private string _editorBody = "";
    [ObservableProperty] private bool _editingDocument;
    [ObservableProperty] private string _localFileInput = "";
    [ObservableProperty] private string _archivePath = "";
    [ObservableProperty] private string _versionText = "";
    [ObservableProperty] private string _libraryQuery = "";
    [ObservableProperty] private IReadOnlyDictionary<string,string> _resourcePaths = new Dictionary<string,string>();
    private string _editorId = "";
    private string _editorKind = "document";
    private string _kind = "document";
    private int _selectionGeneration;
    private bool _loadingEditor;
    private bool _editorDirty;
    private long _editorChange;
    private CancellationTokenSource? _autoSave;
    private readonly SemaphoreSlim _saveGate = new(1,1);
    public Task ShowLibraryImagesAsync()=>ShowImagesAsync();
    private async Task<bool> LoadLocalLibraryAsync()
    {
        LibraryDir=(await Rpc.LibraryInfoAsync()).LibraryDir;
        if(ArchivePath.Length==0)ArchivePath=Path.Combine(Path.GetDirectoryName(LibraryDir)!,"工作台资料-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip");
        var data=await Rpc.LibraryListAsync(query:LibraryQuery,kind:_kind); foreach(var d in data.Items)Docs.Add(new DocEntry((d.Kind=="asset"?"图片 · ":d.Platform+" · ")+d.Title,"",false,d.Id,d.Kind));
        DocDir=LibraryDir;
        if(Docs.Count==0){if(_kind=="asset"||LibraryQuery.Length>0){RawMarkdown=_kind=="asset"?"# 暂无本地图片\n\n可从本机导入图片，也可从产品图管理添加选中的图片。":"# 没有匹配的本地资料\n\n请修改搜索条件。";Content=RawMarkdown;return true;}return false;}
        SelectedDoc=Docs[0];return true;
    }
    private async Task LoadLibraryDocumentAsync(DocEntry entry, int? expectedGeneration=null)
    {
        var generation=expectedGeneration??++_selectionGeneration;var view=await Rpc.LibraryDocumentAsync(entry.Id);if(generation!=_selectionGeneration)return;
        var root=Path.GetFullPath(LibraryDir)+Path.DirectorySeparatorChar;
        ResourcePaths=view.Files.Where(f=>f.Path.StartsWith("files/",StringComparison.Ordinal)).GroupBy(f=>f.Sha256).ToDictionary(g=>g.Key,g=>Path.GetFullPath(Path.Combine(LibraryDir,g.First().Path))).Where(x=>x.Value.StartsWith(root,StringComparison.Ordinal)).ToDictionary(x=>x.Key,x=>x.Value);
        _raw=view.Item.Kind=="asset"?$"# {view.Item.Title}\n\n![原图](library-file:{view.Item.FileHash})\n\n{view.Item.Body}":view.Item.Mime.Length>0&&view.Item.Mime!="text/markdown"?$"# {view.Item.Title}\n\n[打开本地附件](library-file:{view.Item.FileHash})\n\n{view.Item.Body}":view.Item.Body;
        RawMarkdown=_raw;Content=Render(_raw);LineCount=Content.Count(c=>c=='\n')+1;VersionText=$"本地修订 {view.Item.LocalRevision}";
        _loadingEditor=true;try{_editorId=view.Item.Id;_editorKind=view.Item.Kind;EditorTitle=view.Item.Title;EditorBody=view.Item.Body;_editorDirty=false;}finally{_loadingEditor=false;}RunSearch();OnPropertyChanged(nameof(HasDoc));
    }
    [RelayCommand] private Task SearchLibraryAsync()=>GuardAsync(async()=>{await FlushEditorAsync();await ReloadAsync();});
    [RelayCommand] private Task ShowDocumentsAsync()=>GuardAsync(async()=>{await FlushEditorAsync();_kind="document";await ReloadAsync();});
    [RelayCommand] private Task ShowImagesAsync()=>GuardAsync(async()=>{await FlushEditorAsync();_kind="asset";await ReloadAsync();});
    [RelayCommand] private Task ImportLocalFileAsync()=>GuardAsync(async()=>{
        if (LocalFileInput.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            await Rpc.LibraryImportMarkdownAsync(LocalFileInput);
            _kind = "document";
        }
        else if (LocalFileInput.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            await LibraryJobAsync("library.importLibrary", new { path = LocalFileInput });
        else if (new[] { ".pdf", ".docx", ".xlsx", ".pptx" }.Contains(Path.GetExtension(LocalFileInput).ToLowerInvariant()))
        {
            await Rpc.LibraryImportAttachmentAsync(LocalFileInput);
            _kind = "document";
        }
        else
        {
            await Rpc.LibraryAddImageAsync(LocalFileInput);
            _kind = "asset";
        }
        LibraryQuery = "";
        await ReloadAsync();Status="已保存到本地资料库，无需服务器";
    });
    [RelayCommand] private Task ExportLibraryAsync()=>GuardAsync(async()=>{await FlushEditorAsync();await LibraryJobAsync("library.exportLibrary",new{path=ArchivePath});},"导出不含密钥的离线资料包…");
    [RelayCommand] private Task ImportCurrentAsync()=>GuardAsync(async()=>{
        if(SelectedDoc is null||SelectedDoc.Id.Length>0)return;await Rpc.LibraryImportMarkdownAsync(SelectedDoc.Path);await ReloadAsync();Status="已导入，可本地编辑";
    });
    [RelayCommand] private Task NewDocumentAsync()=>GuardAsync(async()=>{await FlushEditorAsync();var item=await Rpc.LibrarySaveDocumentAsync("","新文档","# 新文档\n\n", "common");_kind="document";await ReloadAsync();SelectedDoc=Docs.FirstOrDefault(x=>x.Id==item.Id);EditingDocument=true;});
    [RelayCommand] private Task EditLocalAsync()=>GuardAsync(async()=>{
        if(SelectedDoc is null)return;
        if(SelectedDoc.Id.Length==0){var result=await Rpc.LibraryImportMarkdownAsync(SelectedDoc.Path);await ReloadAsync();SelectedDoc=Docs.FirstOrDefault(x=>x.Id==result.Id);}
        EditingDocument=true;
    });
    [RelayCommand] private async Task SaveLocalAsync(){try{await FlushEditorAsync();Status="已保存到本地";}catch(Exception e){Status="本地保存失败："+e.Message;}}
    [RelayCommand] private async Task PreviewLocalAsync(){await SaveLocalAsync();EditingDocument=false;if(SelectedDoc is{Id.Length:>0} doc)await LoadLibraryDocumentAsync(doc);}
    private async Task<JsonElement> LibraryJobAsync(string method,object? data=null)
    {
        var result=await Rpc.RunJobAsync(method,data,onProgress:p=>Ui.OnUi(()=>Status=p.Text));
        if(!result.TryGetProperty("ok",out var ok)||!ok.GetBoolean())throw new InvalidDataException("任务缺少成功终态或完整业务结果");
        Status=result.TryGetProperty("message",out var text)?text.GetString()??"操作完成":"操作完成";
        return result;
    }
    partial void OnEditorBodyChanged(string value)=>ScheduleSave();
    partial void OnEditorTitleChanged(string value)=>ScheduleSave();
    private void ScheduleSave()
    {
        if(_loadingEditor||!EditingDocument||SelectedDoc is not{Id.Length:>0})return;
        _editorDirty=true;_editorChange++;
        _autoSave?.Cancel();_autoSave=new();var token=_autoSave.Token;_ = AutoSaveAsync(token);
    }
    private async Task AutoSaveAsync(CancellationToken token)
    {
        try{await Task.Delay(700,token);if(!token.IsCancellationRequested)await FlushEditorAsync();}catch(OperationCanceledException){}catch(Exception e){Status="本机自动保存失败："+e.Message;}
    }
    public Task FlushPendingEditsAsync()=>FlushEditorAsync();
    public override void Dispose(){_autoSave?.Cancel();_selectionGeneration++;base.Dispose();}
    private async Task FlushEditorAsync()
    {
        if(_loadingEditor||!_editorDirty||_editorId.Length==0)return;
        var id=_editorId;var kind=_editorKind;var title=EditorTitle;var body=EditorBody;var change=_editorChange;
        await _saveGate.WaitAsync();try{if(kind=="asset")await Rpc.LibrarySaveAssetNoteAsync(id,title,body);else await Rpc.LibrarySaveDocumentAsync(id,title,body);if(id==_editorId&&change==_editorChange){_editorDirty=false;VersionText="本地修改已保存";}}finally{_saveGate.Release();}
    }
}
