using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Checkin;
using DxCore.Modules;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace DxCore.Business;

public sealed record BusinessSettings(
    string Host, int Port, string Database, string Username, string Tls, bool PasswordSet,
    string LocalPath, string BoundInstance, string LastSync, int LocalRecords, int Pending, int LocalDatasets = 0);
public sealed record BusinessConfigureRequest(string Host, int Port, string Database, string Username, string Tls, string? Password = null);
public sealed record BusinessConnectionResult(bool Ok, string Message, bool Initialized, string InstanceId);
public sealed record BusinessProduct(string Id, string Code, string Name, bool Archived, string Revision);
public sealed record BusinessProductList(IReadOnlyList<BusinessProduct> Items, int Total);
public sealed record BusinessProductListRequest(string? Query = null, int Offset = 0, int Limit = 50);
public sealed record BusinessSaveProductRequest(string Code, string Name, bool Archived = false, string? Id = null, string? ExpectedRevision = null);

public sealed record ToolAddProduct(string Id,string Digest,string Code,string Name);
public sealed record ToolLookup(string Id,string Digest,string Code,bool IncludeCost=false);
public sealed record ToolProduct(string Product,string Sku,string? Currency,decimal? Cost,decimal? Shipping,decimal? Packing);

public sealed class BusinessModule : IDxModule, DxCore.Plugins.IBusinessCapability
{
    private readonly IConfigStore _config;
    private readonly ITaskRunner _tasks;
    private readonly IBusinessCredentialStore _credentials;
    private readonly object _gate = new();
    private bool _syncActive;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public BusinessModule(IConfigStore config, ITaskRunner tasks)
        : this(config, tasks, new BusinessCredentialStore(config.AppDir)) { }

    internal BusinessModule(IConfigStore config, ITaskRunner tasks, IBusinessCredentialStore credentials)
    {
        _config = config;
        _tasks = tasks;
        _credentials = credentials;
    }

    public string Name => "business";
    private string LocalPath => BusinessDatabase.PathFor(_config.AppDir);

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, BusinessSettings>("business.get", _ => Settings());
        map.Handle<BusinessConfigureRequest, BusinessSettings>("business.configure", Configure);
        map.Handle<EmptyRequest, BusinessSettings>("business.disconnect", _ => Disconnect());
        map.Handle<EmptyRequest, BusinessSettings>("business.detach", _ => Detach());
        map.HandleJob<EmptyRequest>("business.test", _ => StartTest());
        map.HandleJob<EmptyRequest>("business.sync", _ => StartSync());
        map.HandleJob<BusinessResolveConflictRequest>("business.resolveConflict", StartResolve);
        map.HandleJob<ConfigBackupListRequest>("business.configBackups", StartListConfigBackups);
        map.HandleJob<ConfigBackupUploadRequest>("business.backupConfig", StartBackupConfig);
        map.HandleJob<ConfigBackupRestoreRequest>("business.previewConfigBackup", StartPreviewConfig);
        map.HandleJob<ConfigBackupRestoreRequest>("business.restoreConfig", StartRestoreConfig);
        map.Handle<ToolAddProduct,BusinessProduct>("business.addForTool",request=>
        {
            Market.MarketStore.Current.CheckForm(request.Id,request.Digest,false,true);
            return SaveProduct(new(request.Code,request.Name));
        });
        map.Handle<ToolLookup,ToolProduct>("business.lookupForTool",LookupForTool);
        map.Handle<BusinessProductListRequest, BusinessProductList>("business.products", ListProducts);
        map.Handle<BusinessSaveProductRequest, BusinessProduct>("business.saveProduct", SaveProduct);
        map.Handle<EmptyRequest, BusinessLocalDataList>("business.localData", _ => LocalData());
        map.Handle<BusinessLocalDataSaveRequest, BusinessLocalDataSaveResult>("business.saveLocalData", SaveLocalData);
    }

    private BusinessConnection Connection()
    {
        var section = _config.Load()["business"]?.AsObject() ?? new JsonObject();
        return new BusinessConnection(
            section["host"]?.GetValue<string>() ?? "",
            section["port"]?.GetValue<int>() ?? 3306,
            section["database"]?.GetValue<string>() ?? "",
            section["username"]?.GetValue<string>() ?? "",
            section["tls"]?.GetValue<string>() ?? "verify");
    }

    private BusinessSettings Settings()
    {
        var config = Connection();
        using var db = BusinessDatabase.OpenLocal(LocalPath);
        using var tx = db.BeginTransaction();
        var count = 0;
        var localDatasets = 0;
        var pending = 0;
        foreach (var table in BusinessDatabase.Tables)
        {
            using var c = BusinessDatabase.Command(db, tx, $"SELECT COUNT(*) FROM {table.Name}");
            var rows = Convert.ToInt32(c.ExecuteScalar());
            if (table.Name == "dxb_local_data") localDatasets += rows;
            else count += rows;
            using var p = BusinessDatabase.Command(db, tx, $"""
                SELECT COUNT(*) FROM {table.Name} t LEFT JOIN dxb_sync_state s ON s.entity=@p0 AND s.record_id=t.id
                WHERE s.base_token IS NULL OR s.base_token<>t.change_token
                """, table.Name);
            pending += Convert.ToInt32(p.ExecuteScalar());
        }
        return new(config.Host, config.Port, config.Database, config.Username, config.Tls, _credentials.HasKey,
            LocalPath, BusinessDatabase.ReadMeta(db, tx, "remote_instance") ?? "", BusinessDatabase.ReadMeta(db, tx, "last_sync") ?? "",
            count, pending, localDatasets);
    }

    internal BusinessLocalDataList LocalData()
    {
        lock (_gate)
        {
            CheckIdle();
            using var db = BusinessDatabase.OpenLocal(LocalPath);
            return LocalDataStore.List(_config, db);
        }
    }

    internal BusinessLocalDataSaveResult SaveLocalData(BusinessLocalDataSaveRequest request)
    {
        lock (_gate)
        {
            CheckIdle();
            using var db = BusinessDatabase.OpenLocal(LocalPath);
            return LocalDataStore.Save(_config, db, request.Key, request.AllowSensitive == true);
        }
    }

    internal BusinessSettings Configure(BusinessConfigureRequest request)
    {
        var connection = new BusinessConnection(request.Host, request.Port, request.Database, request.Username, request.Tls).Validate();
        if (!connection.Configured) throw new ArgumentException("请填写服务器、数据库名称和账号");
        lock (_gate)
        {
            CheckIdle();
            var before = Connection();
            if (request.Password is not null)
                _credentials.Save(connection.Identity, request.Password);
            else if (connection.Identity != before.Identity)
                _credentials.Clear();

            _config.Update(cfg => cfg["business"] = new JsonObject
            {
                ["host"] = connection.Host, ["port"] = connection.Port,
                ["database"] = connection.Database, ["username"] = connection.Username, ["tls"] = connection.Tls
            });
            return Settings();
        }
    }

    private BusinessSettings Disconnect()
    {
        lock (_gate)
        {
            CheckIdle();
            _credentials.Clear();
            _config.Update(cfg => cfg["business"] = DxCore.Config.ConfigSchema.Find("business")!.Defaults.DeepClone());
            return Settings();
        }
    }

    private BusinessSettings Detach()
    {
        lock (_gate)
        {
            CheckIdle();
            using var db = BusinessDatabase.OpenLocal(LocalPath);
            using var tx = db.BeginTransaction();
            BusinessDatabase.Execute(db, tx, "DELETE FROM dxb_sync_state");
            BusinessDatabase.WriteMeta(db, tx, "remote_instance", "");
            BusinessDatabase.WriteMeta(db, tx, "last_sync", "");
            tx.Commit();
            return Settings();
        }
    }

    private void CheckIdle()
    {
        if (_syncActive) throw RpcException.Busy("业务数据库操作正在执行");
    }

    private (BusinessConnection Connection, string Password) Remote()
    {
        var connection = Connection().Validate();
        if (!connection.Configured || !_credentials.HasKey)
            throw new InvalidOperationException("请先保存远程数据库连接与密码");
        var password = _credentials.Read(connection.Identity);
        if (password.Length == 0) throw new InvalidOperationException("请重新填写当前数据库密码");
        return (connection, password);
    }

    private JsonObject StartTest() => StartRemote("business-test", (_, remote) =>
    {
        var schema = BusinessDatabase.VersionIfInitialized(remote);
        if (schema is not null && schema != BusinessDatabase.SchemaVersion.ToString())
            throw new InvalidDataException("远程业务数据库结构版本不兼容");
        var instance = schema is null ? "" : BusinessDatabase.ReadMeta(remote, null, "instance") ?? "";
        return JsonSerializer.SerializeToNode(new BusinessConnectionResult(true,
            schema is null ? "数据库连接成功，首次同步时会初始化工作台数据表" : "数据库连接成功，已初始化业务数据表",
            schema is not null, instance), Json)!;
    });

    private JsonObject StartSync() => StartRemote("business-sync", (job, remote) =>
    {
        job.Status("同步业务数据");
        using var local = BusinessDatabase.OpenLocal(LocalPath);
        var result = BusinessSync.Run(local, remote, job);
        return JsonSerializer.SerializeToNode(result, Json)!;
    });

    private JsonObject StartResolve(BusinessResolveConflictRequest request) => StartRemote("business-resolve", (job, remote) =>
    {
        using var local = BusinessDatabase.OpenLocal(LocalPath);
        var message = BusinessSync.Resolve(local, remote, request, job);
        return new JsonObject { ["ok"] = true, ["message"] = message };
    });

    private JsonObject StartListConfigBackups(ConfigBackupListRequest request) => StartRemote("business-config-list", (_, remote) =>
        JsonSerializer.SerializeToNode(ConfigBackupStore.List(remote, request), Json)!);

    private JsonObject StartBackupConfig(ConfigBackupUploadRequest request) => StartRemote("business-config-upload", (job, remote) =>
    {
        job.Status("准备配置并加密");
        var (entry, payload) = new ConfigBackupService(_config).Capture(request.Password,request.Plugins,request.Layout,request.Records);
        job.Check();
        ConfigBackupStore.Upload(remote, entry, payload, job);
        return JsonSerializer.SerializeToNode(entry, Json)!;
    });

    private JsonObject StartPreviewConfig(ConfigBackupRestoreRequest request) => StartRemote("business-config-preview", (job, remote) =>
    {
        var (entry, payload) = ConfigBackupStore.Download(remote, request.Id, job);
        job.Check();
        var preview = new ConfigBackupService(_config).Preview(entry, payload, request.Password, request.FixPaths,request.Plugins,request.Layout,request.Records);
        return JsonSerializer.SerializeToNode(preview, Json)!;
    });

    private JsonObject StartRestoreConfig(ConfigBackupRestoreRequest request) => StartRemote("business-config-restore", (job, remote) =>
    {
        var (entry, payload) = ConfigBackupStore.Download(remote, request.Id, job);
        if (_tasks.HasRunningExcept("business-config-restore"))
            throw RpcException.Busy("请等待其他任务结束后再恢复配置");
        var backup = new ConfigBackupService(_config).Restore(entry, payload, request.Password, request.FixPaths, job,request.Plugins,request.Layout,request.Records);
        ModuleHost.All.OfType<IPromptReload>().FirstOrDefault()?.ReloadPrompts();
        var (ok, message) = Scheduler.CreateTask(_config.Load());
        Store.Log("已从数据库恢复配置，旧配置已备份");
        RpcHost.Emit("config.changed", new JsonObject { ["reason"] = "database_restore" });
        return JsonSerializer.SerializeToNode(new ConfigBackupRestoreResult(true, "配置恢复成功", backup, ok, message), Json)!;
    });

    private JsonObject StartRemote(string name, Func<Job, DbConnection, JsonNode> action)
    {
        lock (_gate)
        {
            CheckIdle();
            var (connection, password) = Remote();
            _syncActive = true;
            try
            {
                return _tasks.Start(name, job =>
                {
                    try
                    {
                        job.Check();
                        job.Status("连接数据库");
                        using var remote = connection.Open(password);
                        job.Check();
                        return action(job, remote);
                    }
                    catch (MySqlException e)
                    {
                        var reason = e.Number switch
                        {
                            1044 or 1142 or 1143 => "数据库账号权限不足",
                            1130 => "数据库未授权当前客户端来源 IP，请在 MySQL 中配置账号的访问权限",
                            1045 => "数据库账号或密码错误",
                            1049 => "找不到指定数据库",
                            1062 => "业务编码或标识重复",
                            1205 or 1213 => "数据库正忙，请重新同步",
                            1451 or 1452 => "业务记录关联约束不满足",
                            _ => "请检查服务器地址、端口、TLS 和网络连接"
                        };
                        throw new InvalidOperationException($"MySQL 操作失败（{e.Number}）：{reason}");
                    }
                    catch (DbException e)
                    {
                        throw new InvalidOperationException($"数据库操作失败（{e.GetType().Name}）。请检查本地数据和权限。");
                    }
                    finally { lock (_gate) _syncActive = false; }
                });
            }
            catch
            {
                _syncActive = false;
                throw;
            }
        }
    }

    private ToolProduct LookupForTool(ToolLookup request)
    {
        Market.MarketStore.Current.CheckForm(request.Id,request.Digest,request.IncludeCost);
        return Lookup(request.Code,request.IncludeCost);
    }

    private ToolProduct Lookup(string code,bool includeCost)
    {
        if (code.Trim().Length is <1 or >80)throw new ArgumentException("请输入 SKU 编码");
        using var db=BusinessDatabase.OpenLocal(LocalPath);
        using var query=BusinessDatabase.Command(db,null,"""
            SELECT p.name,s.id,s.name FROM dxb_skus s JOIN dxb_products p ON p.id=s.product_id
            WHERE s.code=@p0 AND s.archived=0 AND p.archived=0
            """,code.Trim());
        using var sku=query.ExecuteReader();
        if(!sku.Read())throw new ArgumentException("未找到该 SKU，可手工填写");
        var product=sku.GetString(0);
        var id=sku.GetString(1);
        var name=sku.GetString(2);
        sku.Close();
        if(!includeCost)return new(product,name,null,null,null,null);
        using var command=BusinessDatabase.Command(db,null,"""
            SELECT currency,purchase_micros,shipping_micros,packaging_micros FROM dxb_sku_costs
            WHERE sku_id=@p0 AND julianday(effective_at)<=julianday('now')
            ORDER BY julianday(effective_at) DESC,id DESC LIMIT 1
            """,id);
        using var row=command.ExecuteReader();
        if(!row.Read())throw new ArgumentException("未找到已生效的成本记录");
        return new(product,name,row.GetString(0),row.GetInt64(1)/1000000m,row.GetInt64(2)/1000000m,row.GetInt64(3)/1000000m);
    }

    internal BusinessProductList ListProducts(BusinessProductListRequest request)
    {
        if (request.Offset < 0 || request.Limit is < 1 or > 200)
            throw new ArgumentException("分页参数无效");
        using var db = BusinessDatabase.OpenLocal(LocalPath);
        var rows = BusinessDatabase.ReadRows(db, null, BusinessDatabase.Tables[0]).Values.Select(Product);
        if (!string.IsNullOrWhiteSpace(request.Query))
            rows = rows.Where(row => (row.Code + "\n" + row.Name).Contains(request.Query, StringComparison.OrdinalIgnoreCase));
        var ordered = rows.OrderBy(row => row.Code, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal).ToList();
        return new(ordered.Skip(request.Offset).Take(request.Limit).ToList(), ordered.Count);
    }

    internal BusinessProduct SaveProduct(BusinessSaveProductRequest request)
    {
        var code = request.Code.Trim();
        var name = request.Name.Trim();
        if (code.Length is < 1 or > 80 || name.Length is < 1 or > 255)
            throw new ArgumentException("商品编码或名称长度不合规");
        var table = BusinessDatabase.Tables[0];
        var id = string.IsNullOrEmpty(request.Id) ? Guid.NewGuid() :
            Guid.TryParse(request.Id, out var parsed) && parsed != Guid.Empty ? parsed : throw new ArgumentException("商品标识无效");
        var row = new BusinessRow(id.ToString(), Guid.NewGuid().ToString(), [code, name, request.Archived ? 1 : 0]);
        using var db = BusinessDatabase.OpenLocal(LocalPath);
        using var tx = db.BeginTransaction();
        try
        {
            if (string.IsNullOrEmpty(request.ExpectedRevision)) BusinessDatabase.Insert(db, tx, table, row);
            else BusinessDatabase.Replace(db, tx, table, row, request.ExpectedRevision);
            tx.Commit();
            return Product(row);
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        {
            throw new ArgumentException("商品编码或标识已存在");
        }
    }

    private static BusinessProduct Product(BusinessRow row) =>
        new(row.Id, (string)row.Values[0]!, (string)row.Values[1]!, Convert.ToInt32(row.Values[2]) != 0, row.Token);

    DxCore.Plugins.PluginSkuLookup DxCore.Plugins.IBusinessCapability.Lookup(string code,bool includeCost)
    {
        var r=Lookup(code,includeCost);
        return new(r.Product,r.Sku,r.Currency,r.Cost,r.Shipping,r.Packing);
    }
    DxCore.Plugins.PluginProductPage DxCore.Plugins.IBusinessCapability.List(DxCore.Plugins.PluginProductQuery query)
    {
        var r=ListProducts(new(query.Query,query.Offset,query.Limit));
        return new(r.Items.Select(x=>new DxCore.Plugins.PluginProduct(x.Id,x.Code,x.Name,x.Archived,x.Revision)).ToArray(),r.Total);
    }
    DxCore.Plugins.PluginProduct DxCore.Plugins.IBusinessCapability.Save(DxCore.Plugins.PluginProductSave request)
    {
        var r=SaveProduct(new(request.Code,request.Name,request.Archived,request.Id,request.ExpectedRevision));
        return new(r.Id,r.Code,r.Name,r.Archived,r.Revision);
    }
}
