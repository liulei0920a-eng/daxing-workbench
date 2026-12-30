using System.Data.Common;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace DxCore.Business;

internal sealed record BusinessTable(string Name, string[] Fields, string Definition, bool UniqueCode = false);
internal sealed record BusinessRow(string Id, string Token, object?[] Values);

internal static class BusinessDatabase
{
    internal const int SchemaVersion = 1;
    internal static readonly BusinessTable[] Tables =
    [
        new("dxb_products", ["code", "name", "archived"],
            "code VARCHAR(80) NOT NULL UNIQUE, name VARCHAR(255) NOT NULL, archived INTEGER NOT NULL CHECK (archived IN (0,1))", true),
        new("dxb_suppliers", ["code", "name", "archived"],
            "code VARCHAR(80) NOT NULL UNIQUE, name VARCHAR(255) NOT NULL, archived INTEGER NOT NULL CHECK (archived IN (0,1))", true),
        new("dxb_skus", ["product_id", "code", "name", "attributes", "archived"],
            "product_id VARCHAR(36) NOT NULL, code VARCHAR(80) NOT NULL UNIQUE, name VARCHAR(255) NOT NULL, attributes TEXT NOT NULL, archived INTEGER NOT NULL CHECK (archived IN (0,1)), FOREIGN KEY(product_id) REFERENCES dxb_products(id)", true),
        new("dxb_sku_costs", ["sku_id", "supplier_id", "currency", "purchase_micros", "shipping_micros", "packaging_micros", "other_micros", "effective_at", "note"],
            """
            sku_id VARCHAR(36) NOT NULL, supplier_id VARCHAR(36), currency VARCHAR(3) NOT NULL,
            purchase_micros BIGINT NOT NULL CHECK (purchase_micros >= 0),
            shipping_micros BIGINT NOT NULL CHECK (shipping_micros >= 0),
            packaging_micros BIGINT NOT NULL CHECK (packaging_micros >= 0),
            other_micros BIGINT NOT NULL CHECK (other_micros >= 0),
            effective_at VARCHAR(40) NOT NULL, note VARCHAR(2000) NOT NULL,
            FOREIGN KEY(sku_id) REFERENCES dxb_skus(id), FOREIGN KEY(supplier_id) REFERENCES dxb_suppliers(id)
            """),
        new("dxb_local_data", ["code", "title", "payload", "updated_at", "checksum"],
            "code VARCHAR(80) NOT NULL UNIQUE, title VARCHAR(255) NOT NULL, payload LONGTEXT NOT NULL, updated_at VARCHAR(40) NOT NULL, checksum VARCHAR(64) NOT NULL", true)
    ];

    public static string PathFor(string dataDir) => Path.Combine(dataDir, "business", "business.db");

    public static SqliteConnection OpenLocal(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, ForeignKeys = true, DefaultTimeout = 4
        }.ConnectionString);
        try
        {
            connection.Open();
            EnsureSchema(connection, local: true);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static void EnsureSchema(DbConnection connection, bool local = false)
    {
        var current = VersionIfInitialized(connection);
        if (current is not null && current != SchemaVersion.ToString()) throw new InvalidDataException("业务数据库版本不兼容，请升级工作台");
        // 即使 schema_version 已是 v1，也要执行 CREATE IF NOT EXISTS：
        // 新增的附加表（如 dxb_local_data）不需要升主版本，旧版客户端仍可继续使用原四张表。
        var suffix = connection is MySqlConnection ? " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin" : "";
        Execute(connection, null, "CREATE TABLE IF NOT EXISTS dxb_metadata (meta_key VARCHAR(80) PRIMARY KEY, meta_value VARCHAR(255) NOT NULL)" + suffix);
        var version = ReadMeta(connection, null, "schema_version");
        if (version is not null && version != SchemaVersion.ToString())
            throw new InvalidDataException("业务数据库版本不兼容，请升级工作台");
        foreach (var table in Tables)
            Execute(connection, null, $"CREATE TABLE IF NOT EXISTS {table.Name} (id VARCHAR(36) PRIMARY KEY, change_token VARCHAR(36) NOT NULL, {table.Definition})" + suffix);
        if (local)
        {
            Execute(connection, null, "CREATE TABLE IF NOT EXISTS dxb_sync_state (entity VARCHAR(80) NOT NULL, record_id VARCHAR(36) NOT NULL, base_token VARCHAR(36) NOT NULL, PRIMARY KEY(entity, record_id))");
            Execute(connection, null, "CREATE TABLE IF NOT EXISTS dxb_conflict_archive (id VARCHAR(36) PRIMARY KEY, entity VARCHAR(80) NOT NULL, record_id VARCHAR(36) NOT NULL, archived_at VARCHAR(40) NOT NULL, source VARCHAR(16) NOT NULL, record_json TEXT NOT NULL)");
        }
        InsertMeta(connection, "instance", Guid.NewGuid().ToString());
        InsertMeta(connection, "schema_version", SchemaVersion.ToString());
    }

    public static string? VersionIfInitialized(DbConnection connection)
    {
        try { return ReadMeta(connection, null, "schema_version"); }
        catch (MySqlException e) when (e.Number == 1146) { return null; }
        catch (SqliteException e) when (e.SqliteErrorCode == 1 && e.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)) { return null; }
    }

    private static void InsertMeta(DbConnection connection, string key, string value)
    {
        var conflict = connection is MySqlConnection ? " ON DUPLICATE KEY UPDATE meta_key=meta_key" : " ON CONFLICT(meta_key) DO NOTHING";
        Execute(connection, null, "INSERT INTO dxb_metadata(meta_key,meta_value) VALUES (@p0,@p1)" + conflict, key, value);
    }

    public static string? ReadMeta(DbConnection connection, DbTransaction? tx, string key)
    {
        using var command = Command(connection, tx, "SELECT meta_value FROM dxb_metadata WHERE meta_key=@p0", key);
        return command.ExecuteScalar() as string;
    }

    public static void WriteMeta(DbConnection connection, DbTransaction tx, string key, string value)
    {
        if (Execute(connection, tx, "UPDATE dxb_metadata SET meta_value=@p1 WHERE meta_key=@p0", key, value) == 0)
            Execute(connection, tx, "INSERT INTO dxb_metadata(meta_key,meta_value) VALUES (@p0,@p1)", key, value);
    }

    public static string LockInstance(DbConnection connection, DbTransaction tx)
    {
        var suffix = connection is SqliteConnection ? "" : " FOR UPDATE";
        using var command = Command(connection, tx, "SELECT meta_value FROM dxb_metadata WHERE meta_key='instance'" + suffix);
        return command.ExecuteScalar() as string ?? throw new InvalidDataException("数据库缺少实例标识");
    }

    public static Dictionary<string, BusinessRow> ReadRows(DbConnection connection, DbTransaction? tx, BusinessTable table)
    {
        using var command = Command(connection, tx, $"SELECT id,change_token,{string.Join(",", table.Fields)} FROM {table.Name}");
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, BusinessRow>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var values = new object?[table.Fields.Length];
            for (var i = 0; i < values.Length; i++)
            {
                var value = reader.GetValue(i + 2);
                values[i] = value is DBNull ? null : value;
            }
            var id = reader.GetString(0);
            result.Add(id, new(id, reader.GetString(1), values));
        }
        return result;
    }

    public static void Insert(DbConnection connection, DbTransaction tx, BusinessTable table, BusinessRow row)
    {
        var fields = "id,change_token," + string.Join(",", table.Fields);
        var args = new object?[] { row.Id, row.Token }.Concat(row.Values).ToArray();
        var placeholders = string.Join(",", Enumerable.Range(0, args.Length).Select(i => "@p" + i));
        Execute(connection, tx, $"INSERT INTO {table.Name}({fields}) VALUES ({placeholders})", args);
    }

    public static void Replace(DbConnection connection, DbTransaction tx, BusinessTable table, BusinessRow row, string expected)
    {
        var assignments = table.Fields.Select((field, i) => $"{field}=@p{i + 3}");
        var args = new object?[] { row.Id, row.Token, expected }.Concat(row.Values).ToArray();
        var changed = Execute(connection, tx, $"UPDATE {table.Name} SET change_token=@p1,{string.Join(",", assignments)} WHERE id=@p0 AND change_token=@p2", args);
        if (changed != 1) throw new InvalidOperationException("业务记录已被修改，请重新读取后重试");
    }

    public static Dictionary<string, string> BaseTokens(DbConnection db, DbTransaction tx, BusinessTable table)
    {
        using var command = Command(db, tx, "SELECT record_id,base_token FROM dxb_sync_state WHERE entity=@p0", table.Name);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read()) result.Add(reader.GetString(0), reader.GetString(1));
        return result;
    }

    public static void Acknowledge(DbConnection db, DbTransaction tx, BusinessTable table, BusinessRow row)
    {
        Execute(db, tx, """
            INSERT INTO dxb_sync_state(entity,record_id,base_token) VALUES (@p0,@p1,@p2)
            ON CONFLICT(entity,record_id) DO UPDATE SET base_token=excluded.base_token
            """, table.Name, row.Id, row.Token);
    }

    public static DbCommand Command(DbConnection connection, DbTransaction? tx, string sql, params object?[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        command.CommandTimeout = 12;
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@p" + i;
            parameter.Value = parameters[i] ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return command;
    }

    public static int Execute(DbConnection connection, DbTransaction? tx, string sql, params object?[] parameters)
    {
        using var command = Command(connection, tx, sql, parameters);
        return command.ExecuteNonQuery();
    }
}
