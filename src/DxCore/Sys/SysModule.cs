using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Sys;

// ---------------------------------------------------------------- 请求契约

/// <summary>sys.openPath / reveal：path 是用户自己选的文件或目录。</summary>
public sealed record SysPathRequest(string? Path);

/// <summary>
/// sys.* —— 基础设施方法（两端都注册）：契约清单、心跳、版本、路径、打开文件、退出。
///
/// 没有业务逻辑，都是把进程信息与系统动作包成协议。
/// sys.plugins 在 <see cref="PluginModule"/> 里，同前缀不同模块。
/// </summary>
public sealed class SysModule : IDxModule
{
    public string Name => "sys";

    public void Register(IRpcMap map)
    {
        // 契约式写法的参考实现：入参/出参都是 DTO，字段级信息自动进 sys.schema。
        map.Handle<SchemaQuery, SchemaResult>("sys.schema",
            q => RpcSchema.Build(q.Module, q.Verbose));

        map.Handle<EmptyRequest, JsonObject>("sys.ping", _ => new JsonObject
        {
            ["pong"] = true,
            ["pid"] = Environment.ProcessId,
            ["protocol"] = Protocol.ProtocolVersion,
        });

        map.Handle<EmptyRequest, JsonObject>("sys.version", _ => new JsonObject
        {
            ["name"] = AppInfo.AppName,
            ["title"] = AppInfo.AppTitle,
            ["version"] = AppInfo.AppVersion,
            ["build"] = AppInfo.AppBuild,
            ["frozen"] = true,
            // python 字段保留给老前端；runtime 是新增的准确描述
            ["python"] = Environment.Version.ToString(),
            ["runtime"] = $".NET {Environment.Version}",
        });

        map.Handle<EmptyRequest, JsonObject>("sys.paths", _ => new JsonObject
        {
            ["app_dir"] = Store.AppDir(),
            ["config"] = Store.ConfigPath(),
            ["log"] = Store.LogPath(),
            ["profiles"] = Store.ProfilesDir(),
            ["state"] = Store.StatePath(),
        });

        map.Handle<SysPathRequest, JsonObject>("sys.openPath", r => OpenPath(r.Path ?? ""));
        map.Handle<SysPathRequest, JsonObject>("sys.reveal", r => Reveal(r.Path ?? ""));

        map.Handle<EmptyRequest, JsonObject>("sys.shutdown", _ =>
        {
            RpcHost.RequestStop();
            return new JsonObject { ["ok"] = true };
        });
    }

    /// <summary>用系统默认程序打开。只允许打开真实存在的路径。</summary>
    private static JsonObject OpenPath(string path)
    {
        if (path.Length == 0) throw new ArgumentException("缺少 path");
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return new JsonObject { ["ok"] = true };
    }

    /// <summary>在资源管理器里选中这个文件（不是打开它）。</summary>
    private static JsonObject Reveal(string path)
    {
        if (path.Length == 0 || (!File.Exists(path) && !Directory.Exists(path)))
            throw new FileNotFoundException(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Path.GetFullPath(path)}\"")
        {
            UseShellExecute = true,
        });
        return new JsonObject { ["ok"] = true };
    }
}
