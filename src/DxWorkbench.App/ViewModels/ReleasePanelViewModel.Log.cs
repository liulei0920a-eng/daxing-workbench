using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class ReleasePanelViewModel
{
    private void AppendLog(string line)
    {
        // pyinstaller 一跑几千行：只留最近 250 行给界面（完整日志在 %TEMP%\DxRelease），
        // 再加上节流，避免每来一行就把 60KB 文本重设一次、把滚动条顶回开头。
        if (line.Length > 500) line = line[..500] + "…";
        _log.Enqueue(line);
        while (_log.Count > MaxLogLines) _log.Dequeue();
        _logDirty = true;

        var now = DateTime.UtcNow;
        if ((now - _lastFlush).TotalMilliseconds >= 300) { FlushLog(); return; }
        if (_flushScheduled) return;
        _flushScheduled = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(320);
            _flushScheduled = false;
            try { Ui.OnUi(FlushLog); } catch { /* 页面已关，丢掉即可 */ }
        });
    }

    private void FlushLog()
    {
        if (!_logDirty) return;
        _logDirty = false;
        _lastFlush = DateTime.UtcNow;
        BuildLog = string.Join("\n", _log);
    }

    [RelayCommand]
    private void ClearLog()
    {
        _log.Clear();
        _logDirty = false;
        BuildLog = "";
    }
}
