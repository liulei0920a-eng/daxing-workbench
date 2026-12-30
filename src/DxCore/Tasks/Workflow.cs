using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore.Tasks;

/// <summary>
/// 一次工作流执行的上下文。step / retry / checkpoint 都挂在这里，
/// 业务代码不用知道进度事件和取消检查的底层细节。
/// </summary>
public sealed class WorkflowContext
{
    internal WorkflowContext(Job job) => Job = job;

    public Job Job { get; }

    /// <summary>进入一个命名阶段；进度事件固定为 phase/done/total/text 四个字段。</summary>
    public void Step(string name, double done = 0, double total = 0, string text = "")
        => Job.Progress(name, done, total, text);

    /// <summary>只更新当前阶段的文字，不改动完成数。</summary>
    public void Step(string name, string text) => Job.Progress(name, 0, 0, text);

    /// <summary>响应取消。取消异常永远直接向上抛，不会被 retry 吞掉。</summary>
    public void Checkpoint() => Job.Check();

    public void Log(string message) => Store.Log($"[{Job.Name}/{Job.Id}] {message}");

    /// <summary>带进度上报的重试。Attempts 含首次尝试，When 为 null 表示所有异常都重试。</summary>
    public async Task<T> Retry<T>(string step, Func<Task<T>> action, RetryPolicy? policy = null)
    {
        policy ??= new RetryPolicy();
        var attempts = Math.Max(1, policy.Attempts);
        var delay = policy.Delay < TimeSpan.Zero ? TimeSpan.Zero : policy.Delay;

        for (var i = 1; i <= attempts; i++)
        {
            Checkpoint();
            Step(step, i - 1, attempts, i == 1 ? step : $"{step} 第 {i}/{attempts} 次");
            try
            {
                var value = await action().ConfigureAwait(false);
                Step(step, attempts, attempts, $"{step} 完成");
                return value;
            }
            catch (JobCancelledException) { throw; }
            catch (Exception e) when (i < attempts && (policy.When?.Invoke(e) ?? true))
            {
                Log($"{step} 第 {i}/{attempts} 次失败：{e.GetType().Name}: {e.Message}");
                if (delay > TimeSpan.Zero)
                    await WorkflowRunner.WaitAsync(Job, delay).ConfigureAwait(false);
                Checkpoint();
            }
        }
        // 循环里要么返回、要么抛出；到这里只是为了让编译器满意。
        throw new InvalidOperationException("retry 未产生结果");
    }

    /// <summary>无返回值的重试版本。</summary>
    public async Task Retry(string step, Func<Task> action, RetryPolicy? policy = null)
        => await Retry(step, async () => { await action().ConfigureAwait(false); return 0; }, policy)
            .ConfigureAwait(false);
}

/// <summary>重试策略。默认 3 次、间隔 300ms、全部异常可重试。</summary>
public sealed class RetryPolicy
{
    public int Attempts { get; init; } = 3;
    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(300);
    public Func<Exception, bool>? When { get; init; }
}

/// <summary>结果落盘选项。默认不写文件，只有 SaveResult=true 才落 workflows/。</summary>
public sealed class WorkflowOptions
{
    public bool SaveResult { get; init; }
    public string? Directory { get; init; }
}

/// <summary>
/// 把 Jobs.Start 的同步回调和 async 业务体接起来。阻塞只发生在有界调度器的
/// 工作线程上，不占 RPC 主队列；工作流内部直接 await 各步骤，不等待同组嵌套 job。
/// </summary>
public static class WorkflowRunner
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    // 取消看门狗的轮询间隔：够快，又不会在长任务里空转太多。
    private static readonly TimeSpan CancelPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>执行一段工作流。成功返回业务结果；取消/失败由 Jobs.Run 统一发事件。</summary>
    /// <remarks>
    /// 硬取消边界：内部看门狗每 200ms 检查一次 job.Stopping，命中即在 Runner 的 await 点
    /// 抛 JobCancelledException —— 约 200ms 内停止等待、结果不落盘。它只能让 Runner 立即
    /// 收尾；业务体内部已发起的 await 无法被外部强行中止，纯 CPU 忙循环更无法被抢占，
    /// 要真正停下业务动作（尤其 CPU 密集型循环）仍需业务体配合 ctx.Checkpoint() /
    /// CancellationToken。不能把硬取消理解成「强行杀掉业务线程」。
    /// </remarks>
    public static async Task<T> RunAsync<T>(Job job, Func<WorkflowContext, Task<T>> body,
        WorkflowOptions? options = null)
    {
        var ctx = new WorkflowContext(job);
        job.Check();   // 取消已请求时不再启动业务体

        using var stop = new CancellationTokenSource();
        var watchdog = Task.Run(async () =>
        {
            var token = stop.Token;   // 只取一次：finally 里 Dispose 之后不再访问 CTS
            try
            {
                while (!token.IsCancellationRequested)
                {
                    job.Check();   // Stopping 时抛 JobCancelledException，由 WhenAny 接住
                    await Task.Delay(CancelPollInterval, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { /* 正常收尾：任务已结束，看门狗停表 */ }
        });

        try
        {
            var bodyTask = body(ctx);
            // bodyTask 放在前面：同一瞬间都完成时优先取业务结果，再靠 ctx.Checkpoint() 判取消。
            var winner = await Task.WhenAny(bodyTask, watchdog).ConfigureAwait(false);
            if (winner == watchdog)
            {
                await watchdog.ConfigureAwait(false);   // 把 JobCancelledException 抛给 Jobs.Run
                job.Check();                            // 兜底：看门狗不应正常退出
                throw new InvalidOperationException("取消看门狗意外退出");
            }

            var result = await bodyTask.ConfigureAwait(false);
            ctx.Checkpoint();   // 业务体忽略取消时，这里兜底；取消的结果不落盘
            if (options?.SaveResult == true) SaveResult(job, result, options.Directory);
            return result;
        }
        finally
        {
            // 生命周期严格绑定本次执行：先停表，等看门狗真正退出再 Dispose。
            stop.Cancel();
            try { await watchdog.ConfigureAwait(false); }
            catch { /* 已结束任务不再传播看门狗的取消异常 */ }
        }
    }

    /// <summary>
    /// 给 Jobs.Start(name, job =&gt; WorkflowRunner.Run(job, ctx =&gt; ...)) 用的同步适配。
    /// 返回 JsonNode?，正好是 job.done 的 result；泛型 T 的结果是序列化后得到的。
    /// </summary>
    public static JsonNode? Run<T>(Job job, Func<WorkflowContext, T> body, WorkflowOptions? options = null)
        // 同步 body 必须丢到线程池，否则它会占住 job 线程，RunAsync 连 WhenAny 都到不了，
        // 取消只能等 body 自己跑完；交给 Task.Run 后看门狗才能随时代替 body 完成。
        => ToNode(RunAsync<T>(job, ctx => Task.Run(() => body(ctx)), options).GetAwaiter().GetResult());

    /// <summary>等待间隔，但每 100ms 看一次取消标记，避免取消后还干等一整段 sleep。</summary>
    internal static async Task WaitAsync(Job job, TimeSpan delay)
    {
        var left = delay;
        while (left > TimeSpan.Zero && !job.Stopping)
        {
            var slice = left < TimeSpan.FromMilliseconds(100) ? left : TimeSpan.FromMilliseconds(100);
            await Task.Delay(slice).ConfigureAwait(false);
            left -= slice;
        }
        job.Check();
    }

    /// <summary>把结果写到 Store.AppDir()/workflows/；落盘失败只记日志，不影响任务成功。</summary>
    public static void SaveResult(Job job, object? result, string? directory = null)
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(directory)
                ? Path.Combine(Store.AppDir(), "workflows")
                : directory;
            Directory.CreateDirectory(dir);
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var name = $"{stamp}-{Safe(job.Name)}-{Safe(job.Id)}.json";
            var path = Path.Combine(dir, name);
            File.WriteAllText(path, JsonSerializer.Serialize(ToNode(result), Json), new UTF8Encoding(false));
            Store.Log($"[{job.Name}] 结果已写入 {path}");
        }
        catch (Exception e)
        {
            Store.Log($"[{job.Name}] 结果落盘失败：{e.GetType().Name}: {e.Message}");
        }
    }

    private static JsonNode? ToNode<T>(T value) => value switch
    {
        null => null,
        JsonNode node => node,
        _ => JsonSerializer.SerializeToNode(value, Json),
    };

    private static string Safe(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = (text ?? "job").Select(c => invalid.Contains(c) ? '_' : c).Take(48).ToArray();
        return new string(chars.Length == 0 ? new[] { 'j' } : chars);
    }
}
