using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DxCore.Contracts;
using DxCore.Market;
using DxCore.Plugins;
using Xunit;

namespace DxCore.Tests;

public class PluginApi3Tests
{
    private static readonly JsonSerializerOptions Web=new(JsonSerializerDefaults.Web);

    [Fact]
    public void PluginDiscoverySkipsInProgressInstallAndBackup()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var installed = root.CreateSubdirectory("my-plugin");
            root.CreateSubdirectory(".install-123");
            root.CreateSubdirectory(".install-123.bak");
            Assert.Equal(installed.FullName, Assert.Single(PluginLoader.PluginDirectories(root.FullName)));
        }
        finally { root.Delete(true); }
    }

    private static Package Parse(string json)=>MarketStore.ParseDraft(json);

    private static string Api3Form(string fields,string steps,string tables="")
        => $$$"""
        {"id":"mytools.api3test","name":"API3 测试","version":"1.0.0","author":"我的工作台","category":"商品","description":"测试 API 3 声明式能力","api":3,"action":"form.calculate","permission":"form.input","limit":0,"form":{"fields":{{{fields}}},"steps":{{{steps}}}{{{tables}}}}}
        """;

    [Fact]
    public void Api3EvaluatesDatesLookupTextTemplatesOptionalAndBatchRows()
    {
        var json=Api3Form(
            """
            [{"key":"customer","label":"客户","type":"text","value":"张三"},
             {"key":"start","label":"开始日期","type":"date","value":"2026-12-01"},
             {"key":"days","label":"天数","type":"number","value":"10"},
             {"key":"region","label":"地区","type":"select","value":"华东","choices":["华东","华北"]},
             {"key":"note","label":"备注","type":"text","value":"","required":false},
             {"key":"items","label":"明细","type":"rows","value":"商品A,100,60\n商品B,80,50","columns":[
               {"key":"item","label":"商品","type":"text","value":"商品A"},
               {"key":"price","label":"售价","type":"money","value":"100"},
               {"key":"cost","label":"成本","type":"money","value":"60"}]}]
            """,
            """
            [{"key":"ship_date","op":"dateadd","left":"start","right":"days","label":"发货日期"},
             {"key":"duration","op":"datediff","left":"ship_date","right":"start","label":"间隔天数"},
             {"key":"rate","op":"lookup","left":"region","table":"rates","label":"地区费率"},
             {"key":"fee","op":"mul","left":"price","right":"rate","label":"平台费"},
             {"key":"profit","op":"sub","left":"price","right":"cost"},
             {"key":"profit_amount","op":"sub","left":"profit","right":"fee","label":"利润","unit":" 元"},
             {"key":"high","op":"gt","left":"profit_amount","right":"30"},
             {"key":"alert","op":"text","template":"高利润","label":"提示","showWhen":"high"},
             {"key":"summary","op":"text","template":"{customer}：{item}，发货 {ship_date}","label":"汇总"}]
            """,
            ""","tables":[{"key":"rates","label":"地区费率表","values":{"华东":"0.05","华北":"0.08"}}]""");
        var package=Parse(json);
        Assert.Equal(3,package.Api);
        Assert.Contains("items",package.Form!.Fields.Select(f=>f.Key));
        var input=JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["customer"]="李四",["start"]="2026-12-01",["days"]="10",["region"]="华北",
            ["items"]="商品A,100,60\n商品B,80,50"
        });
        var result=package.Run(new("local:"+package.Id,package.Digest(),input),new Job("api3", "plugin-test"));
        Assert.Equal(2,result.Lines.Length);
        Assert.Contains("第 1 行：",result.Lines[0]);
        Assert.Contains("发货日期  2026-12-11",result.Lines[0]);
        Assert.Contains("间隔天数  10.00",result.Lines[0]);
        Assert.Contains("地区费率  0.08",result.Lines[0]);
        Assert.Contains("平台费  8.00",result.Lines[0]);
        Assert.Contains("利润  32.00 元",result.Lines[0]);
        Assert.Contains("提示  高利润",result.Lines[0]);
        Assert.Contains("汇总  李四：商品A，发货 2026-12-11",result.Lines[0]);
        Assert.Contains("利润  23.60 元",result.Lines[1]);
        Assert.DoesNotContain("提示  高利润",result.Lines[1]);
    }

    [Fact]
    public void Api3OptionalRowsAndLookupFallbackWork()
    {
        var json=Api3Form(
            """
            [{"key":"kind","label":"类型","type":"text","value":"未知"},
             {"key":"optional_rows","label":"可选明细","type":"rows","value":"","required":false,"columns":[
               {"key":"item","label":"商品","type":"text","value":"示例","required":false},
               {"key":"amount","label":"金额","type":"money","value":"10"}]}]
            """,
            """
            [{"key":"label","op":"lookup","left":"kind","right":"默认类型","table":"map","label":"映射结果"}]
            """,
            ""","tables":[{"key":"map","label":"映射","values":{"已知":"命中"}}]""");
        var package=Parse(json);
        var empty=package.Run(new("local:"+package.Id,package.Digest(),
            JsonSerializer.Serialize(new Dictionary<string,string>{["kind"]="其他",["optional_rows"]=""})),
            new Job("api3-empty", "plugin-test"));
        Assert.Equal(["没有可计算的明细行"],empty.Lines);
        var one=package.Run(new("local:"+package.Id,package.Digest(),
            JsonSerializer.Serialize(new Dictionary<string,string>{["kind"]="其他",["optional_rows"]="商品C,12"})),
            new Job("api3-one", "plugin-test"));
        Assert.Contains("映射结果  默认类型",one.Lines[0]);
    }

    [Fact]
    public void Api2RejectsApi3OnlyFeaturesAndApi3RejectsBadTemplates()
    {
        var api2="""{"id":"mytools.api2test","name":"API2 测试","version":"1.0.0","author":"我的工作台","category":"商品","description":"测试 API 2 兼容","api":2,"action":"form.calculate","permission":"form.input","limit":0,"form":{"fields":[{"key":"price","label":"售价","type":"money","value":"100"}],"steps":[{"key":"double","op":"mul","left":"price","right":"2","label":"两倍"}]}}""";
        Assert.Equal(2,Parse(api2).Api);
        var api2WithRequired=api2.Replace("\"value\":\"100\"","\"value\":\"100\",\"required\":false");
        Assert.Throws<ArgumentException>(()=>Parse(api2WithRequired));
        var api2WithShow=api2.Replace("\"label\":\"两倍\"","\"label\":\"两倍\",\"showWhen\":\"price\"");
        Assert.Throws<ArgumentException>(()=>Parse(api2WithShow));
        var badTemplate=Api3Form(
            """[{"key":"name","label":"名称","type":"text","value":"甲"}]""",
            """[{"key":"out","op":"text","template":"{missing}","label":"输出"}]""");
        Assert.Throws<ArgumentException>(()=>Parse(badTemplate));
        var badDate=Api3Form(
            """[{"key":"d","label":"日期","type":"date","value":"2026-02-30"}]""",
            """[{"key":"x","op":"add","left":"1","right":"2","label":"结果"}]""");
        Assert.Throws<ArgumentException>(()=>Parse(badDate));
    }

    [Fact]
    public void LocalNativePackageRequiresConfirmationAndDetectsTampering()
    {
        var root=PluginLoader.PluginsDir();
        var name="test-native-"+Guid.NewGuid().ToString("N")[..6];
        var zip=Path.Combine(Path.GetTempPath(),name+".dxn");
        try
        {
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
            {
                var manifest=archive.CreateEntry("plugin.json");
                using(var writer=new StreamWriter(manifest.Open(),new UTF8Encoding(false)))
                    writer.Write($$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","description":"测试","permissions":["network","business"]}""");
                var dll=archive.CreateEntry("Fake.dll");
                using(var stream=dll.Open()) stream.Write([1,2,3,4]);
            }
            var info=NativePluginStore.Inspect(zip);
            Assert.Equal(name,info.Name);
            Assert.Contains("网络访问",info.Summary);
            Assert.Contains("业务库读写",info.Summary);
            Assert.Throws<ArgumentException>(()=>NativePluginStore.Import(zip,info.Digest,false));
            var imported=NativePluginStore.Import(zip,info.Digest,true);
            Assert.True(imported.RestartRequired);
            var trusted=NativePluginStore.LoadTrusted()[name];
            var dir=Path.Combine(root,name);
            Assert.True(NativePluginStore.VerifyTrusted(dir,trusted,out var error),error);
            File.WriteAllBytes(Path.Combine(dir,"Fake.dll"),[9,9,9]);
            Assert.False(NativePluginStore.VerifyTrusted(dir,trusted,out error));
            Assert.Contains("已被修改",error);
            var again=NativePluginStore.Inspect(zip);
            Assert.Equal(info.Digest,again.Digest);
        }
        finally
        {
            if(File.Exists(zip)) File.Delete(zip);
            var dir=Path.Combine(root,name);
            if(Directory.Exists(dir)) Directory.Delete(dir,true);
            var trustPath=Path.Combine(root,"trusted.json");
            if(File.Exists(trustPath))
            {
                try
                {
                    var list=JsonSerializer.Deserialize<TrustedNativePlugin[]>(File.ReadAllText(trustPath),Web) ?? [];
                    var keep=list.Where(x=>x.Name!=name).ToArray();
                    if(keep.Length==0) File.Delete(trustPath);
                    else File.WriteAllText(trustPath,JsonSerializer.Serialize(keep,Web));
                }
                catch(JsonException) { }
            }
        }
    }

    private static string MakeNativeZip(string name, string manifestJson, params (string Name, byte[] Bytes)[] files)
    {
        var zip=Path.Combine(Path.GetTempPath(),name+".dxn");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
        {
            var manifest=archive.CreateEntry("plugin.json");
            using(var writer=new StreamWriter(manifest.Open(),new UTF8Encoding(false))) writer.Write(manifestJson);
            foreach(var file in files)
            {
                var entry=archive.CreateEntry(file.Name);
                using var stream=entry.Open();
                stream.Write(file.Bytes);
            }
        }
        return zip;
    }

    private static void CleanNative(string name, string? zip=null)
    {
        if(zip is not null && File.Exists(zip)) File.Delete(zip);
        var dir=Path.Combine(PluginLoader.PluginsDir(),name);
        if(Directory.Exists(dir)) Directory.Delete(dir,true);
        var trustPath=Path.Combine(PluginLoader.PluginsDir(),"trusted.json");
        if(!File.Exists(trustPath)) return;
        try
        {
            var list=JsonSerializer.Deserialize<TrustedNativePlugin[]>(File.ReadAllText(trustPath),Web) ?? [];
            var keep=list.Where(x=>x.Name!=name).ToArray();
            if(keep.Length==0) File.Delete(trustPath);
            else File.WriteAllText(trustPath,JsonSerializer.Serialize(keep,Web));
        }
        catch(JsonException) { }
    }

    [Fact]
    public void NativeUiPackageValidatesUiPermissionReservedDllsAndTrustRecord()
    {
        var name="test-ui-"+Guid.NewGuid().ToString("N")[..6];
        var zip=MakeNativeZip(name,
            $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","uiAssembly":"Fake.Ui.dll","description":"界面测试","permissions":["ui"]}""",
            ("Fake.dll",[1,2,3]),("Fake.Ui.dll",[4,5,6]));
        try
        {
            var info=NativePluginStore.Inspect(zip);
            Assert.Equal("Fake.Ui.dll",info.UiAssembly);
            Assert.Equal("full",info.Trust);
            Assert.Contains("界面程序集：Fake.Ui.dll",info.Summary);
            Assert.Contains("完全信任",info.Summary);
            Assert.Contains("自定义界面（完全信任）",info.Summary);
            var imported=NativePluginStore.Import(zip,info.Digest,true);
            Assert.True(imported.RestartRequired);
            var trusted=NativePluginStore.LoadTrusted()[name];
            Assert.Equal("Fake.Ui.dll",trusted.UiAssembly);
            Assert.True(NativePluginStore.VerifyTrusted(Path.Combine(PluginLoader.PluginsDir(),name),trusted,out var error),error);
            File.WriteAllBytes(Path.Combine(PluginLoader.PluginsDir(),name,"Fake.Ui.dll"),[9,9,9]);
            Assert.False(NativePluginStore.VerifyTrusted(Path.Combine(PluginLoader.PluginsDir(),name),trusted,out error));
            Assert.Contains("已被修改",error);
        }
        finally { CleanNative(name,zip); }

        var missingUiPermission=MakeNativeZip(name,
            $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","uiAssembly":"Fake.Ui.dll","permissions":["network"]}""",
            ("Fake.dll",[1]),("Fake.Ui.dll",[2]));
        try
        {
            var ex=Assert.Throws<ArgumentException>(()=>NativePluginStore.Inspect(missingUiPermission));
            Assert.Contains("ui",ex.Message);
        }
        finally { CleanNative(name,missingUiPermission); }

        var missingUiAssembly=MakeNativeZip(name,
            $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","permissions":["ui"]}""",
            ("Fake.dll",[1]));
        try
        {
            var ex=Assert.Throws<ArgumentException>(()=>NativePluginStore.Inspect(missingUiAssembly));
            Assert.Contains("uiAssembly",ex.Message);
        }
        finally { CleanNative(name,missingUiAssembly); }

        var reserved=MakeNativeZip(name,
            $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","uiAssembly":"DxWorkbench.UiContracts.dll","permissions":["ui"]}""",
            ("Fake.dll",[1]),("DxWorkbench.UiContracts.dll",[2]));
        try
        {
            var ex=Assert.Throws<ArgumentException>(()=>NativePluginStore.Inspect(reserved));
            Assert.Contains("宿主共享程序集",ex.Message);
        }
        finally { CleanNative(name,reserved); }
    }

    [Fact]
    public void NativePermissionV2SupportsFineGrainedKeysAndUpgradeReconfirmation()
    {
        var name="test-perm-"+Guid.NewGuid().ToString("N")[..6];
        var v1=MakeNativeZip(name,
            $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","description":"权限测试","permissions":["network","business.read","ai"]}""",
            ("Fake.dll",[1,2,3]));
        try
        {
            var first=NativePluginStore.Inspect(v1);
            Assert.Equal(["network","business.read","ai"],first.Permissions);
            Assert.Equal("inproc",first.Execution);
            Assert.Empty(first.NewPermissions ?? []);
            Assert.False(first.RequiresReconfirmation);
            Assert.Contains("业务库只读",first.Summary);
            Assert.Contains("宿主 AI 能力",first.Summary);
            Assert.Throws<ArgumentException>(()=>NativePluginStore.Import(v1,first.Digest,false));
            NativePluginStore.Import(v1,first.Digest,true);
            Assert.Equal(["network","business.read","ai"],NativePluginStore.LoadTrusted()[name].Permissions);
            Assert.True(NativePluginStore.HasPermission(["business"],"business.read"));
            Assert.True(NativePluginStore.HasPermission(["business"],"business.write"));
            Assert.False(NativePluginStore.HasPermission(["business.read"],"business.write"));
            File.Delete(v1);

            var v2=MakeNativeZip(name,
                $$"""{"name":"{{name}}","version":"1.1.0","assembly":"Fake.dll","description":"权限升级","permissions":["network","business.read","business.write","ai"]}""",
                ("Fake.dll",[1,2,4]));
            try
            {
                var upgraded=NativePluginStore.Inspect(v2);
                Assert.True(upgraded.RequiresReconfirmation);
                Assert.Equal(["business.write"],upgraded.NewPermissions ?? []);
                Assert.Contains("新增权限（升级需重新确认）",upgraded.Summary);
                Assert.Contains("业务库写入",upgraded.Summary);
                var imported=NativePluginStore.Import(v2,upgraded.Digest,true);
                Assert.Contains("business.write",imported.Permissions);
                var trusted=NativePluginStore.LoadTrusted()[name];
                Assert.Contains("business.write",trusted.Permissions);
                Assert.True(NativePluginStore.VerifyTrusted(Path.Combine(PluginLoader.PluginsDir(),name),trusted,out var error),error);
                Assert.Contains("plugin.upgrade",PluginAudit.Read(50).ToJsonString());
            }
            finally { CleanNative(name,v2); }
        }
        finally { CleanNative(name,v1); }

        var badWorkerUi=MakeNativeZip(name,
            $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","uiAssembly":"Fake.Ui.dll","execution":"worker","permissions":["ui"]}""",
            ("Fake.dll",[1]),("Fake.Ui.dll",[2]));
        try
        {
            var ex=Assert.Throws<ArgumentException>(()=>NativePluginStore.Inspect(badWorkerUi));
            Assert.Contains("worker",ex.Message);
        }
        finally { CleanNative(name,badWorkerUi); }
    }

    [Fact]
    public void GatedBusinessCapabilityEnforcesReadWriteAndAudits()
    {
        var fake=new RecordingBusiness();
        var readOnly=new PluginLoader.GatedBusinessCapability("test-gate",fake,["business.read"]);
        var lookup=readOnly.Lookup("SKU-1",false);
        Assert.Equal("SKU-1",lookup.Sku);
        Assert.Equal("商品",lookup.Product);
        var page=readOnly.List(new PluginProductQuery("x",0,5));
        Assert.Equal(1,page.Total);
        var denied=Assert.Throws<RpcException>(()=>readOnly.Save(new PluginProductSave("SKU-1","改名")));
        Assert.Equal("permission_denied",denied.Code);
        Assert.Contains("business.write",denied.Message);
        Assert.Equal(0,fake.Saves);
        Assert.Contains("denied",PluginAudit.Read(20).ToJsonString());

        var writeOnly=new PluginLoader.GatedBusinessCapability("test-gate-w",fake,["business.write"]);
        Assert.Equal("permission_denied",Assert.Throws<RpcException>(()=>writeOnly.List(new PluginProductQuery())).Code);
        var saved=writeOnly.Save(new PluginProductSave("SKU-1","改名"));
        Assert.Equal("SKU-1",saved.Code);
        Assert.Equal(1,fake.Saves);

        var legacy=new PluginLoader.GatedBusinessCapability("test-gate-legacy",fake,["business"]);
        Assert.Equal("SKU-1",legacy.Lookup("SKU-1",false).Sku);
        legacy.Save(new PluginProductSave("SKU-1","改名2"));
        Assert.Equal(2,fake.Saves);
    }

    [Fact]
    public void InstalledWorkerManifestParsesExecutionAndPermissions()
    {
        var name="test-worker-"+Guid.NewGuid().ToString("N")[..6];
        var dir=Path.Combine(PluginLoader.PluginsDir(),name);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir,"plugin.json"),
                $$"""{"name":"{{name}}","version":"1.0.0","assembly":"Fake.dll","execution":"worker","description":"worker 测试","permissions":["network","business.read","browser","image"],"pages":[{"key":"main","title":"工作页","kind":"table","rpc":"rpc.list"}]}""",
                new UTF8Encoding(false));
            var manifest=NativePluginStore.ReadInstalledManifest(dir);
            Assert.Equal("worker",manifest.Execution);
            Assert.Equal(["network","business.read","browser","image"],manifest.Permissions);
            Assert.True(manifest.Enabled);
            Assert.Equal(name,manifest.Name);
            Assert.Equal(1,manifest.Pages?.Count ?? 0);
        }
        finally
        {
            if(Directory.Exists(dir)) Directory.Delete(dir,true);
        }
    }

    private sealed class RecordingBusiness : IBusinessCapability
    {
        public int Saves;
        public PluginSkuLookup Lookup(string code,bool includeCost)=>new("商品",code,"CNY",1,1,1);
        public PluginProductPage List(PluginProductQuery request)=>new([new PluginProduct("1","SKU-1","商品",false,"r1")],1);
        public PluginProduct Save(PluginProductSave request){Saves++;return new PluginProduct("1",request.Code,request.Name,request.Archived,"r2");}
    }
}