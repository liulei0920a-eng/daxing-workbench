using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Release;
using DxWorkbench.App.Services;
using DxWorkbench.App.ViewModels;
using Xunit;

namespace DxCore.Tests;

public class FrameworkTests
{
    [Fact]
    public void FailedPageCountFailsProbeEvenWithoutTopLevelError()
    {
        Assert.Equal(1, UiProbe.ExitCode(new JsonObject { ["summary"] = new JsonObject { ["failed"] = 1 } }));
        Assert.Equal(0, UiProbe.ExitCode(new JsonObject { ["summary"] = new JsonObject { ["failed"] = 0 } }));
    }

    [Fact]
    public void ReleaseDraftSurvivesRefreshAndResetsWhenSourceChanges()
    {
        var client = new BackendClient();
        var vm = new ReleasePanelViewModel(new Rpc(client));
        JsonElement Info(string path, bool ok = true) => JsonSerializer.SerializeToElement(new
        {
            source_dir = path, source_ok = ok, current_version = "1.9.35", suggested_version = "1.9.36"
        });
        vm.Apply(Info("source-A"));
        Assert.Equal("1.9.36", vm.NextVersion);
        vm.NextVersion = "2.0.0";
        vm.Apply(Info("source-A"));
        Assert.Equal("2.0.0", vm.NextVersion);
        vm.Apply(Info("source-B"));
        Assert.Equal("1.9.36", vm.NextVersion);
        vm.Apply(Info("", false));
        Assert.Empty(vm.NextVersion);
        Assert.False(vm.CanEditVersion);
    }

    [Fact]
    public async Task SubscriberFailureDoesNotHideTerminalEventFromOtherSubscribers()
    {
        await using var backend = new BackendClient();
        var rpc = new Rpc(backend);
        var received = false;
        rpc.Event += (_, _) => throw new InvalidOperationException("bad subscriber");
        rpc.Event += (name, _) => received = name == "job.done";
        backend.HandleLine("{\"event\":\"job.done\",\"data\":{\"job\":\"early\",\"result\":{\"ok\":true}}}");
        Assert.True(received);
    }

    [Fact]
    public void SnapshotRetainsTerminalResultAndDoesNotExposeMutableState()
    {
        var job = new Job("snapshot", "update-download");
        job.Progress("download", 50, 100, "half");
        Assert.Equal(50, job.Snapshot().Done);
        job.Complete("done", new JsonObject { ["stage"] = "ready" });
        job.Progress("download", 99, 100, "late progress must not reopen a completed job");
        var first = job.Snapshot();
        first.Result!["stage"] = "changed";
        Assert.Equal("done", job.Snapshot().Status);
        Assert.Equal("ready", job.Snapshot().Result!["stage"]!.GetValue<string>());
    }

    [Fact]
    public void VersionWriteChangesOnlyManifestAndValidatesRealCalendarDate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-version-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "version.json"), "{\"version\":\"1.9.35\",\"build\":\"2026-12-09\",\"env\":\"v2\"}");
            var written = VersionWriter.Write(dir, "1.9.36", "2026-12-10", "");
            Assert.Single(written);
            var result = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "version.json")))!;
            Assert.Equal("1.9.36", result["version"]!.GetValue<string>());
            Assert.Equal("v2", result["env"]!.GetValue<string>());
            Assert.Throws<ArgumentException>(() => VersionWriter.Write(dir, "1.9.37", "2026-99-99", ""));
            Assert.Equal("1.9.36", JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "version.json")))!["version"]!.GetValue<string>());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RealKernelRegistersAllModulesWithConcreteInfrastructureContracts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-contracts-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var tests = typeof(FrameworkTests).Assembly.Location;
            var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
                ?? Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            var psi = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { "exec", "--runtimeconfig", Path.ChangeExtension(tests, ".runtimeconfig.json"),
                "--depsfile", Path.ChangeExtension(tests, ".deps.json"), Path.Combine(AppContext.BaseDirectory,"DxCore.dll"), "--mode", "schema" })
                psi.ArgumentList.Add(arg);
            psi.Environment["DXB_DATA_DIR"] = dir;
            psi.Environment["DXB_CACHE_DIR"] = Path.Combine(dir, "cache");
            psi.Environment["DXB_SCHEDULER_TEST"] = "1";
            psi.Environment["DXB_TEST_FULL"] = "1";
            using var process = Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(process.ExitCode == 0, await errors);
            var schema = JsonNode.Parse(await output)!.AsObject();
            Assert.True(schema["total"]!.GetValue<int>() >= 114);
            var methods = schema["methods"]!.AsArray().Select(n => n!.AsObject()).ToList();
            Assert.All(methods, m => Assert.True(m["typed"]!.GetValue<bool>()));
            foreach (var name in new[] { "release.info", "config.get", "config.save", "task.snapshot", "update.state", "update.download" })
                Assert.NotEmpty(methods.Single(m => m["name"]!.GetValue<string>() == name)["response"]!["fields"]!.AsArray());
        }
        finally { Directory.Delete(dir, true); }
    }
}
