using System.Text.Json.Nodes;

namespace DxCore.Release;

/// <summary>
/// 上传：把已打好的包发到发行版。两个渠道各一个脚本，这里只负责拼参数与传令牌。
///   Windows → tools/publish_release.py（Gitee，可选再传一次环境包）
///   macOS   → tools/publish_github.py（GitHub Releases）
///
/// dry_run 是刻意留的：删旧发行版腾配额这一步不可逆，先让脚本把「要删谁、要传什么」
/// 打出来看一眼，比事后发现删错了强。
/// </summary>
internal sealed class PublishService
{
    private readonly ProjectSource _src;

    public PublishService(ProjectSource src) => _src = src;

    public JsonObject UploadGitee(string src, string token, bool withEnv, Job job, bool dryRun = false)
    {
        var (py, note) = Toolchain.FindPython(src);
        if (py.Length == 0) throw new ArgumentException(note);

        var (ver, _) = _src.ReadVersion(src);
        if (!File.Exists(Path.Combine(ProjectSource.OutDir(src), $"DailyCheckin-{ver}-Setup.exe")))
            throw new InvalidOperationException("本机还没有这个版本的安装包，先打包再上传");

        job.Progress("upload", 0, withEnv ? 2 : 1, dryRun ? "== 预演：检查配额与待传文件 ==" : "== 上传到 Gitee ==");
        var args = dryRun
            ? new[] { "tools/publish_release.py", "--keep", "--dry-run" }
            : new[] { "tools/publish_release.py", "--keep" };
        Toolchain.RunSync(py, args, src, job, 3600, new() { ["GT"] = token });

        if (dryRun)
        {
            job.Progress("upload", 1, 1, "预演完成（未做任何改动）");
            return new JsonObject
            {
                ["ok"] = true,
                ["dry_run"] = true,
                ["version"] = ver,
                ["message"] = "预演完成，没有删除也没有上传",
            };
        }

        if (withEnv)
        {
            job.Progress("upload", 1, 2, "== 上传运行环境分卷 ==");
            Toolchain.RunSync(py, new[] { "tools/publish_env.py", "--keep" }, src, job, 3600,
                new() { ["GT"] = token });
        }

        job.Progress("upload", withEnv ? 2 : 1, withEnv ? 2 : 1, "上传完成");
        return new JsonObject
        {
            ["ok"] = true,
            ["version"] = ver,
            ["channel"] = "gitee",
            ["url"] = "https://gitee.com/ldaxing/daxing-workbench/releases",
            ["message"] = "已上传到 Gitee 发行版",
        };
    }

    public JsonObject UploadGithub(string src, string token, Job job)
    {
        var (py, note) = Toolchain.FindPython(src);
        if (py.Length == 0) throw new ArgumentException(note);

        var (ver, _) = _src.ReadVersion(src);
        var arch = ProjectSource.Str(_src.Cfg(), "arch") is { Length: > 0 } a ? a : BuildService.HostArch();
        if (!File.Exists(Path.Combine(src, "dist-mac", $"DailyCheckin-{ver}-{arch}.dmg")))
            throw new InvalidOperationException("本机还没有这个版本的 dmg，先打包再上传");

        job.Progress("upload", 0, 1, "== 上传到 GitHub ==");
        Toolchain.RunSync(py, new[] { "tools/publish_github.py", "--keep", "--arch", arch }, src, job, 3600,
            new() { ["GH_TOKEN"] = token, ["GITHUB_TOKEN"] = token });

        job.Progress("upload", 1, 1, "上传完成");
        return new JsonObject
        {
            ["ok"] = true,
            ["version"] = ver,
            ["channel"] = "github",
            ["url"] = "https://github.com/liulei0920a-eng/daxing-workbench/releases",
            ["message"] = "已上传到 GitHub Releases",
        };
    }
}
