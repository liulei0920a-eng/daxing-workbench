using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.MacUpdate;

/// <summary>
/// 装更新：挂载 dmg → ditto 覆盖 /Applications → 重启。
///
/// 为什么用 ditto 而不是 cp：ditto 保留扩展属性、权限与代码签名，
/// 否则覆盖后 macOS 会报「应用已损坏」。复制前必须 pkill 掉两个进程，
/// 否则「文件正在使用」会让 ditto 只复制一半。
/// </summary>
internal static class MacUpdateInstall
{
    /// <summary>
    /// update.install：用已下载的包覆盖安装，然后发重启事件。
    /// zip 绿色版不自动装 —— 让用户手工拖，避免把签名搞坏。
    /// </summary>
    public static JsonObject Install(string stagePath, MacUpdateSettings settings)
    {
        var stage = stagePath.Length > 0
            ? stagePath
            : (MacUpdateState.Holds.ContainsKey("staged") ? (string?)MacUpdateState.Holds["staged"] ?? "" : "");

        if (stage.Length == 0 || !File.Exists(stage))
            throw new UpdateMacError("没有已下载的更新包，请先下载。");
        if (!stage.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
            throw new UpdateMacError("检测到绿色版安装包（zip）。请解压后手动把「大星网络工作台.app」拖入 /Applications 覆盖。");
        MacUpdateCheck.VerifyStagedForInstall(stage);

        var mnt = MountDmg(stage);
        try
        {
            var app = FindAppInMount(mnt);
            if (app is null) throw new UpdateMacError("dmg 里找不到「大星网络工作台.app」。");
            CopyApp(app);
        }
        finally
        {
            DetachDmg(mnt);
        }

        Store.Log($"[更新] v{AppInfo.AppVersion} → 新版本已覆盖安装到 /Applications，重启应用");

        // 发重启事件，前端收到后自己退出（与 Windows 行为一致）
        RpcHost.Emit("app.restarting", new JsonObject { ["log"] = "" });
        var t = new Thread(() =>
        {
            Thread.Sleep(1500);
            try { RpcHost.RequestStop(); } catch (Exception) { }
        }) { IsBackground = true };
        t.Start();

        return new JsonObject { ["ok"] = true, ["log"] = settings.UpdateRoot() + "/apply.log" };
    }

    /// <summary>挂载 dmg，从 plist 里读挂载点；读不到就找 /Volumes/ 下新出现的卷。</summary>
    private static string MountDmg(string dmg)
    {
        var psi = new ProcessStartInfo("hdiutil")
        {
            ArgumentList = { "attach", dmg, "-nobrowse", "-readonly", "-plist" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi)!;
        var outp = p.StandardOutput.ReadToEnd();
        p.WaitForExit(120000);
        if (p.ExitCode != 0)
            throw new UpdateMacError("挂载更新包失败：hdiutil attach 返回 " + p.ExitCode);

        var m = Regex.Match(outp, @"<key>mount-point</key>\s*<string>(.*?)</string>", RegexOptions.Singleline);
        if (!m.Success)
        {
            var vm = Regex.Match(outp, @"<string>(/Volumes/[^<]+)</string>");
            if (!vm.Success)
                throw new UpdateMacError("无法确定挂载点：" + outp[..Math.Min(300, outp.Length)]);
            return vm.Groups[1].Value;
        }
        return m.Groups[1].Value;
    }

    private static string? FindAppInMount(string mnt)
    {
        foreach (var f in Directory.GetDirectories(mnt))
            if (f.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                return f;
        return null;
    }

    /// <summary>停进程 → 删旧 .app → ditto 复制 → 去隔离属性。</summary>
    private static void CopyApp(string srcApp)
    {
        var dst = "/Applications/" + Path.GetFileName(srcApp);

        foreach (var name in new[] { "DxWorkbench", "DxCore" })
            try
            {
                Process.Start(new ProcessStartInfo("pkill")
                {
                    ArgumentList = { "-f", name }, UseShellExecute = false,
                })?.WaitForExit(5000);
            }
            catch (Exception) { }
        Thread.Sleep(1200);

        if (Directory.Exists(dst))
            Process.Start(new ProcessStartInfo("rm")
            {
                ArgumentList = { "-rf", dst }, UseShellExecute = false,
            })?.WaitForExit(60000);

        var psi = new ProcessStartInfo("ditto")
        {
            ArgumentList = { srcApp, dst },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(300000);
        if (p.ExitCode != 0)
            throw new UpdateMacError("复制应用失败：ditto 返回 " + p.ExitCode + (err.Length > 0 ? " " + err.Trim() : ""));

        try
        {
            Process.Start(new ProcessStartInfo("xattr")
            {
                ArgumentList = { "-dr", "com.apple.quarantine", dst },
                UseShellExecute = false,
            })?.WaitForExit(10000);
        }
        catch (Exception) { }
    }

    private static void DetachDmg(string mnt)
    {
        try
        {
            Process.Start(new ProcessStartInfo("hdiutil")
            {
                ArgumentList = { "detach", mnt }, UseShellExecute = false,
            })?.WaitForExit(60000);
        }
        catch (Exception) { }
    }
}
