using System.Text;
using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Config;

public sealed record ConfigStorageQuery(bool DryRun = true);
public sealed record ConfigStorageInfo(string Mode, string ConfigPath, string RecoveryPath, string Backup);
public sealed record ConfigStorageResult(string Mode, bool Changed, bool DryRun, string Backup);

/// <summary>显式迁移到单文件写入；旧分片保留备份，回滚重新生成分片并保留迁移后的设置。</summary>
internal static class ConfigStorage
{
    private static string Marker => Path.Combine(Store.AppDir(), "config-storage.json");
    internal static string RecoveryPath => Path.Combine(Store.AppDir(), "config.last-good.json");
    // The marker is committed last. Even a damaged marker must not revive obsolete legacy shards.
    internal static bool IsSingleFile => File.Exists(Marker);

    private static JsonObject? ReadObject(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject; }
        catch { return null; }
    }

    internal static JsonObject? ReadRecovery() => ReadObject(RecoveryPath);

    internal static void WriteAtomic(string path, string text)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    internal static void PreserveCurrent()
    {
        var current = ReadObject(Store.ConfigPath());
        if (current is not null) WriteAtomic(RecoveryPath, current.ToJsonString(Protocol.Indented));
    }

    public static ConfigStorageInfo Info()
    {
        lock (Store.SyncRoot)
            return new(IsSingleFile ? "single-file" : "legacy-dual", Store.ConfigPath(), RecoveryPath,
                ReadObject(Marker)?["backup"] is JsonValue value && value.TryGetValue<string>(out var backup) ? backup : "");
    }

    // Preview must not invoke LoadConfig: its schema upgrades may save data.
    private static JsonObject ReadCurrent()
    {
        JsonObject? cfg = null;
        if (!IsSingleFile && ConfigShards.HasShards() && ConfigShards.PreferShards(Store.ConfigPath()))
        {
            var shards = ConfigShards.LoadShards();
            if (shards.Ok) cfg = shards.Config;
        }
        cfg ??= ReadObject(Store.ConfigPath());
        cfg ??= IsSingleFile ? ReadRecovery() : ConfigShards.RecoverAfterMainFailure()?.Config;
        if (cfg is null)
            throw RpcException.Invalid("没有可读取的配置；请先恢复有效配置，再迁移存储格式");
        cfg = Store.Merge(Store.DefaultConfig(), cfg);
        ConfigMigration.Normalize(cfg);
        ConfigMigration.Upgrade(cfg, out _);
        return cfg;
    }

    public static ConfigStorageResult Migrate(bool dryRun)
    {
        lock (Store.SyncRoot)
        {
            if (IsSingleFile) return new("single-file", false, dryRun, Info().Backup);
            var cfg = ReadCurrent();
            if (dryRun) return new("single-file", true, true, "");
            if (Jobs.HasRunningExcept("config-storage")) throw RpcException.Busy("请先结束当前任务，再迁移配置存储格式");

            var backup = Path.Combine(Store.AppDir(), "config-migration", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backup);
            foreach (var name in new[] { "config.json", "config-shards.baseline.json" })
                if (File.Exists(Path.Combine(Store.AppDir(), name))) File.Copy(Path.Combine(Store.AppDir(), name), Path.Combine(backup, name));
            if (Directory.Exists(Store.ConfigShardDir()))
            {
                Directory.CreateDirectory(Path.Combine(backup, "config"));
                foreach (var file in Directory.EnumerateFiles(Store.ConfigShardDir(), "*.json"))
                    File.Copy(file, Path.Combine(backup, "config", Path.GetFileName(file)));
            }
            var text = cfg.ToJsonString(Protocol.Indented);
            WriteAtomic(Path.Combine(backup, "resolved.json"), text);
            WriteAtomic(RecoveryPath, text);
            WriteAtomic(Store.ConfigPath(), text);
            WriteAtomic(Marker, new JsonObject { ["format"] = 1, ["mode"] = "single-file", ["backup"] = backup }
                .ToJsonString(Protocol.Indented));
            return new("single-file", true, false, backup);
        }
    }

    public static ConfigStorageResult Rollback(bool dryRun)
    {
        lock (Store.SyncRoot)
        {
            if (!IsSingleFile) return new("legacy-dual", false, dryRun, "");
            var cfg = ReadCurrent();
            var backup = Info().Backup;
            if (dryRun) return new("legacy-dual", true, true, backup);
            if (Jobs.HasRunningExcept("config-storage")) throw RpcException.Busy("请先结束当前任务，再回滚配置存储格式");
            PreserveCurrent();
            WriteAtomic(Store.ConfigPath(), cfg.ToJsonString(Protocol.Indented));
            var errors = ConfigShards.SaveShards(cfg);
            if (errors.Count > 0) throw new IOException("回滚未完成，仍保持单文件模式：" + string.Join("；", errors));
            ConfigShards.RecordBaseline(Store.ConfigPath());
            File.Delete(Marker);
            return new("legacy-dual", true, false, backup);
        }
    }
}
