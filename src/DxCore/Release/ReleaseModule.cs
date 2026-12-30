using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Release;

// ---------------------------------------------------------------- 请求契约
// 字段名即前端 JSON 参数名（大小写不敏感）；全部可空 = 老界面不传也不会被必填校验拦下。

/// <summary>release.saveSource / release.skillsDir：要保存的目录。</summary>
public sealed record ReleaseSourceRequest(string? Dir);

/// <summary>release.saveToken：传空串表示清空。</summary>
public sealed record ReleaseTokenRequest(string? Token);

/// <summary>release.saveVersion：build 留空则用今天。</summary>
public sealed record ReleaseVersionRequest(string? Version, string? Build, string? Note);

/// <summary>release.build：writeVersion 为 null 时按 true 处理。</summary>
public sealed record ReleaseBuildRequest(
    string? Version, string? Build, string? Note, string? Arch, bool? WriteVersion);

/// <summary>release.upload：withEnv 为 null 时按 false；dryRun 只看不发。</summary>
public sealed record ReleaseUploadRequest(bool? WithEnv, bool? DryRun);

/// <summary>release.pull：remote / branch 留空则 origin / 当前主分支。</summary>
public sealed record ReleasePullRequest(string? Remote, string? Branch);

/// <summary>release.skills：dir 与 target 等价（前端两种都传过）；open 为 null 时按 true。</summary>
public sealed record ReleaseSkillsRequest(string? Dir, string? Target, bool? Open);

/// <summary>
/// release.* —— 一键发版（开发机上的工具，两端都注册，内部按平台分支）。
///
/// 这一域只负责「协议形状 + 任务编排 + 互斥闸门」，实际动作分给三个服务：
///   * <see cref="ProjectSource"/>     —— 源码目录、版本号、产物位置、令牌；
///   * <see cref="BuildService"/>      —— 调 build.py / make_release.py / make_installer.py；
///   * <see cref="PublishService"/>    —— 调 publish_release.py / publish_github.py。
/// 另有 <see cref="GitService"/>（拉源码）与 <see cref="SkillDocService"/>（合并开发文档）。
///
/// 打包与上传共用一把闸门：跑到一半拉代码会让产物和源码对不上，所以三者互斥。
/// </summary>
public sealed class ReleaseModule : IDxModule
{
    private const string JobName = "release";

    private readonly ProjectSource _src;
    private readonly BuildService _build;
    private readonly PublishService _publish;
    private readonly SkillDocService _docs;
    private readonly ITaskRunner _tasks;

    /// <summary>0 = 空闲，1 = 有打包/上传在跑。写在任务线程、读在 RPC 线程，所以走 Interlocked/Volatile。</summary>
    private int _running;

    public ReleaseModule(IConfigStore config, ITaskRunner tasks)
    {
        _src = new ProjectSource(config);
        _build = new BuildService(_src);
        _publish = new PublishService(_src);
        _docs = new SkillDocService();
        _tasks = tasks;
    }

    public string Name => "release";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, ReleaseInfoResponse>("release.info", _ => RpcDto.Read<ReleaseInfoResponse>(Info()));
        map.Handle<ReleaseSourceRequest, JsonObject>("release.saveSource", SaveSource);
        map.Handle<EmptyRequest, JsonObject>("release.detect", _ => Detect());
        map.Handle<ReleaseVersionRequest, JsonObject>("release.saveVersion", SaveVersion);
        map.Handle<ReleaseTokenRequest, JsonObject>("release.saveToken", SaveToken);
        map.HandleJob<ReleaseBuildRequest>("release.build", Build);
        map.HandleJob<ReleaseUploadRequest>("release.upload", Upload);
        // 开发机日常动作：拉最新源码、把仓库自带的 skills 拼成一份开发手册
        map.HandleJob<ReleasePullRequest>("release.pull", Pull);
        map.Handle<ReleaseSkillsRequest, JsonObject>("release.skills", Skills);
        map.Handle<ReleaseSourceRequest, JsonObject>("release.skillsDir", SaveSkillsDir);
    }

    // ---------------------------------------------------------------- 只读
    private JsonObject Info()
    {
        var src = _src.SourceDir();
        var err = _src.ValidateSource(src);
        var ok = err.Length == 0;
        var (ver, build) = ok ? _src.ReadVersion(src) : ("", "");
        var rel = _src.Cfg();
        var (py, pyNote) = Toolchain.FindPython(src);

        var info = new JsonObject
        {
            ["platform"] = ProjectSource.IsWindows ? "windows" : "macos",
            ["platform_text"] = ProjectSource.IsWindows ? "Windows" : "macOS",
            ["channel"] = ProjectSource.IsWindows ? "gitee" : "github",
            ["channel_text"] = ProjectSource.IsWindows ? "Gitee（ldaxing/daxing-workbench）" : "GitHub（liulei0920a-eng/daxing-workbench）",
            ["source_dir"] = src,
            ["source_ok"] = ok,
            ["source_error"] = err,
            ["current_version"] = ver,
            ["current_build"] = build,
            ["suggested_version"] = ok ? ProjectSource.SuggestNext(ver) : "",
            ["python"] = py,
            ["python_note"] = pyNote,
            ["nsis"] = Toolchain.FindNsis(rel),
            ["archives"] = Toolchain.FindArchives(rel),
            ["arch"] = ProjectSource.Str(rel, "arch") is { Length: > 0 } a
                ? a
                : (ProjectSource.IsWindows ? "x64" : BuildService.HostArch()),
            ["token_set"] = ProjectSource.Token(rel).Length > 0,
            ["build_running"] = Volatile.Read(ref _running) != 0,
            ["out_dir"] = ok ? ProjectSource.OutDir(src) : "",
            ["skills_dir"] = _src.SkillsDir(),
            ["artifacts"] = _src.Artifacts(src, ver),
        };
        if (!ProjectSource.IsWindows)
        {
            var legacyApp = Path.Combine(src, "dist-mac", $"stage-{info["arch"]}", "大星网络工作台.app");
            info["app_path"] = Directory.Exists(legacyApp) ? legacyApp : "";
        }
        return info;
    }

    private JsonObject Detect()
    {
        var arr = new JsonArray();
        foreach (var d in _src.GuessSources())
        {
            var (ver, _) = _src.ReadVersion(d);
            arr.Add(new JsonObject { ["dir"] = d, ["version"] = ver });
        }
        return new JsonObject
        {
            ["found"] = arr,
            ["platform"] = ProjectSource.IsWindows ? "windows" : "macos",
        };
    }

    // ---------------------------------------------------------------- 写配置
    private JsonObject SaveSource(ReleaseSourceRequest req)
    {
        var dir = (req.Dir ?? "").Trim().TrimEnd('\\', '/');
        var err = _src.ValidateSource(dir);
        if (err.Length > 0) throw new ArgumentException(err);
        _src.Put("source_dir", Path.GetFullPath(dir));
        return Info();
    }

    private JsonObject SaveToken(ReleaseTokenRequest req)
    {
        var token = (req.Token ?? "").Trim();
        var key = ProjectSource.IsWindows ? "gitee_token" : "github_token";
        _src.Put(key, token.Length == 0 ? "" : Store.Encrypt(token));
        return new JsonObject { ["token_set"] = token.Length > 0 };
    }

    private JsonObject SaveSkillsDir(ReleaseSourceRequest req)
    {
        _src.SetSkillsDir((req.Dir ?? "").Trim().TrimEnd('\\', '/'));
        return Info();
    }

    // ---------------------------------------------------------------- 写版本号
    private JsonObject SaveVersion(ReleaseVersionRequest req)
    {
        var src = _src.SourceDir();
        var err = _src.ValidateSource(src);
        if (err.Length > 0) throw new ArgumentException(err);

        var version = (req.Version ?? "").Trim();
        var date = (req.Build ?? "").Trim();
        if (date.Length == 0) date = DateTime.Now.ToString("yyyy-MM-dd");
        VersionWriter.Validate(version, date);

        var written = ApplyVersion(src, version, date, (req.Note ?? "").Trim());
        return new JsonObject
        {
            ["version"] = version,
            ["build"] = date,
            ["written"] = written,
            ["current_version"] = version,
            ["suggested_version"] = ProjectSource.SuggestNext(version),
        };
    }

    private JsonArray ApplyVersion(string src, string version, string date, string note)
    {
        try
        {
            return VersionWriter.Write(src, version, date, note);
        }
        catch (IOException e)
        {
            throw new InvalidOperationException($"写版本号失败（文件被占用？）：{e.Message}");
        }
    }

    // ---------------------------------------------------------------- 打包
    private JsonObject Build(ReleaseBuildRequest req)
    {
        if (Volatile.Read(ref _running) != 0) throw new ArgumentException("上一次打包还没结束");

        var src = _src.SourceDir();
        var err = _src.ValidateSource(src);
        if (err.Length > 0) throw new ArgumentException(err);

        var version = (req.Version ?? "").Trim();
        var note = (req.Note ?? "").Trim();
        var date = (req.Build ?? "").Trim();
        var writeVersion = req.WriteVersion ?? true;
        var arch = (req.Arch ?? "").Trim();

        if (writeVersion && version.Length > 0)
        {
            if (date.Length == 0) date = DateTime.Now.ToString("yyyy-MM-dd");
            VersionWriter.Validate(version, date);
            ApplyVersion(src, version, date, note);
        }

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new ArgumentException("打包正在运行，请稍候");

        try
        {
            return _tasks.Start(JobName, job =>
            {
                try
                {
                    job.Check();
                    return ProjectSource.IsWindows
                        ? _build.BuildWindows(src, job)
                        : _build.BuildMac(src, arch, job);
                }
                finally { Volatile.Write(ref _running, 0); }
            });
        }
        catch
        {
            Volatile.Write(ref _running, 0);
            throw;
        }
    }

    // ---------------------------------------------------------------- 上传
    private JsonObject Upload(ReleaseUploadRequest req)
    {
        if (Volatile.Read(ref _running) != 0) throw new ArgumentException("有任务正在运行");

        var src = _src.SourceDir();
        var err = _src.ValidateSource(src);
        if (err.Length > 0) throw new ArgumentException(err);

        var withEnv = req.WithEnv ?? false;
        // 只看不发：打印将清理哪些旧发行版、要传哪几个文件，不做任何写操作
        var dryRun = req.DryRun ?? false;
        var token = ProjectSource.Token(_src.Cfg());
        if (token.Length == 0) throw new ArgumentException("还没有填上传令牌");

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new ArgumentException("有任务正在运行");

        try
        {
            return _tasks.Start(JobName, job =>
            {
                try
                {
                    job.Check();
                    return ProjectSource.IsWindows
                        ? _publish.UploadGitee(src, token, withEnv, job, dryRun)
                        : _publish.UploadGithub(src, token, job);
                }
                finally { Volatile.Write(ref _running, 0); }
            });
        }
        catch
        {
            Volatile.Write(ref _running, 0);
            throw;
        }
    }

    // ---------------------------------------------------------------- 拉源码
    private JsonObject Pull(ReleasePullRequest req)
    {
        if (Volatile.Read(ref _running) != 0)
            throw new ArgumentException("打包/上传正在运行，先等它结束再更新源码");

        var src = _src.SourceDir();
        var err = _src.ValidateSource(src);
        if (err.Length > 0) throw new ArgumentException(err);

        var remote = (req.Remote ?? "").Trim();
        var branch = (req.Branch ?? "").Trim();
        if (remote.Length == 0) remote = "origin";


        return _tasks.Start("release-pull", job => GitService.Pull(src, remote, branch, job));
    }

    // ---------------------------------------------------------------- 开发文档
    private JsonObject Skills(ReleaseSkillsRequest req)
    {
        var src = _src.SourceDir();
        var err = _src.ValidateSource(src);
        if (err.Length > 0) throw new ArgumentException(err);

        var root = Path.Combine(src, "skills");
        if (!Directory.Exists(root))
            throw new InvalidOperationException("仓库里没有 skills 目录，请在「开源仓库」获取完整源码");

        // 前端可以随点随传一个目录；传了就顺手记住，下次默认用它
        var target = (req.Target ?? req.Dir ?? "").Trim().TrimEnd('\\', '/');
        if (target.Length > 0) _src.SetSkillsDir(target);
        else target = _src.SkillsDir();

        try { Directory.CreateDirectory(target); }
        catch (Exception e) { throw new InvalidOperationException($"建不了文档目录 {target}：{e.Message}"); }

        var (outPath, sources, files, bytes) = _docs.Build(root, target);

        // 下载完直接把目录弹出来，省得再去资源管理器里一层层找（open=false 可关掉）
        if (req.Open ?? true) RevealDirectory(target);

        Store.Log($"[skills] 合并 {files} 份文档为 {outPath}");
        return new JsonObject
        {
            ["ok"] = true,
            ["target"] = target,
            ["output"] = outPath,
            ["sources"] = sources,
            ["count"] = sources.Count,
            ["files"] = files,
            ["bytes"] = bytes,
            ["message"] = $"已合并 {files} 份文档成《{SkillDocService.ManualFileName}》存到 {target}",
        };
    }

    private static void RevealDirectory(string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", target);
        }
        catch { }
    }
}
