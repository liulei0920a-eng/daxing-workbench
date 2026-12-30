using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Update;

// ---------------------------------------------------------------- 请求契约
// 字段名即前端 JSON 参数名（大小写不敏感）；可空表示「没传」，与传 null 等价。

/// <summary>update.check：force=true 时忽略「跳过此版本」。</summary>
public sealed record UpdateCheckRequest(bool? Force);

/// <summary>update.download：无参数（用上一次 check 的结果）。</summary>
public sealed record UpdateDownloadRequest;

/// <summary>update.install：stage 为空则用本地已解压的那份。</summary>
public sealed record UpdateInstallRequest(string? Stage);

public sealed record UpdateSkipRequest(string? Version);

/// <summary>update.save：只写传入的字段。</summary>
public sealed record UpdateSaveRequest(string? Repo, string? Token, bool? ClearToken, bool? AutoCheck);

public sealed record EnvDownloadRequest(string? Version);

public sealed record EnvInstallRequest(string? Stage);

/// <summary>
/// 关于与更新（P6：update.* 13 个方法从 Python 桥全部迁到 .NET）。
///
/// 分层：
///   * <see cref="PackageService"/> —— 查发行版 / 下载 / 解压校验 / 环境包，只写缓存目录；
///   * <see cref="ApplyService"/>   —— 生成替换脚本、脱离启动，唯一会动安装目录的地方；
///   * 本模块 —— 协议形状、任务编排、退出时机。
///
/// 这样切分是为了让「出错最坏结果」可预测：前两层出错只是下载失败，旧版照常能用；
/// 只有用户明确点「立即安装」才会走到第三层。
/// </summary>
public sealed class UpdateModule : IDxModule
{
    private readonly PackageService _pkg;
    private readonly ITaskRunner _tasks;

    /// <summary>最近一次 check 的结果（download 要用）。</summary>
    private JsonObject? _cacheInfo;

    /// <summary>最近一次 envCheck 的结果 + 已下载的 stage。</summary>
    private JsonObject? _envCache;
    private string _envStaged = "";

    public UpdateModule(IConfigStore config, ITaskRunner tasks)
    {
        _pkg = new PackageService(config);
        _tasks = tasks;
    }

    private int _downloading;
    private JsonObject StartDownload(string name, Func<Job, JsonNode?> body)
    {
        if (Interlocked.CompareExchange(ref _downloading, 1, 0) != 0)
            throw RpcException.Busy("更新下载或校验正在进行，请等待完成");
        try
        {
            return _tasks.Start(name, job =>
            {
                try { job.Check(); return body(job); }
                finally { Volatile.Write(ref _downloading, 0); }
            });
        }
        catch { Volatile.Write(ref _downloading, 0); throw; }
    }

    public string Name => "update";

    public void Register(IRpcMap map)
    {
        // macOS 仍走 MacUpdateModule（GitHub + dmg），这里不抢它的方法
        if (OperatingSystem.IsMacOS()) return;

        map.Handle<EmptyRequest, UpdateInfoResponse>("update.info", _ => Info());
        map.Handle<UpdateSaveRequest, UpdateInfoResponse>("update.save", Save);
        map.Handle<UpdateSkipRequest, JsonObject>("update.skip", Skip);
        map.Handle<EmptyRequest, JsonObject>("update.clearCache", _ => ClearCache());
        map.Handle<EmptyRequest, JsonObject>("update.openRelease", _ => OpenRelease());
        map.Handle<EmptyRequest, JsonObject>("update.openTokenPage", _ => OpenUrl(TokenPage));

        map.Handle<UpdateCheckRequest, JobStartedResponse>("update.check", r => RpcDto.Read<JobStartedResponse>(Check(r)));
        map.Handle<UpdateDownloadRequest, JobStartedResponse>("update.download", _ => RpcDto.Read<JobStartedResponse>(Download()));
        map.Handle<UpdateInstallRequest, JsonObject>("update.install", Install);

        map.Handle<EmptyRequest, UpdateEnvInfoResponse>("update.envInfo", _ => EnvInfo());
        map.Handle<UpdateCheckRequest, JsonObject>("update.envCheck", _ => EnvCheck());
        map.Handle<EnvDownloadRequest, JobStartedResponse>("update.envDownload", r => RpcDto.Read<JobStartedResponse>(EnvDownload(r)));
        map.Handle<EnvInstallRequest, JsonObject>("update.envInstall", EnvInstall);
    }

    private const string TokenPage = "https://gitee.com/profile/personal_access_tokens";

    // ---------------------------------------------------------------- 只读
    private UpdateInfoResponse Info()
    {
        var uc = _pkg.UpdateCfg();
        var repo = GiteeApi.Str(uc["repo"]);
        if (repo.Length == 0) repo = PackageService.DefaultRepo;

        var staged = _pkg.StagedInfo();
        var stagedPath = GiteeApi.Str(staged["path"]);
        // 旧 JsonObject 版本里 staged 恒为对象（无包时是空 {}），前端/回归按对象读；
        // DTO 化后保持这个形状，不能用 null（RpcMap.Out 会省略 null 字段）。
        var stagedOut = new UpdateStagedInfoDto(
            stagedPath.Length > 0 ? stagedPath : null,
            stagedPath.Length > 0 ? GiteeApi.Str(staged["version"]) : null);

        return new UpdateInfoResponse(
            Version: AppInfo.AppVersion,
            Build: AppInfo.AppBuild,
            Describe: AppInfo.Describe(),
            Frozen: ApplyService.IsInstalled(),
            InstallDir: ApplyService.InstallDir(),
            ReleaseUrl: $"https://gitee.com/{repo}/releases",
            Repo: repo,
            TokenSet: GiteeApi.Str(uc["token"]).Length > 0,
            AutoCheck: GiteeApi.Bool(uc["auto_check"], true),
            SkippedVersion: GiteeApi.Str(uc["skipped_version"]),
            CacheBytes: _pkg.CacheSize(),
            Staged: stagedOut,
            LogPath: Store.LogPath(),
            DataDir: Store.AppDir(),
            ConfigPath: Store.ConfigPath());
    }

    private UpdateInfoResponse Save(UpdateSaveRequest req)
    {
        lock (Store.SyncRoot)
        {
            var cfg = _pkg.UpdateCfg();
            if (req.Repo is not null) cfg["repo"] = req.Repo.Trim();
            if (req.Token is not null)
            {
                var token = req.Token.Trim();
                if (token.Length > 0) cfg["token"] = Store.Encrypt(token);
                else if (req.ClearToken == true) cfg["token"] = "";
            }
            if (req.AutoCheck is not null) cfg["auto_check"] = req.AutoCheck.Value;

            var full = Store.LoadConfig();
            full["update"] = cfg;
            Store.SaveConfig(full);
            Store.Log("更新设置已保存（来自 Avalonia 界面）");
            return Info();
        }
    }

    private JsonObject Skip(UpdateSkipRequest req)
    {
        lock (Store.SyncRoot)
        {
            var version = (req.Version ?? "").Trim();
            var cfg = _pkg.UpdateCfg();
            cfg["skipped_version"] = version;
            var full = Store.LoadConfig();
            full["update"] = cfg;
            Store.SaveConfig(full);
            return new JsonObject { ["ok"] = true, ["skipped"] = version };
        }
    }

    private JsonObject ClearCache()
    {
        if (Volatile.Read(ref _downloading) != 0) throw RpcException.Busy("下载过程中不能清理更新缓存");
        var res = _pkg.ClearCache();
        var freed = GiteeApi.Long(res["freed"]);
        Store.Log($"[更新] 已清理下载缓存（释放 {freed / 1048576.0:F0} MB）");
        _cacheInfo = null;
        return res;
    }

    private JsonObject OpenRelease()
    {
        var uc = _pkg.UpdateCfg();
        var repo = GiteeApi.Str(uc["repo"]);
        if (repo.Length == 0) repo = PackageService.DefaultRepo;
        OpenUrl($"https://gitee.com/{repo}/releases");
        return new JsonObject { ["ok"] = true };
    }

    private static JsonObject OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            throw new UpdateException($"打不开浏览器：{e.Message}", "io").ToRpc();
        }
        return new JsonObject { ["ok"] = true };
    }

    // ---------------------------------------------------------------- 检查 / 下载
    private JsonObject Check(UpdateCheckRequest req)
    {
        var force = req.Force ?? true;
        return _tasks.Start("update-check", job =>
        {
            job.Check();
            job.Status("正在连接更新源…");
            JsonObject? info;
            try
            {
                info = _pkg.Check(force);
            }
            catch (UpdateException e)
            {
                // 把「为什么连不上」直接写在错误里，用户不必去翻日志
                var hint = e.Kind switch
                {
                    "auth" => "（私有仓库需要在「访问令牌」里填 Gitee 私人令牌（勾 projects），"
                              + "或把仓库设为公开后留空。）",
                    "network" => "（检查网络 / 代理后重试。）",
                    _ => "",
                };
                throw new UpdateException(e.Message + hint, e.Kind, e.Detail);
            }

            if (info is null)
            {
                _cacheInfo = null;
                return new JsonObject
                {
                    ["newer"] = false,
                    ["current"] = AppInfo.AppVersion,
                    ["message"] = $"已是最新版本 v{AppInfo.AppVersion}",
                };
            }

            _cacheInfo = info;
            return new JsonObject
            {
                ["newer"] = true,
                ["current"] = GiteeApi.Str(info["current"]),
                ["version"] = GiteeApi.Str(info["version"]),
                ["parts"] = info["parts"]?.DeepClone() ?? new JsonArray(),
                ["size"] = GiteeApi.Long(info["total_size"]),
                ["notes"] = GiteeApi.Str(info["notes"]),
                ["skipped"] = GiteeApi.Bool(info["skipped"]),
                ["message"] = $"发现新版本 v{GiteeApi.Str(info["version"])}",
            };
        });
    }

    private JsonObject Download()
    {
        var info = _cacheInfo?.DeepClone() as JsonObject
                   ?? throw RpcException.Invalid("请先检查更新");

        return StartDownload("update-download", job =>
        {
            var progress = ProgressFor(job);
            var cancel = CancelFor(job);

            job.Status("准备下载…");
            var zips = _pkg.Download(info, progress, cancel);
            job.Check();

            job.Status("正在解压校验…");
            var stage = _pkg.Stage(info, zips, progress);
            job.Check();

            // 代码包不含环境：按需从环境仓库补下环境包并解压进 stage
            var env = _pkg.EnsureEnv(stage, progress, cancel);
            job.Check();

            var mode = GiteeApi.Str(env["mode"]);
            var envVer = GiteeApi.Str(env["env"]);
            var downloaded = GiteeApi.Bool(env["downloaded"]);
            Store.Log($"[更新] v{GiteeApi.Str(info["version"])} 已下载并解压校验完成：{stage}"
                      + $"（mode={mode}，环境={(envVer.Length > 0 ? envVer : "随包")}，"
                      + $"环境包{(downloaded ? "已下载" : "复用本机")}）");

            return new JsonObject
            {
                ["stage"] = stage,
                ["version"] = GiteeApi.Str(info["version"]),
                ["mode"] = mode,
                ["env"] = envVer,
                ["env_downloaded"] = downloaded,
                ["cache_bytes"] = _pkg.CacheSize(),
            };
        });
    }

    /// <summary>把 job 的进度与取消接到包服务上：回调里顺手 check，取消能立刻中断。</summary>
    private static Action<string, long, long, string> ProgressFor(Job job)
        => (phase, done, total, text) =>
        {
            job.Progress(phase, done, total, text);
            job.Check();
        };

    private static Func<bool> CancelFor(Job job) => () => job.Stopping;

    // ---------------------------------------------------------------- 安装
    private JsonObject Install(UpdateInstallRequest req)
    {
        if (Volatile.Read(ref _downloading) != 0) throw RpcException.Busy("请等待下载与校验完成后再安装");
        var stage = (req.Stage ?? "").Trim();
        var stagedVersion = "";
        if (stage.Length == 0)
        {
            var staged = _pkg.StagedInfo();
            stage = GiteeApi.Str(staged["path"]);
            stagedVersion = GiteeApi.Str(staged["version"]);
        }
        if (stage.Length == 0 || !Directory.Exists(stage))
            throw RpcException.Invalid("没有待安装的更新，请先下载");
        // 缓存里可能躺着更早版本的包（以前下过没装），拿它去盖新版本只会白跑一趟。
        if (stagedVersion.Length > 0 && UpdateVersion.IsNewer(AppInfo.AppVersion, stagedVersion))
            throw RpcException.Invalid($"缓存里的更新包是 {stagedVersion}，比当前版本旧，请重新检查更新");

        string log;
        try
        {
            PackageService.VerifyStagedForInstall(stage);
            log = ApplyService.InstallAndRestart(stage);
        }
        catch (UpdateException e)
        {
            throw e.ToRpc();
        }

        Store.Log($"[更新] 已启动替换脚本（{log}），界面与内核即将退出，随后自动重启");
        RpcHost.Emit("app.restarting", new JsonObject { ["log"] = log });
        StartExitWatchdog("update-exit");
        return new JsonObject { ["ok"] = true, ["log"] = log };
    }

    /// <summary>
    /// 响应写出去之后让进程自己走：先正常收尾（关浏览器、落日志），
    /// 3 秒还没退就强退 —— 替换脚本的 Wait-Release 最多等 180s，来得及。
    /// 绝不 Kill 进程树：替换脚本是本进程的子进程，杀了它文件就换不掉了。
    /// </summary>
    private static void StartExitWatchdog(string name)
    {
        var t = new Thread(() =>
        {
            Thread.Sleep(1200);
            try { RpcHost.RequestStop(); } catch (Exception) { }
            Thread.Sleep(3000);
            Environment.Exit(0);
        })
        { IsBackground = true, Name = name };
        t.Start();
    }

    // ---------------------------------------------------------------- 环境包
    private UpdateEnvInfoResponse EnvInfo()
    {
        var uc = _pkg.UpdateCfg();
        return new UpdateEnvInfoResponse(
            Local: PackageService.LocalEnvVersion(),
            Required: AppInfo.EnvVersion,
            Repo: PackageService.EnvRepo,
            ReleaseUrl: $"https://gitee.com/{PackageService.EnvRepo}/releases",
            HasToken: GiteeApi.Str(uc["token"]).Length > 0,
            Cache: new UpdateEnvInfoCacheDto(
                Version: GiteeApi.Str(_envCache?["version"]),
                Newer: GiteeApi.Bool(_envCache?["newer"]),
                Staged: GiteeApi.Str(_envCache?["staged"]),
                Size: GiteeApi.Long(_envCache?["size"]),
                Message: GiteeApi.Str(_envCache?["message"])),
            Staged: _envStaged);
    }

    private JsonObject EnvCheck()
    {
        return _tasks.Start("env-check", job =>
        {
            job.Status("正在检测环境版本…");
            JsonObject latest;
            try
            {
                latest = _pkg.FetchLatestEnv(PackageService.Token(_pkg.UpdateCfg()));
            }
            catch (UpdateException e)
            {
                throw new UpdateException(e.Message, e.Kind, e.Detail);
            }

            var local = PackageService.LocalEnvVersion();
            var version = GiteeApi.Str(latest["version"]);
            var newer = UpdateVersion.IsNewer(version, local.Length > 0 ? local : "v0");
            long size = 0;
            foreach (var a in (latest["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var name = GiteeApi.Str(a["name"]);
                if (name.StartsWith("DailyCheckin-env-", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    size += GiteeApi.Long(a["size"]);
            }

            var result = new JsonObject
            {
                ["newer"] = newer,
                ["local"] = local,
                ["version"] = version,
                ["tag"] = GiteeApi.Str(latest["tag"]),
                ["size"] = size,
                ["notes"] = GiteeApi.Str(latest["notes"]),
                ["has_token"] = GiteeApi.Bool(latest["has_token"]),
                ["message"] = newer
                    ? $"发现新环境 {version}（本机 {(local.Length > 0 ? local : "未知")}）"
                    : $"环境已是最新 {version}",
            };
            _envCache = result.DeepClone() as JsonObject;
            return result;
        });
    }

    private JsonObject EnvDownload(EnvDownloadRequest req)
    {
        var ver = (req.Version ?? "").Trim();
        if (ver.Length == 0) ver = GiteeApi.Str(_envCache?["version"]);
        if (ver.Length == 0) throw RpcException.Invalid("请先检测环境更新");

        return StartDownload("env-download", job =>
        {
            var progress = ProgressFor(job);
            var cancel = CancelFor(job);
            job.Status("准备下载环境包…");

            var res = _pkg.StageEnvUpdate(ver, progress, cancel);
            job.Check();
            var stage = GiteeApi.Str(res["stage"]);
            _envStaged = stage;
            if (_envCache is not null) _envCache["staged"] = stage;
            Store.Log($"[环境更新] {ver} 已下载并解压校验完成：{stage}");
            res["staged"] = stage;
            return res;
        });
    }

    private JsonObject EnvInstall(EnvInstallRequest req)
    {
        var stage = (req.Stage ?? "").Trim();
        if (stage.Length == 0) stage = _envStaged;
        if (stage.Length == 0 || !Directory.Exists(stage))
            throw RpcException.Invalid("没有已下载的环境包，请先下载");

        string log;
        try
        {
            log = ApplyService.InstallEnv(stage);
        }
        catch (UpdateException e)
        {
            throw e.ToRpc();
        }

        Store.Log($"[环境更新] 已启动环境替换脚本（{log}），界面与内核即将退出");
        RpcHost.Emit("app.restarting", new JsonObject { ["log"] = log });
        StartExitWatchdog("env-update-exit");
        return new JsonObject { ["ok"] = true, ["log"] = log };
    }
}
