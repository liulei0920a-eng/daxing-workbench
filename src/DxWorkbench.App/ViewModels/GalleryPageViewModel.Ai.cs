using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class GalleryPageViewModel
{
    // ------------------------------------------------------------ 标记 + AI
    [RelayCommand]
    private void UndoMark()
    {
        if (Marks.Count > 0) Marks.RemoveAt(Marks.Count - 1);
    }

    [RelayCommand]
    private void ClearMarks() => Marks.Clear();

    [RelayCommand]
    private void ClearPrompt() => PromptText = "";

    [RelayCommand]
    private Task SaveAiSettingsAsync() => GuardAsync(async () =>
    {
        await Rpc.CallAsync("gallery.setAi", new { model = AiModel, size = AiSize }, 30000);
        Status = "修图设置已保存";
    });

    [RelayCommand]
    private async Task StopGenerateAsync()
    {
        var job = _aiJob;
        if (job is null) return;
        AiStatus = "正在停止…";
        await Rpc.CancelAsync(job);
    }

    [RelayCommand]
    private Task GenerateAsync() => GuardAsync(async () =>
    {
        var item = SelectedItem;
        if (item is null)
        {
            await Ui.InfoAsync("提示", "先选一张图片");
            return;
        }
        if (PromptText.Trim().Length == 0)
        {
            await Ui.InfoAsync("提示", "先在右边写清楚要改成什么，例如：把价格改成 9.9 元，背景换成纯白");
            return;
        }
        var model = AiModel.Trim();
        if (model.Length == 0)
        {
            await Ui.InfoAsync("先选修图模型",
                "在模型框里直接输入图片模型名（例如 gpt-image-1），或到「AI 应用」页刷新模型列表。");
            return;
        }
        if (!AiKeySet)
        {
            await Ui.InfoAsync("还没填 AI Key", "先到「AI 应用」页填写 API Key 并保存。");
            return;
        }
        if (!await Ui.ConfirmAsync("开始修图",
                $"将把这张图（{(Marks.Count > 0 ? $"含 {Marks.Count} 处标记" : "不含标记")}）发给 AI：\n" +
                $"模型 {model} · 尺寸 {AiSize}\n\n结果会保存到同一文件夹，文件名加 _AI 后缀。")) return;

        var marks = Marks.Select(m => new
        {
            kind = m.Kind,
            color = m.ColorHex,
            points = m.ToPayload(),
        }).ToArray();

        AiStatus = "提交修图任务…";
        AiRunning = true;
        try
        {
            var res = await Rpc.RunJobAsync("gallery.aiEdit", new
            {
                path = item.Path,
                prompt = PromptText,
                model,
                size = AiSize,
                marks,
            }, p => Ui.OnUi(() => AiStatus = string.IsNullOrEmpty(p.Text) ? "生成中…" : p.Text),
               null, 30 * 60 * 1000, default, job => _aiJob = job);

            AiStatus = "已生成：" + Str(res, "name");
            PromptText = "";
            Marks.Clear();
            await LoadTreeAsync(item.Folder);
            var newPath = Str(res, "path");
            var created = _all.FirstOrDefault(x => x.Path == newPath);
            if (created is not null)
            {
                if (!Items.Contains(created)) Items.Add(created);
                SelectedItem = created;
            }
            Status = AiStatus;
        }
        catch (BackendException e) when (e.Code == "cancelled")
        {
            AiStatus = "已停止，原图没有改动";
            Status = "已停止";
        }
        finally
        {
            _aiJob = null;
            AiRunning = false;
        }
    }, "正在修图…");
}
