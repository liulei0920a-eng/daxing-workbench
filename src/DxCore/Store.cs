using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Config;

namespace DxCore;

/// <summary>
/// 配置存储 + 本机加密 + 日志。
/// 逐条对应 Python 侧 store.py，配置文件格式必须完全一致（两边要能互读）。
/// 加密：Windows 走 DPAPI，macOS 走 AES-GCM（见 MacPlatform），密文格式不同、
/// 互不通用——换平台需要重新填一次密码，这是有意的。
/// </summary>
public static class Store
{
    public const string AppDirName = "DailyCheckin";
    public static readonly object SyncRoot = new();

    /// <summary>需要 DPAPI 加解密的字段（accounts 里的 password 单独处理）。</summary>
    private static readonly (string Parent, string Key)[] SecretFields =
    {
        ("shop", "password"), ("ai", "key"), ("update", "token"),
        ("xiumi", "portalPassword"),
    };

    /// <summary>只在本机有意义、换机器会误事的缓存字段。</summary>
    private static readonly (string Parent, string Key, JsonNode? Default)[] VolatileFields =
    {
        ("ai", "models_cache", new JsonArray()),
        ("ai", "balance_text", ""),
    };

    private static readonly List<Action<string>> Listeners = new();
    private static readonly object ListenerGate = new();

    // ------------------------------------------------------------ 路径
    public static string AppDir()
    {
        var dir = DailyCheckin.Shared.StoragePaths.DataDir();
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string ConfigPath() => Path.Combine(AppDir(), "config.json");
    public static string LogPath() => Path.Combine(AppDir(), "app.log");
    public static string LogBackupPath() => Path.Combine(AppDir(), "app.log.1");

    /// <summary>单个日志文件上限，超了滚一份 .1（只留一份备份）。</summary>
    private const long LogMaxBytes = 5L * 1024 * 1024;

    /// <summary>已写字节数的本地估算，-1 表示还没和磁盘对齐过。省掉每次写都 stat 一次。</summary>
    private static long _logBytes = -1;

    public static string ProfilesDir()
    {
        var d = Path.Combine(AppDir(), "profiles");
        Directory.CreateDirectory(d);
        return d;
    }

    public static string StatePath() => Path.Combine(AppDir(), "state.json");

    // ------------------------------------------------------------ 本机加密
    public static string Encrypt(string text)
    {
        if (!OperatingSystem.IsWindows()) return MacPlatform.Encrypt(text);
        var raw = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(raw);
    }

    public static string Decrypt(string b64)
    {
        if (!OperatingSystem.IsWindows()) return MacPlatform.Decrypt(b64);
        var raw = ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(raw);
    }

    private static string TryConvert(string value, Func<string, string> conv)
    {
        if (string.IsNullOrEmpty(value)) return "";
        try { return conv(value); }
        catch { return ""; }
    }

    // ------------------------------------------------------------ 默认配置
    /// <summary>
    /// 默认配置。结构定义在 ConfigSchema（按模块分节登记），这里只是转发。
    /// 键名、层级、默认值必须与 Python 侧 DEFAULT_CONFIG 完全一致，
    /// 否则老用户升上来会丢字段。
    /// </summary>
    public static JsonObject DefaultConfig() => ConfigSchema.Defaults();

    // ------------------------------------------------------------ 读写
    /// <summary>物理分片目录（config/），rpc config.shards 也用这个口径。</summary>
    public static string ConfigShardDir() => ConfigShards.Dir(AppDir());

    public static JsonObject LoadConfig()
    {
        lock (SyncRoot)
        {
        JsonObject? saved = null;

        // 0) 分片优先，但要完整且「没被主文件反超」才认。缺一节/坏一节都当没有分片，
        //    老用户（只有 config.json）走的还是下面原来的单文件路径。
        //    PreferShards 用双写后的哈希基线判定谁被外部改过：手改 config.json 或手改分片
        //    都能读到，不再只看 mtime；没有基线时回退原来的 mtime 判定。
        var p = ConfigPath();
        if (!ConfigStorage.IsSingleFile && ConfigShards.HasShards())
        {
            if (ConfigShards.PreferShards(p))
            {
                var shards = ConfigShards.LoadShards();
                if (shards.Ok) saved = shards.Config;
                else Log("[配置] 分片损坏，回退 config.json：" + string.Join("；", shards.Errors));
            }
            else
                Log("[配置] config.json 被改过或分片较旧，以主文件为准（忽略分片）");
        }

        // 1) 老路径：config.json 始终是主协议，导入导出/备份/老版本都读它。
        if (saved is null && File.Exists(p))
        {
            try
            {
                saved = JsonNode.Parse(File.ReadAllText(p, Encoding.UTF8)) as JsonObject;
            }
            catch
            {
                // 配置损坏时退回默认，不让程序起不来
            }
            if (saved is null && !ConfigStorage.IsSingleFile && ConfigShards.RecoverAfterMainFailure() is { } recovered)
            {
                saved = recovered.Config;
                Log("[配置] 主文件无法读取，已从完整分片恢复配置");
            }
        }

        if (saved is null && ConfigStorage.IsSingleFile) saved = ConfigStorage.ReadRecovery();

        if (saved is not null)
        {
            var cfg = Merge(DefaultConfig(), saved);

            // 1) 结构规整：用户手改坏了、或者老版本写进来的类型不对，
            //    这里强制回默认，保证界面拿到的永远是可用结构。
            ConfigMigration.Normalize(cfg);

            // 2) 结构版本迁移：落后就补新字段，先备份再写盘。
            //    失败最多是少补一个字段，绝不让程序起不来。
            var steps = ConfigMigration.Upgrade(cfg, out var fromVersion);
            if (steps.Count > 0)
            {
                BackupConfig(fromVersion);
                SaveConfig(cfg);
                Log($"[配置] 结构迁移 v{fromVersion}→v{ConfigSchema.Version}：" +
                    string.Join("；", steps));
            }
            return cfg;
        }
        return DefaultConfig();
        }
    }

    public static void SaveConfig(JsonObject cfg)
    {
        lock (SyncRoot)
        {
        var p = ConfigPath();
        if (ConfigStorage.IsSingleFile) ConfigStorage.PreserveCurrent();
        var tmp = p + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(tmp, cfg.ToJsonString(Protocol.Indented), new UTF8Encoding(false));
            File.Move(tmp, p, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }

        if (ConfigStorage.IsSingleFile) return;
        // Persist the fallback before touching shards, including the crash window between shard writes.
        ConfigShards.RecordBaseline(p, appDir: null, complete: false);
        var errors = ConfigShards.SaveShards(cfg);
        foreach (var err in errors)
            Log($"[配置] 分片写入失败：{err}");

        // 双写完成后记内容哈希基线。LoadConfig 靠它区分「手改主文件」和「手改分片」，
        // 不再单纯依赖 mtime；写基线失败不影响配置本身。
        if (errors.Count == 0) ConfigShards.RecordBaseline(p);
        }
    }

    /// <summary>
    /// 迁移前备份配置。文件名带起始版本与时间戳，出问题用户能直接拿回去覆盖。
    /// 备份失败不阻断迁移（只是少一层保险）。
    /// </summary>
    public static string BackupConfig(int fromVersion, string reason = "schema")
    {
        lock (SyncRoot)
        {
        try
        {
            var p = ConfigPath();
            if (!File.Exists(p)) return "";
            var bp = Path.Combine(Path.GetDirectoryName(p)!,
                $"config.bak-{reason}{fromVersion}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(p, bp, overwrite: true);
            return bp;
        }
        catch { return ""; }
        }
    }

    /// <summary>patch 覆盖 base；对象递归合并，数组与标量整体替换（与 Python _deep_merge 一致）。</summary>
    public static JsonObject Merge(JsonObject baseObj, JsonObject patch)
    {
        var outObj = baseObj.DeepClone().AsObject();
        foreach (var kv in patch)
        {
            if (kv.Value is JsonObject po && outObj[kv.Key] is JsonObject bo)
                outObj[kv.Key] = Merge(bo, po);
            else
                outObj[kv.Key] = kv.Value?.DeepClone();
        }
        return outObj;
    }

    public static JsonObject LoadState()
    {
        lock (SyncRoot)
        {
        try
        {
            return JsonNode.Parse(File.ReadAllText(StatePath(), Encoding.UTF8)) as JsonObject ?? new JsonObject();
        }
        catch { return new JsonObject(); }
    
        }
    }

    public static void SaveState(JsonObject state)
    {
        lock (SyncRoot)
        {
        try { File.WriteAllText(StatePath(), state.ToJsonString(Protocol.Indented), new UTF8Encoding(false)); }
        catch { /* 状态写不进去不影响主流程 */ }
    
        }
    }

    // ------------------------------------------------------------ 密钥处理
    /// <summary>把配置里所有密钥字段按 conv 处理一遍（导出解密 / 导入加密），返回深拷贝。</summary>
    public static JsonObject SecretConvert(JsonObject cfg, Func<string, string> conv)
        => SecretConvert(cfg, conv, SecretFields, strict: false);

    /// <summary>数据库备份需要跨机器搬运所有已知凭据，包括独立的发布令牌。任何密钥转换失败都中止。</summary>
    internal static JsonObject PortableSecretConvert(JsonObject cfg, Func<string, string> conv)
        => SecretConvert(cfg, conv, SecretFields.Concat(new[] { ("release", "gitee_token"), ("release", "github_token") }), strict: true);

    private static JsonObject SecretConvert(JsonObject cfg, Func<string, string> conv,
        IEnumerable<(string Parent, string Key)> fields, bool strict)
    {
        string ConvertSecret(string value)
        {
            if (!strict) return TryConvert(value, conv);
            try { return conv(value); }
            catch (Exception) { throw new InvalidDataException("配置中有无法转换的本机凭据，请重新保存对应的密码或令牌后再试"); }
        }
        var outObj = cfg.DeepClone().AsObject();
        if (outObj["accounts"] is JsonArray accounts)
        {
            foreach (var acc in accounts)
            {
                if (acc is JsonObject ao && ao["password"] is JsonValue pv && pv.TryGetValue<string>(out var pw) && !string.IsNullOrEmpty(pw))
                    ao["password"] = ConvertSecret(pw);
            }
        }
        if (outObj["xiumi"] is JsonObject xiumi)
        {
            foreach (var arrayKey in new[] { "accounts", "portalAccounts" })
            {
                if (xiumi[arrayKey] is not JsonArray xiumiAccounts) continue;
                foreach (var acc in xiumiAccounts)
                {
                    if (acc is JsonObject ao && ao["password"] is JsonValue pv && pv.TryGetValue<string>(out var pw) && !string.IsNullOrEmpty(pw))
                        ao["password"] = ConvertSecret(pw);
                }
            }
        }
        foreach (var (parent, key) in fields)
        {
            if (outObj[parent] is JsonObject d && d[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s))
                d[key] = ConvertSecret(s);
        }
        return outObj;
    }

    private static string PortalAccountKey(string portal, string username)
    {
        var address = portal.Trim();
        if (address.Length > 0)
        {
            if (!address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
                address = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        }
        return address + "|" + username.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// 导入的是「不含密码」的导出文件时，本机原有的密码别被清空。
    /// 账号按 username 对回本机的密文；店铺账号一致才保留；AI Key / 令牌直接沿用。
    /// </summary>
    public static JsonObject KeepMissingSecrets(JsonObject newCfg, JsonObject oldCfg)
    {
        var oldByUser = new Dictionary<string, string>();
        if (oldCfg["accounts"] is JsonArray oldAccs)
        {
            foreach (var acc in oldAccs)
            {
                if (acc is JsonObject ao && ao["username"]?.GetValue<string>() is { Length: > 0 } u)
                    oldByUser[u] = ao["password"]?.GetValue<string>() ?? "";
            }
        }
        if (newCfg["accounts"] is JsonArray newAccs)
        {
            foreach (var acc in newAccs)
            {
                if (acc is not JsonObject ao) continue;
                var cur = ao["password"]?.GetValue<string>() ?? "";
                if (cur.Length > 0) continue;
                var user = ao["username"]?.GetValue<string>() ?? "";
                ao["password"] = oldByUser.TryGetValue(user, out var old) ? old : "";
            }
        }
        if (oldCfg["xiumi"] is JsonObject oldXiumi && newCfg["xiumi"] is JsonObject newXiumi)
        {
            var oldXiumiUsers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (oldXiumi["accounts"] is JsonArray oldXAccounts)
            {
                foreach (var acc in oldXAccounts)
                    if (acc is JsonObject ao && ao["username"]?.GetValue<string>() is { Length: > 0 } u)
                        oldXiumiUsers[u] = ao["password"]?.GetValue<string>() ?? "";
            }
            if (newXiumi["accounts"] is JsonArray newXAccounts)
            {
                foreach (var acc in newXAccounts)
                {
                    if (acc is not JsonObject ao) continue;
                    var cur = ao["password"]?.GetValue<string>() ?? "";
                    if (cur.Length > 0) continue;
                    var user = ao["username"]?.GetValue<string>() ?? "";
                    if (oldXiumiUsers.TryGetValue(user, out var old)) ao["password"] = old;
                }
            }
            var oldPortalPasswords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (oldXiumi["portalAccounts"] is JsonArray oldPortalAccounts)
            {
                foreach (var acc in oldPortalAccounts)
                {
                    if (acc is not JsonObject ao) continue;
                    var user = ao["username"]?.GetValue<string>() ?? "";
                    if (user.Length == 0) continue;
                    oldPortalPasswords[PortalAccountKey(ao["portal"]?.GetValue<string>() ?? "", user)] =
                        ao["password"]?.GetValue<string>() ?? "";
                }
            }
            var legacyUser = oldXiumi["portalUsername"]?.GetValue<string>() ?? "";
            var legacyPassword = oldXiumi["portalPassword"]?.GetValue<string>() ?? "";
            if (legacyUser.Length > 0 && legacyPassword.Length > 0 && oldXiumi["portalAccounts"] is not JsonArray)
                oldPortalPasswords[PortalAccountKey(oldXiumi["portal"]?.GetValue<string>() ?? "", legacyUser)] = legacyPassword;
            if (newXiumi["portalAccounts"] is JsonArray newPortalAccounts)
            {
                foreach (var acc in newPortalAccounts)
                {
                    if (acc is not JsonObject ao) continue;
                    var cur = ao["password"]?.GetValue<string>() ?? "";
                    if (cur.Length > 0) continue;
                    var user = ao["username"]?.GetValue<string>() ?? "";
                    if (user.Length == 0) continue;
                    var key = PortalAccountKey(ao["portal"]?.GetValue<string>() ?? "", user);
                    if (oldPortalPasswords.TryGetValue(key, out var old)) ao["password"] = old;
                }
            }
        }
        foreach (var (parent, key) in SecretFields)
        {
            if (newCfg[parent] is not JsonObject newD || oldCfg[parent] is not JsonObject oldD) continue;
            if (!string.IsNullOrEmpty(newD[key]?.GetValue<string>())) continue;
            var sameUser = parent != "shop"
                           || (newD["username"]?.GetValue<string>() ?? "") == (oldD["username"]?.GetValue<string>() ?? "");
            if (sameUser) newD[key] = oldD[key]?.DeepClone();
        }
        return newCfg;
    }

    /// <summary>把只读标记（password_set 之类）从待写盘的数据里剔掉。</summary>
    public static JsonObject StripFlags(JsonObject cfg)
    {
        var outObj = cfg.DeepClone().AsObject();
        if (outObj["accounts"] is JsonArray accounts)
            foreach (var acc in accounts)
                if (acc is JsonObject ao) ao.Remove("password_set");
        if (outObj["xiumi"] is JsonObject xiumi)
        {
            foreach (var arrayKey in new[] { "accounts", "portalAccounts" })
            {
                if (xiumi[arrayKey] is not JsonArray xiumiAccounts) continue;
                foreach (var acc in xiumiAccounts)
                    if (acc is JsonObject ao) ao.Remove("password_set");
            }
        }
        foreach (var (parent, key) in SecretFields)
            if (outObj[parent] is JsonObject d) d.Remove($"{key}_set");
        return outObj;
    }

    /// <summary>
    /// 给前端看的配置：密文一律清空，只留「有没有设置」的布尔标记。
    /// 密文只在本机 DPAPI 下有意义，传给界面既没用又危险。
    /// </summary>
    public static JsonObject PublicConfig(JsonObject cfg)
    {
        var outObj = cfg.DeepClone().AsObject();
        var publicAccounts = new JsonArray();
        if (outObj["accounts"] is JsonArray accounts)
        {
            foreach (var acc in accounts)
            {
                if (acc is not JsonObject ao) continue;
                publicAccounts.Add(new JsonObject
                {
                    ["label"] = ao["label"]?.DeepClone() ?? "",
                    ["username"] = ao["username"]?.DeepClone() ?? "",
                    ["enabled"] = ao["enabled"] is null || ao["enabled"]!.GetValue<bool>(),
                    ["password_set"] = !string.IsNullOrEmpty(ao["password"]?.GetValue<string>()),
                });
            }
        }
        outObj["accounts"] = publicAccounts;
        if (outObj["xiumi"] is JsonObject xiumi)
        {
            if (xiumi["accounts"] is JsonArray xiumiAccounts)
            {
                var publicXiumiAccounts = new JsonArray();
                foreach (var acc in xiumiAccounts)
                {
                    if (acc is not JsonObject ao) continue;
                    publicXiumiAccounts.Add(new JsonObject
                    {
                        ["label"] = ao["label"]?.DeepClone() ?? "",
                        ["username"] = ao["username"]?.DeepClone() ?? "",
                        ["enabled"] = ao["enabled"] is null || ao["enabled"]!.GetValue<bool>(),
                        ["password_set"] = !string.IsNullOrEmpty(ao["password"]?.GetValue<string>()),
                    });
                }
                xiumi["accounts"] = publicXiumiAccounts;
            }
            if (xiumi["portalAccounts"] is JsonArray portalAccounts)
            {
                var publicPortalAccounts = new JsonArray();
                foreach (var acc in portalAccounts)
                {
                    if (acc is not JsonObject ao) continue;
                    publicPortalAccounts.Add(new JsonObject
                    {
                        ["label"] = ao["label"]?.DeepClone() ?? "",
                        ["portal"] = ao["portal"]?.DeepClone() ?? "",
                        ["username"] = ao["username"]?.DeepClone() ?? "",
                        ["enabled"] = ao["enabled"] is null || ao["enabled"]!.GetValue<bool>(),
                        ["lang"] = ao["lang"]?.DeepClone() ?? "zh",
                        ["account"] = ao["account"]?.DeepClone() ?? "",
                        ["category"] = ao["category"]?.DeepClone() ?? "",
                        ["password_set"] = !string.IsNullOrEmpty(ao["password"]?.GetValue<string>()),
                    });
                }
                xiumi["portalAccounts"] = publicPortalAccounts;
            }
        }
        foreach (var (parent, key) in SecretFields)
        {
            if (outObj[parent] is JsonObject d)
            {
                d[$"{key}_set"] = !string.IsNullOrEmpty(d[key]?.GetValue<string>());
                d[key] = "";
            }
        }
        return outObj;
    }

    // ------------------------------------------------------------ 配置导出 / 导入
    public const int ExportFormat = 1;

    /// <summary>把当前配置写成可跨机器带走的 JSON，返回写出去的 payload。默认脱敏，不含任何密码与 Key。</summary>
    public static JsonObject ExportConfig(string path, bool includeSecrets = false)
    {
        var cfg = LoadConfig();
        var data = includeSecrets
            ? SecretConvert(cfg, Decrypt)
            : SecretConvert(cfg, _ => "");
        data = StripVolatile(data);

        var payload = new JsonObject
        {
            ["_app"] = AppInfo.AppName,
            ["_format"] = ExportFormat,
            ["_exported_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["_includes_secrets"] = includeSecrets,
            ["_note"] = includeSecrets
                ? "包含账号密码与 Key 的明文，只在两台自己的电脑之间用，别外发"
                : "不含账号密码与 Key，导入后需要重新填写",
            ["config"] = data,
        };
        File.WriteAllText(path, payload.ToJsonString(Protocol.Indented), new UTF8Encoding(false));
        return payload;
    }

    /// <summary>读导出文件；结构不对抛异常。</summary>
    public static JsonObject ReadExport(string path)
    {
        JsonNode? obj;
        try
        {
            obj = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"不是合法的 JSON：{e.Message}");
        }
        return ValidateExport(obj);
    }

    internal static JsonObject ValidateExport(JsonNode? obj)
    {
        if (obj is not JsonObject o || o["config"] is not JsonObject)
            throw new ArgumentException("配置备份缺少有效的配置内容");
        if (o["_format"] is JsonValue fv && (!fv.TryGetValue<int>(out var format) || format != ExportFormat))
            throw new ArgumentException("此配置文件版本不受支持，请使用格式 1 的导出文件");
        var cfg = o["config"]!.AsObject();
        foreach (var key in new[] { "shop", "gallery", "update", "ai", "toolbox", "business", "release", "cloud" })
            if (cfg[key] is not null && cfg[key] is not JsonObject)
                throw new ArgumentException($"配置项 {key} 必须是对象");
        if (cfg["accounts"] is not null && cfg["accounts"] is not JsonArray)
            throw new ArgumentException("账号列表必须是数组");
        if (cfg["accounts"] is JsonArray accounts)
        {
            var users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var account in accounts)
            {
                if (account is not JsonObject ao || ao["username"] is not JsonValue uv ||
                    !uv.TryGetValue<string>(out var user) || string.IsNullOrWhiteSpace(user))
                    throw new ArgumentException("配置里存在空账号");
                if (!users.Add(user.Trim())) throw new ArgumentException("配置里有重复账号");
            }
        }
        return o;
    }

    /// <summary>导入导出文件：密钥重新用本机 DPAPI 加密，写盘前备份旧配置。</summary>
    public static JsonObject ImportConfig(string path, bool backup = true, bool fixPaths = false)
    {
        lock (Store.SyncRoot)
        {
            var obj = ReadExport(path);
            var oldCfg = LoadConfig();
            var includesSecrets = obj["_includes_secrets"]?.GetValue<bool>() ?? false;

            var data = (JsonObject)obj["config"]!;
            if (fixPaths) ConfigTransfer.AdaptPaths(data, create: true);
            data = includesSecrets ? SecretConvert(data, Encrypt) : SecretConvert(data, _ => "");
            data = KeepMissingSecrets(data, oldCfg);
            data = StripVolatile(data);
            data = KeepLocalVolatile(data, oldCfg);

            var backupPath = "";
            var cfgPath = ConfigPath();
            if (backup && File.Exists(cfgPath))
            {
                try
                {
                    var bp = Path.Combine(Path.GetDirectoryName(cfgPath)!,
                        $"config.bak-{DateTime.Now:yyyyMMdd-HHmmssfff}.json");
                    File.Copy(cfgPath, bp, overwrite: true);
                    backupPath = bp;
                }
                catch (Exception) { backupPath = ""; }
            }

            SaveConfig(data);
            return new JsonObject
            {
                ["config"] = LoadConfig(),
                ["includes_secrets"] = includesSecrets,
                ["exported_at"] = obj["_exported_at"]?.GetValue<string>() ?? "",
                ["app"] = obj["_app"]?.GetValue<string>() ?? "",
                ["backup"] = backupPath,
            };
        }
    }

    private static JsonObject StripVolatile(JsonObject cfg)
    {
        foreach (var (parent, key, def) in VolatileFields)
            if (cfg[parent] is JsonObject d) d[key] = def?.DeepClone();
        return cfg;
    }

    /// <summary>缓存类字段一律用本机现有的：模型下拉、余额不该被别的机器（或空值）冲掉。</summary>
    private static JsonObject KeepLocalVolatile(JsonObject newCfg, JsonObject oldCfg)
    {
        foreach (var (parent, key, def) in VolatileFields)
        {
            if (newCfg[parent] is not JsonObject newD) continue;
            var oldV = (oldCfg[parent] as JsonObject)?[key]?.DeepClone() ?? def?.DeepClone();
            var newV = newD[key];
            var newEmpty = newV is null
                           || (newV is JsonArray a && a.Count == 0)
                           || (newV is JsonValue v && v.TryGetValue<string>(out var s) && s.Length == 0);
            if (newEmpty) newD[key] = oldV;
        }
        return newCfg;
    }

    // ------------------------------------------------------------ 日志
    public static void AddLogListener(Action<string> fn)
    {
        lock (ListenerGate)
        {
            if (!Listeners.Contains(fn)) Listeners.Add(fn);
        }
    }

    public static void Log(string msg, bool alsoStderr = true)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}";
        if (alsoStderr)
        {
            try { Console.Error.WriteLine(line); } catch { /* stderr 已关闭 */ }
        }
        try
        {
            var bytes = Encoding.UTF8.GetByteCount(line) + 1;
            lock (SyncRoot)
            {
                var p = LogPath();
                if (_logBytes < 0) _logBytes = File.Exists(p) ? new FileInfo(p).Length : 0;
                if (_logBytes + bytes > LogMaxBytes) RollLog(p);
                File.AppendAllText(p, line + "\n", new UTF8Encoding(false));
                _logBytes += bytes;
            }
        }
        catch { /* 日志写不进去不能影响主流程 */ }

        Action<string>[] snapshot;
        lock (ListenerGate) snapshot = Listeners.ToArray();
        foreach (var fn in snapshot)
        {
            try { fn(line); } catch { /* 监听器异常不能影响写日志 */ }
        }
    }

    /// <summary>滚到 app.log.1。滚不动（被占用）就让文件继续长，绝不能因此丢日志。</summary>
    private static void RollLog(string path)
    {
        try
        {
            if (File.Exists(path)) File.Move(path, LogBackupPath(), overwrite: true);
        }
        catch { /* 下一次写入再试 */ }
        _logBytes = 0;
    }

    /// <summary>
    /// 读最后 limit 行。日志可能有几十 MB，整份 ReadAllLines 会让界面卡一下，
    /// 这里只留一个 limit 大小的环形缓冲；FileShare.ReadWrite 是为了不挡正在写日志的进程。
    /// </summary>
    public static string[] TailLog(int limit)
    {
        if (limit <= 0) limit = 200;
        var p = LogPath();
        if (!File.Exists(p)) return Array.Empty<string>();

        var buf = new Queue<string>(limit);
        using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (buf.Count == limit) buf.Dequeue();
            buf.Enqueue(line);
        }
        return buf.ToArray();
    }

    public static JsonObject ClearLog()
    {
        var p = LogPath();
        long freed = 0;
        try
        {
            if (File.Exists(p))
            {
                freed = new FileInfo(p).Length;
                File.WriteAllText(p, "", new UTF8Encoding(false));
            }
            _logBytes = 0;   // 不清零的话下一次写入会误判成「已超上限」而立刻轮转
            return new JsonObject { ["ok"] = true, ["freed"] = freed, ["path"] = p };
        }
        catch (Exception e)
        {
            return new JsonObject { ["ok"] = false, ["freed"] = 0, ["path"] = p, ["error"] = e.Message };
        }
    }

    /// <summary>由用户名派生的安全目录名（与 Python 一致：sha1 前 16 位十六进制）。</summary>
    public static string AccountSlug(string username)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(username));
        return Convert.ToHexString(bytes).ToLowerInvariant()[..16];
    }
}
