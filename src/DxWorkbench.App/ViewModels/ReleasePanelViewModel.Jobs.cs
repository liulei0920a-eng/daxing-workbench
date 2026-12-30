using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class ReleasePanelViewModel
{
    // ------------------------------------------------------------ 上传
    /// <summary>只以任务终态收尾；事件漏收由 Rpc 的快照恢复处理。</summary>
    private Task<JsonElement> RunReleaseJobAsync(string method, object? parameters, int timeoutMs)
        => _rpc.RunJobAsync(method, parameters, OnProgress, null, timeoutMs,
            onJobStarted: job => _job = job);

    [RelayCommand]
    private async Task UploadAsync()
    {
        if (Busy) { Status = "上一个任务还在跑，先点「取消」或等它结束"; return; }
        if (!TokenSet && Token.Trim().Length == 0)
        {
            Status = "先填上传令牌并保存";
            return;
        }
        // 上传发的是所选源码的当前版本（内核按它去产物目录找安装包），
        // 不是输入框里的「下一个版本」——否则确认框永远比实际发的多一版。
        var ver = CurrentVersion.Length > 0 ? CurrentVersion : NextVersion.Trim();
        Rpc.Dbg($"upload: 弹确认框 v{ver} busy={Busy}");
        var ok = await Ui.ConfirmAsync("上传发行版",
            $"把 v{ver} 发到 {ChannelText}。\n\n" +
            (IsMac ? "上传：源码包 + dmg。" : "上传：源码包 + 安装包。" +
                (WithEnv ? "\n另外会传运行环境分卷（已传过的自动跳过）。" : "")) +
            "\n同名附件会被替换，上传后立即可见。",
            "上传", "取消");
        Rpc.Dbg($"upload: 确认框返回 {ok}");
        if (!ok) return;

        Busy = true; Progress = 0; Status = "正在上传…"; ProgressText = "连接中";
        try
        {
            var v = await RunReleaseJobAsync("release.upload", new { with_env = WithEnv }, 1800_000);
            if (v.ValueKind != JsonValueKind.Object) throw new InvalidDataException("缺少上传结果，请刷新核对发行版");
            UploadUrl = Str(v, "url");
            Status = Str(v, "message");
            Progress = 100; ProgressText = "上传完成";
            AppendLog("== " + Status + " ==");
            Rpc.Dbg("upload: 拿到结果 " + Status);
        }
        catch (Exception e) when (e is OperationCanceledException or BackendException { Code: "cancelled" })
        {
            Status = "已取消上传";
            ProgressText = "已取消";
            Rpc.Dbg("upload: 已取消");
        }
        catch (Exception e)
        {
            Status = "上传失败：" + e.Message;
            AppendLog("!! " + e.Message);
            ProgressText = "失败";
            Rpc.Dbg("upload: 异常 " + e.Message);
        }
        finally
        {
            Busy = false; _job = "";
            FlushLog();
            Rpc.Dbg("upload: 收尾");
        }
    }

    [RelayCommand]
    private async Task CancelAsync()
    {
        var job = _job;
        if (!Busy || job.Length == 0) return;
        Status = "正在取消，等待当前步骤结束…";
        await _rpc.CancelAsync(job);
        // Busy is cleared only after the task's cancelled/done/failed terminal state arrives.
    }

    /// <summary>
    /// 进度事件由读线程 Post，而「作业完成」的回调由同步上下文 Post，两条投递路径
    /// 先后顺序不保证：脚本都跑完了、进度条也满了，最后那条「上传中」却可能落在
    /// 完成回调后面，把「上传完成」重新盖成「上传中」——界面就永久停在「上传中」。
    /// 落地时再次检查作业 id；收尾之后迟到的进度只补日志。
    /// 步骤到 100% 仍不代表整个作业成功，完成文案只由真实终态结果设置。
    /// </summary>
    private void OnProgress(JobProgress p)
    {
        Ui.OnUi(() =>
        {
            var current = _job;
            if (current.Length == 0 || p.Job != current)
            {
                // 作业已经收尾（或这是别的作业的进度）：日志照收，进度不动
                if (p.Text.Length > 0) AppendLog(p.Text);
                Rpc.Dbg($"progress: 丢弃迟到事件 {p.Job}（当前 {current}）");
                return;
            }
            if (p.Total > 0) Progress = Math.Min(100, p.Done / p.Total * 100);
            if (p.Text.Length > 0)
            {
                ProgressText = p.Phase switch
                {
                    "build" => "打包中",
                    "upload" => "上传中",
                    "pull" => "更新中",
                    _ => p.Text.Length > 40 ? p.Text[..40] + "…" : p.Text,
                };
                AppendLog(p.Text);
            }
        });
    }
}
