using System.Text.Json.Nodes;

namespace DxCore.Release;

/// <summary>
/// 拉源码：git pull --ff-only。只做快进，本地有分叉直接失败，绝不自动 merge/rebase ——
/// 这是开发者自己的仓库，静默合并比报错更危险。
///
/// 与打包/上传互斥由 <see cref="ReleaseModule"/> 的闸门管，这里只管 git 本身。
/// </summary>
internal static class GitService
{
    internal static bool IsPublicOrigin(string url)
    {
        var normalized = url.Trim().TrimEnd('/');
        if (normalized.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) normalized = normalized[..^4];
        return new[] { $"https://github.com/{Update.PublicUpdates.Mac}", $"git@github.com:{Update.PublicUpdates.Mac}",
                       $"https://gitee.com/{Update.PublicUpdates.Windows}", $"git@gitee.com:{Update.PublicUpdates.Windows}" }
            .Contains(normalized, StringComparer.OrdinalIgnoreCase);
    }

    public static JsonObject Pull(string src, string remote, string branch, Job job)
    {
        job.Check();
        var gitMetadata = Path.Combine(src, ".git");
        if (!Directory.Exists(gitMetadata) && !File.Exists(gitMetadata))
            throw new InvalidOperationException("源码目录不是 git 仓库（缺 .git），没法拉取");

        var git = Toolchain.GitExe();
        if (git.Length == 0)
            throw new InvalidOperationException(ProjectSource.IsWindows
                ? "没有找到 Git，请安装 Git for Windows 或将 Git 的 cmd 目录加入 PATH 后重试"
                : "没有找到 Git，请安装 Xcode 命令行工具或配置 Git 的 PATH 后重试");

        var before = Toolchain.RunCapture(git, new[] { "rev-parse", "HEAD" }, src);
        if (before.Length == 0)
            throw new InvalidOperationException("Git 未返回当前提交，请确认源码仓库已有提交");
        var shortBefore = before[..Math.Min(8, before.Length)];
        var branchNow = Toolchain.RunCapture(git, new[] { "rev-parse", "--abbrev-ref", "HEAD" }, src);
        if (remote == "official")
        {
            if (branchNow != "main" || !IsPublicOrigin(Toolchain.RunCapture(git, new[] { "remote", "get-url", "origin" }, src)))
                throw new InvalidOperationException("请在「开源仓库」克隆工作台，选择该仓库的 main 分支目录。");
            remote = "origin";
            branch = "main";
        }
        if (branch.Length == 0)
        {
            // Both official remotes use main. Keep legacy branch support for custom remotes.
            if (branchNow is not ("main" or "master"))
                throw new InvalidOperationException("请先切换到 main 或 master 主分支再更新源码。");
            branch = branchNow;
        }
        var dirty = Toolchain.RunCapture(git, new[] { "status", "--porcelain" }, src);

        job.Progress("pull", 0, 3,
            $"当前 {branchNow}@{shortBefore}" + (dirty.Length > 0 ? "（有未提交改动，不会被覆盖）" : ""));

        job.Progress("pull", 1, 3, $"git pull --ff-only {remote} {branch}");
        try
        {
            // LANG=C 让 git 说英文：cmd 重定向到日志文件后中文会被按 UTF-8 解坏。
            // GIT_TERMINAL_PROMPT=0：需要凭据时立刻失败，别在后台静默等输入（界面会像卡死）。
            Toolchain.RunSync(git, new[] { "-c", "core.quotepath=false", "pull", "--ff-only", remote, branch },
                src, job, 600, new()
                {
                    ["LANG"] = "C",
                    ["LC_ALL"] = "C",
                    ["GIT_TERMINAL_PROMPT"] = "0",
                    ["GCM_INTERACTIVE"] = "never",
                });
        }
        catch (InvalidOperationException e)
        {
            throw new InvalidOperationException(
                e.Message + "\n提示：本地改过同一个文件时 --ff-only 会被拒绝，先提交或暂存再重试。");
        }

        var after = Toolchain.RunCapture(git, new[] { "rev-parse", "HEAD" }, src);
        if (after.Length == 0)
            throw new InvalidOperationException("更新后 Git 未返回当前提交，请检查仓库状态");
        var shortAfter = after[..Math.Min(8, after.Length)];
        var changed = !string.Equals(before, after, StringComparison.OrdinalIgnoreCase);

        var commits = new JsonArray();
        if (changed)
        {
            var log = Toolchain.RunCapture(git, new[] { "log", "--oneline", "--no-decorate", $"{before}..{after}" }, src);
            foreach (var raw in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                commits.Add(line);
                job.Progress("pull", 2, 3, line);
            }
        }
        job.Progress("pull", 3, 3, changed ? $"已更新到 {shortAfter}" : "已经是最新代码");

        var message = changed
            ? $"已拉取 {commits.Count} 个提交：{shortBefore} → {shortAfter}"
            : $"已经是最新代码（{shortAfter}）";
        return new JsonObject
        {
            ["ok"] = true,
            ["changed"] = changed,
            ["before"] = shortBefore,
            ["after"] = shortAfter,
            ["branch"] = branchNow,
            ["dirty"] = dirty.Length > 0,
            ["commits"] = commits,
            ["message"] = message,
        };
    }
}
