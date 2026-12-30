using System.Text.Json;

namespace DxWorkbench.App.Services;

/// <summary>
/// 两页共用的「迁移文件」流程：选来源 → 预览统计 → 确认 → 剪切执行。
/// 目标目录由各页面传入（商品图下载的输出文件夹 / 产品图管理的管理文件夹）。
/// </summary>
internal static class FileMigrateUi
{
    public static async Task<string> RunAsync(Rpc rpc, string targetDir, string pageName)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
            return "请先设置目标文件夹";

        var source = await Ui.PickFolderAsync($"选择要迁入「{pageName}」的来源文件夹", targetDir);
        if (source is null) return ""; // 用户取消

        // 先同步预览，让用户看到将移动多少文件、有没有同名冲突
        var preview = await rpc.CallAsync("files.preview", new { source, target = targetDir }, 60000);
        var count = Num(preview, "files");
        var bytes = Num(preview, "bytes");
        var conflicts = Num(preview, "conflicts");
        var tip = $"来源：{source}\n\n目标：{targetDir}\n\n" +
                  $"共 {count} 个文件（{Human(bytes)}）" +
                  (conflicts > 0 ? $"，其中 {conflicts} 个同名文件会跳过" : "") +
                  "\n\n文件会按原目录结构剪切过去，原位置不再保留。确定继续吗？";
        if (!await Ui.ConfirmAsync("迁移文件", tip, "开始迁移", "取消")) return "已取消";

        var res = await rpc.RunJobAsync("files.migrate",
            new { source, target = targetDir, dry_run = false, overwrite = false },
            p => Ui.OnUi(() => { /* 进度由 PageViewModel.Status 统一显示 */ }),
            null, 30 * 60 * 1000);
        var moved = Num(res, "moved");
        var skipped = Num(res, "skipped");
        var failed = Num(res, "failed");
        return failed > 0
            ? $"已迁移 {moved} 个，跳过 {skipped} 个，失败 {failed} 个"
            : $"已迁移 {moved} 个文件，跳过 {skipped} 个";
    }

    private static long Num(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static string Human(long bytes)
    {
        double n = bytes;
        foreach (var unit in new[] { "B", "KB", "MB", "GB" })
        {
            if (n < 1024 || unit == "GB")
                return unit == "B" ? $"{n:F0} {unit}" : $"{n:F1} {unit}";
            n /= 1024;
        }
        return $"{n:F1} GB";
    }
}
