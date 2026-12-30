using System.Data.Common;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace DxCore.Business;

public sealed record ConfigBackupEntry(string Id, string CreatedAt, string Device, string Platform, string Version, int Bytes)
{
    public string Display => $"{CreatedAt.Replace("T", " ").TrimEnd('Z')} · {Device} · {Platform} · v{Version}";
}
public sealed record ConfigBackupList(IReadOnlyList<ConfigBackupEntry> Items, int Total);
public sealed record ConfigBackupListRequest(int Offset = 0, int Limit = 50);
public sealed record ConfigBackupUploadRequest(string Password,bool Plugins=false,bool Layout=false,bool Records=false);
public sealed record ConfigBackupRestoreRequest(string Id, string Password, bool FixPaths = true,bool Plugins=false,bool Layout=false,bool Records=false);

internal static class ConfigBackupStore
{
    internal const int ChunkSize = 256 * 1024;

    // Independent additive tables keep the existing v1 business schema and older clients compatible.
    internal static void Ensure(DbConnection connection)
    {
        var suffix = connection is MySqlConnection ? " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin" : "";
        var blob = connection is MySqlConnection ? "MEDIUMBLOB" : "BLOB";
        BusinessDatabase.Execute(connection, null, """
            CREATE TABLE IF NOT EXISTS dxb_config_backups (
                id VARCHAR(36) PRIMARY KEY,
                created_at VARCHAR(40) NOT NULL,
                device VARCHAR(128) NOT NULL,
                platform VARCHAR(16) NOT NULL,
                app_version VARCHAR(32) NOT NULL,
                payload_size INTEGER NOT NULL
            )
            """ + suffix);
        BusinessDatabase.Execute(connection, null, $"""
            CREATE TABLE IF NOT EXISTS dxb_config_backup_parts (
                backup_id VARCHAR(36) NOT NULL,
                part_no INTEGER NOT NULL,
                payload {blob} NOT NULL,
                PRIMARY KEY(backup_id,part_no),
                FOREIGN KEY(backup_id) REFERENCES dxb_config_backups(id)
            )
            """ + suffix);
    }

    internal static ConfigBackupList List(DbConnection db, ConfigBackupListRequest request)
    {
        if (request.Offset < 0 || request.Limit is < 1 or > 100)
            throw new ArgumentException("配置备份分页参数无效");
        try
        {
            using var count = BusinessDatabase.Command(db, null, "SELECT COUNT(*) FROM dxb_config_backups");
            var total = Convert.ToInt32(count.ExecuteScalar());
            // LIMIT then OFFSET is supported by MySQL 5.6 and SQLite.
            using var cmd = BusinessDatabase.Command(db, null, """
                SELECT id,created_at,device,platform,app_version,payload_size FROM dxb_config_backups
                ORDER BY created_at DESC,id DESC LIMIT @p0 OFFSET @p1
                """, request.Limit, request.Offset);
            using var reader = cmd.ExecuteReader();
            var items = new List<ConfigBackupEntry>();
            while (reader.Read()) items.Add(ReadEntry(reader));
            return new(items, total);
        }
        catch (MySqlException e) when (e.Number == 1146) { return new([], 0); }
        catch (SqliteException e) when (e.SqliteErrorCode == 1 && e.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)) { return new([], 0); }
    }

    internal static void Upload(DbConnection db, ConfigBackupEntry entry, byte[] payload, Job job)
    {
        if (payload.Length != entry.Bytes || payload.Length > ConfigBackupCrypto.MaxBytes)
            throw new InvalidDataException("配置备份大小无效");
        Ensure(db);
        using var tx = db.BeginTransaction();
        BusinessDatabase.Execute(db, tx, """
            INSERT INTO dxb_config_backups(id,created_at,device,platform,app_version,payload_size)
            VALUES (@p0,@p1,@p2,@p3,@p4,@p5)
            """, entry.Id, entry.CreatedAt, entry.Device, entry.Platform, entry.Version, entry.Bytes);
        var part = 0;
        for (var offset = 0; offset < payload.Length; offset += ChunkSize)
        {
            job.Check();
            var bytes = payload.AsSpan(offset, Math.Min(ChunkSize, payload.Length - offset)).ToArray();
            BusinessDatabase.Execute(db, tx, "INSERT INTO dxb_config_backup_parts(backup_id,part_no,payload) VALUES (@p0,@p1,@p2)",
                entry.Id, part++, bytes);
            job.Progress("上传加密配置", offset + bytes.Length, payload.Length, "上传配置备份");
        }
        job.Check();
        tx.Commit();
    }

    internal static (ConfigBackupEntry Entry, byte[] Payload) Download(DbConnection db, string id, Job job)
    {
        if (!Guid.TryParse(id, out var parsed)) throw new ArgumentException("配置备份标识无效");
        using var tx = db.BeginTransaction();
        ConfigBackupEntry entry;
        using (var cmd = BusinessDatabase.Command(db, tx, """
            SELECT id,created_at,device,platform,app_version,payload_size FROM dxb_config_backups WHERE id=@p0
            """, parsed.ToString()))
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) throw new FileNotFoundException("配置备份不存在，请刷新列表");
            entry = ReadEntry(reader);
        }
        if (entry.Bytes <= 0 || entry.Bytes > ConfigBackupCrypto.MaxBytes)
            throw new InvalidDataException("配置备份大小无效");
        using var cmdParts = BusinessDatabase.Command(db, tx, """
            SELECT part_no,payload FROM dxb_config_backup_parts WHERE backup_id=@p0 ORDER BY part_no
            """, entry.Id);
        using var parts = cmdParts.ExecuteReader();
        var payload = new byte[entry.Bytes];
        var part = 0;
        var offset = 0;
        while (parts.Read())
        {
            job.Check();
            var expected = Math.Min(ChunkSize, payload.Length - offset);
            if (parts.GetInt32(0) != part++ || expected <= 0 ||
                parts.GetBytes(1, 0, null, 0, 0) != expected)
                throw new InvalidDataException("配置备份分片不完整");
            if (parts.GetBytes(1, 0, payload, offset, expected) != expected)
                throw new InvalidDataException("配置备份分片读取失败");
            offset += expected;
            job.Progress("下载加密配置", offset, payload.Length, "下载配置备份");
        }
        if (offset != payload.Length) throw new InvalidDataException("配置备份不完整");
        parts.Close();
        tx.Commit();
        return (entry, payload);
    }

    private static ConfigBackupEntry ReadEntry(DbDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5));
}
