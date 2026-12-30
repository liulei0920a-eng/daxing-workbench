using System.Data.Common;
using System.Text.Json;
using MySqlConnector;

namespace DxCore.Business;

public sealed record BusinessConnection(
    string Host = "", int Port = 3306,
    string Database = "", string Username = "", string Tls = "verify")
{
    public string Identity => JsonSerializer.Serialize(new[] { Host, Port.ToString(), Database, Username, Tls });
    public bool Configured => Host.Length > 0 && Database.Length > 0 && Username.Length > 0;

    public BusinessConnection Validate()
    {
        var result = this with
        {
            Host = Host.Trim(),
            Database = Database.Trim(),
            Username = Username.Trim(),
            Tls = Tls.Trim().ToLowerInvariant()
        };
        if (result.Port is < 1 or > 65535 || result.Tls is not ("verify" or "require" or "disable"))
            throw new ArgumentException("请检查端口及 TLS 设置");
        if (result.Host.Length > 255 || result.Host.Any(c => char.IsWhiteSpace(c) || c is ';' or '/' or '\\' or ',' or '@') ||
            result.Database.Length > 128 || result.Username.Length > 128 ||
            result.Database.Any(char.IsControl) || result.Username.Any(char.IsControl))
            throw new ArgumentException("数据库连接信息格式无效");
        return result;
    }

    internal DbConnection Open(string password)
    {
        if (!Configured) throw new InvalidOperationException("请先填写并保存数据库连接信息");
        DbConnection connection = new MySqlConnection(new MySqlConnectionStringBuilder
        {
            Server = Host, Port = (uint)Port, Database = Database, UserID = Username, Password = password,
            SslMode = Tls switch { "verify" => MySqlSslMode.VerifyFull, "require" => MySqlSslMode.Required, _ => MySqlSslMode.Disabled },
            ConnectionTimeout = 6, DefaultCommandTimeout = 12, Pooling = false
        }.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
