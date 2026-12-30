using System.Text.Json.Nodes;
using DxCore.Business;
using DxCore.Config;
using DxCore.Modules;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DxCore.Tests;

public sealed class BusinessSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dx-business-" + Guid.NewGuid().ToString("N"));
    private string PathFor(string name) => BusinessDatabase.PathFor(Path.Combine(_root, name));
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private BusinessModule Module(string name) => new(new Config(Path.Combine(_root, name)), new NoTasks(), new NoKeys());
    private sealed class Config(string root) : IConfigStore
    {
        private JsonObject _cfg = ConfigSchema.Defaults();
        public string AppDir => root;
        public JsonObject Load() => _cfg.DeepClone().AsObject();
        public void Save(JsonObject value) => _cfg = value.DeepClone().AsObject();
    }
    private sealed class NoTasks : ITaskRunner
    {
        public JsonObject Start(string name, Func<DxCore.Job, JsonNode?> fn) => throw new InvalidOperationException();
        public bool HasRunningExcept(string name) => false;
    }
    private sealed class NoKeys : IBusinessCredentialStore
    {
        public bool HasKey => false;
        public string Read(string address) => "";
        public void Save(string address, string key) => throw new InvalidOperationException();
        public void Clear() { }
    }
    private BusinessSyncResult Sync(string local, string remote)
    {
        using var a = BusinessDatabase.OpenLocal(PathFor(local));
        using var b = BusinessDatabase.OpenLocal(PathFor(remote));
        return BusinessSync.Run(a, b, new DxCore.Job("test", "business-sync"));
    }

    [Fact]
    public void OfflineProductsSynchronizeAcrossDevicesAndServerRevisions()
    {
        var a = Module("a");
        var b = Module("b");
        var initial = a.SaveProduct(new("P001", "商品"));
        Assert.Equal(initial, Module("a").ListProducts(new()).Items.Single());
        Assert.Equal(1, Sync("a", "remote").Uploaded);
        Assert.Equal(1, Sync("b", "remote").Downloaded);
        var saved = b.SaveProduct(new(initial.Code, "第二台电脑修改", false, initial.Id, initial.Revision));
        Assert.Equal(1, Sync("b", "remote").Uploaded);
        Assert.Equal(1, Sync("a", "remote").Downloaded);
        Assert.Equal(saved, a.ListProducts(new()).Items.Single());
        Assert.Equal(0, Sync("a", "remote").Uploaded);
        Assert.Equal(0, Sync("a", "remote").Downloaded);
    }

    [Fact]
    public void UnchangedSyncSkipsPerRowAcknowledgementWrites()
    {
        Module("a").SaveProduct(new("P001", "商品"));
        using var local = BusinessDatabase.OpenLocal(PathFor("a"));
        using var remote = BusinessDatabase.OpenLocal(PathFor("remote"));
        var first = BusinessSync.Run(local, remote, new DxCore.Job("test", "business-sync"));
        Assert.True(first.Ok);
        Assert.Equal(1, first.Uploaded);
        var before = TotalChanges(local);
        var second = BusinessSync.Run(local, remote, new DxCore.Job("test", "business-sync"));
        var changed = TotalChanges(local) - before;
        Assert.True(second.Ok);
        Assert.Equal(0, second.Uploaded);
        Assert.Equal(0, second.Downloaded);
        Assert.True(changed <= 2, $"未变更行仍写入了 {changed} 次同步状态");
    }

    private static long TotalChanges(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT total_changes()";
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public void ConcurrentOfflineEditsSkipConflictButStillUploadUnrelatedProduct()
    {
        var a = Module("a");
        var b = Module("b");
        var initial = a.SaveProduct(new("P001", "初始版本"));
        Sync("a", "remote");
        Sync("b", "remote");
        var left = a.SaveProduct(new(initial.Code, "本机修改", false, initial.Id, initial.Revision));
        var right = b.SaveProduct(new(initial.Code, "另一台修改", false, initial.Id, initial.Revision));
        Sync("b", "remote");
        var unrelated = a.SaveProduct(new("P002", "无关新商品"));
        var result = Sync("a", "remote");
        Assert.False(result.Ok);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal("本地和服务器均已修改", conflict.Reason);
        Assert.Equal(1, result.Uploaded);
        Assert.Equal(0, result.Downloaded);
        Assert.Equal(1, result.Pending);
        Assert.Equal(new[] { left, unrelated }, a.ListProducts(new()).Items.OrderBy(x => x.Code));
        Assert.Equal(new[] { right, unrelated }, Module("remote").ListProducts(new()).Items.OrderBy(x => x.Code));
        var retry = Sync("a", "remote");
        Assert.False(retry.Ok);
        Assert.Equal(0, retry.Uploaded);
        Assert.Equal(0, retry.Downloaded);
        Assert.Equal(1, retry.Pending);
        Assert.Equal(conflict.Reason, Assert.Single(retry.Conflicts).Reason);
    }

    [Fact]
    public void ConflictResolutionArchivesOtherVersionAndCanRetry()
    {
        var a = Module("a");
        var b = Module("b");
        var initial = a.SaveProduct(new("P001", "初始版本"));
        Sync("a", "remote");
        Sync("b", "remote");
        var local = a.SaveProduct(new(initial.Code, "本机版本", false, initial.Id, initial.Revision));
        var remote = b.SaveProduct(new(initial.Code, "服务器版本", false, initial.Id, initial.Revision));
        Sync("b", "remote");
        var conflict = Sync("a", "remote").Conflicts.Single();
        using (var left = BusinessDatabase.OpenLocal(PathFor("a")))
        using (var right = BusinessDatabase.OpenLocal(PathFor("remote")))
        {
            BusinessSync.Resolve(left, right, new(conflict.Entity, conflict.Id, conflict.LocalToken, conflict.RemoteToken, "local"), new DxCore.Job("test", "business-resolve"));
            using var command = BusinessDatabase.Command(left, null, "SELECT record_json FROM dxb_conflict_archive");
            Assert.Contains(remote.Revision, command.ExecuteScalar()!.ToString()!);
        }
        Assert.Equal(1, Sync("a", "remote").Uploaded);
        Assert.Equal(local, Module("remote").ListProducts(new()).Items.Single());
    }

    [Fact]
    public void DuplicateCodeConflictSkipsOnlyConflictedPairAndUploadsUnrelatedRow()
    {
        Module("a").SaveProduct(new("P001", "本地"));
        var unrelated = Module("a").SaveProduct(new("P002", "无关新商品"));
        Module("remote").SaveProduct(new("P001", "服务器"));
        var result = Sync("a", "remote");
        Assert.False(result.Ok);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal("dxb_products", conflict.Entity);
        Assert.Contains("业务编码 P001", conflict.Reason);
        Assert.Equal(1, result.Uploaded);
        Assert.Equal(0, result.Downloaded);
        Assert.Equal(1, result.Pending);
        Assert.Equal(new[] { "P001", "P002" }, Module("a").ListProducts(new()).Items.Select(x => x.Code).OrderBy(x => x));
        Assert.Equal(new[] { "P001", "P002" }, Module("remote").ListProducts(new()).Items.Select(x => x.Code).OrderBy(x => x));
        Assert.Equal("本地", Module("a").ListProducts(new()).Items.Single(x => x.Code == "P001").Name);
        Assert.Equal("服务器", Module("remote").ListProducts(new()).Items.Single(x => x.Code == "P001").Name);
        Assert.Equal(unrelated.Revision, Module("remote").ListProducts(new()).Items.Single(x => x.Code == "P002").Revision);
    }

    [Fact]
    public void DuplicateCodeConflictRetryIsIdempotent()
    {
        var localP001 = Module("a").SaveProduct(new("P001", "本地"));
        var unrelated = Module("a").SaveProduct(new("P002", "无关新商品"));
        var remoteP001 = Module("remote").SaveProduct(new("P001", "服务器"));
        var first = Sync("a", "remote");
        Assert.Equal(1, first.Uploaded);
        Assert.Single(first.Conflicts);
        var second = Sync("a", "remote");
        Assert.False(second.Ok);
        Assert.Equal(0, second.Uploaded);
        Assert.Equal(0, second.Downloaded);
        Assert.Equal(1, second.Pending);
        var conflict = Assert.Single(second.Conflicts);
        Assert.Equal("dxb_products", conflict.Entity);
        Assert.Contains("业务编码 P001", conflict.Reason);
        Assert.Equal(2, Module("a").ListProducts(new()).Total);
        Assert.Equal(2, Module("remote").ListProducts(new()).Total);
        Assert.Equal(localP001.Revision, Module("a").ListProducts(new()).Items.Single(x => x.Code == "P001").Revision);
        Assert.Equal(remoteP001.Revision, Module("remote").ListProducts(new()).Items.Single(x => x.Code == "P001").Revision);
        Assert.Equal(unrelated.Revision, Module("remote").ListProducts(new()).Items.Single(x => x.Code == "P002").Revision);
    }

    [Fact]
    public void DuplicateCodeConflictSkipsDependentSkuAndCostUntilConflictingCodeIsFixed()
    {
        var localProduct = Module("a").SaveProduct(new("P001", "本地"));
        var unrelated = Module("a").SaveProduct(new("P002", "无关新商品"));
        Module("remote").SaveProduct(new("P001", "服务器"));
        AddSkuAndCost(PathFor("a"), localProduct.Id, Guid.NewGuid().ToString(), "S001");
        var result = Sync("a", "remote");
        Assert.False(result.Ok);
        Assert.Equal(1, result.Uploaded);
        Assert.Equal(0, result.Downloaded);
        Assert.Equal(3, result.Pending);
        Assert.Equal(3, result.Conflicts.Count);
        Assert.Contains(result.Conflicts, c => c.Entity == "dxb_products" && c.Reason.Contains("业务编码 P001"));
        Assert.Contains(result.Conflicts, c => c.Entity == "dxb_skus" && c.Reason.Contains("关联的商品记录存在冲突"));
        Assert.Contains(result.Conflicts, c => c.Entity == "dxb_sku_costs" && c.Reason.Contains("关联的 SKU 记录存在冲突"));
        using (var remote = BusinessDatabase.OpenLocal(PathFor("remote")))
        {
            Assert.Empty(BusinessDatabase.ReadRows(remote, null, BusinessDatabase.Tables[2]));
            Assert.Empty(BusinessDatabase.ReadRows(remote, null, BusinessDatabase.Tables[3]));
        }
        var fixedLocal = Module("a").SaveProduct(new("P009", "本地", false, localProduct.Id, localProduct.Revision));
        var resolved = Sync("a", "remote");
        Assert.True(resolved.Ok);
        Assert.Equal(3, resolved.Uploaded);
        Assert.Equal(0, resolved.Pending);
        using (var remote = BusinessDatabase.OpenLocal(PathFor("remote")))
        {
            Assert.Single(BusinessDatabase.ReadRows(remote, null, BusinessDatabase.Tables[2]));
            Assert.Single(BusinessDatabase.ReadRows(remote, null, BusinessDatabase.Tables[3]));
        }
        Assert.Contains(Module("remote").ListProducts(new()).Items, p => p.Id == fixedLocal.Id && p.Code == "P009" && p.Name == "本地");
        Assert.Equal(unrelated.Revision, Module("remote").ListProducts(new()).Items.Single(x => x.Code == "P002").Revision);
    }

    private static void AddSkuAndCost(string localPath, string productId, string skuId, string skuCode)
    {
        using var db = BusinessDatabase.OpenLocal(localPath);
        using var tx = db.BeginTransaction();
        BusinessDatabase.Insert(db, tx, BusinessDatabase.Tables[2],
            new BusinessRow(skuId, Guid.NewGuid().ToString(), [productId, skuCode, "规格", "{}", 0]));
        BusinessDatabase.Insert(db, tx, BusinessDatabase.Tables[3],
            new BusinessRow(Guid.NewGuid().ToString(), Guid.NewGuid().ToString(),
                [skuId, null, "CNY", 12345678L, 1000000L, 2000000L, 0L, "2026-01-01T00:00:00Z", ""]));
        tx.Commit();
    }

    [Fact]
    public void RetryRecognizesAlreadyUploadedTokenAfterInterruptedAcknowledgement()
    {
        var initial = Module("a").SaveProduct(new("P1", "商品"));
        using (var local = BusinessDatabase.OpenLocal(PathFor("a")))
        using (var remote = BusinessDatabase.OpenLocal(PathFor("remote")))
        {
            var row = BusinessDatabase.ReadRows(local, null, BusinessDatabase.Tables[0])[initial.Id];
            using var tx = remote.BeginTransaction();
            BusinessDatabase.Insert(remote, tx, BusinessDatabase.Tables[0], row);
            tx.Commit();
        }
        Assert.True(Sync("a", "remote").Ok);
        Assert.Equal(0, Sync("a", "remote").Uploaded);
        Assert.Single(Module("remote").ListProducts(new()).Items);
    }

    [Fact]
    public void BoundLocalDatabaseCannotAccidentallySyncIntoAnotherInstance()
    {
        Module("a").SaveProduct(new("P1", "商品"));
        Sync("a", "remote");
        Assert.Throws<InvalidOperationException>(() => Sync("a", "other"));
        Assert.Single(Module("a").ListProducts(new()).Items);
        Assert.Empty(Module("other").ListProducts(new()).Items);
    }

    [Fact]
    public void LocalDataStructuresCanBeSavedIntoBusinessDatabaseAndSynced()
    {
        var root = Path.Combine(_root, "a");
        Directory.CreateDirectory(Path.Combine(root, "prompts"));
        File.WriteAllText(Path.Combine(root, "ui_theme.txt"), "dark");
        File.WriteAllText(Path.Combine(root, "ui_menu.json"), """{"items":[{"key":"workspace"}]}""");
        File.WriteAllText(Path.Combine(root, "prompts", "translate.json"), """{"id":"translate","name":"文本翻译"}""");
        var module = Module("a");
        var initial = module.LocalData();
        Assert.Contains(initial.Items, i => i.Key == "config" && i.Exists && !i.Saved && i.Sensitive);
        Assert.Contains(initial.Items, i => i.Key == "prompts" && i.Exists && i.CountText.Contains("1 个模板"));
        Assert.False(module.LocalData().Items.Single(i => i.Key == "theme").Saved);

        var result = module.SaveLocalData(new(null));
        Assert.True(result.Saved >= 3, result.Message);
        Assert.Equal(0, result.Failed);
        Assert.True(result.SkippedSensitive >= 1);
        var saved = module.LocalData();
        Assert.Contains(saved.Items, i => i.Key == "prompts" && i.Saved && i.UpToDate);
        Assert.Contains(saved.Items, i => i.Key == "theme" && i.Saved && i.UpToDate);
        Assert.Contains(saved.Items, i => i.Key == "menu" && i.Saved && i.UpToDate);
        Assert.DoesNotContain(saved.Items, i => i.Key == "config" && i.Saved);
        Assert.True(saved.Pending >= result.Saved);

        File.WriteAllText(Path.Combine(root, "prompts", "translate.json"), """{"id":"translate","name":"文本翻译新版"}""");
        Assert.False(module.LocalData().Items.Single(i => i.Key == "prompts").UpToDate);
        var updated = module.SaveLocalData(new("prompts"));
        Assert.Equal(1, updated.Saved);
        Assert.True(module.LocalData().Items.Single(i => i.Key == "prompts").UpToDate);

        Assert.Equal(1, module.SaveLocalData(new("config", true)).Saved);
        Assert.True(module.LocalData().Items.Single(i => i.Key == "config").Saved);
        var sync = Sync("a", "remote");
        Assert.True(sync.Ok);
        using var remote = BusinessDatabase.OpenLocal(PathFor("remote"));
        var rows = BusinessDatabase.ReadRows(remote, null, BusinessDatabase.Tables[^1]).Values.ToList();
        Assert.Contains(rows, r => (string?)r.Values[0] == "prompts" && ((string?)r.Values[2])!.Contains("文本翻译新版"));
        Assert.Contains(rows, r => (string?)r.Values[0] == "config");
        Assert.Equal(0, Sync("a", "remote").Pending);
    }

    [Fact]
    public void ExistingV1BusinessDatabaseGetsLocalDataTableWithoutVersionBump()
    {
        var path = PathFor("old");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var raw = new SqliteConnection($"Data Source={path}"))
        {
            raw.Open();
            using var command = raw.CreateCommand();
            command.CommandText = """
                CREATE TABLE dxb_metadata (meta_key VARCHAR(80) PRIMARY KEY, meta_value VARCHAR(255) NOT NULL);
                INSERT INTO dxb_metadata VALUES ('schema_version','1');
                INSERT INTO dxb_metadata VALUES ('instance','old-instance');
                """;
            command.ExecuteNonQuery();
        }
        using (var upgraded = BusinessDatabase.OpenLocal(path))
        {
            using var count = BusinessDatabase.Command(upgraded, null, "SELECT COUNT(*) FROM dxb_local_data");
            Assert.Equal(0, Convert.ToInt32(count.ExecuteScalar()));
            Assert.Equal("old-instance", BusinessDatabase.ReadMeta(upgraded, null, "instance"));
            Assert.Equal("1", BusinessDatabase.ReadMeta(upgraded, null, "schema_version"));
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void LocalRevisionsPreventLostEditsAndCostsKeepExactPrecision()
    {
        var products = Module("a");
        var initial = products.SaveProduct(new("P1", "商品"));
        products.SaveProduct(new("P1", "更新", false, initial.Id, initial.Revision));
        Assert.Throws<InvalidOperationException>(() => products.SaveProduct(new("P1", "冲突", false, initial.Id, initial.Revision)));
        using var db = BusinessDatabase.OpenLocal(PathFor("a"));
        using var tx = db.BeginTransaction();
        var sku = Guid.NewGuid().ToString();
        BusinessDatabase.Insert(db, tx, BusinessDatabase.Tables[2], new(sku, Guid.NewGuid().ToString(), [initial.Id, "SKU1", "规格", "{}", 0]));
        BusinessDatabase.Insert(db, tx, BusinessDatabase.Tables[3], new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), [sku, null, "CNY", 12345678L, 1000000L, 2000000L, 0L, "2026-01-01T00:00:00Z", ""]));
        tx.Commit();
        Assert.Equal(3, Sync("a", "remote").Uploaded);
        using var remote = BusinessDatabase.OpenLocal(PathFor("remote"));
        var costs = BusinessDatabase.ReadRows(remote, null, BusinessDatabase.Tables[3]).Values.Single();
        Assert.Equal(12345678L, (long)costs.Values[3]!);
    }
}
