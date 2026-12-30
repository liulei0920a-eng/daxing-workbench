using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using DxWorkbench.App.Views.Dialogs;
using Avalonia.Media;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxWorkbench.App.ViewModels;

public sealed record ToolCard(string Id,string Name,string Author,string Category,string Description,string Version,
    string Action,string Digest,bool Installed,bool Enabled,string? Available,string? Previous,bool Revoked,bool Home)
{
    public System.Text.Json.JsonElement Manifest { get; init; }
    public bool Pinned { get; init; }
    public bool IsDefaultOpen { get; init; }
    public bool Active { get; init; }
    public string PinText => Pinned ? "取消固定" : "固定到菜单";
    public string DefaultOpenText => IsDefaultOpen ? "启动" : "默认打开";
    public Geometry Icon => StreamGeometry.Parse(PageCatalog.Find(NativeKey)?.IconPath ?? (Action == "native" ? NativeKey : Action) switch
    {
        "images.inspect" => Icons.Gallery,
        "text.check" => Icons.Tasks,
        "text.count" => "M4 5 H20 M4 10 H20 M4 15 H16 M4 20 H11",
        "price.quote" => "M5 3 H19 V21 H5 Z M8 7 H16 M8 12 H10 M14 12 H16 M8 16 H10 M14 16 H16",
        "business" => "M3 5 H21 V19 H3 Z M3 10 H21 M10 10 V19 M3 15 H21",
        "release" => "M12 16 V3 M6 9 L12 3 L18 9 M4 14 V21 H20 V14",
        "imagebatch" => "M6 3 H21 V17 H6 Z M6 14 L11 9 L15 13 L18 10 L21 13 M2 7 V21 H17",
        _ => Icons.Toolbox
    });
    public string? Origin {get;init;}
    public bool HasOrigin=>!Home && !string.IsNullOrEmpty(Origin);
    public double CardWidth {get;init;}=284;
    public bool Personal => Id.StartsWith("local:",StringComparison.Ordinal);
    public bool CanExport => Personal && !Home;
    public string Source => (Personal ? "个人" : Id.StartsWith("daxing.",StringComparison.Ordinal) ? "官方" : "社区") + " · "+Author;
    public string Info => $"{Category}  /  v{Version}" + (Revoked?" · 已撤回":Installed&&!Enabled?" · 已停用":"");
    public bool Manage => Installed&&!Home;
    public bool Update => Manage&&Available!=null;
    public bool Rollback => Manage&&Previous!=null;
    public bool CanToggle => Manage&&!Revoked;
    public bool CanInstall => !Installed&&!Revoked;
    public string ToggleText => Enabled?"停用":"启用";
    public string OpenText => NativeKey=="toolbox"?"使用说明":"打开";
    public string UpdateText => "更新至 "+Available;
    public string NativeKey => Action=="native" ? Id[7..] : "";
}

public partial class MarketPageViewModel : PageViewModel
{
    public bool Home {get;}
    public bool Market => !Home;
    public MarketPageViewModel(Rpc rpc,bool home=false):base(rpc)
    {
        Home=home;
        Title=home?"我的工作区":"插件市场";
        Subtitle=home?"拖拽卡片调整顺序，固定常用工具后可在插件页快速切换":"发现工具、管理授权与独立更新";
    }
    internal Action<MarketListResponse>? Changed;
    internal Func<Task>? BeforeChange;
    internal MainWindowViewModel? Shell { get; set; }
    private ToolLayout _layout = new([], []);
    internal void SetLayout(ToolLayout layout)
    {
        _layout = layout;
        SelectCards();
    }
    private ToolCard[] _all=[];
    [ObservableProperty] private ToolCard[] _cards=[];
    [ObservableProperty] private string _search="";
    [ObservableProperty] private string _category="全部分类";
    [ObservableProperty] private string _filter="发现";
    [ObservableProperty] private string _source="全部来源";
    [ObservableProperty] private string _notice="";
    [ObservableProperty] private string _summary="";
    [ObservableProperty] private bool _recovery;
    [ObservableProperty] private bool _includeLocalPaths = true;
    private const string PublicFeed="https://raw.githubusercontent.com/liulei0920a-eng/workbench-market/gh-pages/catalog-v2.json";
    [ObservableProperty] private string _feedUrl=Environment.GetEnvironmentVariable("DXB_MARKET_URL")??PublicFeed;
    [ObservableProperty] private string[] _categories=["全部分类"];
    public string[] Filters {get;}=["发现","已安装","个人插件","可更新"];
    public string[] Sources {get;}=["全部来源","官方","社区","个人"];
    public bool HasStatus=>!string.IsNullOrEmpty(Status);
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if(e.PropertyName==nameof(Status))OnPropertyChanged(nameof(HasStatus));
    }
    public bool HasNotice=>!string.IsNullOrEmpty(Notice);
    partial void OnNoticeChanged(string value)=>OnPropertyChanged(nameof(HasNotice));
    public bool Empty=>Cards.Length==0;
    public string EmptyText=>Home?"还没有可用工具，去插件市场选择几个吧。":"没有匹配的插件，试试其他分类。";
    partial void OnCardsChanged(ToolCard[] value)=>OnPropertyChanged(nameof(Empty));
    partial void OnSearchChanged(string value)=>SelectCards();
    partial void OnCategoryChanged(string value)=>SelectCards();
    partial void OnFilterChanged(string value)=>SelectCards();
    partial void OnSourceChanged(string value)=>SelectCards();

    private double _width=284;
    internal void Fit(double width)
    {
        if(width<280)return;
        int columns=Math.Clamp((int)((width+12)/294),1,5);
        var next=Math.Floor((width-12*(columns-1)-2)/columns);
        if(next==_width)return;
        _width=next;
        SelectCards();
    }
    private void SelectCards()
    {
        var filtered=_all.Where(p=>Home ? p.Enabled && !p.Revoked :
            (Filter switch {"已安装"=>p.Installed,"个人插件"=>p.Personal,"可更新"=>p.Available!=null,_=>true}) &&
            (string.IsNullOrEmpty(Category)||Category=="全部分类"||Category==p.Category) &&
            (string.IsNullOrEmpty(Source)||Source=="全部来源"||p.Source.StartsWith(Source,StringComparison.Ordinal)) &&
            $"{p.Name} {p.Id} {p.Author} {p.Description}".Contains(Search?.Trim()??"",StringComparison.OrdinalIgnoreCase));
        if (Home)
        {
            var rank = _layout.Cards.Index().ToDictionary(pair => pair.Item, pair => pair.Index);
            filtered = filtered.OrderBy(c => rank.GetValueOrDefault(c.Id, int.MaxValue));
        }
        var pinned = _layout.Pins.ToHashSet(StringComparer.Ordinal);
        Cards = filtered.Select(p => p with { CardWidth = _width, Pinned = pinned.Contains(p.Id), IsDefaultOpen = Home && p.Id == _layout.DefaultOpen }).ToArray();
        Summary=Home?$"已启用 {Cards.Length} 个工具":$"找到 {Cards.Length} 个 · 已安装 {_all.Count(p=>p.Installed)} 个 · 可更新 {_all.Count(p=>p.Available!=null)} 个";
    }

    internal async Task DownloadSkillAsync(bool zip)
    {
        try
        {
            var path = await Ui.PickFileAsync("保存插件开发 Skill", true,
                zip ? PluginDevSkill.Archive : PluginDevSkill.Document,
                zip ? ("Skill 压缩包", new[] { "*.zip" }) : ("Markdown 文档", new[] { "*.md" }));
            if (path is null) return;
            await PluginDevSkill.SaveAsync(path, zip, IncludeLocalPaths);
            Status = $"插件开发 Skill 已保存到 {path}";
        }
        catch (Exception e) { await ReportAsync(e); }
    }

    protected override async Task LoadCoreAsync()
    {
        var cached=await Rpc.MarketListAsync();
        Read(cached);
        // Show the local tools immediately. Only the marketplace refreshes the public feed.
        if (Home || cached.SafeMode || FeedUrl!=PublicFeed || Busy ||
            Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST")=="1") return;
        try
        {
            Status="正在核验社区目录…";
            await Rpc.RunJobAsync("market.refresh",new{location=PublicFeed});
            // Re-read the current snapshot in case an install finished during the request.
            var current=await Rpc.MarketListAsync();
            Read(current);
            Changed?.Invoke(current);
        }
        catch(Exception e)
        {
            Notice="社区目录暂未更新，本地工具仍可用。"+e.Message;
        }
        finally { if(Status=="正在核验社区目录…")Status=""; }
    }
    internal void Read(MarketListResponse data)
    {
        _all=data.Items.Select(i=>new ToolCard(Str(i.Package,"id"),Str(i.Package,"name"),Str(i.Package,"author"),
            Str(i.Package,"category"),Str(i.Package,"description"),Str(i.Package,"version"),Str(i.Package,"action"),
            i.Digest,i.Installed,i.Enabled,i.Available,i.Previous,i.Revoked,Home){Origin=i.Origin,Manifest=i.Package.Clone()}).ToArray();
        var previous=Category;
        Categories=["全部分类",.._all.Select(p=>p.Category).Distinct()];
        Category=Categories.Contains(previous)?previous:"全部分类";
        Recovery=data.SafeMode&&data.Message.Contains("安装记录异常");
        // 旧版首次迁移提示与“知道了”按钮已移除：按需安装说明只在插件市场展示，不再打断进入工作区。
        Notice=data.Message.Length>0?data.Message:
            data.Revision>0?$"已验证社区目录 #{data.Revision} · 有效至 {data.Expires}":(Home?"":"内置离线目录 · 可导入签名社区目录");
        SelectCards();
    }

    private async Task Change(string method,object args)
    {
        if (BeforeChange!=null) await BeforeChange();
        var result=await Rpc.RunJobAsync(method,args,p=>Ui.OnUi(()=>Status=p.Text));
        var data=Parse<MarketListResponse>(result);
        Read(data);
        Changed?.Invoke(data);
        Status=data.Message.Length>0?data.Message:"已完成";
    }

    [RelayCommand] private void Restore()=>PageNav.Go("update#backup");
    [RelayCommand] private Task BrowseAsync(){PageNav.Go("plugin-pages");return Task.CompletedTask;}
    public bool ShowNativePages => Home && PageCatalog.Find("native-pages") is not null;
    [RelayCommand] private void OpenNativePages(){Shell?.NavigateToPageKey("native-pages");}
    [RelayCommand] private Task RecoverAsync()=>GuardAsync(async ()=>{
        if(await Ui.ConfirmAsync("恢复安装记录",$"将保留损坏文件并恢复最近一份有效备份，随后请重启。\n{Notice}"))
            await Change("plugin.apply",new{id="",operation="recover",digest=""});
    });
    [RelayCommand] private Task ImportNativeAsync()=>GuardAsync(async ()=>{
        var path=await Ui.PickFileAsync("选择官方原生插件更新包");
        if(path==null)return;
        var plan=await Rpc.CallAsync("plugin.inspectNative",new{location=path,digest=""});
        if(!await Ui.ConfirmAsync("官方插件更新",Str(plan,"summary"),"安装更新"))return;
        await Rpc.RunJobAsync("plugin.stageNative",new{location=path,digest=Str(plan,"digest")});
        Status="签名已验证，请重启工作台启用新版。";
    },"正在验证原生包…");
    [RelayCommand] private Task ImportAsync()=>GuardAsync(async ()=>{
        var path=await Ui.PickFileAsync("选择已签名的市场目录");
        if(path!=null) await Change("market.refresh",new{location=path});
    },"正在验证目录…");
    [RelayCommand] private Task RefreshFeedAsync()=>GuardAsync(async ()=>{
        if(!Uri.TryCreate(FeedUrl,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo!="")
            throw new ArgumentException("请填写不包含凭据的 HTTPS 目录地址");
        await Change("market.refresh",new{location=FeedUrl});
    },"正在下载并验证…");

    internal Task ActAsync(ToolCard card,string action)=>GuardAsync(async ()=>{
        if (action == "open") { Shell?.OpenTool(card.Id); return; }
        if (action == "default")
        {
            if (card.IsDefaultOpen) Shell?.OpenTool(card.Id);
            else Shell?.SetDefaultOpen(card.Id);
            return;
        }
        if (action == "pin") { Shell?.TogglePin(card.Id); return; }
        if(action is "source" or "feedback" or "review")
        {
            if(!card.HasOrigin)return;
            var parts=card.Origin!.Split('@');
            var url="https://github.com/"+parts[0]+(action switch
            {
                "source"=>"/blob/"+parts[1]+"/community/"+card.Id+".json",
                "review"=>"/commit/"+parts[1],
                _=>"/issues/new?title="+Uri.EscapeDataString(card.Id+" v"+card.Version+" ")
            });
            if(await Ui.ConfirmAsync("在浏览器打开 GitHub",url))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});
            return;
        }
        if(action is "export" or "edit" or "submit") { await EditPersonalAsync(card,action); return; }
        if(action=="details")
        {
            await Ui.InfoAsync(card.Name,$"{card.Id} · v{card.Version}\n{card.Source}\n{card.Description}\n"+
                (card.Action=="native"?"官方原生模块，拥有宿主级权限，支持签名包更新。":$"受限动作 · {card.Action}\n由工作台执行，不允许插件自行联网。")+
                "\n适用系统 · macOS / Windows · 工作台 2.0" +
                (card.HasOrigin?"\n来源 · "+card.Origin+"\n许可与审核记录请查阅来源仓库。":"\n来源 · 本地文件或内置工具。") +
                $"\n清单 SHA-256\n{card.Digest}");
            return;
        }
        var op=action=="toggle"?(card.Enabled?"disable":"enable"):action;
        var label=op switch {"update"=>"更新","install"=>"安装","disable"=>"停用","enable"=>"启用","remove"=>"卸载","rollback"=>"回退",_=>"确认"};
        if(op=="remove" && card.Personal && card.Action=="form.calculate" &&
            await Ui.ConfirmAsync("卸载时清除记录？","清除后无法恢复。下一步仍需确认卸载。","同时清除","保留记录")) op="purge";
        var plan=await Rpc.PluginPlanAsync(card.Id,op,"");
        if(op=="install")
        {
            var requiresApiKey = card.Id == "daxing.ai";
            var hasApiKey = false;
            if (requiresApiKey)
            {
                try { hasApiKey = (await Rpc.AiGetAsync(15000)).KeySet ?? false; }
                catch { hasApiKey = false; }
            }
            var info=new PluginInstallInfo(card.Name,card.Id,card.Version,card.Author,card.Description,
                card.Source,card.Category,card.Action,plan.Summary,plan.Digest,
                RequiresApiKey:requiresApiKey,HasApiKey:hasApiKey);
            var pluginApplied=false;
            var installed=await Ui.InstallPluginAsync(info,async (key,models)=>{
                if(!pluginApplied)
                {
                    await Change("plugin.apply",new{id=card.Id,operation=op,digest=plan.Digest});
                    pluginApplied=true;
                }
                if(requiresApiKey)
                {
                    await Rpc.CallAsync("ai.save",new{
                        key=string.IsNullOrWhiteSpace(key)?null:key.Trim(),
                        chat_model=models?.TextModel,
                        image_model=models?.ImageModel,
                        video_model=models?.VideoModel
                    },30000);
                }
            }, requiresApiKey ? LoadAiSetupModelsAsync : null);
            if(installed) Status=requiresApiKey
                ? $"已安装 {card.Name}，API Key 与默认模型已自动配置，可在工作区直接使用。"
                : $"已安装 {card.Name}，可在工作区打开。";
            return;
        }
        if(!await Ui.ConfirmAsync(label+"插件",plan.Summary,label)) return;
        await Change("plugin.apply",new{id=card.Id,operation=op,digest=plan.Digest});
    });
}
