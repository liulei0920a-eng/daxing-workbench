using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Files;

/// <summary>
/// files.migrate：把来源目录里的文件按原目录结构剪切到目标目录。
/// dry_run=true 只统计不落盘（同步返回）；执行用 File.Move，同盘是原子操作、跨盘回落到复制+删除。
/// </summary>
public sealed record FileMigrateRequest(
    string? Source,
    string? Target,
    bool? DryRun,
    bool? Overwrite);

/// <summary>
/// 目录数据迁移。典型场景：配置从旧电脑迁到新电脑后路径对不上，
/// 选一个来源文件夹，一键把里面的图片按原结构搬进当前配置的输出/管理目录。
///
/// 安全约束：
///   * 目标不能是来源的子目录（否则边扫边搬会递归）；
///   * 同名文件默认跳过，只有 overwrite=true 才覆盖；
///   * 每个文件移动前 job.Check() 响应取消；
///   * 只搬文件，空目录不建（避免把来源的空壳结构复制过去）。
/// </summary>
internal static class FileMigrator
{
    private sealed record Plan(string Source, string Target, List<(string From, string To, long Size)> Files)
    {
        public long Bytes => Files.Sum(f => f.Size);
    }

    /// <summary>同步预览：只枚举与统计，不改动任何文件。</summary>
    public static JsonObject Preview(FileMigrateRequest req)
    {
        var plan = BuildPlan(req);
        var preview = new JsonArray();
        foreach (var f in plan.Files.Take(50))
        {
            preview.Add(new JsonObject
            {
                ["from"] = Path.GetRelativePath(plan.Source, f.From),
                ["to"] = Path.GetRelativePath(plan.Target, f.To),
                ["size"] = f.Size,
                ["exists"] = File.Exists(f.To),
            });
        }
        var conflicts = plan.Files.Count(f => File.Exists(f.To));
        return new JsonObject
        {
            ["dry_run"] = true,
            ["source"] = plan.Source,
            ["target"] = plan.Target,
            ["files"] = plan.Files.Count,
            ["bytes"] = plan.Bytes,
            ["conflicts"] = conflicts,
            ["preview"] = preview,
            ["message"] = conflicts > 0
                ? $"预计迁移 {plan.Files.Count} 个文件（{ImgUtil.HumanSize(plan.Bytes)}），其中 {conflicts} 个同名将跳过"
                : $"预计迁移 {plan.Files.Count} 个文件（{ImgUtil.HumanSize(plan.Bytes)}），未改动任何文件",
        };
    }

    /// <summary>执行迁移（长任务）。</summary>
    public static JsonObject Run(FileMigrateRequest req, Job job)
    {
        job.Check();
        var plan = BuildPlan(req);
        var overwrite = req.Overwrite ?? false;

        Directory.CreateDirectory(plan.Target);
        var moved = 0;
        var skipped = 0;
        long movedBytes = 0;
        var failures = new JsonArray();

        job.Status($"准备迁移 {plan.Files.Count} 个文件…");
        foreach (var (from, to, size) in plan.Files)
        {
            job.Check();
            try
            {
                if (File.Exists(to) && !overwrite)
                {
                    skipped++;
                    continue;
                }
                var dir = Path.GetDirectoryName(to);
                if (dir is not null) Directory.CreateDirectory(dir);
                File.Move(from, to, overwrite);
                moved++;
                movedBytes += size;
                if (moved % 10 == 0) job.Status($"已迁移 {moved}/{plan.Files.Count} 个文件…");
            }
            catch (Exception e)
            {
                failures.Add(new JsonObject
                {
                    ["path"] = Path.GetRelativePath(plan.Source, from),
                    ["error"] = e.Message,
                });
            }
        }

        var result = new JsonObject
        {
            ["dry_run"] = false,
            ["source"] = plan.Source,
            ["target"] = plan.Target,
            ["files"] = plan.Files.Count,
            ["moved"] = moved,
            ["skipped"] = skipped,
            ["bytes"] = movedBytes,
            ["failed"] = failures.Count,
            ["failures"] = failures,
        };
        result["message"] = failures.Count > 0
            ? $"已迁移 {moved} 个文件，跳过 {skipped} 个，失败 {failures.Count} 个"
            : $"已迁移 {moved} 个文件（{ImgUtil.HumanSize(movedBytes)}），跳过 {skipped} 个";

        Store.Log($"[迁移] {plan.Source} → {plan.Target}：移动 {moved}，跳过 {skipped}，失败 {failures.Count}");
        return result;
    }

    private static Plan BuildPlan(FileMigrateRequest req)
    {
        var source = Full(req.Source);
        var target = Full(req.Target);
        if (source.Length == 0 || !Directory.Exists(source))
            throw new ArgumentException($"来源文件夹不存在：{req.Source ?? ""}");
        if (target.Length == 0)
            throw new ArgumentException("缺少目标文件夹");
        foreach (var name in new[] { "library", "business" })
        {
            var persistent = Path.TrimEndingDirectorySeparator(Path.Combine(Store.AppDir(), name));
            foreach (var path in new[] { Path.TrimEndingDirectorySeparator(source), Path.TrimEndingDirectorySeparator(target) })
                if (path.Equals(persistent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(persistent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || persistent.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("本地资料库和业务数据库受保护，请使用设置中的数据目录迁移");
        }

        var srcRoot = Path.TrimEndingDirectorySeparator(source);
        var dstRoot = Path.TrimEndingDirectorySeparator(target);
        if (string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("来源和目标不能是同一个文件夹");
        if (dstRoot.StartsWith(srcRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("目标文件夹不能在来源文件夹里面，请先换一个目标");

        // 先枚举成清单，避免边移动边遍历导致漏文件
        var files = new List<(string From, string To, long Size)>();
        try
        {
            foreach (var from in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(source, from);
                files.Add((from, Path.Combine(target, rel), new FileInfo(from).Length));
            }
        }
        catch (Exception e)
        {
            throw new IOException($"读取来源文件夹失败：{e.Message}", e);
        }
        return new Plan(source, target, files);
    }

    private static string Full(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { return Path.GetFullPath(raw.Trim()); }
        catch { return raw.Trim(); }
    }
}
