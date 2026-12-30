using System.Text.Json.Nodes;

namespace DxCore.Release;

/// <summary>
/// 打包：调仓库自己的脚本，不在这里重写编译/分卷逻辑。
///   Windows：tools/build.py → make_release.py → make_installer.py
///   macOS  ：build_mac.sh → dmg
///
/// 脚本改了参数，这里跟着改一行即可，两边不会各写一套。
/// </summary>
internal sealed class BuildService
{
    private readonly ProjectSource _src;

    public BuildService(ProjectSource src) => _src = src;

    public JsonObject BuildWindows(string src, Job job)
    {
        var (py, note) = Toolchain.FindPython(src);
        if (py.Length == 0) throw new ArgumentException(note);

        var rel = _src.Cfg();
        var nsis = Toolchain.FindNsis(rel);
        var archives = Toolchain.FindArchives(rel);
        if (nsis.Length == 0) throw new ArgumentException("没找到 makensis（NSIS），装一个或在设置里指定路径");
        if (archives.Length == 0) throw new ArgumentException("没找到运行环境分卷目录（env_downloads）");

        job.Progress("build", 0, 3, "== 1/3 编译前端与内核 ==");
        Toolchain.RunSync(py, new[] { "tools/build.py" }, src, job, 1800);

        job.Progress("build", 1, 3, "== 2/3 打源码包 ==");
        Toolchain.RunSync(py, new[] { "tools/make_release.py" }, src, job, 1800);

        job.Progress("build", 2, 3, "== 3/3 生成安装包 ==");
        Toolchain.RunSync(py, new[] { "tools/make_installer.py", "--nsis", nsis, "--archives", archives }, src, job, 1800);

        return Done(src);
    }

    public JsonObject BuildMac(string src, string arch, Job job)
    {
        if (arch.Length == 0) arch = HostArch();
        job.Progress("build", 0, 2, $"== 1/2 编译 macOS（{arch}）==");
        Toolchain.RunSync("/bin/bash", new[] { "build_mac.sh", arch }, src, job, 2400);

        job.Progress("build", 1, 2, "== 2/2 校验产物 ==");
        var (ver, _) = _src.ReadVersion(src);
        var dmg = Path.Combine(src, "dist-mac", $"DailyCheckin-{ver}-{arch}.dmg");
        if (!File.Exists(dmg)) throw new InvalidOperationException("没找到生成的 dmg，看上面的日志");

        job.Progress("build", 2, 2, "打包完成：" + Path.GetFileName(dmg));
        return new JsonObject
        {
            ["ok"] = true,
            ["version"] = ver,
            ["message"] = "打包完成",
            ["artifacts"] = _src.Artifacts(src, ver),
        };
    }

    /// <summary>产物必须真的落地，否则界面会显示「打包完成」却列不出文件。</summary>
    private JsonObject Done(string src)
    {
        var (ver, _) = _src.ReadVersion(src);
        var setup = Path.Combine(ProjectSource.OutDir(src), $"DailyCheckin-{ver}-Setup.exe");
        if (!File.Exists(setup)) throw new InvalidOperationException("没找到生成的 Setup.exe，看上面的日志");
        return new JsonObject
        {
            ["ok"] = true,
            ["version"] = ver,
            ["message"] = "打包完成",
            ["artifacts"] = _src.Artifacts(src, ver),
        };
    }

    public static string HostArch()
    {
        var a = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;
        return a == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
    }
}
