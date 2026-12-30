using System.Text.Json.Nodes;
using DxCore.Checkin;
using DxCore.Modules;

namespace DxCore.Config;

/// <summary>
/// 配置的读写与导入导出（config.get / save / export / previewImport / import）。
///
/// 结构描述、校验、迁移在 <see cref="ConfigModule"/> 的另外三个方法里；
/// 这里只做「把整份配置读出来 / 存回去 / 搬到另一台机器」。
///
/// 一条铁律：前端永远不持有密文。保存时把空值当「没改」，
/// 保留本机原有的账号密码、AI Key、令牌。
/// </summary>
internal sealed class ConfigIo
{
    private readonly IConfigStore _store;

    public ConfigIo(IConfigStore store) => _store = store;

    /// <summary>整份配置，密文已打码（只留 xxx_set 标记）。</summary>
    public JsonObject Get() => new() { ["config"] = Store.PublicConfig(_store.Load()) };

    /// <summary>
    /// 保存整份配置。合并顺序要紧：
    /// 先剔掉前端回传的只读标记（_ 开头的字段），再深合并进现有配置，
    /// 最后把「合并后变空」的密钥补回原值 —— 否则前端一次保存就把密码清空了。
    /// </summary>
    public JsonObject Save(ConfigSaveRequest req)
    {
        var incoming = req.Config;
        if (incoming is null || incoming.Count == 0) throw new ArgumentException("缺少 config");

        _store.Update(current =>
        {
            var cleaned = Store.StripFlags(incoming);
            var merged = Store.KeepMissingSecrets(Store.Merge(current, cleaned), current);
            current.Clear();
            foreach (var item in merged) current[item.Key] = item.Value?.DeepClone();
        });
        Store.Log("配置已保存（来自 Avalonia 界面）");
        return new JsonObject { ["config"] = Store.PublicConfig(_store.Load()) };
    }

    /// <summary>导出到指定路径。includeSecrets 缺省视为 false；仅用户明确勾选才导出明文密钥。</summary>
    public JsonObject Export(ConfigExportRequest req)
    {
        var path = req.Path ?? "";
        if (path.Length == 0) throw new ArgumentException("缺少 path");

        var includeSecrets = req.IncludeSecrets ?? false;
        var payload = Store.ExportConfig(path, includeSecrets);
        return new JsonObject
        {
            ["path"] = path,
            ["includes_secrets"] = includeSecrets,
            ["bytes"] = new FileInfo(path).Length,
            ["accounts"] = (payload["config"] as JsonObject)?["accounts"] is JsonArray a ? a.Count : 0,
        };
    }

    /// <summary>导入预览：只说「会导入什么、哪些路径对不上」，不落盘。</summary>
    public JsonObject PreviewImport(ConfigImportRequest req)
    {
        var path = req.Path ?? "";
        if (path.Length == 0) throw new ArgumentException("缺少 path");
        return ConfigTransfer.Preview(path);
    }

    /// <summary>
    /// 导入配置：合并 → 落盘 → 重建计划任务 → 广播 config.changed。
    /// 计划任务失败不回滚（用户至少能看到「配置进来了但任务没建上」）。
    /// </summary>
    public JsonObject Import(ConfigImportRequest req)
    {
        var path = req.Path ?? "";
        if (path.Length == 0) throw new ArgumentException("缺少 path");

        var res = Store.ImportConfig(path, fixPaths: req.FixPaths ?? false);
        var cfg = (JsonObject)res["config"]!;
        var (scheduleOk, scheduleMessage) = Scheduler.CreateTask(cfg);

        Store.Log($"已导入配置：{Path.GetFileName(path)}");
        RpcHost.Emit("config.changed", new JsonObject { ["reason"] = "import" });

        return new JsonObject
        {
            ["config"] = Store.PublicConfig(cfg),
            ["includes_secrets"] = res["includes_secrets"]?.DeepClone(),
            ["exported_at"] = res["exported_at"]?.DeepClone(),
            ["app"] = res["app"]?.DeepClone(),
            ["backup"] = res["backup"]?.DeepClone(),
            ["schedule_ok"] = scheduleOk,
            ["schedule_message"] = scheduleMessage,
        };
    }
}
