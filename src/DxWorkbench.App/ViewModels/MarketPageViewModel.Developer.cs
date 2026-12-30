using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using DxWorkbench.App.Views.Dialogs;

namespace DxWorkbench.App.ViewModels;

public partial class MarketPageViewModel
{
    private static readonly JsonSerializerOptions Pretty = new(JsonSerializerDefaults.Web)
        {WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    [ObservableProperty] private bool _editorOpen;
    public string DeveloperButtonText => EditorOpen ? "返回插件市场" : "开发者中心";
    partial void OnEditorOpenChanged(bool value) => OnPropertyChanged(nameof(DeveloperButtonText));
    [ObservableProperty] private string _draft="";
    [ObservableProperty] private string _diagnostic="";
    [ObservableProperty] private ToolPageViewModel? _preview;
    [ObservableProperty] private string _summaryText="";
    private string? _draftPath;
    public bool Checked => Preview!=null;
    partial void OnPreviewChanged(ToolPageViewModel? value)=>OnPropertyChanged(nameof(Checked));
    partial void OnDraftChanged(string value)
    {
        Preview=null;
        SummaryText=Diagnostic="";
        _draftPath=null;
    }

    protected override void OnRpcChanged(Rpc rpc) => Preview?.Rebind(rpc);

    [RelayCommand] private Task TemplateAsync(string name)=>GuardAsync(async ()=>{
        if (Draft.Length>0 && !await Ui.ConfirmAsync("载入模板","替换当前编辑内容？已安装的插件不会改变。"))return;
        using var stream=typeof(PluginDevSkill).Assembly.GetManifestResourceStream($"template.{name}.json")!;
        Draft=await new StreamReader(stream).ReadToEndAsync();
        _draftPath=null;
        await ValidateDraftAsync();
    });

    [RelayCommand] private Task CopyDiagnosticAsync()=>GuardAsync(async ()=>{
        if (Ui.Shell?.Clipboard is not { } clipboard) throw new InvalidOperationException("暂时无法访问剪贴板");
        var message=Preview?.Status.StartsWith("失败：",StringComparison.Ordinal)==true ? Preview.Status :
            Diagnostic.Length>0 ? Diagnostic : "请先校验清单";
        if(message.Contains('/') || message.Contains('\\') || message.Contains('@') || message.Length>300)
            message="请检查字段名、类型、运算符、引用顺序与权限。原始错误可能含本机信息，已省略。";
        await clipboard.SetTextAsync("大星工作台插件开发 · API 1 / 2 / 3。请根据以下提示修复清单，仅返回完整 JSON。\n"+message);
        Status="已复制校验提示，未附加输入数据或清单。";
    });

    [RelayCommand] private void Developer() => EditorOpen = !EditorOpen;
    [RelayCommand] private void CloseEditor() => EditorOpen = false;

    private static async Task<string> ReadDocument(string path)
    {
        if (!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择插件 JSON。Skill ZIP 和 SKILL.md 请交给开发助手。");
        await using var input = File.OpenRead(path);
        if (input.Length>65536) throw new ArgumentException("插件文件不能超过 64 KB");
        var bytes = new byte[input.Length];
        await input.ReadExactlyAsync(bytes);
        return new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
    }

    [RelayCommand] private Task ImportLocalAsync()=>GuardAsync(async ()=>{
        var path=await Ui.PickFileAsync("导入个人插件",false,null,("插件清单",["*.json"]));
        if(path==null)return;
        Draft=await ReadDocument(path);
        _draftPath=path;
        EditorOpen=true;
        await ValidateDraftAsync();
    });

    [RelayCommand] private Task ImportLocalNativeAsync()=>GuardAsync(async ()=>{
        var path=await Ui.PickFileAsync("导入本地原生插件",false,null,("原生插件包",["*.zip","*.dxn"]));
        if(path==null)return;
        var preview=await Rpc.CallAsync("plugin.inspectLocalNative",new{path});
        var digest=Str(preview,"digest");
        var info=new PluginInstallInfo(Str(preview,"name"),"local-native",Str(preview,"version"),"本机",
            Str(preview,"description"),"本地 · 本机","原生","native",Str(preview,"summary"),digest,true,true);
        var installed=await Ui.InstallPluginAsync(info,async (_,_)=>await Rpc.CallAsync("plugin.importLocalNative",new{path,digest,confirmed=true}));
        if(installed) Status="原生插件已安装，重启工作台后生效。";
    });

    [RelayCommand] private async Task ValidateDraftAsync()
    {
        var json=Draft;
        Preview=null;
        try
        {
            var plan=await Rpc.CallAsync("plugin.inspectLocal",new{json});
            if(json!=Draft)return;
            var p=plan.GetProperty("package");
            SummaryText=Str(plan,"summary");
            var card=new ToolCard("local:"+Str(p,"id"),Str(p,"name"),Str(p,"author"),Str(p,"category"),
                Str(p,"description"),Str(p,"version"),Str(p,"action"),Str(plan,"digest"),false,false,null,null,false,false)
                { Manifest=p.Clone() };
            Preview=new ToolPageViewModel(Rpc,card){DraftJson=json};
            Diagnostic="校验通过，可试跑。试跑不会安装或保存数据。";
        }
        catch(Exception e) { if(json==Draft)Diagnostic=e.Message; }
    }

    [RelayCommand] private Task InstallDraftAsync()=>GuardAsync(async ()=>{
        if(Preview is not { } preview)return;
        var json=Draft;
        var path=_draftPath;
        var card=preview.Card;
        var info=new PluginInstallInfo(card.Name,card.Id,card.Version,card.Author,card.Description,
            card.Source,card.Category,card.Action,SummaryText,card.Digest);
        var installed=await Ui.InstallPluginAsync(info,async (_,_)=>{
            if(Preview!=preview || path!=null && await ReadDocument(path)!=json)
                throw new ArgumentException("文件已变化，请重新导入并确认。");
            await Change("plugin.importLocal",new{json,digest=card.Digest});
            EditorOpen=false;
            Draft="";
        });
        if(installed) Status="个人插件已安装，可在工作区打开。";
    });

    [RelayCommand] private Task SaveDraftAsync()=>GuardAsync(async ()=>{
        if(Preview!=null)await SaveJson(Draft,Preview.Card.Id[6..]+".dxplugin.json");
    });

    private async Task SaveJson(string json,string name)
    {
        var path=await Ui.PickFileAsync("导出插件清单",true,name,("插件清单",["*.json"]));
        if(path==null)return;
        await File.WriteAllTextAsync(path,json,new UTF8Encoding(false));
        Status="已导出 "+path;
    }

    private async Task EditPersonalAsync(ToolCard card,string action)
    {
        var doc=await Rpc.CallAsync("plugin.exportLocal",new{id=card.Id,digest=card.Digest});
        var json=JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(Str(doc,"json")),Pretty);
        if(action=="export") { await SaveJson(json,card.Id[6..]+".dxplugin.json"); return; }
        if(action=="submit")
        {
            var login=(await Ui.PromptAsync("准备社区投稿","输入 GitHub 登录名。只导出投稿清单，不会上传。"))?.Trim().ToLowerInvariant();
            if(string.IsNullOrEmpty(login))return;
            var obj=JsonNode.Parse(json)!.AsObject();
            var id=login+"."+card.Id.Split('.').Last();
            obj["id"]=id;
            obj["author"]=login;
            var proposal=obj.ToJsonString(Pretty);
            await Rpc.CallAsync("plugin.inspectLocal",new{json=proposal});
            if(await Ui.ConfirmAsync("导出投稿清单",$"请核对模板默认值、说明和署名，删除商业数据。文件不含运行记录。\n保存为 community/{id}.json，附中英文说明，提交至 liulei0920a-eng/workbench-market 审核。个人版会保留。","导出"))
                await SaveJson(proposal,id+".json");
            return;
        }
        Draft=json;
        _draftPath=null;
        EditorOpen=true;
        await ValidateDraftAsync();
    }
}
