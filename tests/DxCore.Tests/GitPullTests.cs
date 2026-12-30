using DxCore.Release;
using Xunit;

namespace DxCore.Tests;

public class GitPullTests
{
    [Theory]
    [InlineData("https://github.com/liulei0920a-eng/daxing-workbench.git", true)]
    [InlineData("git@gitee.com:ldaxing/daxing-workbench.git", true)]
    [InlineData("https://gitee.com/other/daxing-workbench.git", false)]
    [InlineData("https://github.com/liulei0920a-eng/daxing-workbench-fork", false)]
    public void OfficialPullChecksOrigin(string url, bool accepted) =>
        Assert.Equal(accepted, GitService.IsPublicOrigin(url));

    [Fact]
    public void PullUsesNativeGitAndReportsActualCommits()
    {
        var root = Path.Combine(Path.GetTempPath(), "工作台 Git 测试 " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var git = Toolchain.GitExe();
            Assert.True(File.Exists(git), "Git must be available for release pull");
            string Run(string cwd, params string[] args) => Toolchain.RunCapture(git, args, cwd);
            var remote = Path.Combine(root, "远程仓库.git");
            var source = Path.Combine(root, "源码目录");
            var clone = Path.Combine(root, "本地副本");
            Directory.CreateDirectory(source);
            Run(root, "init", "--bare", "--initial-branch=master", remote);
            Run(source, "init", "--initial-branch=master");
            Assert.Throws<InvalidOperationException>(() => Run(source, "rev-parse", "HEAD"));
            Run(source, "config", "user.name", "Release Test");
            Run(source, "config", "user.email", "release-test@example.invalid");
            Run(source, "remote", "add", "origin", remote);

            File.WriteAllText(Path.Combine(source, "version.txt"), "first");
            Run(source, "add", "version.txt");
            Run(source, "commit", "-m", "initial version");
            Run(source, "push", "origin", "master");
            Run(root, "clone", remote, clone);
            var before = Run(clone, "rev-parse", "HEAD");
            Assert.Equal("", Run(clone, "status", "--porcelain"));

            File.WriteAllText(Path.Combine(source, "version.txt"), "second");
            Run(source, "commit", "-am", "update version");
            Run(source, "push", "origin", "master");
            var after = Run(source, "rev-parse", "HEAD");
            var localFile = Path.Combine(clone, "local-notes.txt");
            File.WriteAllText(localFile, "keep");

            Assert.Throws<InvalidOperationException>(() =>
                GitService.Pull(clone, "official", "", new Job("reject-test", "release-pull")));
            Assert.Equal(before, Run(clone, "rev-parse", "HEAD"));

            var updated = GitService.Pull(clone, "origin", "master", new Job("pull-test", "release-pull"));
            Assert.True(updated["changed"]!.GetValue<bool>());
            Assert.True(updated["dirty"]!.GetValue<bool>());
            Assert.Equal(before[..8], updated["before"]!.GetValue<string>());
            Assert.Equal(after[..8], updated["after"]!.GetValue<string>());
            Assert.Equal("second", File.ReadAllText(Path.Combine(clone, "version.txt")));
            Assert.Equal("keep", File.ReadAllText(localFile));
            Assert.Single(updated["commits"]!.AsArray());

            var current = GitService.Pull(clone, "origin", "master", new Job("current-test", "release-pull"));
            Assert.False(current["changed"]!.GetValue<bool>());
            Assert.Empty(current["commits"]!.AsArray());
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            Directory.Delete(root, recursive: true);
        }
    }
}
