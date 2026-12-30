using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DxCore.Modules;

namespace DxCore.Update;

/// <summary>
/// 在线更新的「包」这一层：查发行版、下分卷、解压校验、补环境包。
/// 不碰安装目录，只写缓存目录 —— 出问题时最坏结果是「下载失败」，旧版照常能用。
///
/// 逐条对齐 updater.py 的行为（错误文案、跳过已下载、校验规则），
/// 因为用户会在新旧两版之间来回，看到的必须是同一套说法。
/// </summary>
internal sealed class PackageService
{
    public const string DefaultRepo = "ldaxing/win";
    public const string EnvRepo = "ldaxing/huanjing";
    public const string EnvInfoFile = "env_info.json";
    public const string FrontendExe = "DxWorkbench.exe";
    public const string CoreExe = "DxCore.exe";

    /// <summary>
    /// 环境层必须带的运行时依赖（1.9.18 起 Python 内核下线，环境层只剩这两件）。
    /// 模型有两个合法位置：新包在 _internal\ddddocr\，老安装也在那儿，
    /// 所以只需要认这一个；node 驱动同理。
    /// </summary>
    public static readonly string[] RequiredEnvFiles =
    {
        Path.Combine("_internal", "playwright", "driver", "node.exe"),
        Path.Combine("_internal", "ddddocr", "common_old.onnx"),
    };

    /// <summary>缺哪些环境层文件（相对路径）。</summary>
    public static List<string> MissingEnv(string dir)
        => RequiredEnvFiles.Where(f => !File.Exists(Path.Combine(dir, f))).ToList();

    private static readonly Regex CodeAssetRe =
        new(@"^DailyCheckin-[\w.\-]*-code\.zip$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LegacyPartRe =
        new(@"^DailyCheckin-[\w.\-]*-part\d+of\d+\.zip$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex EnvPartRe =
        new(@"^DailyCheckin-env-[\w.\-]*-part\d+of\d+\.zip$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex EnvTagRe =
        new(@"^env-v(\d+(?:\.\d+)*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IConfigStore _config;

    public PackageService(IConfigStore config) => _config = config;

    // ---------------------------------------------------------------- 目录
    public static string UpdateRoot()
    {
        var dir = Path.Combine(DailyCheckin.Shared.StoragePaths.CacheDir(), "update");
        var legacy = Path.Combine(DailyCheckin.Shared.StoragePaths.DataDir(), "update");
        if (!Directory.Exists(dir) && Directory.Exists(legacy)
            && !string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
                Directory.Move(legacy, dir);
            }
            catch (Exception) { /* 搬不动就各用各的，不影响功能 */ }
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    public long CacheSize()
    {
        try
        {
            return Directory.EnumerateFiles(UpdateRoot(), "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }
        catch { return 0; }
    }

    /// <summary>
    /// 已解压待安装的更新：{"version","path","code_only"} 或空对象。
    /// 缓存里可能躺着好几个历史版本（以前下过没装的），按版本号取最高的那个 ——
    /// 否则会拿 1.8.0 的老包去盖 1.9.x，替换脚本发现版本对不上就白跑一趟。
    /// </summary>
    public JsonObject StagedInfo()
    {
        try
        {
            var found = new List<(string Version, string Path)>();
            foreach (var dir in Directory.GetDirectories(UpdateRoot()))
            {
                foreach (var cand in new[] { Path.Combine(dir, "stage"), Path.Combine(dir, "stage", "DailyCheckin") })
                {
                    if (File.Exists(Path.Combine(cand, CoreExe)))
                    {
                        found.Add((Path.GetFileName(dir), cand));
                        break;
                    }
                }
            }
            if (found.Count == 0) return new JsonObject();

            var pick = found[0];
            foreach (var item in found.Skip(1))
            {
                if (UpdateVersion.IsNewer(item.Version, pick.Version)) pick = item;
            }
            return new JsonObject
            {
                ["version"] = pick.Version,
                ["path"] = pick.Path,
                ["code_only"] = !Directory.Exists(Path.Combine(pick.Path, "_internal")),
            };
        }
        catch (Exception) { /* 缓存目录读不到就当没有 */ }
        return new JsonObject();
    }

    public JsonObject ClearCache()
    {
        var root = UpdateRoot();
        long freed = 0;
        foreach (var d in Directory.GetDirectories(root))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                    freed += new FileInfo(f).Length;
                Directory.Delete(d, true);
            }
            catch (Exception) { /* 被占用就跳过，下次再清 */ }
        }
        foreach (var f in Directory.GetFiles(root))
        {
            try { freed += new FileInfo(f).Length; File.Delete(f); }
            catch (Exception) { }
        }
        return new JsonObject { ["ok"] = true, ["freed"] = freed, ["cache_bytes"] = CacheSize() };
    }

    // ---------------------------------------------------------------- 配置
    /// <summary>update 节（合并默认值）。</summary>
    public JsonObject UpdateCfg()
    {
        JsonObject cfg;
        try { cfg = _config.Load(); }
        catch (Exception) { cfg = new JsonObject(); }
        var uc = cfg["update"] as JsonObject;
        return new JsonObject
        {
            ["auto_check"] = GiteeApi.Bool(uc?["auto_check"], true),
            ["repo"] = Str(uc?["repo"]),
            ["token"] = Str(uc?["token"]),
            ["skipped_version"] = Str(uc?["skipped_version"]),
        };
    }

    /// <summary>
    /// 令牌明文：只使用用户自己配置的令牌（配置里存的是 DPAPI 密文，手工写进去的明文也认）。
    /// 不再内置任何共享令牌，避免令牌随发行包被提取；公开仓库匿名访问时返回空串。
    /// </summary>
    public static string Token(JsonObject uc)
    {
        var raw = Str(uc["token"]).Trim();
        if (raw.Length == 0) return "";
        try
        {
            var plain = Store.Decrypt(raw).Trim();
            return plain.Length > 0 ? plain : "";
        }
        catch { return raw; }
    }

    /// <summary>用户自己存了令牌没有（界面上的「已保存令牌」按这个算）。</summary>
    public static bool HasUserToken(JsonObject uc) => Str(uc["token"]).Trim().Length > 0;

    private static string Str(JsonNode? node) => GiteeApi.Str(node);

    /// <summary>
    /// 上一次真正可用的令牌。公开仓库匿名访问成功时为空串；
    /// 检查阶段用了用户令牌，紧接着的下载继续复用同一令牌，避免重复读配置。
    /// </summary>
    private string _effectiveToken = "";

    // ---------------------------------------------------------------- 检查
    public JsonObject FetchLatest(string? repo = null, string? token = null)
    {
        var uc = UpdateCfg();
        var name = (repo ?? Str(uc["repo"]) ?? "").Trim().Trim('/');
        if (name.Length == 0) name = DefaultRepo;
        var tok = token ?? Token(uc);
        if (name.Count(c => c == '/') != 1)
            throw new UpdateException($"更新源格式应为「用户名/仓库名」，当前是「{name}」。", "format");

        var url = $"{GiteeApi.Root}/{name}/releases/latest";
        JsonObject data;
        try
        {
            data = GiteeApi.GetObject(url, tok);
        }
        catch (UpdateException e) when (e.Kind == "auth" && tok.Length == 0)
        {
            throw new UpdateException(
                "当前更新源需要访问权限，但本机还没有配置访问令牌。请在「设置与更新 → 关于与更新」下方填写只读令牌，或到官方发行版页面手动下载新版。",
                "auth", e.Detail);
        }
        _effectiveToken = tok;
        var tag = Str(data["tag_name"]);
        if (tag.Length == 0)
            throw new UpdateException("更新源没有可用的发行版（还没发过版本）。", "format");

        var assets = new JsonArray();
        foreach (var node in data["assets"] as JsonArray ?? new JsonArray())
        {
            if (node is not JsonObject a) continue;
            assets.Add(new JsonObject
            {
                ["name"] = Str(a["name"]),
                ["size"] = GiteeApi.Long(a["size"]),
                ["url"] = Str(a["browser_download_url"]),
                ["id"] = GiteeApi.Long(a["id"]),
            });
        }

        return new JsonObject
        {
            ["repo"] = name,
            ["version"] = tag.TrimStart('v', 'V'),
            ["tag"] = tag,
            ["name"] = Str(data["name"]) is { Length: > 0 } n ? n : tag,
            ["notes"] = Str(data["body"]),
            ["created_at"] = Str(data["created_at"]),
            ["release_id"] = GiteeApi.Long(data["id"]),
            ["html_url"] = $"https://gitee.com/{name}/releases/tag/{tag}",
            ["assets"] = assets,
            ["has_token"] = tok.Length > 0,
            ["prerelease"] = GiteeApi.Bool(data["prerelease"]),
        };
    }

    /// <summary>有新版本返回 info（含 current / total_size），否则 null。force=true 忽略「跳过此版本」。</summary>
    public JsonObject? Check(bool force)
    {
        var uc = UpdateCfg();
        var info = FetchLatest(token: null);
        var current = AppInfo.AppVersion;
        info["current"] = current;
        var version = Str(info["version"]);
        if (!UpdateVersion.IsNewer(version, current)) return null;

        info["newer"] = true;
        info["skipped"] = !force && Str(uc["skipped_version"]) == version;

        var parts = PickAssets(info);
        // Gitee 的 releases/latest 不带附件体积，顺手补一下，确认框才能显示「约 xxx MB」
        if (parts.Any(p => GiteeApi.Long(p["size"]) == 0))
        {
            try
            {
                var ids = GiteeApi.AttachIds(Str(info["repo"]), GiteeApi.Long(info["release_id"]), Token(uc));
                foreach (var p in parts)
                {
                    if (GiteeApi.Long(p["size"]) != 0) continue;
                    if (ids.TryGetValue(Str(p["name"]), out var meta) && meta.Size > 0) p["size"] = meta.Size;
                }
            }
            catch (UpdateException) { /* 体积补不上不影响检查更新 */ }
        }

        var names = new JsonArray();
        long total = 0;
        var manifestText = FetchAndVerifyManifest(info, version, Token(uc));
        var manifest = ReleaseSignature.VerifyEnvelope(manifestText, version, "windows", "win-x64");
        foreach (var p in parts)
        {
            var name = Str(p["name"]);
            var declared = manifest.Find(name)
                ?? throw new UpdateException($"签名清单没有绑定更新文件 {name}，已停止更新。", "format");
            if (GiteeApi.Long(p["size"]) > 0 && GiteeApi.Long(p["size"]) != declared.Size)
                throw new UpdateException($"更新文件 {name} 的大小与签名清单不一致，已停止更新。", "format");
            p["size"] = declared.Size;
            p["sha256"] = declared.Sha256;
            names.Add(name);
            total += declared.Size;
        }
        info["parts"] = names;
        info["total_size"] = total;
        info["manifest_envelope"] = manifestText;

        // 代码包结构下，额外告诉界面「环境包要不要一起下」，确认框才能显示真实体积
        var codeOnly = parts.Count > 0 && parts.All(p => CodeAssetRe.IsMatch(Str(p["name"])));
        info["code_only"] = codeOnly;
        if (codeOnly)
        {
            var need = AppInfo.EnvVersion;
            var local = LocalEnvVersion();
            info["env_need"] = need;
            info["env_local"] = local;
            info["env_download"] = local != need;
            if (local != need)
            {
                try
                {
                    var envInfo = FetchEnvRelease(need, Token(uc));
                    var envParts = PickEnvAssets(envInfo);
                    long envSize = 0;
                    var envNames = new JsonArray();
                    foreach (var a in envParts)
                    {
                        envSize += GiteeApi.Long(a["size"]);
                        envNames.Add(Str(a["name"]));
                    }
                    info["env_size"] = envSize;
                    info["total_size"] = total + envSize;
                    info["env_parts"] = envNames;
                }
                catch (Exception)
                {
                    // 查不到环境包大小不影响检查更新，真正下载时才会报错
                    info["env_size"] = 0;
                }
            }
        }
        return info;
    }

    private string FetchAndVerifyManifest(JsonObject info, string version, string token)
    {
        var manifestName = $"DailyCheckin-{version}-manifest.json";
        var asset = (info["assets"] as JsonArray ?? new JsonArray())
            .OfType<JsonObject>()
            .FirstOrDefault(a => string.Equals(Str(a["name"]), manifestName, StringComparison.Ordinal));
        if (asset is null)
            throw new UpdateException($"发行版缺少签名校验清单（{manifestName}），已停止更新。请到官方发行版页面手动下载。", "format");
        var repo = Str(info["repo"]);
        var releaseId = GiteeApi.Long(info["release_id"]);
        var id = GiteeApi.Long(asset["id"]);
        if (id <= 0 && releaseId > 0)
        {
            var ids = GiteeApi.AttachIds(repo, releaseId, token);
            if (ids.TryGetValue(manifestName, out var meta)) id = meta.Id;
        }
        string url;
        if (id > 0 && (token.Length > 0 || Str(asset["url"]).Length == 0))
            url = $"{GiteeApi.Root}/{repo}/releases/{releaseId}/attach_files/{id}/download";
        else
            url = Str(asset["url"]);
        if (url.Length == 0)
            throw new UpdateException("无法获取更新校验清单的下载地址。", "format");
        return GiteeApi.GetText(url, token);
    }

    internal static ReleaseSignature.ReleasePayload VerifyManifestForInfo(JsonObject info)
    {
        var version = Str(info["version"]);
        var envelope = Str(info["manifest_envelope"]);
        if (envelope.Length == 0)
            throw new UpdateException("缺少更新校验清单，请重新检查更新。", "format");
        return ReleaseSignature.VerifyEnvelope(envelope, version, "windows", "win-x64");
    }

    private static List<JsonObject> PickAssets(JsonObject info)
    {
        var assets = (info["assets"] as JsonArray ?? new JsonArray())
            .OfType<JsonObject>().ToList();
        var ver = Str(info["version"]);

        // 新结构：单个代码包（环境包在另一个仓库，按需下载）
        var code = assets.Where(a => CodeAssetRe.IsMatch(Str(a["name"]))).ToList();
        if (code.Count > 0)
        {
            var same = code.Where(a => ver.Length > 0 && Str(a["name"]).Contains(ver)).ToList();
            return (same.Count > 0 ? same : code)
                .OrderBy(a => Str(a["name"]), StringComparer.Ordinal).ToList();
        }

        // 老结构：完整分卷
        var parts = assets.Where(a => LegacyPartRe.IsMatch(Str(a["name"]))).ToList();
        if (parts.Count == 0)
        {
            parts = assets.Where(a =>
            {
                var n = Str(a["name"]).ToLowerInvariant();
                return n.StartsWith("dailycheckin") && n.EndsWith(".zip");
            }).ToList();
        }
        var sameVer = parts.Where(a => ver.Length > 0 && Str(a["name"]).Contains(ver)).ToList();
        return (sameVer.Count > 0 ? sameVer : parts)
            .OrderBy(a => Str(a["name"]), StringComparer.Ordinal).ToList();
    }

    private static List<JsonObject> PickEnvAssets(JsonObject info)
        => (info["assets"] as JsonArray ?? new JsonArray())
            .OfType<JsonObject>()
            .Where(a => EnvPartRe.IsMatch(Str(a["name"])))
            .OrderBy(a => Str(a["name"]), StringComparer.Ordinal)
            .ToList();

    // ---------------------------------------------------------------- 下载
    public List<string> Download(JsonObject info, Action<string, long, long, string>? progress,
                                 Func<bool>? cancel)
    {
        var uc = UpdateCfg();
        var token = _effectiveToken.Length > 0 ? _effectiveToken : Token(uc);
        var parts = PickAssets(info);
        if (parts.Count == 0)
            throw new UpdateException("该发行版没有安装包附件（DailyCheckin-*.zip）。", "format");
        var manifest = VerifyManifestForInfo(info);
        var version = Str(info["version"]);

        var ids = new Dictionary<string, (long Id, long Size)>(StringComparer.Ordinal);
        if (token.Length > 0)
            ids = GiteeApi.AttachIds(Str(info["repo"]), GiteeApi.Long(info["release_id"]), token);

        foreach (var a in parts)
        {
            var name = Str(a["name"]);
            var declared = manifest.Find(name)
                ?? throw new UpdateException($"签名清单没有绑定更新文件 {name}，已停止更新。", "format");
            a["size"] = declared.Size;
            a["sha256"] = declared.Sha256;
        }

        var dest = Path.Combine(UpdateRoot(), version);
        Directory.CreateDirectory(dest);
        try
        {
            File.WriteAllText(Path.Combine(dest, "manifest.json"), Str(info["manifest_envelope"]), new System.Text.UTF8Encoding(false));
        }
        catch (IOException e)
        {
            throw new UpdateException("保存更新校验清单失败：" + e.Message, "io");
        }

        long totalHint = parts.Sum(a => GiteeApi.Long(a["size"]));
        long baseDone = 0;
        var outFiles = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            var a = parts[i];
            var name = Str(a["name"]);
            var size = GiteeApi.Long(a["size"]);
            var declared = manifest.Find(name)!;
            var target = Path.Combine(dest, name);
            var label = $"下载 {i + 1}/{parts.Count}：{name}";

            if (File.Exists(target) && new FileInfo(target).Length == size)
            {
                try
                {
                    ReleaseSignature.VerifyFile(target, declared);
                    progress?.Invoke("download", baseDone + size, Math.Max(totalHint, baseDone + size),
                        $"{label}（已存在，校验通过，跳过）");
                    outFiles.Add(target);
                    baseDone += size;
                    continue;
                }
                catch (UpdateException)
                {
                    try { File.Delete(target); } catch { /* 下一轮下载会覆盖 */ }
                }
            }

            string url;
            if (token.Length > 0)
            {
                if (!ids.TryGetValue(name, out var meta) || meta.Id <= 0)
                    throw new UpdateException($"发行版里找不到附件 {name} 的 id，无法下载。", "format");
                url = $"{GiteeApi.Root}/{Str(info["repo"])}/releases/{GiteeApi.Long(info["release_id"])}"
                      + $"/attach_files/{meta.Id}/download?access_token={Uri.EscapeDataString(token)}";
            }
            else
            {
                url = Str(a["url"]);
                if (url.Length == 0)
                    throw new UpdateException($"附件 {name} 没有下载地址。", "format");
            }

            progress?.Invoke("download", baseDone, Math.Max(totalHint, baseDone), $"{label}  0%");
            DownloadFile(url, target, size, progress, label, baseDone, totalHint, cancel);
            try
            {
                ReleaseSignature.VerifyFile(target, declared);
            }
            catch (UpdateException)
            {
                try { File.Delete(target); } catch { /* 保留原始校验失败提示 */ }
                throw;
            }
            outFiles.Add(target);
            baseDone += size;
        }
        return outFiles;
    }

    private static void DownloadFile(string url, string target, long expected,
                                     Action<string, long, long, string>? progress, string label,
                                     long baseDone, long totalHint, Func<bool>? cancel)
    {
        GiteeApi.Downloader.DownloadAsync(url, target, expected,
            (done, total) => progress?.Invoke("download", baseDone + done,
                total > 0 ? Math.Max(totalHint, baseDone + total) : totalHint, label), cancel)
            .GetAwaiter().GetResult();
    }


    // ---------------------------------------------------------------- 解压校验
    /// <summary>防 zip slip：绝对路径与 .. 一律跳过。</summary>
    public static void SafeExtract(string zipPath, string target)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var root = Path.GetFullPath(target);
        foreach (var entry in zip.Entries)
        {
            var rel = entry.FullName.Replace('\\', '/');
            if (rel.Length == 0 || rel.EndsWith('/')) continue;
            if (Path.IsPathRooted(rel) || rel.Split('/').Contains("..")) continue;
            var full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
        }
    }

    /// <summary>解压分卷到 stage 并校验，返回真正的程序根目录。</summary>
    public string Stage(JsonObject info, List<string> zips, Action<string, long, long, string>? progress)
    {
        var version = Str(info["version"]);
        var manifest = VerifyManifestForInfo(info);
        var stageDir = Path.Combine(UpdateRoot(), version, "stage");
        if (Directory.Exists(stageDir))
        {
            progress?.Invoke("verify", 0, 1, "清理上一次的解压结果…");
            try { Directory.Delete(stageDir, true); } catch (Exception) { }
        }
        Directory.CreateDirectory(stageDir);

        for (var i = 0; i < zips.Count; i++)
        {
            var fileName = Path.GetFileName(zips[i]);
            var declared = manifest.Find(fileName)
                ?? throw new UpdateException($"签名清单没有绑定压缩包 {fileName}，已停止解压。", "format");
            progress?.Invoke("verify", i, zips.Count + 1, $"校验 {i + 1}/{zips.Count}：{fileName}");
            ReleaseSignature.VerifyFile(zips[i], declared);
            progress?.Invoke("verify", i, zips.Count + 1, $"解压 {i + 1}/{zips.Count}：{fileName}");
            try
            {
                SafeExtract(zips[i], stageDir);
            }
            catch (InvalidDataException e)
            {
                throw new UpdateException($"{Path.GetFileName(zips[i])} 已损坏：{e.Message}", "format");
            }
            catch (IOException e)
            {
                throw new UpdateException($"解压失败：{e.Message}", "io");
            }
        }

        var baseDir = stageDir;
        if (!File.Exists(Path.Combine(baseDir, CoreExe)))
        {
            var nested = Path.Combine(baseDir, "DailyCheckin");
            if (File.Exists(Path.Combine(nested, CoreExe))) baseDir = nested;
        }
        if (!File.Exists(Path.Combine(baseDir, CoreExe)))
            throw new UpdateException($"解压后找不到 {CoreExe}（.NET 内核），包不完整。", "format");
        if (!File.Exists(Path.Combine(baseDir, FrontendExe)))
            throw new UpdateException($"解压后找不到 {FrontendExe}（界面程序），包不完整。", "format");

        var hasEnv = Directory.Exists(Path.Combine(baseDir, "_internal"));
        if (hasEnv)
        {
            // 完整包：验证码依赖必须随包下发。以前源码版漏装 ddddocr，
            // 登录时验证码一直刷新，用户完全看不出原因，所以宁可拦在安装前。
            var missing = MissingEnv(baseDir);
            if (missing.Count > 0)
                throw new UpdateException(
                    "这个安装包缺少运行时依赖（" + string.Join("、", missing) + "），"
                    + "装上去浏览器和验证码都用不了，已阻止安装。请重新下载完整分卷。", "format");
        }
        // 代码包（只有几个文件、无 _internal）是正常结构：环境由 EnsureEnv 负责，
        // 这里不能按「文件数太少」判它不完整。

        var infoFile = Path.Combine(baseDir, "build_info.json");
        if (File.Exists(infoFile))
        {
            try
            {
                var built = JsonNode.Parse(File.ReadAllText(infoFile)) as JsonObject;
                var builtVer = Str(built?["version"]);
                if (builtVer.Length > 0 && builtVer != version)
                    throw new UpdateException($"下载到的包版本是 {builtVer}，与发行版 {version} 不一致。", "format");
            }
            catch (UpdateException) { throw; }
            catch (Exception) { /* build_info 坏了不影响解压结果 */ }
        }

        var files = Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories).Count();
        if (hasEnv && files < 50)
            throw new UpdateException($"解压后只有 {files} 个文件，包不完整。", "format");

        progress?.Invoke("verify", zips.Count + 1, zips.Count + 1,
            $"校验通过：{files} 个文件" + (hasEnv ? "" : "（代码包）"));
        return baseDir;
    }

    /// <summary>
    /// 安装前再次校验：从 stage 向上找到本次更新的签名清单，重新验签并核对
    /// 解压出的 build_info 版本、缓存压缩包的 SHA-256。清单缺失或被替换都拒绝安装。
    /// </summary>
    internal static void VerifyStagedForInstall(string stageDir)
    {
        var stage = Path.GetFullPath(stageDir);
        var root = Path.GetFullPath(UpdateRoot()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!stage.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("待安装目录不在更新缓存目录内，已阻止安装。", "format");
        var dir = new DirectoryInfo(stage);
        string? manifestPath = null;
        for (var i = 0; i < 4 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "manifest.json");
            if (File.Exists(candidate)) { manifestPath = candidate; break; }
        }
        if (manifestPath is null)
            throw new UpdateException("缺少更新校验清单，无法确认安装包来源，已阻止安装。", "format");
        var buildInfo = Path.Combine(stage, "build_info.json");
        if (!File.Exists(buildInfo))
            buildInfo = Path.Combine(stage, "DailyCheckin", "build_info.json");
        var built = JsonNode.Parse(File.ReadAllText(buildInfo)) as JsonObject;
        var version = Str(built?["version"]);
        if (version.Length == 0)
            throw new UpdateException("待安装目录缺少版本信息，已阻止安装。", "format");
        var envelope = File.ReadAllText(manifestPath);
        var manifest = ReleaseSignature.VerifyEnvelope(envelope, version, "windows", "win-x64");
        var versionDir = Path.GetDirectoryName(manifestPath)!;
        foreach (var file in manifest.Files)
        {
            var path = Path.Combine(versionDir, file.Name);
            if (!File.Exists(path))
                throw new UpdateException($"更新缓存缺少已签名文件 {file.Name}，请重新下载。", "format");
            ReleaseSignature.VerifyFile(path, file);
        }
    }

    // ---------------------------------------------------------------- 环境包
    /// <summary>本机已装的环境包版本（没有 env_info.json 的老安装返回空串）。</summary>
    public static string LocalEnvVersion()
    {
        try
        {
            // 必须读安装目录而不是程序集目录：DXB_INSTALL_DIR 用于隔离测试，
            // 且内核可能从 backend\ 子目录启动，两种情况下程序集目录都不是安装根。
            var p = Path.Combine(ApplyService.InstallDir(), EnvInfoFile);
            if (!File.Exists(p)) return "";
            var obj = JsonNode.Parse(File.ReadAllText(p)) as JsonObject;
            return Str(obj?["env"]);
        }
        catch { return ""; }
    }

    private static string StageEnvRequirement(string baseDir)
    {
        try
        {
            var p = Path.Combine(baseDir, "build_info.json");
            var obj = JsonNode.Parse(File.ReadAllText(p)) as JsonObject;
            return Str(obj?["env"]);
        }
        catch { return ""; }
    }

    public JsonObject FetchEnvRelease(string envVer, string token = "")
    {
        var tag = $"env-{envVer}";
        var data = GiteeApi.GetObject($"{GiteeApi.Root}/{EnvRepo}/releases/tags/{tag}", token);
        if (Str(data["tag_name"]).Length == 0)
            throw new UpdateException($"环境仓库里没有 {tag} 这个环境包。", "format");
        return new JsonObject
        {
            ["repo"] = EnvRepo,
            ["version"] = envVer,
            ["tag"] = Str(data["tag_name"]),
            ["release_id"] = GiteeApi.Long(data["id"]),
            ["assets"] = CopyAssets(data),
            ["has_token"] = token.Length > 0,
        };
    }

    private static JsonArray CopyAssets(JsonObject release)
    {
        var assets = new JsonArray();
        foreach (var node in release["assets"] as JsonArray ?? new JsonArray())
        {
            if (node is not JsonObject a) continue;
            assets.Add(new JsonObject
            {
                ["name"] = Str(a["name"]),
                ["size"] = GiteeApi.Long(a["size"]),
                ["url"] = Str(a["browser_download_url"]),
                ["id"] = GiteeApi.Long(a["id"]),
            });
        }
        return assets;
    }

    private List<string> DownloadEnv(JsonObject info, string dest, Action<string, long, long, string>? progress,
                                     Func<bool>? cancel)
    {
        var parts = PickEnvAssets(info);
        if (parts.Count == 0)
            throw new UpdateException($"环境包 {Str(info["tag"])} 没有分卷附件。", "format");

        Directory.CreateDirectory(dest);
        long totalHint = parts.Sum(a => GiteeApi.Long(a["size"]));
        long baseDone = 0;
        var outFiles = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            var a = parts[i];
            var name = Str(a["name"]);
            var size = GiteeApi.Long(a["size"]);
            var target = Path.Combine(dest, name);
            var label = $"下载环境包 {i + 1}/{parts.Count}：{name}";

            if (size > 0 && File.Exists(target) && new FileInfo(target).Length == size)
            {
                progress?.Invoke("download", baseDone + size, Math.Max(totalHint, baseDone + size),
                    $"{label}（已存在，跳过）");
                outFiles.Add(target);
                baseDone += size;
                continue;
            }

            var url = Str(a["url"]);
            if (url.Length == 0)
                throw new UpdateException($"环境包附件 {name} 没有下载地址。", "format");
            progress?.Invoke("download", baseDone, Math.Max(totalHint, baseDone), $"{label}  0%");
            DownloadFile(url, target, size, progress, label, baseDone, totalHint, cancel);
            outFiles.Add(target);
            baseDone += size > 0 ? size : new FileInfo(target).Length;
        }
        return outFiles;
    }

    /// <summary>
    /// 保证 stage 里的代码能跑起来：按需补下环境包。
    /// 返回 mode=full（自带环境，替换时全量镜像）/ code（本机环境够用，只覆盖代码）。
    /// </summary>
    public JsonObject EnsureEnv(string stageDir, Action<string, long, long, string>? progress, Func<bool>? cancel)
    {
        var need = StageEnvRequirement(stageDir);
        if (Directory.Exists(Path.Combine(stageDir, "_internal")))
            return new JsonObject { ["mode"] = "full", ["env"] = need, ["downloaded"] = false };
        if (need.Length == 0)
            throw new UpdateException(
                "这个安装包既没有环境层，也没声明需要哪个环境版本，无法判断是否完整。", "format");

        var local = LocalEnvVersion();
        if (local == need)
        {
            progress?.Invoke("verify", 1, 1, $"本机环境已是 {need}，无需下载环境包");
            return new JsonObject { ["mode"] = "code", ["env"] = need, ["downloaded"] = false };
        }

        progress?.Invoke("verify", 0, 1, $"需要环境包 {need}（本机是 {(local.Length > 0 ? local : "未知")}），开始下载…");
        var uc = UpdateCfg();
        var info = FetchEnvRelease(need, Token(uc));
        var dest = Path.Combine(UpdateRoot(), $"env-{need}");
        var zips = DownloadEnv(info, dest, progress, cancel);

        for (var i = 0; i < zips.Count; i++)
        {
            progress?.Invoke("verify", i, zips.Count + 1,
                $"解压环境包 {i + 1}/{zips.Count}：{Path.GetFileName(zips[i])}");
            try
            {
                // stage 根若已叫 DailyCheckin，说明 zip 里带了这一层，解压到父目录才对得上
                var target = Path.GetFileName(stageDir).Equals("DailyCheckin", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(stageDir)!
                    : stageDir;
                SafeExtract(zips[i], target);
            }
            catch (InvalidDataException e)
            {
                throw new UpdateException($"环境包 {Path.GetFileName(zips[i])} 已损坏：{e.Message}", "format");
            }
            catch (IOException e)
            {
                throw new UpdateException($"环境包解压失败：{e.Message}", "io");
            }
        }

        var missing = MissingEnv(stageDir);
        if (missing.Count > 0)
            throw new UpdateException(
                "环境包解压后缺少运行时依赖（" + string.Join("、", missing) + "），已阻止安装。", "format");

        progress?.Invoke("verify", zips.Count + 1, zips.Count + 1, $"环境包 {need} 就绪");
        return new JsonObject { ["mode"] = "full", ["env"] = need, ["downloaded"] = true };
    }

    /// <summary>查环境仓库最新 env-vN。环境仓库是公开的，优先匿名，失败再用令牌。</summary>
    public JsonObject FetchLatestEnv(string token = "")
    {
        JsonObject? Load(string tok)
        {
            var data = GiteeApi.GetArray($"{GiteeApi.Root}/{EnvRepo}/releases?per_page=100", tok);
            JsonObject? best = null;
            var bestVer = "";
            foreach (var node in data)
            {
                if (node is not JsonObject rel) continue;
                var m = EnvTagRe.Match(Str(rel["tag_name"]));
                if (!m.Success) continue;
                var ver = "v" + m.Groups[1].Value;
                if (best is null || UpdateVersion.IsNewer(ver, bestVer))
                {
                    bestVer = ver;
                    best = new JsonObject
                    {
                        ["version"] = ver,
                        ["tag"] = Str(rel["tag_name"]),
                        ["release_id"] = GiteeApi.Long(rel["id"]),
                        ["assets"] = CopyAssets(rel),
                        ["repo"] = EnvRepo,
                        ["notes"] = Str(rel["body"]),
                        ["has_token"] = tok.Length > 0,
                    };
                }
            }
            return best;
        }

        JsonObject? best;
        try
        {
            best = Load("");
        }
        catch (UpdateException)
        {
            if (token.Length == 0) throw;
            best = Load(token);
        }
        if (best is null)
            throw new UpdateException("环境仓库里没有 env-vN 格式的发行版。", "format");

        // Gitee 的列表里 assets 常不带 size，走 attach_files 补；否则界面显示「环境包 0 B」
        try
        {
            var ids = GiteeApi.AttachIds(EnvRepo, GiteeApi.Long(best["release_id"]),
                GiteeApi.Bool(best["has_token"]) ? token : "");
            foreach (var a in (best["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                if (ids.TryGetValue(Str(a["name"]), out var meta) && meta.Size > 0) a["size"] = meta.Size;
            }
        }
        catch (UpdateException) { /* 体积补不上不影响后续下载 */ }
        return best;
    }

    /// <summary>下载并解压指定版本的环境包到独立 stage（不安装）。</summary>
    public JsonObject StageEnvUpdate(string ver, Action<string, long, long, string>? progress, Func<bool>? cancel)
    {
        var baseDir = Path.Combine(UpdateRoot(), $"env-{ver}");
        var uc = UpdateCfg();
        var info = FetchEnvRelease(ver, Token(uc));
        var zips = DownloadEnv(info, baseDir, progress, cancel);

        var stage = Path.Combine(baseDir, "DailyCheckin");
        Directory.CreateDirectory(stage);
        for (var i = 0; i < zips.Count; i++)
        {
            progress?.Invoke("verify", i, zips.Count + 1,
                $"解压环境包 {i + 1}/{zips.Count}：{Path.GetFileName(zips[i])}");
            try
            {
                SafeExtract(zips[i], baseDir);
            }
            catch (InvalidDataException e)
            {
                throw new UpdateException($"环境包 {Path.GetFileName(zips[i])} 已损坏：{e.Message}", "format");
            }
            catch (IOException e)
            {
                throw new UpdateException($"环境包解压失败：{e.Message}", "io");
            }
        }

        var missing = MissingEnv(stage);
        if (missing.Count > 0)
            throw new UpdateException(
                "环境包解压后缺少运行时依赖（" + string.Join("、", missing) + "），已阻止安装。", "format");

        var got = "";
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(Path.Combine(stage, EnvInfoFile))) as JsonObject;
            got = Str(obj?["env"]);
        }
        catch (Exception) { got = ""; }
        if (got != ver)
            throw new UpdateException($"环境包版本不符：期望 {ver}，实际 {(got.Length > 0 ? got : "未知")}。", "format");

        progress?.Invoke("verify", zips.Count + 1, zips.Count + 1, $"环境包 {ver} 就绪");
        return new JsonObject { ["stage"] = stage, ["version"] = ver, ["cache_bytes"] = CacheSize() };
    }
}
