using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.MacUpdate;

// ---------------------------------------------------------------- 请求契约
// 与 Windows 的 Update/* 同名同协议，字段含义一致；两端各注册各的，靠平台判断互斥。

/// <summary>update.save：token 传空串表示「没改」，要清空必须显式带 clearToken。</summary>
public sealed record MacUpdateSaveRequest(string? Repo, string? Token, bool? ClearToken, bool? AutoCheck);

/// <summary>update.check：force 为 null 时按 true（手动点检查就是要看到结果）。</summary>
public sealed record MacUpdateCheckRequest(bool? Force);

/// <summary>update.install：stage 为空时用本次会话里已下载的那个包。</summary>
public sealed record MacUpdateInstallRequest(string? Stage);

/// <summary>update.skip：version 是要跳过的版本号。</summary>
public sealed record MacUpdateSkipRequest(string? Version);

/// <summary>
/// update.* —— macOS 在线更新（GitHub release + dmg）。
///
/// 与 Windows 的 <see cref="DxCore.Update.UpdateModule"/> 同协议、不同渠道：
/// Windows 走 Gitee 分卷 zip，macOS 走 GitHub dmg 挂载覆盖。
/// 两个模块都在 Register 里按平台判断，同一个进程只会有一个真正注册。
///
/// 分工：
///   * <see cref="MacUpdateSettings"/> —— 配置、状态视图、跳过、清缓存、环境信息；
///   * <see cref="MacUpdateCheck"/>    —— 查版本、挑资产、下载；
///   * <see cref="MacUpdateInstall"/>  —— 挂载 dmg、ditto 覆盖、重启。
/// </summary>
public sealed class MacUpdateModule : IDxModule
{
    private readonly MacUpdateSettings _settings;
    private readonly ITaskRunner _tasks;

    public MacUpdateModule(IConfigStore config, ITaskRunner tasks)
    {
        _settings = new MacUpdateSettings(config);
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

    public string Name => "mac-update";

    public void Register(IRpcMap map)
    {
        if (!OperatingSystem.IsMacOS()) return;   // 只在 Mac 上接管 update.*

        map.Handle<EmptyRequest, UpdateInfoResponse>("update.info", _ => ToInfo(_settings.Info()));
        map.Handle<MacUpdateSaveRequest, UpdateInfoResponse>("update.save", r => ToInfo(_settings.Save(r)));
        map.Handle<MacUpdateSkipRequest, JsonObject>("update.skip", r => _settings.Skip(r.Version ?? ""));
        map.Handle<EmptyRequest, JsonObject>("update.clearCache", _ => _settings.ClearCache());

        map.Handle<EmptyRequest, JsonObject>("update.openRelease", _ =>
        {
            MacUpdateSettings.OpenUrl(_settings.ReleaseUrl());
            return new JsonObject { ["ok"] = true };
        });
        map.Handle<EmptyRequest, JsonObject>("update.openTokenPage", _ =>
        {
            MacUpdateSettings.OpenUrl("https://github.com/settings/tokens");
            return new JsonObject { ["ok"] = true };
        });

        map.Handle<MacUpdateCheckRequest, JobStartedResponse>("update.check",
            r => RpcDto.Read<JobStartedResponse>(_tasks.Start("update-check", job => MacUpdateCheck.Check(job, r.Force ?? true, _settings))));
        map.Handle<EmptyRequest, JobStartedResponse>("update.download", _ => RpcDto.Read<JobStartedResponse>(Download()));
        map.Handle<MacUpdateInstallRequest, JsonObject>("update.install",
            r => MacUpdateInstall.Install(r.Stage ?? "", _settings));

        // 环境包在 macOS 上随 .app 内置，这四个方法只为协议对齐
        map.Handle<EmptyRequest, UpdateEnvInfoResponse>("update.envInfo", _ => ToEnvInfo(MacUpdateSettings.EnvInfo()));
        map.Handle<EmptyRequest, JsonObject>("update.envCheck", _ => new JsonObject
        {
            ["newer"] = false,
            ["local"] = AppInfo.EnvVersion,
            ["version"] = AppInfo.EnvVersion,
            ["tag"] = "env-" + AppInfo.EnvVersion,
            ["size"] = 0,
            ["notes"] = "macOS 版环境（OCR 模型 / 浏览器驱动）已内置在 .app 中，随主程序一起更新，无需单独更新。",
            ["has_token"] = false,
            ["message"] = "macOS 版环境随主程序内置，无需单独更新",
        });
        map.Handle<EmptyRequest, JsonObject>("update.envDownload",
            _ => throw new UpdateMacError("macOS 版环境随主程序内置，无需下载环境包"));
        map.Handle<EmptyRequest, JsonObject>("update.envInstall",
            _ => throw new UpdateMacError("macOS 版环境随主程序内置，无需安装环境包"));
    }

    /// <summary>下载必须先检查过 —— 没有 latest 就不知道该下哪个包。</summary>
    private JsonObject Download()
    {
        if (MacUpdateState.Holds.TryGetValue("latest", out var latest) && latest is JsonObject info)
            return StartDownload("update-download", job => MacUpdateCheck.Download(job, info, _settings));
        throw new UpdateMacError("请先检查更新，再下载。");
    }

    // ------------------------------------------------------------ 视图 DTO
    // MacUpdateSettings 仍按原来的方式产出 JsonObject；这里只做形状映射，
    // 保证 macOS 与 Windows 的 update.info / update.save / update.envInfo 契约一致。

    private static UpdateInfoResponse ToInfo(JsonObject o) => new(
        Version: Str(o["version"]),
        Build: Str(o["build"]),
        Describe: Str(o["describe"]),
        Frozen: Bool(o["frozen"], true),
        InstallDir: Str(o["install_dir"]),
        ReleaseUrl: Str(o["release_url"]),
        Repo: Str(o["repo"]),
        TokenSet: Bool(o["token_set"]),
        AutoCheck: Bool(o["auto_check"], true),
        SkippedVersion: Str(o["skipped_version"]),
        CacheBytes: Num(o["cache_bytes"]),
        // 与 Windows 端一致：staged 恒为对象（无包时两个字段为 null），不能输出 null。
        Staged: new UpdateStagedInfoDto(
            Str(o["staged"]?["path"]) is { Length: > 0 } path ? path : null,
            Str(o["staged"]?["path"]) is { Length: > 0 } ? Str(o["staged"]?["version"]) : null),
        LogPath: Str(o["log_path"]),
        DataDir: Str(o["data_dir"]),
        ConfigPath: Str(o["config_path"]));

    private static UpdateEnvInfoResponse ToEnvInfo(JsonObject o) => new(
        Local: Str(o["local"]),
        Required: Str(o["required"]),
        Repo: Str(o["repo"]),
        ReleaseUrl: Str(o["release_url"]),
        HasToken: Bool(o["has_token"]),
        Cache: new UpdateEnvInfoCacheDto(
            Version: Str(o["cache"]?["version"]),
            Newer: Bool(o["cache"]?["newer"]),
            Staged: Str(o["cache"]?["staged"]),
            Size: Num(o["cache"]?["size"]),
            Message: Str(o["cache"]?["message"])),
        Staged: Str(o["staged"]));

    private static string Str(JsonNode? n) => DxCore.Update.GiteeApi.Str(n);
    private static bool Bool(JsonNode? n, bool fallback = false) => DxCore.Update.GiteeApi.Bool(n, fallback);
    private static double Num(JsonNode? n) => DxCore.Update.GiteeApi.Long(n);
}
