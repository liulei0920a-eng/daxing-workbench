using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Market;
using Xunit;
namespace DxCore.Tests;

public class MarketTests : IDisposable
{
    private readonly string _root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
    private readonly RSA _rsa=RSA.Create(2048);
    private readonly Job _job=new("test","market");
    private readonly Package _p=new("sample.test","1.0.0","测试","内容","检查字符","示例",1,"text.check","text.input",3);
    private MarketStore Open()=>new(_root,_rsa.ExportSubjectPublicKeyInfoPem());
    private string FeedFile(long revision,Package[] packages,string[]? revoked=null,int days=2,int protocol=1)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new Feed(revision,DateTimeOffset.UtcNow.AddDays(days),
            packages,revoked??[],Protocol:protocol),Package.Strict);
        var sig=_rsa.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var file=Path.Combine(_root,"catalog.json");
        File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(bytes),
            Convert.ToBase64String(sig)),Package.Strict));
        return file;
    }
    private MarketView Apply(MarketStore store,string op)
    {
        var req=new MarketRequest(_p.Id,op,"");
        return store.Apply(req with {Digest=store.Plan(req).Digest},_job);
    }
    [Fact]
    public async Task SkillExampleRunsWithTheDocumentedInputs()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "SKILL.md");
        await DxWorkbench.App.Services.PluginDevSkill.SaveAsync(path, false);
        var doc = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        string Example(string language) => doc.Split("```" + language + "\n")[^1].Split("\n```")[0];
        var plugin = JsonSerializer.Deserialize<Package>(Example("json"), Package.Strict)!;
        plugin.Validate(community: true);
        var result = plugin.Run(new InvokeRequest(plugin.Id, plugin.Digest(), Example("text")), _job);
        Assert.Collection(result.Lines,
            line => Assert.EndsWith("通过", line),
            line => Assert.Contains("超过 20 字符", line),
            line => Assert.Contains("有重复词", line),
            line => Assert.Contains("连续空格", line));
    }

    [Fact]
    public void SignedLifecycleTracksExactPermissionsAndRollback()
    {
        var store=Open();
        Assert.DoesNotContain(store.List().Items,p=>p.Installed);
        store.Refresh(FeedFile(1,[_p]),_job);
        var req=new InvokeRequest(_p.Id,_p.Digest(),"abcde");
        Assert.Throws<InvalidOperationException>(()=>store.Invoke(req,_job));
        Apply(store,"install");
        Assert.Contains("超过",Open().Invoke(req,_job).Lines[0]);
        Apply(store,"disable");
        Assert.Throws<InvalidOperationException>(()=>store.Invoke(req,_job));
        Apply(store,"enable");
        var next=_p with {Version="1.1.0",Action="images.inspect",Permission="images.metadata.selected",Limit=0};
        store.Refresh(FeedFile(2,[next]),_job);
        var upgrade=new MarketRequest(_p.Id,"update","wrong");
        Assert.Contains("权限有变化",store.Plan(upgrade).Summary);
        Assert.Throws<ArgumentException>(()=>store.Apply(upgrade,_job));
        Apply(store,"update");
        Assert.Throws<InvalidOperationException>(()=>store.Invoke(req,_job));
        store=Open();
        Apply(store,"rollback");
        Assert.Contains("超过",store.Invoke(req,_job).Lines[0]);
        Apply(store,"remove");
        Assert.False(Open().List().Items.Single(x=>x.Package.Id==_p.Id).Installed);
    }

    [Fact]
    public void RefusesUntrustedStaleOrOverprivilegedPackagesAndRevokesInstalled()
    {
        var store=Open();
        var file=FeedFile(2,[_p]);
        store.Refresh(file,_job);
        Apply(store,"install");
        using var other=RSA.Create(2048);
        Assert.Throws<ArgumentException>(()=>Feed.Verify(JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(file),Package.Strict)!,other.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<InvalidOperationException>(()=>store.Refresh(FeedFile(1,[_p]),_job));
        Assert.Throws<ArgumentException>(()=>store.Refresh(FeedFile(3,[_p],days:-1),_job));
        foreach(var bad in new[]{_p with {Id="daxing.fake"},_p with {Action="release.pull"},_p with{Permission="business.get"},
            _p with {Id="../escape"},_p with {Action="native"},_p with {Api=2},_p with{Limit=0},_p with{Limit=4}})
            Assert.Throws<ArgumentException>(()=>store.Refresh(FeedFile(4,[bad]),_job));
        Assert.Equal(2,store.List().Revision);
        store.Refresh(FeedFile(5,[],[_p.Digest()]),_job);
        Assert.Throws<InvalidOperationException>(()=>Open().Invoke(new(_p.Id,_p.Digest(),"hello"),_job));
        Assert.Throws<InvalidOperationException>(()=>store.Refresh(FeedFile(6,[_p]),_job));
        Apply(store,"remove");
    }

    [Fact]
    public void CorruptionFailsClosedAndCanRecover()
    {
        var store=Open();
        store.Refresh(FeedFile(1,[_p]),_job);
        Apply(store,"install");
        Apply(store,"disable");
        File.WriteAllText(Path.Combine(_root,"extensions","state.json"),"{");
        var safe=Open();
        Assert.True(safe.List().SafeMode);
        Assert.DoesNotContain(safe.List().Items,p=>p.Enabled);
        safe.Apply(new("","recover",""),_job);
        Assert.True(Open().List().Items.Single(i=>i.Package.Id==_p.Id).Installed);
    }

    [Fact]
    public void FirstCatalogWriteCreatesVerifiedBackupAndPreservesDamagedOriginal()
    {
        var store=Open();
        store.Refresh(FeedFile(1,[_p],protocol:2),_job);
        Apply(store,"install");
        var statePath=Path.Combine(_root,"extensions","state.v2.json");
        File.WriteAllText(statePath,"{broken");
        var safe=Open();
        var view=safe.List();
        Assert.True(view.SafeMode);
        Assert.Contains("可恢复版本",view.Message);
        safe.Apply(new("","recover",""),_job);
        var recovered=Open().List();
        Assert.False(recovered.SafeMode);
        Assert.Contains(recovered.Items,i=>i.Package.Id==_p.Id && i.Installed);
        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(statePath)!,"state.v2.json.damaged-*"));
        Assert.True(File.Exists(statePath+".bak"));
    }

    [Fact]
    public void SignedFormsDoNotReplacePersonalPluginsOrBreakOldClients()
    {
        var store=Open();
        store.Refresh(FeedFile(1,[_p]),_job);
        var legacy=File.ReadAllBytes(Path.Combine(_root,"extensions","state.json"));
        using var stream=typeof(DxWorkbench.App.Services.PluginDevSkill).Assembly.GetManifestResourceStream("template.profit.json")!;
        var json=new StreamReader(stream).ReadToEnd();
        var draft=store.Inspect(new(json));
        var form=draft.Package;
        var key="local:"+form.Id;
        store.Import(new(json,draft.Digest),_job);
        Assert.Throws<ArgumentException>(()=>store.Refresh(FeedFile(2,[form]),_job));
        store.Refresh(FeedFile(2,[_p,form],protocol:2),_job);
        void Do(string op)
        {
            var req=new MarketRequest(form.Id,op,"");
            store.Apply(req with {Digest=store.Plan(req).Digest},_job);
        }
        Do("install");
        var update=form with {Version="1.1.0"};
        store.Refresh(FeedFile(3,[update],protocol:2),_job);
        Do("update");
        store=Open();
        Assert.Equal("1.1.0",store.List().Items.Single(i=>i.Package.Id==form.Id).Package.Version);
        Assert.Equal("1.0.0",store.List().Items.Single(i=>i.Package.Id==key).Package.Version);
        Do("rollback");
        Assert.Throws<InvalidOperationException>(()=>store.Refresh(FeedFile(4,[_p]),_job));
        store.Refresh(FeedFile(4,[update],[form.Digest()],protocol:2),_job);
        Assert.Equal(2,Open().List().Items.Count(i=>i.Revoked));
        Assert.Throws<ArgumentException>(()=>store.Inspect(new(json)));
        Assert.Equal(legacy,File.ReadAllBytes(Path.Combine(_root,"extensions","state.json")));
    }

    [Fact]
    public void MalformedPersonalPackageDoesNotDisableOtherTools()
    {
        var market=Open();
        var json=JsonSerializer.Serialize(_p,Package.Strict);
        var draft=market.Inspect(new(json));
        market.Import(new(json,draft.Digest),_job);
        File.WriteAllText(Path.Combine(_root,"extensions","personal","broken.json"),"{");
        var view=Open().List();
        Assert.False(view.SafeMode);
        Assert.Contains(view.Items,x=>x.Package.Id=="local:"+_p.Id && x.Enabled);
        Assert.Contains("损坏",view.Message);
        Assert.Throws<ArgumentException>(()=>MarketStore.ParseDraft(json.Replace("sample.test","daxing.test")));
        Assert.Throws<ArgumentException>(()=>MarketStore.ParseDraft(json.Replace("text.input","host.full")));
        Assert.Throws<ArgumentException>(()=>MarketStore.ParseDraft(json.Replace("text.check","native")));
    }

    [Fact]
    public void ExistingNativePluginsResetToUninstalledOnlyOnceAndKeepPersonalPlugins()
    {
        Directory.CreateDirectory(Path.Combine(_root,"extensions"));
        var installed=NativeTools.Packages.ToDictionary(p=>p.Id,p=>(object)new { digest=p.Digest(), enabled=true });
        var statePath=Path.Combine(_root,"extensions","state.v2.json");
        File.WriteAllText(statePath,JsonSerializer.Serialize(new { installed },new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        var reset=Open();
        var view=reset.List();
        Assert.True(view.Migration);
        Assert.False(view.SafeMode);
        Assert.Equal(9,view.Items.Count(p=>p.Package.Action=="native"));
        Assert.All(view.Items.Where(p=>p.Package.Action=="native"),p=>Assert.False(p.Installed));
        Assert.All(view.Items.Where(p=>p.Package.Action=="native"),p=>Assert.False(p.Enabled));
        reset.Apply(new MarketRequest("","acceptMigration",""),_job);
        Assert.False(reset.List().Migration);

        var json=JsonSerializer.Serialize(_p,Package.Strict);
        var draft=reset.Inspect(new(json));
        reset.Import(new(json,draft.Digest),_job);
        var store=Open();
        Assert.Contains(store.List().Items,p=>p.Package.Id=="local:"+_p.Id&&p.Installed);
        // 重置只执行一次：手动写回已安装的官方记录后再次打开，不应再次被清空。
        var gallery=NativeTools.Packages.Single(p=>p.Id=="daxing.gallery");
        var saved=JsonNode.Parse(File.ReadAllText(statePath))!.AsObject();
        var installedNode=saved["installed"]!.AsObject();
        installedNode["daxing.gallery"]=new JsonObject { ["digest"]=gallery.Digest(), ["enabled"]=true };
        File.WriteAllText(statePath,saved.ToJsonString());
        var reopened=Open().List();
        Assert.True(reopened.Items.Single(p=>p.Package.Id=="daxing.gallery").Installed);
        Assert.False(reopened.Migration);
    }

    [Fact]
    public void RetiredOfficialApi1PackagesStayHiddenAndLegacyInstallRecordsAreDropped()
    {
        Directory.CreateDirectory(Path.Combine(_root,"extensions"));
        var retired = new[]{"daxing.image-inspector","daxing.quote","daxing.title-check","daxing.word-count",
            "duolexing.short-title","duolexing.social-title","daxing.checkin"};
        var legacy = new Dictionary<string,object>();
        foreach (var id in retired) legacy[id] = new {digest="legacy-"+id,enabled=true};
        File.WriteAllText(Path.Combine(_root,"extensions","state.v2.json"),
            JsonSerializer.Serialize(new {installed=legacy},new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var view = Open().List();
        Assert.False(view.SafeMode);
        Assert.DoesNotContain(view.Items,p=>retired.Contains(p.Package.Id));
        Assert.DoesNotContain(Open().List().Items,p=>retired.Contains(p.Package.Id));

        var store=Open();
        var blockedTitle=new Package("duolexing.short-title","1.0.0","短标题检查","商品","检查每行是否超出 20 字符","大星网络",1,"text.check","text.input",20);
        var blockedSocial=new Package("duolexing.social-title","1.0.0","公众号标题检查","内容","检查推文标题","大星网络",1,"text.check","text.input",64);
        store.Refresh(FeedFile(1,[_p,blockedTitle,blockedSocial]),_job);
        var feedView=store.List();
        Assert.DoesNotContain(feedView.Items,p=>retired.Contains(p.Package.Id));
        Assert.Contains(feedView.Items,p=>p.Package.Id==_p.Id);
    }

    public void Dispose()
    {
        _rsa.Dispose();
        if(Directory.Exists(_root))Directory.Delete(_root,true);
    }
}
