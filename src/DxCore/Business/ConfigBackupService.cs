using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DxCore.Config;
using DxCore.Market;
using System.Text.Json;
using DxCore.Modules;

namespace DxCore.Business;

public sealed record ConfigBackupPreview(
    ConfigBackupEntry Backup, int Accounts, int Keywords, int Workspaces, int PromptFiles,
    string Theme, IReadOnlyList<string> Warnings,
    int PluginAdded = 0, int PluginSkipped = 0, int PluginConflicts = 0,
    int RecordAdded = 0, int RecordSkipped = 0, int RecordConflicts = 0);
public sealed record ConfigBackupRestoreResult(bool Ok, string Message, string LocalBackup, bool ScheduleOk, string ScheduleMessage);

internal sealed class ConfigBackupService(IConfigStore config, MarketStore? pluginsStore=null)
{
    private MarketStore Plugins=>pluginsStore??MarketStore.Current;
    private const int PayloadFormat = 1;
    private static string Platform => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
    private string ThemePath => Path.Combine(config.AppDir, "ui_theme.txt");
    private string PromptsPath => Path.Combine(config.AppDir, "prompts");

    internal (ConfigBackupEntry Entry, byte[] Payload) Capture(string password,bool plugins=false,bool layout=false,bool records=false)
    {
        JsonObject payload;
        lock (Store.SyncRoot)
        {
            var current = config.Load();
            var portable = Store.PortableSecretConvert(current, Store.Decrypt);
            var prompts = new JsonObject();
            if (Directory.Exists(PromptsPath))
            {
                if (File.GetAttributes(PromptsPath).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("提示词目录是链接，请使用本机普通目录进行备份");
                long total = 0;
                foreach (var file in Directory.EnumerateFiles(PromptsPath, "*.json"))
                {
                    if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                        throw new InvalidDataException("提示词目录中存在链接文件，请使用普通 JSON 文件进行配置备份");
                    var size = new FileInfo(file).Length;
                    total = checked(total + size);
                    if (total > ConfigBackupCrypto.MaxBytes) throw new InvalidDataException("提示词模板超过配置备份大小限制");
                    var name = Path.GetFileName(file);
                    ValidatePromptName(name);
                    prompts[name] = File.ReadAllText(file);
                }
            }
            var theme = File.Exists(ThemePath) ? File.ReadAllText(ThemePath).Trim() : "system";
            payload = new JsonObject
            {
                ["_format"] = PayloadFormat,
                ["config"] = portable,
                ["theme"] = NormalizeTheme(theme),
                ["prompts"] = prompts
            };
        }

        if(plugins||layout||records)
            payload["pluginSnapshot"]=JsonSerializer.SerializeToNode(Plugins.CapturePlugins(plugins,layout,records),Package.Strict);
        var entry = new ConfigBackupEntry(Guid.NewGuid().ToString(),
            DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            Environment.MachineName.Length > 128 ? Environment.MachineName[..128] : Environment.MachineName,
            Platform, AppInfo.AppVersion, 0);
        var plain = Encoding.UTF8.GetBytes(payload.ToJsonString(Protocol.Compact));
        try
        {
            var cipher = ConfigBackupCrypto.Seal(plain, password, entry);
            return (entry with { Bytes = cipher.Length }, cipher);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private sealed record Prepared(JsonObject Config, JsonObject Prompts, string Theme, List<string> Warnings,
        PluginSnapshot? Snapshot, PluginRestorePreview? PluginPreview);

    private Prepared Prepare(ConfigBackupEntry entry, byte[] encrypted, string password, bool fixPaths, JsonObject current,bool plugins,bool layout,bool records)
    {
        var plain = ConfigBackupCrypto.Open(encrypted, password, entry);
        JsonObject data;
        try
        {
            data = JsonNode.Parse(plain)?.AsObject() ?? throw new InvalidDataException("配置备份内容不存在");
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("配置备份格式不正确");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }

        if (data["_format"]?.GetValue<int>() != PayloadFormat) throw new InvalidDataException("配置备份版本不支持");
        var exported = Store.ValidateExport(data);
        var source = exported["config"]!.AsObject();
        if (ConfigMigration.VersionOf(source) > ConfigSchema.Version)
            throw new InvalidDataException("备份来自更新的工作台，请先升级软件");
        var cfg = Store.Merge(ConfigSchema.Defaults(), source);
        ConfigMigration.Normalize(cfg);
        ConfigMigration.Upgrade(cfg, out _);
        var validation = ConfigSchema.Validate(cfg);
        if (validation.Count > 0) throw new InvalidDataException("备份配置结构无效：" + string.Join("；", validation));

        var warnings = new List<string>();
        // The configured database is the bootstrap connection that made this restore possible.
        cfg["business"] = current["business"]?.DeepClone() ?? ConfigSchema.Find("business")!.Defaults.DeepClone();
        if (cfg["cloud"] is JsonObject cloud) cloud["local_only"] = true;

        // Update repository and token belong to different hosting providers on Windows and macOS.
        if (entry.Platform != Platform)
        {
            var targetUpdate = current["update"]?.AsObject() ?? ConfigSchema.Find("update")!.Defaults;
            var update = cfg["update"]!.AsObject();
            update["repo"] = targetUpdate["repo"]?.DeepClone();
            // The current value is already encrypted on the destination. Restore it after conversion below.
            update["token"] = "";
            warnings.Add("跨系统恢复时沿用本机的更新仓库和对应令牌");
        }
        if (fixPaths)
        {
            warnings.AddRange(ConfigTransfer.AdaptPaths(cfg).Select(x => x?.GetValue<string>() ?? ""));
            if (cfg["release"] is JsonObject release)
            {
                foreach (var key in new[] { "source_dir", "skills_dir" })
                {
                    var path = release[key]?.GetValue<string>() ?? "";
                    if (path.Length > 0 && (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)))
                    {
                        release[key] = (current["release"] as JsonObject)?[key]?.DeepClone() ?? "";
                        warnings.Add($"原电脑的发布目录 {key} 不可用，沿用本机设置");
                    }
                }
            }
            if (cfg["toolbox"] is JsonObject toolbox)
            {
                var lastDir = toolbox["last_dir"]?.GetValue<string>() ?? "";
                if (lastDir.Length > 0 && (!Path.IsPathFullyQualified(lastDir) || !Directory.Exists(lastDir)))
                    toolbox["last_dir"] = "";
            }
        }

        var prompts = data["prompts"]?.AsObject() ?? new JsonObject();
        foreach (var item in prompts)
        {
            ValidatePromptName(item.Key);
            if (item.Value is not JsonValue value || !value.TryGetValue<string>(out _))
                throw new InvalidDataException("备份提示词文件内容无效");
        }
        if (cfg["ai"] is JsonObject ai)
        {
            ai["models_cache"] = current["ai"]?["models_cache"]?.DeepClone() ?? new JsonArray();
            ai["balance_text"] = current["ai"]?["balance_text"]?.DeepClone() ?? "";
        }
        var snapshot=(plugins||layout||records)?data["pluginSnapshot"]?.Deserialize<PluginSnapshot>(Package.Strict):null;
        PluginRestorePreview? pluginPreview=null;
        if(snapshot!=null)
        {
            pluginPreview=Plugins.PreviewPlugins(snapshot,plugins,layout,records);
            warnings.Insert(0,pluginPreview.Message);
        }
        else if(plugins||layout||records)warnings.Insert(0,"该备份不含插件快照");
        return new(cfg, prompts, NormalizeTheme(data["theme"]?.GetValue<string>() ?? "system"), warnings,snapshot,pluginPreview);
    }

    internal ConfigBackupPreview Preview(ConfigBackupEntry entry, byte[] encrypted, string password, bool fixPaths,bool plugins=false,bool layout=false,bool records=false)
    {
        var prepared = Prepare(entry, encrypted, password, fixPaths, config.Load(),plugins,layout,records);
        var plugin = prepared.PluginPreview;
        return new(entry,
            (prepared.Config["accounts"] as JsonArray)?.Count ?? 0,
            (prepared.Config["shop"]?["keywords"] as JsonArray)?.Count ?? 0,
            (prepared.Config["gallery"]?["workspaces"] as JsonArray)?.Count ?? 0,
            prepared.Prompts.Count, prepared.Theme, prepared.Warnings,
            plugin?.PluginAdded ?? 0, plugin?.PluginSkipped ?? 0, plugin?.PluginConflicts ?? 0,
            plugin?.RecordAdded ?? 0, plugin?.RecordSkipped ?? 0, plugin?.RecordConflicts ?? 0);
    }

    internal string Restore(ConfigBackupEntry entry, byte[] encrypted, string password, bool fixPaths, Job job,bool plugins=false,bool layout=false,bool records=false)
    {
        lock (Store.SyncRoot)
        {
            job.Check();
            var current = config.Load();
            var prepared = Prepare(entry, encrypted, password, fixPaths, current,plugins,layout,records);
            // Convert independently of the old machine's DPAPI/AES key before writing any file.
            var restored = Store.PortableSecretConvert(prepared.Config, Store.Encrypt);
            if (entry.Platform != Platform)
                restored["update"]!["token"] = current["update"]?["token"]?.DeepClone() ?? "";

            var backup = Path.Combine(config.AppDir, "business", "config-restore-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(backup);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(backup, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            AtomicFile.AtomicWrite(Path.Combine(backup, "config.json"), Encoding.UTF8.GetBytes(current.ToJsonString(Protocol.Indented)));
            var oldTheme = File.Exists(ThemePath) ? File.ReadAllBytes(ThemePath) : null;
            if (oldTheme is not null) AtomicFile.AtomicWrite(Path.Combine(backup, "ui_theme.txt"), oldTheme);

            if (Directory.Exists(PromptsPath) && File.GetAttributes(PromptsPath).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("提示词目录是链接，无法安全恢复");
            var originals = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in prepared.Prompts)
            {
                var target = Path.Combine(PromptsPath, item.Key);
                if (File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("本机提示词目录包含链接文件，无法安全恢复");
                var original = File.Exists(target) ? File.ReadAllBytes(target) : null;
                originals.Add(target, original);
                if (original is not null) AtomicFile.AtomicWrite(Path.Combine(backup, "prompts", item.Key), original);
            }

            job.Check();
            var configWritten = false;
            var modified = new List<string>();
            try
            {
                configWritten = true;
                config.Save(restored);
                AtomicFile.AtomicWrite(ThemePath, Encoding.UTF8.GetBytes(prepared.Theme));
                foreach (var item in prepared.Prompts)
                {
                    var target = Path.Combine(PromptsPath, item.Key);
                    AtomicFile.AtomicWrite(target, Encoding.UTF8.GetBytes(item.Value!.GetValue<string>()));
                    modified.Add(target);
                }
                if(prepared.Snapshot!=null)Plugins.RestorePlugins(prepared.Snapshot,plugins,layout,records,job);
            }
            catch
            {
                if (configWritten) config.Save(current);
                RestoreFile(ThemePath, oldTheme);
                foreach (var path in modified) RestoreFile(path, originals[path]);
                throw;
            }
            return backup;
        }
    }

    private static void RestoreFile(string path, byte[]? data)
    {
        if (data is not null) AtomicFile.AtomicWrite(path, data);
        else if (File.Exists(path)) File.Delete(path);
    }

    private static string NormalizeTheme(string value) => value is "light" or "dark" ? value : "system";

    private static void ValidatePromptName(string name)
    {
        if (name.Length is < 1 or > 200 || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':') || name.Any(char.IsControl) ||
            name != Path.GetFileName(name) || name.Any(c => c is '<' or '>' or '"' or '|' or '?' or '*'))
            throw new InvalidDataException("备份中存在非法提示词文件名");
    }
}
