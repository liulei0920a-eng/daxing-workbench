using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DxCore.Config;

/// <summary>一个分片文件的状态（config.shards 的返回项）。</summary>
public sealed record ConfigShardFileDto(string Name, string File, bool Exists, long Size);

/// <summary>分片目录总览。</summary>
public sealed record ConfigShardStatusDto(string Dir, int Count, IReadOnlyList<ConfigShardFileDto> Sections);

/// <summary>
/// 一次分片读取的结果。Ok=false 时 Config 里可能有部分数据，调用方必须整体丢弃并回退 config.json。
/// </summary>
public sealed record ConfigShardLoadResult(JsonObject Config, bool Ok, IReadOnlyList<string> Errors);

/// <summary>
/// 按节物理分片落盘：&lt;AppDir&gt;/config/&lt;section&gt;.json，每节一个文件，内容只有该节的 JsonObject。
///
/// 兼容策略：分片是新增的「快路径」，config.json 仍是主协议。
///   * 老用户只有 config.json、没有分片目录 → 走原路径，行为完全不变；
///   * 新版本 SaveConfig 双写，老客户端继续读 config.json；
///   * 分片缺失或损坏 → 回退 config.json，绝不因为分片问题丢配置。
///
/// core 节特殊：它的键在顶层，分片里放「顶层里不属于其它节的所有键」，
/// 包括 _schema_version；这样分片单独读出来也能还原完整配置和结构版本。
/// </summary>
public static class ConfigShards
{
    public const string DirName = "config";

    /// <summary>分片目录。appDir 传 null 时用真实 AppDir；测试传临时目录即可隔离。</summary>
    public static string Dir(string? appDir = null) => Path.Combine(appDir ?? Store.AppDir(), DirName);

    /// <summary>某一节的分片文件路径。节名来自注册表，仍然做一次白名单校验防路径穿越。</summary>
    public static string FileFor(string section, string? appDir = null)
    {
        if (string.IsNullOrEmpty(section) || !section.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new ArgumentException($"非法配置节名：{section}", nameof(section));
        return Path.Combine(Dir(appDir), section + ".json");
    }

    /// <summary>分片目录存在且所有已登记节都有文件，才算完整可用。</summary>
    public static bool HasShards(string? appDir = null)
    {
        var dir = Dir(appDir);
        if (!Directory.Exists(dir)) return false;
        return ConfigSchema.All.All(s => (File.Exists(FileFor(s.Name, appDir)) || IsLegacySectionAddition(s.Name, appDir)));
    }

    // New optional sections must not invalidate a complete older shard set.
    private static bool IsLegacySectionAddition(string section, string? appDir)
    {
        var introduced = section switch { "cloud" => 4, "business" => 5, "xiumi" => 6, _ => 0 };
        if (introduced == 0) return false;
        try { var core = JsonNode.Parse(File.ReadAllText(FileFor("core", appDir))) as JsonObject; return core is not null && (core["_schema_version"]?.GetValue<int>() ?? 0) < introduced; }
        catch { return false; }
    }

    /// <summary>双写基线文件名。放 appDir 根目录、不进 config/，避免被当成分片。</summary>
    private const string BaselineFileName = "config-shards.baseline.json";

    private static string BaselinePath(string? appDir) => Path.Combine(appDir ?? Store.AppDir(), BaselineFileName);

    private static string? HashFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch { return null; }
    }

    private static JsonObject? ReadBaseline(string? appDir)
    {
        try
        {
            var p = BaselinePath(appDir);
            if (!File.Exists(p)) return null;
            return JsonNode.Parse(File.ReadAllText(p, Encoding.UTF8)) as JsonObject;
        }
        catch { return null; }
    }

    /// <summary>
    /// 记下「这次双写完成后」config.json 与每个分片的内容哈希。
    /// Store.SaveConfig 在分片写入前记录 complete=false，全部完成后更新为 true；外部改文件不会碰它，
    /// 所以下一次 LoadConfig 能靠哈希差判定到底是谁被手改了，而不是靠 mtime。
    /// 写不出来就当没有基线，自动退回 mtime 判定，不影响配置读写。
    /// </summary>
    public static void RecordBaseline(string configPath, string? appDir = null)
        => RecordBaseline(configPath, appDir, complete: true);

    public static void RecordBaseline(string configPath, string? appDir, bool complete)
    {
        try
        {
            var shards = new JsonObject();
            foreach (var section in ConfigSchema.All)
            {
                var f = FileFor(section.Name, appDir);
                shards[section.Name] = File.Exists(f) ? HashFile(f) ?? "" : "";
            }
            var baseline = new JsonObject
            {
                ["complete"] = complete,
                ["main"] = File.Exists(configPath) ? HashFile(configPath) ?? "" : "",
                ["shards"] = shards,
            };
            var p = BaselinePath(appDir);
            var tmp = p + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, baseline.ToJsonString(Protocol.Indented), new UTF8Encoding(false));
                File.Move(tmp, p, overwrite: true);   // 同盘 rename，原子替换
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        catch { /* 基线是优化项，写不出来退回 mtime 判定 */ }
    }

    /// <summary>
    /// 纯 mtime 判定，作为「没有基线 / 两边都被外部改过」时的回退。
    /// 双写时 config.json 先写、分片后写 → 正常分片较新；手改 config.json → 主文件较新。
    /// </summary>
    public static bool IsNewerThan(string configPath, string? appDir = null)
    {
        if (!File.Exists(configPath)) return true;   // 没有主文件就只能靠分片
        try
        {
            var main = File.GetLastWriteTimeUtc(configPath);
            foreach (var section in ConfigSchema.All)
            {
                var file = FileFor(section.Name, appDir);
                if (!File.Exists(file)) { if (IsLegacySectionAddition(section.Name, appDir)) continue; return false; }
                if (File.GetLastWriteTimeUtc(file) > main) return true;
            }
        }
        catch
        {
            return false;   // 时间戳读不到就退回主文件，宁可保守
        }
        return false;
    }

    /// <summary>
    /// 分片是否应优先于 config.json。
    ///
    /// 只比 mtime 的旧策略有边界：外部直接改了某个分片但没更新 mtime
    /// （比如从备份还原、拷贝时保留时间戳），那份改动会被较新的主文件吞掉。
    /// 这里用 RecordBaseline 记下的双写后哈希判定「谁被外部改过」：
    ///   * 主文件变了、分片没变 → 用主文件（手改 config.json 仍生效，回归脚本依赖这条）；
    ///   * 分片变了、主文件没变 → 用分片（手改分片生效，完全不看 mtime）；
    ///   * 都没变 → 用分片（双写后的正常快路径，和旧版行为一致）；
    ///   * 都变了 → 信息不足，退回 mtime 判定（平局用主文件，主协议优先）。
    /// 没有基线（老用户升级上来 / 基线损坏）时也退回 mtime，行为与旧版完全一致。
    /// 注意：LoadConfig 读主文件后不刷新基线，否则「主文件被手改」的信号会丢，
    /// 后续每次都该以主文件为准，直到 SaveConfig 重新双写并记新基线。
    /// </summary>
    public static bool PreferShards(string configPath, string? appDir = null)
    {
        if (!File.Exists(configPath)) return HasShards(appDir);   // 没有主文件只能靠分片

        var baseline = ReadBaseline(appDir);
        if (baseline is null) return IsNewerThan(configPath, appDir);

        try
        {
            // 分片有写入失败时，磁盘上可能是新旧数据混合，必须继续读已完整保存的主文件。
            if (baseline["complete"]?.GetValue<bool>() == false) return false;
            var mainHash = HashFile(configPath);
            if (mainHash is null) return false;   // 主文件读不出来，保守不认分片
            var mainChanged = !string.Equals(mainHash,
                baseline["main"]?.GetValue<string>() ?? "", StringComparison.Ordinal);

            var shardsChanged = false;
            var oldShards = baseline["shards"] as JsonObject;
            foreach (var section in ConfigSchema.All)
            {
                var f = FileFor(section.Name, appDir);
                var now = File.Exists(f) ? HashFile(f) ?? "" : "";
                var old = oldShards?[section.Name]?.GetValue<string>() ?? "";
                if (!string.Equals(now, old, StringComparison.Ordinal)) { shardsChanged = true; break; }
            }

            if (mainChanged && !shardsChanged) return false;
            if (!mainChanged && shardsChanged) return true;
            if (!mainChanged && !shardsChanged) return true;
            return IsNewerThan(configPath, appDir);   // 两边都变了：mtime 兜底
        }
        catch
        {
            // 基线文件被外部写坏（字段类型不对等）→ 当没有基线，退回 mtime。
            return IsNewerThan(configPath, appDir);
        }
    }

    internal static ConfigShardLoadResult? RecoverAfterMainFailure()
    {
        try
        {
            if (!HasShards() || ReadBaseline(null)?["complete"]?.GetValue<bool>() == false) return null;
            var recovered = LoadShards();
            return recovered.Ok ? recovered : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 读分片并合并出完整配置。每节单独 try：一节坏了就整体判失败，
    /// 让 Store 回退 config.json，而不是给出一个半截配置。
    /// </summary>
    public static ConfigShardLoadResult LoadShards(string? appDir = null)
    {
        var cfg = ConfigSchema.Defaults();
        var errors = new List<string>();
        foreach (var section in ConfigSchema.All)
        {
            var file = FileFor(section.Name, appDir);
            if (!File.Exists(file))
            {
                if (IsLegacySectionAddition(section.Name, appDir)) continue;
                errors.Add($"缺少分片 {file}");
                continue;
            }
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8));
                if (node is not JsonObject obj)
                {
                    errors.Add($"{section.Name}: 分片顶层不是 JSON 对象");
                    continue;
                }
                if (section.Name == "core")
                {
                    foreach (var kv in obj) cfg[kv.Key] = kv.Value?.DeepClone();
                }
                else
                {
                    cfg[section.Name] = obj.DeepClone();
                }
            }
            catch (Exception e)
            {
                errors.Add($"{section.Name}: {e.Message}");
            }
        }
        return new ConfigShardLoadResult(cfg, errors.Count == 0, errors);
    }

    /// <summary>
    /// 写全部分片。逐节独立写（临时文件 + 原子替换），单节失败只记录、不影响其它节，
    /// 也不回滚已经写好的 config.json —— 调用方负责记日志。
    /// 返回失败原因列表，空列表表示全部成功。
    /// </summary>
    public static IReadOnlyList<string> SaveShards(JsonObject cfg, string? appDir = null)
    {
        var errors = new List<string>();
        string dir;
        try
        {
            dir = Dir(appDir);
            Directory.CreateDirectory(dir);
        }
        catch (Exception e)
        {
            errors.Add($"无法创建分片目录：{e.Message}");
            return errors;
        }

        var nested = ConfigSchema.All.Where(s => s.Name != "core")
            .Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var section in ConfigSchema.All)
        {
            var tmp = "";
            try
            {
                var shard = new JsonObject();
                if (section.Name == "core")
                {
                    // 顶层里除「其它节」以外的键全带上：未知键和 _schema_version 都不会丢。
                    foreach (var kv in cfg)
                        if (!nested.Contains(kv.Key)) shard[kv.Key] = kv.Value?.DeepClone();
                }
                else
                {
                    var node = cfg[section.Name] as JsonObject
                               ?? (JsonObject)section.Defaults.DeepClone();
                    foreach (var kv in node) shard[kv.Key] = kv.Value?.DeepClone();
                }

                tmp = Path.Combine(dir, section.Name + ".json." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(tmp, shard.ToJsonString(Protocol.Indented), new UTF8Encoding(false));
                File.Move(tmp, FileFor(section.Name, appDir), overwrite: true);
            }
            catch (Exception e)
            {
                errors.Add($"{section.Name}: {e.Message}");
            }
            finally
            {
                try { if (tmp.Length > 0 && File.Exists(tmp)) File.Delete(tmp); } catch { /* 临时文件清不掉不影响配置 */ }
            }
        }
        return errors;
    }

    /// <summary>config.shards 用：返回目录、节数与每个分片的存在性/大小。</summary>
    public static ConfigShardStatusDto Describe(string? appDir = null)
    {
        var dir = Dir(appDir);
        var list = new List<ConfigShardFileDto>();
        foreach (var section in ConfigSchema.All)
        {
            var file = FileFor(section.Name, appDir);
            var exists = File.Exists(file);
            long size = 0;
            if (exists)
            {
                try { size = new FileInfo(file).Length; } catch { /* 文件刚好被删/锁住，按 0 报 */ }
            }
            list.Add(new ConfigShardFileDto(section.Name, file, exists, size));
        }
        return new ConfigShardStatusDto(dir, list.Count, list);
    }
}
