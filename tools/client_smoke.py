"""Exercise real frontend RPC concurrency/restart behavior in an isolated profile."""
import argparse
import os
import shutil
import subprocess
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape
import workdir

ROOT = Path(__file__).resolve().parent.parent
PROGRAM = r"""
using DxWorkbench.App.Services;
using System.Collections.Concurrent;
using System.Diagnostics;
Environment.SetEnvironmentVariable("DXB_BACKEND", args[0]);
await using var client = new BackendClient();
var failures = new ConcurrentBag<string>();
for(var round=0;round<3;round++)
{
    await client.StartAsync(30000);
    if(client.Spec?.FileName != args[0] || BackendLauncher.Candidates().Count != 1)
        throw new InvalidOperationException("Explicit test backend was not pinned");
    if(Environment.GetEnvironmentVariable("DXB_TEST_PLUGIN")=="1")
    {
        var loaded=await client.RequestAsync("sys.plugins");
        if(loaded.GetProperty("count").GetInt32()<1 || loaded.GetProperty("failed").GetInt32()!=0)
            throw new InvalidOperationException("Sample plugin missing after backend restart");
    }
    var results=await Task.WhenAll(Enumerable.Range(0,100).Select(i=>Task.Run(async()=>{
        try {
            var r=await client.RequestAsync("config.get",new{test=new string('x',32000),index=i},15000);
            return r.TryGetProperty("config",out _);
        } catch(Exception e) { failures.Add(e.Message);return false; }
    })));
    Console.WriteLine($"round {round+1}: {results.Count(x=>x)}/100 concurrent requests passed");
    if(results.Any(x=>!x))break;
    if(round<2)
    {
        using var process=Process.GetProcessById(client.Pid);
        process.Kill();
        process.WaitForExit();
    }
}
using(var cts=new CancellationTokenSource())
{
    cts.Cancel();
    try {await client.RequestAsync("config.get",ct:cts.Token);failures.Add("cancelled request completed");}
    catch(OperationCanceledException){}
}
try {await client.RequestAsync("__unknown_regression_method__");failures.Add("unknown method completed");}
catch(BackendException e) when(e.Code=="unknown_method"){}
var final=await client.RequestAsync("config.get");
if(!final.TryGetProperty("config",out _))failures.Add("post-error request failed");
if(Environment.GetEnvironmentVariable("DXB_TEST_PLUGIN")=="1")
{
    var rpc = new Rpc(client);
    var progress = 0;
    var completed = await rpc.RunJobAsync("hello.work",new{steps=3},_=>Interlocked.Increment(ref progress));
    if(completed.GetProperty("completed").GetInt32()!=3 || progress==0) failures.Add("job progress/completion failed");
    // Drop Rpc's event subscription to simulate a lost event channel; snapshots must finish the job.
    var field=typeof(BackendClient).GetField("EventReceived",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
    field.SetValue(client,null);
    var recovered=await rpc.RunJobAsync("hello.work",new{steps=3},timeoutMs:10000);
    if(recovered.GetProperty("completed").GetInt32()!=3) failures.Add("snapshot recovery failed");
    try {await rpc.RunJobAsync("hello.work",new{steps=1,fail=true},timeoutMs:10000);failures.Add("failed job reported success");}
    catch(BackendException e) when(e.Code=="job_failed"){}
    using var cancel=new CancellationTokenSource(300);
    try {await rpc.RunJobAsync("hello.work",new{steps=30},ct:cancel.Token,timeoutMs:10000);failures.Add("cancelled job reported success");}
    catch(OperationCanceledException){}
    await Task.Delay(300);
    var pending=typeof(Rpc).GetField("_jobs",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
    if(((System.Collections.IDictionary)pending.GetValue(rpc)!).Count!=0)failures.Add("cancelled waiter leaked");
    Console.WriteLine("PASS job progress, terminal events, lost-event recovery, failure and cancellation cleanup");
}
if(Environment.GetEnvironmentVariable("DXB_TEST_WORKER")=="1")
{
    var wrpc = new Rpc(client);
    var echo = await client.RequestAsync("hello-worker.echo", new { text = "worker" }, 15000);
    if (echo.GetProperty("echo").GetString() != "worker" || !echo.GetProperty("hasRead").GetBoolean() || echo.GetProperty("hasWrite").GetBoolean())
        failures.Add("worker echo/permission flags wrong");
    var wcaps = await wrpc.CallAsync("hello-worker.capabilities", new { }, timeoutMs: 15000);
    var workerDataDir = wcaps.GetProperty("dataDir").GetString()!;
    var wl = await client.RequestAsync("hello-worker.list", new { }, 15000);
    if (!wl.TryGetProperty("total", out _)) failures.Add("worker broker list failed");
    try { await client.RequestAsync("hello-worker.save", new { }, 15000); failures.Add("worker save allowed without business.write"); }
    catch (BackendException e) when (e.Code == "permission_denied") { }

    var wprogress = 0;
    var wdone = await wrpc.RunJobAsync("hello-worker.work", new { steps = 3, label = "basic" }, _ => Interlocked.Increment(ref wprogress), timeoutMs: 15000);
    if (wdone.GetProperty("completed").GetInt32() != 3 || wprogress == 0) failures.Add("worker job progress/completion failed");

    Func<string, int> stepCount = path =>
    {
        // A poll must not deny the worker write access to its next step on Windows.
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Count(c => c == '\n');
        }
        catch (FileNotFoundException) { return 0; }
        catch (IOException) { return -1; }
    };
    async Task<bool> WaitTerminal(string job, string want, int timeoutMs)
    {
        var started = Environment.TickCount64;
        while (Environment.TickCount64 - started < timeoutMs)
        {
            var snap = await wrpc.CallAsync("task.snapshot", new { job }, 5000);
            var status = snap.GetProperty("status").GetString() ?? "";
            if (status == want) return true;
            if (status is "done" or "failed" or "cancelled") return false;
            await Task.Delay(40);
        }
        return false;
    }
    async Task<bool> WaitFile(string path, int minLines, int timeoutMs)
    {
        var started = Environment.TickCount64;
        while (Environment.TickCount64 - started < timeoutMs)
        {
            if (stepCount(path) >= minLines) return true;
            await Task.Delay(30);
        }
        return false;
    }

    var terminalCounts = new ConcurrentDictionary<string, int>();
    Action<string, System.Text.Json.JsonElement> terminalHandler = (name, data) =>
    {
        if (name is not ("job.done" or "job.failed" or "job.cancelled")) return;
        if (data.TryGetProperty("job", out var jp) && jp.GetString() is { Length: > 0 } id)
            terminalCounts.AddOrUpdate(id, 1, (_, v) => v + 1);
    };
    wrpc.Event += terminalHandler;

    // StartJob 后延迟返回句柄：80ms / 4.9s / 5.1s / 6.1s 都必须成功，且返回句柄前任务体不得启动。
    var delayedIds = new HashSet<string>();
    async Task<string?> CheckDelayedWork(string label, int delayMs)
    {
        var path = Path.Combine(workerDataDir, $"steps-{label}.log");
        if (File.Exists(path)) File.Delete(path);
        var callTask = Task.Run(() => wrpc.CallAsync("hello-worker.work", new { steps = 1, label, delayMs }, 15000));
        if (delayMs >= 6000)
        {
            await Task.Delay(5500);
            if (File.Exists(path)) failures.Add($"delayed handle {delayMs}ms wrote before returning handle: {label}");
        }
        System.Text.Json.JsonElement started;
        try { started = await callTask; }
        catch (Exception e) { failures.Add($"delayed handle {delayMs}ms call failed: {e.Message}"); return null; }
        var job = started.GetProperty("job").GetString();
        if (string.IsNullOrEmpty(job)) { failures.Add($"delayed handle {delayMs}ms missing job id"); return null; }
        if (!delayedIds.Add(job)) failures.Add($"delayed handle {delayMs}ms reused job id {job}");
        if (!await WaitTerminal(job, "done", 5000)) failures.Add($"delayed handle {delayMs}ms job did not finish done: {label}");
        if (stepCount(path) != 1) failures.Add($"delayed handle {delayMs}ms steps={stepCount(path)}: {label}");
        await Task.Delay(80);
        if (!terminalCounts.TryGetValue(job, out var terminal) || terminal != 1)
            failures.Add($"delayed handle {delayMs}ms terminal count={terminal}: {label}");
        return job;
    }
    await CheckDelayedWork("delay80", 80);
    await CheckDelayedWork("delay4900", 4900);
    await CheckDelayedWork("delay5100", 5100);
    await CheckDelayedWork("delay6100", 6100);

    // StartJob 后延迟 6.1 秒再抛异常：请求失败且任务体零写入，不能留下活动任务。
    var delayedErrorLog = Path.Combine(workerDataDir, "steps-delayerror.log");
    if (File.Exists(delayedErrorLog)) File.Delete(delayedErrorLog);
    var delayedErrorTask = Task.Run(async () =>
    {
        try
        {
            await wrpc.CallAsync("hello-worker.work", new { steps = 1, label = "delayerror", delayMs = 6100, failAfterDelay = true }, 15000);
            return "success";
        }
        catch (BackendException e) { return e.Code; }
    });
    await Task.Delay(5500);
    if (File.Exists(delayedErrorLog)) failures.Add("delayed error wrote before request failed");
    var delayedErrorCode = await delayedErrorTask;
    if (delayedErrorCode != "internal") failures.Add($"delayed error expected internal got {delayedErrorCode}");
    await Task.Delay(100);
    if (File.Exists(delayedErrorLog)) failures.Add("delayed error produced side effects");
    var listAfterDelayedError = await wrpc.CallAsync("task.list", new { }, 5000);
    if (listAfterDelayedError.GetProperty("jobs").EnumerateArray().Any(j => j.GetProperty("name").GetString() == "hello-worker-work"))
        failures.Add("failed delayed reservation left active task");

    // 超过 60 秒约定时限：预留撤销、调用超时、零写入、worker 仍可用、队列不残留。
    var overLimitLog = Path.Combine(workerDataDir, "steps-overlimit.log");
    if (File.Exists(overLimitLog)) File.Delete(overLimitLog);
    var overStarted = Environment.TickCount64;
    string? overCode = null;
    try
    {
        await wrpc.CallAsync("hello-worker.work", new { steps = 1, label = "overlimit", delayMs = 61200 }, 65000);
        failures.Add("over-limit delayed handle unexpectedly succeeded");
    }
    catch (BackendException e) { overCode = e.Code; }
    if (overCode != "timeout") failures.Add($"over-limit expected timeout got {overCode}");
    if (Environment.TickCount64 - overStarted < 58000) failures.Add("over-limit timeout returned too early");
    await Task.Delay(1700);
    if (File.Exists(overLimitLog)) failures.Add("over-limit task wrote side effects after reservation revoked");
    var echoAfterOverLimit = await wrpc.CallAsync("hello-worker.echo", new { text = "after-overlimit" }, 5000);
    if (echoAfterOverLimit.GetProperty("echo").GetString() != "after-overlimit") failures.Add("worker unhealthy after over-limit reservation");
    var listAfterOverLimit = await wrpc.CallAsync("task.list", new { }, 5000);
    if (listAfterOverLimit.GetProperty("jobs").EnumerateArray().Any(j => j.GetProperty("name").GetString() == "hello-worker-work"))
        failures.Add("over-limit reservation left active task");

    // 100 次立即完成：不得丢失终态、超时或重复推送终态
    var fastIds = new ConcurrentDictionary<string, byte>();
    var fastTerminal = new ConcurrentDictionary<string, int>();
    var fastErrors = new ConcurrentBag<string>();
    Action<string, System.Text.Json.JsonElement> fastHandler = (name, data) =>
    {
        if (name is not ("job.done" or "job.failed" or "job.cancelled")) return;
        if (data.TryGetProperty("job", out var jp) && jp.GetString() is { Length: > 0 } id)
            fastTerminal.AddOrUpdate(id, 1, (_, v) => v + 1);
    };
    wrpc.Event += fastHandler;
    for (var i = 0; i < 100; i++)
    {
        try
        {
            var one = await wrpc.RunJobAsync("hello-worker.fast", new { }, timeoutMs: 1500,
                onJobStarted: id => fastIds[id] = 1);
            if (!one.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) fastErrors.Add($"fast #{i} wrong result");
        }
        catch (Exception e)
        {
            fastErrors.Add($"fast #{i}: {e.Message}");
            if (fastErrors.Count >= 3) break;
        }
    }
    await Task.Delay(100);
    wrpc.Event -= fastHandler;
    foreach (var id in fastIds.Keys)
        if (!fastTerminal.TryGetValue(id, out var count) || count != 1)
            fastErrors.Add($"fast terminal count={count} for {id}");
    if (fastIds.Count != 100) fastErrors.Add($"fast started {fastIds.Count}/100");
    if (!fastErrors.IsEmpty) failures.Add("fast jobs: " + string.Join(" | ", fastErrors.Take(5)));

    // 取消必须等 worker 确认停止后才报 cancelled，确认后步数文件不再增长
    var cancelLog = Path.Combine(workerDataDir, "steps-cancel.log");
    if (File.Exists(cancelLog)) File.Delete(cancelLog);
    var cjobRes = await wrpc.CallAsync("hello-worker.work", new { steps = 30, label = "cancel" }, 15000);
    var cjob = cjobRes.GetProperty("job").GetString()!;
    if (!await WaitFile(cancelLog, 2, 3000)) failures.Add("worker cancel log did not reach step 2");
    await wrpc.CancelAsync(cjob);
    var cstatus = await WaitTerminal(cjob, "cancelled", 5000);
    var cbefore = stepCount(cancelLog);
    await Task.Delay(500);
    var cafter = stepCount(cancelLog);
    if (!cstatus) failures.Add("worker cancel was not confirmed as cancelled");
    if (cafter != cbefore) failures.Add($"worker steps kept growing after cancel: {cbefore}->{cafter}");
    if (cbefore < 2 || cbefore >= 30) failures.Add($"worker cancel stopped at unexpected step {cbefore}");

    // 排队中的任务取消：没有副作用、不执行 work，并正常清理
    var hold1Log = Path.Combine(workerDataDir, "steps-hold1.log");
    var hold2Log = Path.Combine(workerDataDir, "steps-hold2.log");
    var queuedLog = Path.Combine(workerDataDir, "steps-queued.log");
    foreach (var p in new[] { hold1Log, hold2Log, queuedLog }) if (File.Exists(p)) File.Delete(p);
    var hold1 = (await wrpc.CallAsync("hello-worker.work", new { steps = 60, label = "hold1" }, 15000)).GetProperty("job").GetString()!;
    var hold2 = (await wrpc.CallAsync("hello-worker.work", new { steps = 60, label = "hold2" }, 15000)).GetProperty("job").GetString()!;
    if (!await WaitFile(hold1Log, 1, 3000) || !await WaitFile(hold2Log, 1, 3000))
        failures.Add("worker hold jobs did not start");
    var queued = (await wrpc.CallAsync("hello-worker.work", new { steps = 60, label = "queued" }, 15000)).GetProperty("job").GetString()!;
    var queuedSnap = await wrpc.CallAsync("task.snapshot", new { job = queued }, 5000);
    if (queuedSnap.GetProperty("status").GetString() != "queued")
        failures.Add("worker queued job not queued: " + queuedSnap.GetProperty("status").GetString());
    await wrpc.CancelAsync(queued);
    await Task.Delay(100);
    await wrpc.CancelAsync(hold1);
    await wrpc.CancelAsync(hold2);
    if (!await WaitTerminal(queued, "cancelled", 5000)) failures.Add("queued worker cancel did not finish cancelled");
    if (!await WaitTerminal(hold1, "cancelled", 5000) || !await WaitTerminal(hold2, "cancelled", 5000))
        failures.Add("worker hold jobs did not cancel");
    await Task.Delay(200);
    if (File.Exists(queuedLog)) failures.Add("queued worker job produced side effects");

    // 保留旧的 CancellationToken 路径回归
    using (var wcancel = new CancellationTokenSource(300))
    {
        try { await wrpc.RunJobAsync("hello-worker.work", new { steps = 30, label = "ctcancel" }, ct: wcancel.Token, timeoutMs: 10000); failures.Add("worker cancelled job reported success"); }
        catch (OperationCanceledException) { }
    }
    await Task.Delay(300);
    var listAfterCancel = await wrpc.CallAsync("task.list", new { }, 5000);
    if (listAfterCancel.GetProperty("jobs").EnumerateArray().Any(j => j.GetProperty("name").GetString() is "hello-worker-work" or "hello-worker-fast"))
        failures.Add("worker task queue or pending reservations not empty after cancellations");
    wrpc.Event -= terminalHandler;

    // 预留后子进程退出：任务不执行、活动任务清理、主进程存活并标记 worker 不可用。
    var reserveCrashLog = Path.Combine(workerDataDir, "steps-crash-after-start.log");
    if (File.Exists(reserveCrashLog)) File.Delete(reserveCrashLog);
    try { await client.RequestAsync("hello-worker.crash-after-start", new { }, 10000); failures.Add("worker crash after reservation returned success"); }
    catch (BackendException e) when (e.Code == "plugin_crashed") { }
    await Task.Delay(200);
    if (File.Exists(reserveCrashLog)) failures.Add("worker crash after reservation produced side effects");
    var listAfterCrash = await client.RequestAsync("task.list", new { }, 5000);
    if (listAfterCrash.GetProperty("jobs").EnumerateArray().Any(j => j.GetProperty("name").GetString() == "hello-worker-crash-after-start"))
        failures.Add("worker crash left pending reservation active");
    try { await client.RequestAsync("hello-worker.echo", new { text = "after" }, 10000); failures.Add("dead worker still callable"); }
    catch (BackendException e) when (e.Code == "plugin_unavailable") { }
    var alive = await client.RequestAsync("sys.version", new { }, 10000);
    if (!alive.TryGetProperty("version", out _)) failures.Add("host died after worker crash");
    Console.WriteLine("PASS worker RPC, broker permission gate, delayed handle boundaries, 100 fast completions, confirmed cancellation, queued cancel, crash isolation");
}
Console.WriteLine(failures.IsEmpty?"PASS concurrency, restart, cancellation and error recovery":string.Join(" | ",failures.Distinct()));
return failures.IsEmpty?0:1;
"""

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--exe",type=Path,default=ROOT/"src/DxCore/bin/Debug/net10.0/DxCore.exe")
    p.add_argument("--plugin-data", type=Path)
    args=p.parse_args()
    root=os.environ.get("DOTNET_ROOT","")
    dotnet=str(Path(root)/("dotnet.exe" if os.name == "nt" else "dotnet")) if root else shutil.which("dotnet")
    if not dotnet:raise SystemExit("dotnet SDK is required")
    parent=workdir.WORK/"tests"
    parent.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="client_",dir=parent) as temp:
        temp=Path(temp)
        source=escape(str(ROOT/"src/DxWorkbench.App/Services/BackendClient.cs"),{'"':"&quot;"})
        (temp/"ClientSmoke.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
            '<Nullable>enable</Nullable></PropertyGroup><ItemGroup>'
            f'<Compile Include="{source}" Link="BackendClient.cs" /><Compile Include="{escape(str(ROOT / "src/DxWorkbench.App/Services/Rpc.cs"))}" Link="Rpc.cs" /><Compile Include="{escape(str(ROOT / "src/Shared/StoragePaths.cs"))}" Link="StoragePaths.cs" />'
            '</ItemGroup></Project>',encoding="utf-8")
        (temp/"Program.cs").write_text(PROGRAM,encoding="utf-8")
        data = args.plugin_data.resolve() if args.plugin_data else temp / "data"
        env=dict(os.environ,APPDATA=str(temp/"bootstrap"),DXB_DATA_DIR=str(data),DXB_CACHE_DIR=str(temp/"cache"),DXB_SCHEDULER_TEST="1")
        if args.plugin_data: env["DXB_TEST_PLUGIN"] = "1"
        result=subprocess.run([dotnet,"run","--project",str(temp),"--no-launch-profile",
            "--verbosity","quiet","--",str(args.exe.resolve())],env=env,cwd=str(ROOT),timeout=300)
        return result.returncode

if __name__=="__main__":
    raise SystemExit(main())
