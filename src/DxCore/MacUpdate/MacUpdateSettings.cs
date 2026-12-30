using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Modules;

namespace DxCore.MacUpdate;

/// <summary>
/// 进程内的更新会话状态：上次检查到的版本、已下载待安装的包。
///
/// 不落盘是刻意的 —— 重启后「已下载」需要重新确认（用户可能手工删了 dmg），
/// 落盘反而会出现「显示已下载、点安装说文件不存在」。
/// </summary>
internal static class MacUpdateState
{
    /// <summary>latest（检查结果）/ staged（待安装路径）/ stageInfo（下载详情）。</summary>
    public static readonly Dictionary<string, object?> Holds = new();
}

/// <summary>
/// macOS 更新域里不涉及网络和安装的部分：配置读写、状态视图、跳过版本、清缓存、打开链接、环境信息。
///
/// 检查与下载在 <see cref="MacUpdateCheck"/>，挂载安装包在 <see cref="MacUpdateInstall"/>。
/// </summary>
internal sealed class MacUpdateSettings
{
    public const string DefaultRepo = "liulei0920a-eng/daxing-workbench";
    public const string EnvRepo = DefaultRepo;

    private readonly IConfigStore _config;

    public MacUpdateSettings(IConfigStore config) => _config = config;

    /// <summary>更新目录：数据目录下的 update/，下载的 dmg 都放这里。</summary>
    public string UpdateRoot()
    {
        var d = Path.Combine(_config.AppDir, "update");
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>配置视图。repo 为空或还是 Windows 的仓库名时回落默认值。</summary>
    public JsonObject Cfg()
    {
        try
        {
            var sec = _config.Load()["update"] as JsonObject ?? new JsonObject();
            var repo = (sec["repo"]?.GetValue<string>() ?? "").Trim();
            var legacy = repo.Equals("duolexing/daxing-workbench", StringComparison.OrdinalIgnoreCase);
            if (repo.Length == 0 || repo == "ldaxing/win" || legacy) repo = DefaultRepo;
            return new JsonObject
            {
                ["auto_check"] = sec["auto_check"]?.GetValue<bool>() ?? true,
                ["repo"] = repo,
                ["token"] = legacy ? "" : sec["token"]?.GetValue<string>() ?? "",
                ["skipped_version"] = sec["skipped_version"]?.GetValue<string>() ?? "",
            };
        }
        catch (Exception)
        {
            return new JsonObject
            {
                ["auto_check"] = true, ["repo"] = DefaultRepo, ["token"] = "", ["skipped_version"] = "",
            };
        }
    }

    public string Repo() => Cfg()["repo"]?.GetValue<string>() ?? DefaultRepo;

    public string ReleaseUrl() => $"https://github.com/{Repo()}/releases";

    /// <summary>update.info：版本、仓库、令牌是否已配、缓存体积、待安装包。</summary>
    public JsonObject Info()
    {
        var uc = Cfg();
        var staged = MacUpdateState.Holds.ContainsKey("staged") ? (string?)MacUpdateState.Holds["staged"] : "";

        return new JsonObject
        {
            ["version"] = AppInfo.AppVersion,
            ["build"] = AppInfo.AppBuild,
            ["title"] = AppInfo.AppTitle,
            ["describe"] = AppInfo.Describe(),
            ["frozen"] = true,
            ["install_dir"] = _config.AppDir,
            ["release_url"] = ReleaseUrl(),
            ["repo"] = uc["repo"]?.GetValue<string>(),
            ["token_set"] = (uc["token"]?.GetValue<string>() ?? "").Length > 0,
            ["auto_check"] = uc["auto_check"]?.GetValue<bool>() ?? true,
            ["skipped_version"] = uc["skipped_version"]?.GetValue<string>(),
            ["cache_bytes"] = CacheBytes(),
            ["staged"] = staged is { Length: > 0 }
                ? new JsonObject { ["version"] = "", ["path"] = staged }
                : new JsonObject(),
            ["log_path"] = Store.LogPath(),
            ["data_dir"] = _config.AppDir,
            ["config_path"] = Store.ConfigPath(),
        };
    }

    /// <summary>
    /// 保存更新设置。空令牌视为「没改」；要清空令牌必须显式带 clear_token，
    /// 否则「保存一次设置就把令牌弄丢」会很难查。
    /// </summary>
    public JsonObject Save(MacUpdateSaveRequest req)
    {
        _config.Update(cfg =>
        {
            var sec = cfg["update"] as JsonObject ?? new JsonObject();

            if (req.Repo is not null) sec["repo"] = req.Repo.Trim();
            if (req.Token is not null)
            {
                var newTok = req.Token.Trim();
                if (newTok.Length > 0) sec["token"] = Store.Encrypt(newTok);
                else if (req.ClearToken == true) sec["token"] = "";
            }
            if (req.AutoCheck is { } ac) sec["auto_check"] = ac;

            cfg["update"] = sec;
        });
        Store.Log("更新设置已保存（macOS）");
        return Info();
    }

    /// <summary>「跳过这个版本」：下次自动检查不再提示，手动检查仍会提示。</summary>
    public JsonObject Skip(string version)
    {
        _config.Update(cfg =>
        {
            var sec = cfg["update"] as JsonObject ?? new JsonObject();
            sec["skipped_version"] = version;
            cfg["update"] = sec;
        });
        return new JsonObject { ["ok"] = true, ["skipped"] = version };
    }

    /// <summary>清空 update/ 下的所有版本目录与残包，返回释放的字节数。</summary>
    public JsonObject ClearCache()
    {
        var root = UpdateRoot();
        long freed = 0;

        foreach (var d in Directory.GetDirectories(root))
        {
            try
            {
                foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories))
                    freed += new FileInfo(f).Length;
                Directory.Delete(d, true);
            }
            catch (Exception) { }
        }
        foreach (var f in Directory.GetFiles(root))
        {
            try { freed += new FileInfo(f).Length; File.Delete(f); }
            catch (Exception) { }
        }
        return new JsonObject { ["ok"] = true, ["freed"] = freed, ["cache_bytes"] = CacheBytes() };
    }

    public long CacheBytes()
    {
        long n = 0;
        try
        {
            foreach (var f in Directory.GetFiles(UpdateRoot(), "*", SearchOption.AllDirectories))
                n += new FileInfo(f).Length;
        }
        catch (Exception) { }
        return n;
    }

    public static void OpenUrl(string url)
        => Process.Start(new ProcessStartInfo("open") { ArgumentList = { url }, UseShellExecute = false });

    /// <summary>
    /// 环境信息。macOS 的 OCR 模型与浏览器驱动内置在 .app 里，
    /// 随主程序一起更新，所以这里永远报「无需单独更新」。
    /// </summary>
    public static JsonObject EnvInfo() => new()
    {
        ["local"] = AppInfo.EnvVersion,
        ["required"] = AppInfo.EnvVersion,
        ["repo"] = EnvRepo,
        ["release_url"] = $"https://github.com/{EnvRepo}/releases",
        ["has_token"] = false,
        ["cache"] = new JsonObject(),
        ["staged"] = "",
    };
}
