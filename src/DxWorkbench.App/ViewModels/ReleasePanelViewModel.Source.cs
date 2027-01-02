using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class ReleasePanelViewModel
{
    // ------------------------------------------------------------ 源码路径
    [RelayCommand]
    private async Task PickSourceAsync()
    {
        var dir = await Ui.PickFolderAsync("选择源码目录", SourceDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        SourceDir = dir;
        await SaveSourceAsync();
    }

    [RelayCommand]
    private async Task SaveSourceAsync()
    {
        try
        {
            var v = await _rpc.CallAsync("release.saveSource", new { dir = SourceDir }, 20000);
            Apply(v);
            Status = "源码路径已保存：" + SourceDir;
        }
        catch (Exception e)
        {
            SourceOk = false;
            SourceError = e.Message;
            Status = e.Message;
        }
    }

    // ------------------------------------------------------------ 文档下载目录
    [RelayCommand]
    private async Task PickSkillDirAsync()
    {
        var dir = await Ui.PickFolderAsync("选择文档下载目录", SkillDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        await SaveSkillDirAsync(dir);
    }

    /// <summary>恢复默认目录（桌面\DailyCheckin-skills）。</summary>
    [RelayCommand]
    private async Task ResetSkillDirAsync() => await SaveSkillDirAsync("");

    private async Task SaveSkillDirAsync(string dir)
    {
        try
        {
            var v = await _rpc.CallAsync("release.skillsDir", new { dir }, 20000);
            Apply(v);
            QuickFailed = false;
            QuickStatus = "文档下载目录：" + SkillDir;
        }
        catch (Exception e)
        {
            QuickFailed = true;
            QuickStatus = "改文档目录失败：" + e.Message;
        }
    }

    [RelayCommand]
    private async Task AutoDetectAsync()    {
        try
        {
            var v = await _rpc.CallAsync("release.detect", null, 20000);
            if (!v.TryGetProperty("found", out var found)
                || found.ValueKind != JsonValueKind.Array || found.GetArrayLength() == 0)
            {
                Status = "常见位置没找到源码，手动选一下目录";
                return;
            }
            var first = found[0];
            var dir = Str(first, "dir");
            var ver = Str(first, "version");
            SourceDir = dir;
            await _rpc.CallAsync("release.saveSource", new { dir }, 20000);
            await LoadAsync();
            Status = $"已找到源码：{dir}" + (ver.Length > 0 ? $"（v{ver}）" : "");
        }
        catch (Exception e)
        {
            Status = e.Message;
        }
    }

    // ------------------------------------------------------------ 更新源码 / 下载技能
    internal static string RepositoryUrl(string? provider) => provider switch
    {
        "github" => "https://github.com/liulei0920a-eng/daxing-workbench",
        "gitee" => "https://gitee.com/ldaxing/daxing-workbench",
        "website" => "https://52agent.cn",
        _ => throw new ArgumentException(nameof(provider))
    };

    [RelayCommand]
    private async Task OpenRepositoryAsync(string provider)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(RepositoryUrl(provider))
                { UseShellExecute = true });
        }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    /// <summary>只更新已保存的公开仓库副本。</summary>
    [RelayCommand]
    private async Task PullAsync()
    {
        if (Busy) { QuickFailed = false; QuickStatus = "上一个任务还在跑，先点「取消」或等它结束"; return; }
        if (!SourceOk) { QuickFailed = true; QuickStatus = SourceError; return; }

        if (SourceDir != _loadedSourceDir) { QuickFailed = true; QuickStatus = "请先保存源码目录。"; return; }
        Busy = true; Progress = 0; Status = "正在拉取最新代码…"; ProgressText = "连接中";
        QuickFailed = false; QuickStatus = "正在拉取最新代码…";
        ClearLog();
        try
        {
            var v = await RunReleaseJobAsync("release.pull", new { remote = "official" }, 600_000);
            var changed = Bool(v, "changed");
            Status = Str(v, "message");
            Progress = 100;
            ProgressText = changed ? "已更新" : "已是最新";
            AppendLog("== " + Status + " ==");
            if (v.TryGetProperty("commits", out var commits) && commits.ValueKind == JsonValueKind.Array)
                foreach (var c in commits.EnumerateArray())
                    if (c.GetString() is { Length: > 0 } line) AppendLog("   " + line);

            // 源码变了，版本号 / 产物列表都要重读；Status 在 LoadAsync 后不会被「先选」覆盖
            await LoadAsync();
            if (changed) Status += "；版本号可能已变，重新打包再发版";
            QuickFailed = false;
            QuickStatus = Status;
            Rpc.Dbg($"pull: {Str(v, "before")} -> {Str(v, "after")} changed={changed}");
        }
        catch (Exception e) when (e is OperationCanceledException or BackendException { Code: "cancelled" })
        {
            Status = "已取消更新";
            ProgressText = "已取消";
            QuickFailed = false;
            QuickStatus = "已取消更新";
        }
        catch (Exception e)
        {
            Status = "更新失败：" + e.Message;
            AppendLog("!! " + e.Message);
            ProgressText = "失败";
            QuickFailed = true;
            QuickStatus = "更新失败：" + e.Message;
            Rpc.Dbg("pull: 异常 " + e.Message);
        }
        finally
        {
            Busy = false; _job = "";
            FlushLog();
        }
    }

    /// <summary>把仓库 skills/ 下的技能装到本机，WorkBuddy 新会话即可用。</summary>
    [RelayCommand]
    private async Task DownloadSkillsAsync()
    {
        if (Busy) { QuickFailed = false; QuickStatus = "上一个任务还在跑，先点「取消」或等它结束"; return; }
        if (!SourceOk) { QuickFailed = true; QuickStatus = SourceError; return; }

        QuickFailed = false; QuickStatus = "正在整理开发文档…";
        try
        {
            // 手改了路径不点「选择」也能生效：带上就顺手存进配置
            object? ps = SkillDir.Trim().Length > 0 ? new { dir = SkillDir.Trim() } : null;
            var v = await _rpc.CallAsync("release.skills", ps, 120_000);
            Status = Str(v, "message");
            QuickFailed = false;
            QuickStatus = Status;
            AppendLog("== " + Status + " ==");
            if (v.TryGetProperty("sources", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var s in arr.EnumerateArray())
                {
                    var n = s.ValueKind == JsonValueKind.Object && s.TryGetProperty("files", out var f)
                            && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 0;
                    AppendLog($"   {Str(s, "group")}（{Str(s, "name")}）：并入 {n} 份");
                }
            if (Str(v, "output") is { Length: > 0 } outPath) AppendLog("   → " + outPath);
        }
        catch (Exception e)
        {
            Status = "下载文档失败：" + e.Message;
            QuickFailed = true;
            QuickStatus = "下载文档失败：" + e.Message;
            AppendLog("!! " + e.Message);
        }
    }
}
