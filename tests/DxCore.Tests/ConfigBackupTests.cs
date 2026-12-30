using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DxCore.Business;
using DxCore.Market;
using System.Text.Json;
using DxCore.Modules;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DxCore.Tests;

public sealed class ConfigBackupTests : IDisposable
{
    private const string Password = "portable-test-backup-passphrase";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dx-config-backup-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldData = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
    private readonly string? _oldCache = Environment.GetEnvironmentVariable("DXB_CACHE_DIR");

    private StoreConfig Device(string name)
    {
        var dir = Path.Combine(_root, name);
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", dir);
        Environment.SetEnvironmentVariable("DXB_CACHE_DIR", dir + "-cache");
        Directory.CreateDirectory(dir);
        return new StoreConfig();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", _oldData);
        Environment.SetEnvironmentVariable("DXB_CACHE_DIR", _oldCache);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private SqliteConnection Remote()
    {
        Directory.CreateDirectory(_root);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root, "remote.db"), Pooling = false, ForeignKeys = true
        }.ConnectionString);
        db.Open();
        return db;
    }

    private static DxCore.Job Job() => new("backup-test", "business-config-test");

    [Fact]
    public void EncryptedPluginTransferRestoresDisabledWithIndependentRecords()
    {
        var source=Device("workbench-one");
        var market=new MarketStore(source.AppDir,"");
        using var stream=typeof(DxWorkbench.App.Services.PluginDevSkill).Assembly.GetManifestResourceStream("template.profit.json")!;
        var json=new StreamReader(stream).ReadToEnd();
        var draft=market.Inspect(new(json));
        market.Import(new(json,draft.Digest), Job());
        var id="local:"+draft.Package.Id;
        var digest=draft.Package.Digest();
        var input=JsonSerializer.Serialize(draft.Package.Form!.Fields.ToDictionary(x=>x.Key,x=>x.Value));
        var rows=market.Records(new(id,digest,"save",input),Job());
        Assert.Contains("25.00%",rows.Rows.Single().Lines.Last());
        File.WriteAllText(Path.Combine(source.AppDir,"ui_tools.json"),JsonSerializer.Serialize(new {Cards=new[]{id},Pins=new[]{id},DefaultOpen=id}));
        var (entry,payload)=new ConfigBackupService(source,market).Capture(Password,true,true,true);
        var dest=Device("workbench-two");
        var target=new MarketStore(dest.AppDir,"");
        var service=new ConfigBackupService(dest,target);
        Assert.Contains(service.Preview(entry,payload,Password,false,true,true,true).Warnings,x=>x.Contains("1 个个人插件"));
        Assert.DoesNotContain(target.List().Items,i=>i.Package.Id==id);
        service.Restore(entry,payload,Password,false,Job(),true,true,true);
        var restoredLayout=File.ReadAllText(Path.Combine(dest.AppDir,"ui_tools.json"));
        Assert.Contains(id,restoredLayout);
        Assert.Equal(id,JsonDocument.Parse(restoredLayout).RootElement.GetProperty("DefaultOpen").GetString());
        Assert.False(target.List().Items.Single(i=>i.Package.Id==id).Enabled);
        Assert.Throws<ArgumentException>(()=>target.Records(new(id,digest,"list"),Job()));
        var req=new MarketRequest(id,"enable","");
        target.Apply(req with {Digest=target.Plan(req).Digest},Job());
        Assert.Equal(input,target.Records(new(id,digest,"list"),Job()).Rows.Single().Input);
        Assert.Empty(target.Records(new(id,digest,"clear"),Job()).Rows);
        Assert.Single(market.Records(new(id,digest,"list"),Job()).Rows);
    }

    [Fact]
    public void LegacyLayoutBackupKeepsLocalDefaultOpen()
    {
        var source=Device("legacy-layout-source");
        var market=new MarketStore(source.AppDir,"");
        File.WriteAllText(Path.Combine(source.AppDir,"ui_tools.json"),JsonSerializer.Serialize(new {Cards=Array.Empty<string>(),Pins=Array.Empty<string>()}));
        var (entry,payload)=new ConfigBackupService(source,market).Capture(Password,false,true,false);
        var dest=Device("legacy-layout-dest");
        Directory.CreateDirectory(dest.AppDir);
        File.WriteAllText(Path.Combine(dest.AppDir,"ui_tools.json"),JsonSerializer.Serialize(new
        {
            Cards=new[]{"mytools.old"},Pins=Array.Empty<string>(),DefaultOpen="mytools.old"
        }));
        var service=new ConfigBackupService(dest,new MarketStore(dest.AppDir,""));
        service.Restore(entry,payload,Password,false,Job(),false,true,false);
        var restored=JsonDocument.Parse(File.ReadAllText(Path.Combine(dest.AppDir,"ui_tools.json"))).RootElement;
        Assert.Equal("mytools.old",restored.GetProperty("DefaultOpen").GetString());
        Assert.Contains("mytools.old",restored.GetProperty("Cards").EnumerateArray().Select(x=>x.GetString()));
    }

    [Fact]
    public void RestoreRecordsIntoExistingPersonalPluginWithoutOverwritingLocalData()
    {
        var source=Device("records-source");
        var sourceMarket=new MarketStore(source.AppDir,"");
        using var stream=typeof(DxWorkbench.App.Services.PluginDevSkill).Assembly.GetManifestResourceStream("template.profit.json")!;
        var json=new StreamReader(stream).ReadToEnd();
        var draft=sourceMarket.Inspect(new(json));
        sourceMarket.Import(new(json,draft.Digest),Job());
        var id="local:"+draft.Package.Id;
        var digest=draft.Package.Digest();
        var input=JsonSerializer.Serialize(draft.Package.Form!.Fields.ToDictionary(x=>x.Key,x=>x.Value));
        sourceMarket.Records(new(id,digest,"save",input),Job());
        sourceMarket.Records(new(id,digest,"defaults",input),Job());
        var (entry,payload)=new ConfigBackupService(source,sourceMarket).Capture(Password,true,false,true);

        var dest=Device("records-dest");
        var destMarket=new MarketStore(dest.AppDir,"");
        destMarket.Import(new(json,draft.Digest),Job());
        var service=new ConfigBackupService(dest,destMarket);
        var preview=service.Preview(entry,payload,Password,false,true,false,true);
        Assert.Equal(0,preview.PluginAdded);
        Assert.Equal(1,preview.PluginSkipped);
        Assert.Equal(0,preview.PluginConflicts);
        Assert.Equal(2,preview.RecordAdded);
        Assert.Equal(0,preview.RecordSkipped);
        Assert.Equal(0,preview.RecordConflicts);
        Assert.Contains("记录与预设新增 2 条",preview.Warnings[0]);

        service.Restore(entry,payload,Password,false,Job(),true,false,true);
        var restored=destMarket.Records(new(id,digest,"list"),Job());
        Assert.Single(restored.Rows);
        Assert.Single(restored.Defaults!);
        Assert.Equal(input,restored.Rows[0].Input);

        // 再恢复一次：完全相同的记录与预设跳过，不重写，也不会清掉本机已有数据。
        var again=service.Preview(entry,payload,Password,false,true,false,true);
        Assert.Equal(0,again.RecordAdded);
        Assert.Equal(2,again.RecordSkipped);
        Assert.Equal(0,again.RecordConflicts);
    }

    [Fact]
    public void InstallingPluginsAndRestoringRecordsCanBeChosenSeparately()
    {
        var source=Device("split-source");
        var sourceMarket=new MarketStore(source.AppDir,"");
        using var stream=typeof(DxWorkbench.App.Services.PluginDevSkill).Assembly.GetManifestResourceStream("template.profit.json")!;
        var json=new StreamReader(stream).ReadToEnd();
        var draft=sourceMarket.Inspect(new(json));
        sourceMarket.Import(new(json,draft.Digest),Job());
        var id="local:"+draft.Package.Id;
        var digest=draft.Package.Digest();
        var input=JsonSerializer.Serialize(draft.Package.Form!.Fields.ToDictionary(x=>x.Key,x=>x.Value));
        sourceMarket.Records(new(id,digest,"save",input),Job());
        var (entry,payload)=new ConfigBackupService(source,sourceMarket).Capture(Password,true,false,true);

        var dest=Device("split-dest");
        var destMarket=new MarketStore(dest.AppDir,"");
        var service=new ConfigBackupService(dest,destMarket);
        var withoutPlugin=service.Preview(entry,payload,Password,false,false,false,true);
        Assert.Equal(1,withoutPlugin.PluginSkipped);
        Assert.Equal(0,withoutPlugin.PluginAdded);
        Assert.Equal(1,withoutPlugin.RecordSkipped);
        Assert.Equal(0,withoutPlugin.RecordAdded);
        service.Restore(entry,payload,Password,false,Job(),false,false,true);
        Assert.DoesNotContain(destMarket.List().Items,i=>i.Package.Id==id);

        destMarket.Import(new(json,draft.Digest),Job());
        service.Restore(entry,payload,Password,false,Job(),false,false,true);
        Assert.Single(destMarket.Records(new(id,digest,"list"),Job()).Rows);
    }

    [Fact]
    public void CompleteSettingsAndCredentialsRestoreUnderDestinationEncryption()
    {
        var source = Device("source");
        var cfg = source.Load();
        cfg["accounts"] = new JsonArray(new JsonObject
        {
            ["username"] = "source-account",
            ["password"] = Store.Encrypt("checkin-secret"),
            ["enabled"] = true
        });
        cfg["shop"]!["username"] = "shop-user";
        cfg["shop"]!["password"] = Store.Encrypt("shop-secret");
        cfg["shop"]!["keywords"] = new JsonArray("商品关键词");
        cfg["ai"]!["key"] = Store.Encrypt("ai-secret");
        cfg["update"]!["token"] = Store.Encrypt("update-secret");
        cfg["release"] = new JsonObject { ["github_token"] = Store.Encrypt("github-secret"), ["gitee_token"] = Store.Encrypt("gitee-secret") };
        cfg["xiumi"]!["portalPassword"] = Store.Encrypt("portal-secret");
        cfg["xiumi"]!["accounts"] = new JsonArray(new JsonObject
        {
            ["label"] = "秀米主号",
            ["username"] = "xiumi-user",
            ["enabled"] = true,
            ["password"] = Store.Encrypt("xiumi-secret"),
        });
        cfg["xiumi"]!["portalAccounts"] = new JsonArray(
            new JsonObject
            {
                ["label"] = "中文站",
                ["portal"] = "zh.webportal.top",
                ["username"] = "portal-zh",
                ["password"] = Store.Encrypt("portal-zh-secret"),
                ["enabled"] = true,
                ["lang"] = "zh",
                ["account"] = "中文公众号",
                ["category"] = "2026年活动",
            },
            new JsonObject
            {
                ["label"] = "英文站",
                ["portal"] = "en.webportal.top",
                ["username"] = "portal-en",
                ["password"] = Store.Encrypt("portal-en-secret"),
                ["enabled"] = true,
                ["lang"] = "en",
                ["account"] = "英文公众号",
                ["category"] = "Eventin 2026",
            });
        cfg["business"]!["host"] = "source-database.example";
        cfg["future_config"] = new JsonObject { ["preserved"] = true, ["large"] = new string('x', ConfigBackupStore.ChunkSize * 2) };
        source.Save(cfg);
        File.WriteAllText(Path.Combine(source.AppDir, "ui_theme.txt"), "dark");
        Directory.CreateDirectory(Path.Combine(source.AppDir, "prompts"));
        File.WriteAllText(Path.Combine(source.AppDir, "prompts", "custom.json"), "{\"id\":\"custom\",\"prompt\":\"测试提示词\"}");

        var (entry, payload) = new ConfigBackupService(source).Capture(Password);
        Assert.True(payload.Length > ConfigBackupStore.ChunkSize);
        Assert.DoesNotContain("checkin-secret", Encoding.UTF8.GetString(payload));
        Assert.DoesNotContain("source-account", Encoding.UTF8.GetString(payload));
        Assert.DoesNotContain("xiumi-secret", Encoding.UTF8.GetString(payload));
        Assert.DoesNotContain("portal-secret", Encoding.UTF8.GetString(payload));
        Assert.DoesNotContain("portal-zh-secret", Encoding.UTF8.GetString(payload));
        Assert.DoesNotContain("portal-en-secret", Encoding.UTF8.GetString(payload));
        using var remote = Remote();
        Assert.Empty(ConfigBackupStore.List(remote, new()).Items);
        ConfigBackupStore.Upload(remote, entry, payload, Job());
        Assert.Equal(entry, ConfigBackupStore.List(remote, new()).Items.Single());
        var downloaded = ConfigBackupStore.Download(remote, entry.Id, Job());
        Assert.Equal(payload, downloaded.Payload);
        var target = Device("target");
        var existing = target.Load();
        existing["business"]!["host"] = "destination-database.example";
        existing["business"]!["port"] = 3307;
        existing["ai"]!["balance_text"] = "local balance";
        target.Save(existing);
        File.WriteAllText(Path.Combine(target.AppDir, "ui_theme.txt"), "light");
        Directory.CreateDirectory(Path.Combine(target.AppDir, "prompts"));
        File.WriteAllText(Path.Combine(target.AppDir, "prompts", "custom.json"), "{\"id\":\"previous\"}");

        var service = new ConfigBackupService(target);
        var preview = service.Preview(entry, downloaded.Payload, Password, false);
        Assert.Equal(1, preview.Accounts);
        Assert.Equal(1, preview.PromptFiles);
        Assert.Equal("light", File.ReadAllText(Path.Combine(target.AppDir, "ui_theme.txt")));
        Assert.Throws<InvalidDataException>(() => service.Restore(entry, downloaded.Payload, "incorrect-password", false, Job()));
        Assert.Equal("destination-database.example", target.Load()["business"]!["host"]!.GetValue<string>());
        var backup = service.Restore(entry, downloaded.Payload, Password, false, Job());
        var restored = target.Load();
        Assert.Equal("source-account", restored["accounts"]![0]!["username"]!.GetValue<string>());
        Assert.Equal("checkin-secret", Store.Decrypt(restored["accounts"]![0]!["password"]!.GetValue<string>()));
        Assert.Equal("shop-secret", Store.Decrypt(restored["shop"]!["password"]!.GetValue<string>()));
        Assert.Equal("ai-secret", Store.Decrypt(restored["ai"]!["key"]!.GetValue<string>()));
        Assert.Equal("update-secret", Store.Decrypt(restored["update"]!["token"]!.GetValue<string>()));
        Assert.Equal("github-secret", Store.Decrypt(restored["release"]!["github_token"]!.GetValue<string>()));
        Assert.Equal("gitee-secret", Store.Decrypt(restored["release"]!["gitee_token"]!.GetValue<string>()));
        Assert.Equal("portal-secret", Store.Decrypt(restored["xiumi"]!["portalPassword"]!.GetValue<string>()));
        Assert.Equal("xiumi-secret", Store.Decrypt(restored["xiumi"]!["accounts"]![0]!["password"]!.GetValue<string>()));
        var restoredPortalAccounts = restored["xiumi"]!["portalAccounts"]!.AsArray();
        Assert.Equal(2, restoredPortalAccounts.Count);
        Assert.Equal("portal-zh-secret", Store.Decrypt(restoredPortalAccounts[0]!["password"]!.GetValue<string>()));
        Assert.Equal("portal-en-secret", Store.Decrypt(restoredPortalAccounts[1]!["password"]!.GetValue<string>()));
        Assert.Equal("Eventin 2026", restoredPortalAccounts[1]!["category"]!.GetValue<string>());
        Assert.Equal("destination-database.example", restored["business"]!["host"]!.GetValue<string>());
        Assert.Equal(3307, restored["business"]!["port"]!.GetValue<int>());
        Assert.Equal("local balance", restored["ai"]!["balance_text"]!.GetValue<string>());
        Assert.True(restored["future_config"]!["preserved"]!.GetValue<bool>());
        Assert.Equal("dark", File.ReadAllText(Path.Combine(target.AppDir, "ui_theme.txt")));
        Assert.Contains("测试提示词", File.ReadAllText(Path.Combine(target.AppDir, "prompts", "custom.json")));
        Assert.Equal("light", File.ReadAllText(Path.Combine(backup, "ui_theme.txt")));
        Assert.Contains("previous", File.ReadAllText(Path.Combine(backup, "prompts", "custom.json")));
        Assert.True(File.Exists(Path.Combine(backup, "config.json")));
    }

    [Fact]
    public void SnapshotsAreAuthenticatedAndNeverOverwriteHistory()
    {
        var entry = new ConfigBackupEntry(Guid.NewGuid().ToString(), "2026-12-19T12:00:00.000Z", "test", "macOS", "1.9.60", 0);
        var plain = Encoding.UTF8.GetBytes("private-config");
        var cipher = ConfigBackupCrypto.Seal(plain, Password, entry);
        entry = entry with { Bytes = cipher.Length };
        Assert.Equal(plain, ConfigBackupCrypto.Open(cipher, Password, entry));
        Assert.NotEqual(cipher, ConfigBackupCrypto.Seal(plain, Password, entry));
        Assert.Throws<InvalidDataException>(() => ConfigBackupCrypto.Open(cipher, Password, entry with { Device = "changed" }));
        var tampered = cipher.ToArray();
        tampered[^1] ^= 0x80;
        Assert.Throws<InvalidDataException>(() => ConfigBackupCrypto.Open(tampered, Password, entry));
        using var db = Remote();
        ConfigBackupStore.Upload(db, entry, cipher, Job());
        var second = entry with { Id = Guid.NewGuid().ToString(), CreatedAt = "2026-12-19T13:00:00.000Z" };
        var secondPayload = ConfigBackupCrypto.Seal(plain, Password, second);
        ConfigBackupStore.Upload(db, second with { Bytes = secondPayload.Length }, secondPayload, Job());
        var page = ConfigBackupStore.List(db, new(0, 1));
        Assert.Equal(2, page.Total);
        Assert.Equal(second.Id, page.Items.Single().Id);
        Assert.Equal(entry.Id, ConfigBackupStore.List(db, new(1, 1)).Items.Single().Id);
    }

    [Fact]
    public void CancelledUploadAndMissingPartCannotProduceAValidBackup()
    {
        var entry = new ConfigBackupEntry(Guid.NewGuid().ToString(), "2026-12-19T12:00:00.000Z", "test", "macOS", "1.9.60", 0);
        var cipher = ConfigBackupCrypto.Seal(new byte[ConfigBackupStore.ChunkSize + 10], Password, entry);
        entry = entry with { Bytes = cipher.Length };
        using var db = Remote();
        var cancelled = Job();
        cancelled.Cancel();
        Assert.Throws<DxCore.JobCancelledException>(() => ConfigBackupStore.Upload(db, entry, cipher, cancelled));
        Assert.Empty(ConfigBackupStore.List(db, new()).Items);
        ConfigBackupStore.Upload(db, entry, cipher, Job());
        BusinessDatabase.Execute(db, null, "DELETE FROM dxb_config_backup_parts WHERE backup_id=@p0 AND part_no=1", entry.Id);
        Assert.Throws<InvalidDataException>(() => ConfigBackupStore.Download(db, entry.Id, Job()));
    }

    [Fact]
    public void BackupRejectsUnreadableCredentialInsteadOfLosingIt()
    {
        var source = Device("invalid");
        var cfg = source.Load();
        cfg["ai"]!["key"] = "broken-ciphertext";
        source.Save(cfg);
        Assert.Throws<InvalidDataException>(() => new ConfigBackupService(source).Capture(Password));
    }
}
