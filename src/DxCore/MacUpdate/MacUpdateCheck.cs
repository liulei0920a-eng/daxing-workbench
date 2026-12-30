using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DxCore.Update;

namespace DxCore.MacUpdate;

/// <summary>
/// 查更新与下载安装包。
///
/// 版本比较按语义版本逐段比（1.9.10 &gt; 1.9.9），资产按「当前架构 + .dmg/.zip」匹配；
/// 同版本重复检查不会重复下载（目标文件大小对得上就跳过）。
/// </summary>
internal static class MacUpdateCheck
{
    /// <summary>
    /// update.check：查 GitHub 最新发行版，比当前版本新就回发行说明 + 匹配到的资产。
    /// force=false 时用户跳过的版本回 skipped=true（界面据此静默）。
    /// </summary>
    public static JsonObject Check(Job job, bool force, MacUpdateSettings settings)
    {
        job.Check();
        job.Status("正在连接 GitHub 更新源…");
        var uc = settings.Cfg();
        var repo = uc["repo"]?.GetValue<string>() ?? MacUpdateSettings.DefaultRepo;
        if (!Regex.IsMatch(repo, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
            throw new UpdateMacError($"更新源格式应为「用户名/仓库名」，当前是「{repo}」。");

        MacUpdateState.Holds["latest"] = null;
        var json = MacUpdateFeed.Latest(repo);
        if (json is null) return PublicUpdates.Empty(repo);
        var tag = json["tag_name"]?.GetValue<string>() ?? "";
        if (tag.Length == 0)
            throw new UpdateMacError("更新源没有可用的发行版（还没发过版本）。");

        var ver = tag.TrimStart('v', 'V');
        var current = AppInfo.AppVersion;
        if (!IsNewer(ver, current))
        {
            MacUpdateState.Holds["latest"] = null;
            MacUpdateState.Holds["staged"] = null;
            return new JsonObject
            {
                ["newer"] = false,
                ["current"] = current,
                ["message"] = $"已是最新版本 v{current}",
                ["repo"] = repo,
            };
        }

        var (assets, pick, size) = PickAssets(json, ver, repo);
        if (pick is null)
        {
            var names = (json["assets"] as JsonArray ?? new JsonArray())
                .Select(a => a?["name"]?.GetValue<string>() ?? "").Take(6);
            throw new UpdateMacError(
                $"新版本 v{ver} 没有 {MacUpdateFeed.Arch} 架构的安装包（{string.Join("、", names)}…）。",
                $"请在 {settings.ReleaseUrl()} 下载适合的包。");
        }

        var pickName = pick["name"]!.GetValue<string>();
        var manifestName = $"DailyCheckin-{ver}-manifest-{MacUpdateFeed.Arch}.json";
        var manifestAsset = (json["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .FirstOrDefault(a => string.Equals(a["name"]?.GetValue<string>(), manifestName, StringComparison.Ordinal));
        if (manifestAsset is null || (manifestAsset["id"]?.GetValue<long>() ?? 0) <= 0)
            throw new UpdateMacError($"发行版缺少签名校验清单（{manifestName}），已停止更新。", $"请在 {settings.ReleaseUrl()} 手动下载。");
        string envelope;
        ReleaseSignature.ReleasePayload manifest;
        try
        {
            envelope = MacUpdateFeed.GetText(
                $"https://api.github.com/repos/{repo}/releases/assets/{manifestAsset["id"]!.GetValue<long>()}");
            manifest = ReleaseSignature.VerifyEnvelope(envelope, ver, "macos", "osx-" + MacUpdateFeed.Arch);
        }
        catch (UpdateException e)
        {
            throw new UpdateMacError(e.Message, e.Detail);
        }
        var declared = manifest.Find(pickName)
            ?? throw new UpdateMacError($"签名清单没有绑定安装包 {pickName}，已停止更新。");
        if (size > 0 && size != declared.Size)
            throw new UpdateMacError($"安装包 {pickName} 的大小与签名清单不一致，已停止更新。");
        pick["size"] = size = declared.Size;
        pick["sha256"] = declared.Sha256;

        var skipped = !force && uc["skipped_version"]?.GetValue<string>() == ver;
        var info = new JsonObject
        {
            ["manifest_envelope"] = envelope,
            ["repo"] = repo,
            ["version"] = ver,
            ["tag"] = tag,
            ["name"] = json["name"]?.GetValue<string>() ?? tag,
            ["notes"] = json["body"]?.GetValue<string>() ?? "",
            ["created_at"] = json["published_at"]?.GetValue<string>() ?? "",
            ["release_id"] = json["id"]?.GetValue<long>() ?? 0,
            ["html_url"] = settings.ReleaseUrl() + "/tag/" + tag,
            ["assets"] = assets,
            ["has_token"] = (uc["token"]?.GetValue<string>() ?? "").Length > 0,
            ["prerelease"] = json["prerelease"]?.GetValue<bool>() ?? false,
            ["current"] = current,
            ["newer"] = true,
            ["skipped"] = skipped,
            ["parts"] = new JsonArray(pick["name"]!.GetValue<string>()),
            ["total_size"] = size,
            ["size"] = size,
            ["env_local"] = AppInfo.EnvVersion,
            ["env_need"] = AppInfo.EnvVersion,
            ["env_download"] = false,
        };

        MacUpdateState.Holds["latest"] = info;
        MacUpdateState.Holds["staged"] = null;
        MacUpdateState.Holds["stageInfo"] = null;
        return info;
    }

    /// <summary>
    /// 从资产列表里挑当前架构的 dmg（优先）或 zip。
    /// 版本号带不带 v 前缀都认，因为历史 tag 两种写法都有。
    /// </summary>
    internal static (JsonArray Assets, JsonObject? Pick, long Size) PickAssets(JsonObject json, string ver, string repo)
    {
        var assets = new JsonArray();
        JsonObject? pick = null;
        var verV = "v" + ver;

        string MatchPrefix(bool v) => $"DailyCheckin-{(v ? verV : ver)}-{MacUpdateFeed.Arch}";

        foreach (var a in json["assets"] as JsonArray ?? new JsonArray())
        {
            var obj = a as JsonObject;
            var name = obj?["name"]?.GetValue<string>() ?? "";
            var isDmg = name.Equals(MatchPrefix(false) + ".dmg", StringComparison.OrdinalIgnoreCase)
                        || name.Equals(MatchPrefix(true) + ".dmg", StringComparison.OrdinalIgnoreCase);
            var isZip = name.Equals(MatchPrefix(false) + ".zip", StringComparison.OrdinalIgnoreCase)
                        || name.Equals(MatchPrefix(true) + ".zip", StringComparison.OrdinalIgnoreCase);
            if (!isDmg && !isZip) continue;
            var id = obj?["id"]?.GetValue<long>() ?? 0;
            var size = obj?["size"]?.GetValue<long>() ?? 0;
            if (id <= 0 || size <= 0) continue;

            var asset = new JsonObject
            {
                ["name"] = name,
                ["size"] = size,
                ["url"] = $"https://api.github.com/repos/{repo}/releases/assets/{id}",
                ["digest"] = obj?["digest"]?.GetValue<string>() ?? "",
            };
            assets.Add(asset);
            if (pick is null || (isDmg && !pick["name"]!.GetValue<string>().EndsWith(".dmg", StringComparison.OrdinalIgnoreCase)))
                pick = asset;
        }
        return (assets, pick, pick?["size"]?.GetValue<long>() ?? 0);
    }

    /// <summary>
    /// update.download：下载匹配到的安装包到 update/&lt;版本&gt;/。
    /// 已经下过且大小对得上就跳过，避免重复拉几十 MB。
    /// </summary>
    public static JsonObject Download(Job job, JsonObject info, MacUpdateSettings settings)
    {
        var ver = info["version"]?.GetValue<string>() ?? "";
        var selectedName = (info["parts"] as JsonArray)?.FirstOrDefault()?.GetValue<string>();
        var pick = (info["assets"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(asset => asset["name"]?.GetValue<string>() == selectedName);
        if (pick is null) throw new UpdateMacError("该发行版没有可下载的安装包。");

        var name = pick["name"]!.GetValue<string>();
        var url = pick["url"]!.GetValue<string>();
        var exSize = pick["size"]?.GetValue<long>() ?? 0;
        var digest = pick["digest"]?.GetValue<string>() ?? "";
        var envelope = info["manifest_envelope"]?.GetValue<string>() ?? "";
        if (envelope.Length == 0)
            throw new UpdateMacError("缺少更新校验清单，请重新检查更新。");
        ReleaseSignature.ReleasePayload manifest;
        try { manifest = ReleaseSignature.VerifyEnvelope(envelope, ver, "macos", "osx-" + MacUpdateFeed.Arch); }
        catch (UpdateException e) { throw new UpdateMacError(e.Message, e.Detail); }
        var declared = manifest.Find(name)
            ?? throw new UpdateMacError($"签名清单没有绑定安装包 {name}，已停止更新。");

        MacUpdateState.Holds["staged"] = null;
        MacUpdateState.Holds["stageInfo"] = null;
        job.Check();
        var dest = Path.Combine(settings.UpdateRoot(), ver);
        Directory.CreateDirectory(dest);
        var target = Path.Combine(dest, name);
        try
        {
            File.WriteAllText(Path.Combine(dest, "manifest.json"), envelope,
                new System.Text.UTF8Encoding(false));
        }
        catch (IOException e)
        {
            throw new UpdateMacError("保存更新校验清单失败：" + e.Message);
        }

        bool CacheValid()
        {
            if (!IsValidAsset(target, exSize, digest)) return false;
            try { ReleaseSignature.VerifyFile(target, declared); return true; }
            catch (UpdateException) { return false; }
        }

        if (CacheValid())
        {
            job.Progress("download", exSize, exSize, $"{name}（已存在，校验通过，跳过）");
        }
        else
        {
            try { if (File.Exists(target)) File.Delete(target); } catch { /* 重新下载会覆盖 */ }
            job.Status($"正在下载 {name}…");
            MacUpdateFeed.DownloadFile(url, target, job, name, declared.Size);
            job.Progress("verify", 0, 1, "正在校验更新包");
            job.Check();
            try
            {
                if (!IsValidAsset(target, declared.Size, digest))
                    throw new UpdateMacError("更新包大小或 SHA-256 校验失败，请重新下载。");
                ReleaseSignature.VerifyFile(target, declared);
            }
            catch (Exception)
            {
                try { File.Delete(target); } catch { /* 保留原始错误 */ }
                throw;
            }
        }
        job.Check();
        job.Progress("verify", 1, 1, "下载与校验完成");

        var stage = new JsonObject
        {
            ["stage"] = target,
            ["version"] = ver,
            ["mode"] = "dmg",
            ["env"] = AppInfo.EnvVersion,
            ["env_downloaded"] = false,
            ["cache_bytes"] = settings.CacheBytes(),
        };
        MacUpdateState.Holds["staged"] = target;
        MacUpdateState.Holds["stageInfo"] = stage;
        return stage;
    }

    internal static void VerifyStagedForInstall(string stage)
    {
        var manifestPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stage))!, "manifest.json");
        if (!File.Exists(manifestPath))
            throw new UpdateMacError("缺少更新校验清单，无法确认安装包来源，已阻止安装。");
        var envelope = File.ReadAllText(manifestPath);
        ReleaseSignature.ReleasePayload manifest;
        var ver = "";
        try
        {
            // 先从磁盘上的 dmg 文件名解析版本，再按当前平台/架构验签；清单内绑定版本会与文件名版本一致。
            var fileName = Path.GetFileName(stage);
            var m = Regex.Match(fileName, @"DailyCheckin-v?(\d+(?:\.\d+)+)-");
            ver = m.Success ? m.Groups[1].Value : "";
            if (ver.Length == 0) throw new UpdateMacError("无法从安装包文件名确认版本，已阻止安装。");
            manifest = ReleaseSignature.VerifyEnvelope(envelope, ver, "macos", "osx-" + MacUpdateFeed.Arch);
            var declared = manifest.Find(fileName)
                ?? throw new UpdateMacError("签名清单没有绑定该安装包，已阻止安装。");
            ReleaseSignature.VerifyFile(stage, declared);
        }
        catch (UpdateException e)
        {
            throw new UpdateMacError(e.Message, e.Detail);
        }
    }

    internal static bool IsValidAsset(string path, long size, string digest)
    {
        if (size <= 0 || !File.Exists(path) || new FileInfo(path).Length != size)
            return false;
        if (string.IsNullOrWhiteSpace(digest)) return true;
        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return false;
        using var stream = File.OpenRead(path);
        return string.Equals(digest[7..], Convert.ToHexString(SHA256.HashData(stream)),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>语义版本比较：逐段比，缺的段补 0。1.9.10 要大于 1.9.9。</summary>
    internal static bool IsNewer(string latest, string current)
    {
        var (a, b) = (Parse(latest), Parse(current));
        var n = Math.Max(a.Count, b.Count);
        while (a.Count < n) a.Add(0);
        while (b.Count < n) b.Add(0);
        for (var i = 0; i < n; i++)
            if (a[i] != b[i]) return a[i] > b[i];
        return false;
    }

    private static List<int> Parse(string v)
    {
        var m = Regex.Match(v, @"(\d+(?:\.\d+)*)");
        if (!m.Success) return new List<int>();
        return m.Groups[1].Value.Split('.').Select(int.Parse).ToList();
    }
}
