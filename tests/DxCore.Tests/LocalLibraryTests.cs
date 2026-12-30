using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Library;
using DxCore.Business;
using DxCore.Config;
using DxCore.Modules;
using Xunit;

namespace DxCore.Tests;
public sealed class LocalLibraryTests
{
    private sealed class Temp : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(),"dx-library-tests-"+Guid.NewGuid().ToString("N"));
        public Temp()=>Directory.CreateDirectory(Root);
        public void Dispose(){try{Directory.Delete(Root,true);}catch{}}
    }
    private sealed class Config(string root) : IConfigStore
    {
        private JsonObject _value=ConfigSchema.Defaults();
        public string AppDir=>root;
        public JsonObject Load()=>_value.DeepClone().AsObject();
        public void Save(JsonObject c)=>_value=c.DeepClone().AsObject();
    }
    [Fact] public void LegacyLibraryIndexAndFilesStayReadableAndEditable()
    {
        using var t = new Temp();
        var lib = new LocalLibrary(t.Root);
        var doc = lib.Save(null, "独立资料", "# 离线正文");
        var index = Path.Combine(lib.Root, "library.json");
        var legacy = JsonNode.Parse(File.ReadAllText(index))!.AsObject();
        var item = legacy["items"]![0]!.AsObject();
        item["sourceServer"] = "old-instance";
        item["cloudId"] = "42";
        item["cloudRevision"] = 7;
        item["dirty"] = false;
        File.WriteAllText(index, legacy.ToJsonString());
        var restarted = new LocalLibrary(t.Root);
        Assert.Equal("# 离线正文", restarted.Get(doc.Id).Item.Body);
        Assert.Equal("旧资料仍可编辑", restarted.Save(doc.Id, "独立资料", "旧资料仍可编辑").Body);
        Assert.Equal(doc.Id, restarted.List().Items.Single().Id);
        Assert.Equal("旧资料仍可编辑", File.ReadAllText(restarted.Get(doc.Id).FilePath));
        Assert.False(Directory.Exists(Path.Combine(t.Root, "credentials")));
    }
    [Fact] public void OfflineArchiveRoundTripDoesNotRequireServerOrKey()
    {
        using var a=new Temp();using var b=new Temp();var lib=new LocalLibrary(a.Root);lib.Save(null,"中文文档","# 内容\n离线搜索");var zip=Path.Combine(a.Root,"export.zip");lib.Export(zip);
        var other=new LocalLibrary(b.Root);var result=other.Import(zip);Assert.True(result.Ok);Assert.Single(other.List("离线搜索").Items);Assert.False(Directory.Exists(Path.Combine(b.Root,"credentials")));
    }
    [Fact] public void MaliciousArchiveCannotWriteOutsideLibrary()
    {
        using var t=new Temp();var zip=Path.Combine(t.Root,"bad.zip");using(var z=ZipFile.Open(zip,ZipArchiveMode.Create))
        {
            var e=z.CreateEntry("library.json");using var w=new StreamWriter(e.Open());w.Write(JsonSerializer.Serialize(new{format=1,items=Array.Empty<object>(),files=new[]{new{sha256=new string('a',64),path="../escape.txt",size=3,mime="text/plain",name="escape.txt"}}}));
        }
        Assert.Throws<InvalidDataException>(()=>new LocalLibrary(t.Root).Import(zip));Assert.False(File.Exists(Path.Combine(t.Root,"escape.txt")));
    }
    [Fact] public void DecompressedBytesCannotExceedTheDeclaredArchiveLimit()
    {
        using var input=new MemoryStream(new byte[100000]);using var output=new MemoryStream();Assert.Throws<InvalidDataException>(()=>LocalLibrary.CopyLimited(input,output,16));Assert.True(output.Length<=16);Assert.True(input.Position<=17);
    }
    [Fact] public void FileHashMismatchNeverRegistersAResource()
    {
        using var t=new Temp();var file=Path.Combine(t.Root,"input");File.WriteAllText(file,"abc");var lib=new LocalLibrary(t.Root);
        Assert.Throws<InvalidDataException>(()=>lib.PutFile(file,"a.txt","text/plain",expectedHash:new string('0',64),expectedSize:3));Assert.Empty(lib.List().Items);
    }
    [Fact] public void VerifiedImportRepairsACorruptedImmutableDestination()
    {
        using var t = new Temp();
        var lib = new LocalLibrary(t.Root);
        var input = Path.Combine(t.Root, "valid.txt");
        File.WriteAllText(input, "good");
        var first = lib.PutFile(input, "original.txt", "text/plain");
        File.WriteAllText(lib.Resolve(first.Path), "evil");
        lib.PutFile(input, "original.txt", "text/plain", expectedHash: first.Sha256, expectedSize: 4);
        Assert.Equal("good", File.ReadAllText(lib.Resolve(first.Path)));
    }
    [Fact] public void CacheCleanupAndGenericFileMovesCannotDestroyTheLibrary()
    {
        using var t=new Temp();var data=Environment.GetEnvironmentVariable("DXB_DATA_DIR");var cache=Environment.GetEnvironmentVariable("DXB_CACHE_DIR");
        try{Environment.SetEnvironmentVariable("DXB_DATA_DIR",t.Root);Environment.SetEnvironmentVariable("DXB_CACHE_DIR",Path.Combine(t.Root,"cache"));var lib=new LocalLibrary(t.Root);var doc=lib.Save(null,"持久资料","不能随缓存清理");Directory.CreateDirectory(Path.Combine(t.Root,"cache","temp"));File.WriteAllText(Path.Combine(t.Root,"cache","temp","discard.txt"),"cache");DxCore.Storage.StorageMigrator.ClearCache();Assert.Equal("不能随缓存清理",new LocalLibrary(t.Root).Get(doc.Id).Item.Body);Assert.Throws<ArgumentException>(()=>DxCore.Files.FileMigrator.Preview(new(lib.Root,Path.Combine(t.Root,"elsewhere"),true,false)));}
        finally{Environment.SetEnvironmentVariable("DXB_DATA_DIR",data);Environment.SetEnvironmentVariable("DXB_CACHE_DIR",cache);}
    }
    [Fact] public void ReimportedArchiveKeepsLinksWithinItsOwnCopy()
    {
        using var t=new Temp();var lib=new LocalLibrary(t.Root);var child=lib.Save(null,"关联","内容");var parent=lib.Save(null,"入口",$"[关联](library-doc:{child.Id})");var zip=Path.Combine(t.Root,"copy.zip");lib.Export(zip);lib.Import(zip);
        var copy=lib.List().Items.Single(x=>x.Title=="入口"&&x.Id!=parent.Id);var linked=lib.List().Items.Single(x=>x.Title=="关联"&&x.Id!=child.Id);
        Assert.Contains("library-doc:"+linked.Id,copy.Body);Assert.Equal(copy.Body,File.ReadAllText(lib.Get(copy.Id).FilePath));Assert.Equal(4,lib.List().Items.Count);
    }
    [Fact] public void CodeExamplesAreNotTreatedAsResourceDependencies()
    {
        var body="```md\n![example](workbench-file:fake)\n```\n`[sample](library-file:fake)`\n[真实链接](library-doc:real)\n~~~\n[code](library-doc:example)\n~~~\n";
        Assert.Equal(new[]{"library-doc:real"},MarkdownReferences.Targets(body));
        Assert.Equal(body.Replace("library-doc:real","library-doc:changed"),MarkdownReferences.Rewrite(body,x=>x=="library-doc:real"?"library-doc:changed":throw new InvalidDataException()));
    }
    [Fact] public void LegacyV3ShardEditSurvivesAddingOptionalCloudSection()
    {
        using var t=new Temp();var old=Environment.GetEnvironmentVariable("DXB_DATA_DIR");Environment.SetEnvironmentVariable("DXB_DATA_DIR",t.Root);
        try
        {
            var cfg=ConfigSchema.Defaults();cfg["_schema_version"]=3;cfg.Remove("cloud");cfg.Remove("business");Directory.CreateDirectory(ConfigShards.Dir(t.Root));
            foreach(var section in ConfigSchema.All.Where(x=>x.Name!="cloud"&&x.Name!="business"))
            {
                var value=section.Name=="core"?new JsonObject(cfg.Where(kv=>ConfigSchema.Find(kv.Key) is null||kv.Key=="_schema_version").Select(kv=>new KeyValuePair<string,JsonNode?>(kv.Key,kv.Value?.DeepClone()))):cfg[section.Name]!.DeepClone();
                File.WriteAllText(ConfigShards.FileFor(section.Name,t.Root),value.ToJsonString());
            }
            File.WriteAllText(Store.ConfigPath(),cfg.ToJsonString());ConfigShards.RecordBaseline(Store.ConfigPath());
            var shop=JsonNode.Parse(File.ReadAllText(ConfigShards.FileFor("shop",t.Root)))!.AsObject();shop["batch_gap"]=37;File.WriteAllText(ConfigShards.FileFor("shop",t.Root),shop.ToJsonString());
            var loaded=Store.LoadConfig();Assert.Equal(37,loaded["shop"]!["batch_gap"]!.GetValue<int>());Assert.True(loaded["cloud"]!["local_only"]!.GetValue<bool>());
            Assert.Equal(ConfigSchema.Version,loaded["_schema_version"]!.GetValue<int>());
            ConfigStorage.Migrate(false);loaded["cloud"]!["base_url"]="https://test.example/api/workbench/v1/";Store.SaveConfig(loaded);ConfigStorage.Rollback(false);
            Assert.Equal("https://test.example/api/workbench/v1/",Store.LoadConfig()["cloud"]!["base_url"]!.GetValue<string>());
        }
        finally{Environment.SetEnvironmentVariable("DXB_DATA_DIR",old);}
    }
    [Fact] public void V4ConfigDisablesLegacySyncWithoutReusingItsAddress()
    {
        var config = ConfigSchema.Defaults();
        config["_schema_version"] = 4;
        config.Remove("business");
        config["cloud"]!["base_url"] = "https://legacy.example";
        config["cloud"]!["local_only"] = false;
        ConfigMigration.Upgrade(config, out _);
        Assert.True(config["cloud"]!["local_only"]!.GetValue<bool>());
        Assert.Equal("https://legacy.example", config["cloud"]!["base_url"]!.GetValue<string>());
        Assert.Equal("", config["business"]!["host"]!.GetValue<string>());
    }

    private sealed class Keys : IBusinessCredentialStore
    {
        private string _address = "";
        private string _key = "";
        public bool HasKey => _key.Length > 0;
        public string Read(string address) => address == _address ? _key : "";
        public void Save(string address, string key) { _address = address; _key = key; }
        public void Clear() { _address = ""; _key = ""; }
    }

    private sealed class NoTasks : ITaskRunner
    {
        public JsonObject Start(string name, Func<DxCore.Job, JsonNode?> fn) => throw new InvalidOperationException();
        public bool HasRunningExcept(string name) => false;
    }

    [Fact] public void BusinessConnectionIsIndependentOfLegacyCredentials()
    {
        using var t = new Temp();
        var config = new Config(t.Root);
        var legacy = config.Load();
        legacy["cloud"]!["base_url"] = "https://legacy.example";
        config.Save(legacy);
        var keys = new Keys();
        var module = new BusinessModule(config, new NoTasks(), keys);
        var first = new BusinessConnection("one.example", 3306, "testdb", "user", "verify");
        module.Configure(new(first.Host, first.Port, first.Database, first.Username, first.Tls, "test-password"));
        Assert.Equal("test-password", keys.Read(first.Identity));
        Assert.DoesNotContain("test-password", config.Load().ToJsonString());
        module.Configure(new("two.example", 3306, "testdb", "user", "verify"));
        Assert.False(keys.HasKey);
        Assert.Equal("https://legacy.example", config.Load()["cloud"]!["base_url"]!.GetValue<string>());
        Assert.Throws<ArgumentException>(() => (first with { Host = "https://test.example" }).Validate());
        Assert.Throws<ArgumentException>(() => (first with { Port = 0 }).Validate());
    }
}
