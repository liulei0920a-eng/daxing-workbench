using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class ReleasePanelViewModel
{
    // ------------------------------------------------------------ 打包
    [RelayCommand]
    private async Task BuildAsync()
    {
        if (Busy) { Status = "上一个任务还在跑，先点「取消」或等它结束"; return; }
        if (!CheckVersion()) return;
        var ok = await Ui.ConfirmAsync("开始打包",
            $"把源码写成 v{NextVersion.Trim()}（{BuildDate}）后开始构建。\n\n" +
            (IsMac ? "编译 → 组装 .app → 出 dmg，约 3～5 分钟。" : "编译 → 源码包 → 安装包，约 3～5 分钟。") +
            "\n过程中可以取消。",
            "开始打包", "取消");
        if (!ok) return;

        Busy = true; Progress = 0; UploadUrl = ""; Artifacts.Clear();
        ClearLog(); OnPropertyChanged(nameof(HasArtifacts));
        Status = "正在打包…"; ProgressText = "准备中";
        try
        {
            var v = await RunReleaseJobAsync("release.build", new
            {
                version = NextVersion.Trim(),
                build = BuildDate,
                note = Note,
                arch = Arch,
                write_version = true,
            }, 1800_000);

            Apply(await _rpc.CallAsync("release.info", null, 20000));
            if (v.ValueKind != JsonValueKind.Object) throw new InvalidDataException("缺少打包结果，请刷新核对产物");
            Status = Str(v, "message") + "：v" + Str(v, "version");
            Progress = 100;
            ProgressText = "完成";
            AppendLog($"== 打包结束，产物 {Artifacts.Count} 个 ==");
            Rpc.Dbg("build: 结束 " + Status);
        }
        catch (Exception e) when (e is OperationCanceledException or BackendException { Code: "cancelled" })
        {
            Status = "已取消打包";
            ProgressText = "已取消";
            Rpc.Dbg("build: 已取消");
        }
        catch (Exception e)
        {
            Status = "打包失败：" + e.Message;
            AppendLog("!! " + e.Message);
            ProgressText = "失败";
            Rpc.Dbg("build: 异常 " + e.Message);
        }
        finally
        {
            Busy = false; _job = "";
            FlushLog();   // 最后几行别卡在节流里
            Rpc.Dbg("build: 收尾");
        }
    }
}
