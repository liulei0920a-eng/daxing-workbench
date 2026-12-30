using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace DxCore.Business;

public sealed record BusinessConflict(string Entity, string Id, string LocalToken, string RemoteToken, string Reason);
public sealed record BusinessResolveConflictRequest(string Entity, string Id, string LocalToken, string RemoteToken, string Choice);
public sealed record BusinessSyncResult(bool Ok, int Uploaded, int Downloaded, int Pending, string Message, IReadOnlyList<BusinessConflict> Conflicts);

internal static class BusinessSync
{
    private sealed record Transfer(BusinessTable Table, BusinessRow Row, BusinessRow? Previous, bool Upload);

    public static BusinessSyncResult Run(SqliteConnection local, DbConnection remote, Job job)
    {
        BusinessDatabase.EnsureSchema(remote);
        using var remoteTx = remote is SqliteConnection
            ? remote.BeginTransaction()
            : remote.BeginTransaction(IsolationLevel.ReadCommitted);
        var instance = BusinessDatabase.LockInstance(remote, remoteTx);
        using var localTx = local.BeginTransaction();
        var bound = BusinessDatabase.ReadMeta(local, localTx, "remote_instance") ?? "";
        if (bound.Length > 0 && bound != instance)
            throw new InvalidOperationException("本地业务数据已绑定另一数据库实例。请先确认并解除原同步关系，再连接新数据库。");

        var transfers = new List<Transfer>();
        var acknowledgements = new List<(BusinessTable, BusinessRow)>();
        var conflicts = new List<BusinessConflict>();
        var conflictKeys = new HashSet<(string Entity, string Id)>();
        var blockedByTable = BusinessDatabase.Tables.ToDictionary(t => t.Name, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);

        void AddConflict(BusinessTable table, string id, string localToken, string remoteToken, string reason)
        {
            if (conflictKeys.Add((table.Name, id)))
                conflicts.Add(new(table.Name, id, localToken, remoteToken, reason));
        }

        foreach (var table in BusinessDatabase.Tables)
        {
            job.Check();
            var localRows = BusinessDatabase.ReadRows(local, localTx, table);
            var remoteRows = BusinessDatabase.ReadRows(remote, remoteTx, table);
            var bases = BusinessDatabase.BaseTokens(local, localTx, table);
            var blocked = blockedByTable[table.Name];
            var dependencyReasons = new Dictionary<string, string>(StringComparer.Ordinal);

            // 1) 同一记录两端同时修改、服务器记录缺失：只跳过该记录，不再暂停整批同步。
            foreach (var id in localRows.Keys.Union(remoteRows.Keys))
            {
                job.Check();
                localRows.TryGetValue(id, out var l);
                remoteRows.TryGetValue(id, out var r);
                if (l is null) continue;
                var baseline = bases.GetValueOrDefault(id) ?? "";
                if (r is null)
                {
                    if (baseline.Length > 0)
                    {
                        blocked.Add(id);
                        AddConflict(table, id, l.Token, "", "服务器记录缺失");
                    }
                }
                else if (r.Token != l.Token && l.Token != baseline && r.Token != baseline)
                {
                    blocked.Add(id);
                    AddConflict(table, id, l.Token, r.Token, "本地和服务器均已修改");
                }
            }

            // 2) 不同记录使用了重复业务编码：冲突双方都跳过，避免唯一约束导致写入失败。
            if (table.UniqueCode)
            {
                var codeIndex = Array.IndexOf(table.Fields, "code");
                var remoteCodes = remoteRows.Values.ToDictionary(r => (string)r.Values[codeIndex]!, StringComparer.Ordinal);
                foreach (var row in localRows.Values)
                {
                    job.Check();
                    var code = (string)row.Values[codeIndex]!;
                    if (remoteCodes.TryGetValue(code, out var other) && row.Id != other.Id)
                    {
                        blocked.Add(row.Id);
                        blocked.Add(other.Id);
                        AddConflict(table, row.Id, row.Token, other.Token, $"业务编码 {code} 已存在于另一记录");
                    }
                }
            }

            // 3) 外键依赖的“冲突域”：父记录冲突时，同域子记录的写入也一并跳过。
            if (table.Name == "dxb_skus")
            {
                var blockedProducts = blockedByTable["dxb_products"];
                foreach (var row in localRows.Values.Concat(remoteRows.Values))
                {
                    if (row.Values[0] is string productId && blockedProducts.Contains(productId))
                    {
                        blocked.Add(row.Id);
                        dependencyReasons.TryAdd(row.Id, "关联的商品记录存在冲突，已跳过");
                    }
                }
            }
            else if (table.Name == "dxb_sku_costs")
            {
                var blockedSkus = blockedByTable["dxb_skus"];
                var blockedSuppliers = blockedByTable["dxb_suppliers"];
                foreach (var row in localRows.Values.Concat(remoteRows.Values))
                {
                    var skuBlocked = row.Values[0] is string skuId && blockedSkus.Contains(skuId);
                    var supplierBlocked = row.Values[1] is string supplierId && blockedSuppliers.Contains(supplierId);
                    if (skuBlocked || supplierBlocked)
                    {
                        blocked.Add(row.Id);
                        dependencyReasons.TryAdd(row.Id,
                            skuBlocked && supplierBlocked ? "关联的 SKU 与供应商记录存在冲突，已跳过"
                            : skuBlocked ? "关联的 SKU 记录存在冲突，已跳过"
                            : "关联的供应商记录存在冲突，已跳过");
                    }
                }
            }

            // 4) 只为未受冲突影响的记录生成传输或确认；被跳过的记录在下一轮仍会保留并再次提示。
            foreach (var id in localRows.Keys.Union(remoteRows.Keys))
            {
                job.Check();
                localRows.TryGetValue(id, out var l);
                remoteRows.TryGetValue(id, out var r);
                var baseline = bases.GetValueOrDefault(id) ?? "";
                if (blocked.Contains(id))
                {
                    if (dependencyReasons.TryGetValue(id, out var reason) && !conflictKeys.Contains((table.Name, id))
                        && HasTransferCandidate(l, r, baseline))
                    {
                        AddConflict(table, id, l?.Token ?? "", r?.Token ?? "", reason);
                    }
                    continue;
                }
                if (l is null)
                {
                    if (r is not null) transfers.Add(new(table, r, null, false));
                    continue;
                }
                var dirty = l.Token != baseline;
                if (r?.Token == l.Token)
                {
                    // 两端内容和基线已一致时跳过确认写入，避免每次同步都重写全部行。
                    if (baseline != l.Token) acknowledgements.Add((table, l));
                }
                else if (r is null)
                {
                    if (baseline.Length == 0)
                        transfers.Add(new(table, l, null, true));
                }
                else if (!dirty)
                {
                    transfers.Add(new(table, r, l, false));
                }
                else if (r.Token == baseline)
                {
                    transfers.Add(new(table, l, r, true));
                }
            }
        }

        var uploaded = 0;
        var downloaded = 0;
        foreach (var transfer in transfers)
        {
            job.Check();
            var connection = transfer.Upload ? remote : local;
            DbTransaction tx = transfer.Upload ? remoteTx : localTx;
            if (transfer.Previous is null) BusinessDatabase.Insert(connection, tx, transfer.Table, transfer.Row);
            else BusinessDatabase.Replace(connection, tx, transfer.Table, transfer.Row, transfer.Previous.Token);
            BusinessDatabase.Acknowledge(local, localTx, transfer.Table, transfer.Row);
            if (transfer.Upload) uploaded++; else downloaded++;
        }
        foreach (var (table, row) in acknowledgements)
            BusinessDatabase.Acknowledge(local, localTx, table, row);
        BusinessDatabase.WriteMeta(local, localTx, "remote_instance", instance);
        BusinessDatabase.WriteMeta(local, localTx, "last_sync", DateTimeOffset.UtcNow.ToString("O"));
        job.Check();
        var remainingPending = CountPending(local, localTx);
        // Commit server first. A retry recognizes change tokens if the local acknowledgement was interrupted.
        remoteTx.Commit();
        localTx.Commit();
        var message = conflicts.Count == 0
            ? $"同步完成，上传 {uploaded} 条，下载 {downloaded} 条。"
            : $"同步完成，上传 {uploaded} 条，下载 {downloaded} 条；跳过 {conflicts.Count} 处冲突并保留双方记录，处理后可重新同步。";
        return new(conflicts.Count == 0, uploaded, downloaded, remainingPending, message, conflicts);
    }

    private static bool HasTransferCandidate(BusinessRow? localRow, BusinessRow? remoteRow, string baseline)
    {
        if (localRow is null) return remoteRow is not null;
        if (remoteRow is null) return baseline.Length == 0;
        if (remoteRow.Token == localRow.Token) return false;
        return localRow.Token == baseline || remoteRow.Token == baseline;
    }

    private static int CountPending(SqliteConnection local, DbTransaction tx)
    {
        var pending = 0;
        foreach (var table in BusinessDatabase.Tables)
        {
            using var command = BusinessDatabase.Command(local, tx, $"""
                SELECT COUNT(*) FROM {table.Name} t LEFT JOIN dxb_sync_state s ON s.entity=@p0 AND s.record_id=t.id
                WHERE s.base_token IS NULL OR s.base_token<>t.change_token
                """, table.Name);
            pending += Convert.ToInt32(command.ExecuteScalar());
        }
        return pending;
    }

    public static string Resolve(SqliteConnection local, DbConnection remote, BusinessResolveConflictRequest request, Job job)
    {
        if (request.Choice is not ("local" or "remote")) throw new ArgumentException("请选择需要保留的版本");
        var table = BusinessDatabase.Tables.SingleOrDefault(t => t.Name == request.Entity)
            ?? throw new ArgumentException("业务实体不存在");
        using var remoteTx = remote is SqliteConnection ? remote.BeginTransaction() : remote.BeginTransaction(IsolationLevel.ReadCommitted);
        var instance = BusinessDatabase.LockInstance(remote, remoteTx);
        using var localTx = local.BeginTransaction();
        var bound = BusinessDatabase.ReadMeta(local, localTx, "remote_instance") ?? "";
        if (bound.Length > 0 && bound != instance)
            throw new InvalidOperationException("本地业务数据与当前服务器实例不匹配");
        var localRow = BusinessDatabase.ReadRows(local, localTx, table).GetValueOrDefault(request.Id);
        var remoteRow = BusinessDatabase.ReadRows(remote, remoteTx, table).GetValueOrDefault(request.Id);
        if (localRow is null || remoteRow is null || localRow.Token != request.LocalToken || remoteRow.Token != request.RemoteToken)
            throw new InvalidOperationException("冲突记录已发生变化，请重新同步后选择版本");
        job.Check();
        var replaced = request.Choice == "local" ? remoteRow : localRow;
        BusinessDatabase.Execute(local, localTx, """
            INSERT INTO dxb_conflict_archive(id,entity,record_id,archived_at,source,record_json)
            VALUES (@p0,@p1,@p2,@p3,@p4,@p5)
            """, Guid.NewGuid().ToString(), table.Name, replaced.Id, DateTimeOffset.UtcNow.ToString("O"),
            request.Choice == "local" ? "remote" : "local", JsonSerializer.Serialize(replaced));
        if (request.Choice == "remote")
            BusinessDatabase.Replace(local, localTx, table, remoteRow, localRow.Token);
        BusinessDatabase.Acknowledge(local, localTx, table, remoteRow);
        BusinessDatabase.WriteMeta(local, localTx, "remote_instance", instance);
        job.Check();
        remoteTx.Commit();
        localTx.Commit();
        return request.Choice == "local" ? "已确认保留本机版本，原服务器版本已备份，重新同步即可上传。" : "已采用服务器版本，原本机版本已备份。";
    }

}