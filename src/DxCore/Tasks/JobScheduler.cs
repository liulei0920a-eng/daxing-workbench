namespace DxCore.Tasks;

/// <summary>独立于 RPC 读写线程的固定工作线程；有界排队，同一模块有自己的并发额度。</summary>
internal sealed class JobScheduler : IDisposable
{
    private sealed record Work(string Group, Action Run);
    private readonly object _gate = new();
    private readonly List<Work> _queue = new();
    private readonly Dictionary<string, int> _running = new(StringComparer.Ordinal);
    private readonly Thread[] _workers;
    private readonly int _capacity;
    private readonly Func<string, int> _limit;
    private bool _closing;
    private int _reserved;

    public JobScheduler(int workers, int capacity, Func<string, int> limit)
    {
        if (workers < 1 || capacity < 1) throw new ArgumentOutOfRangeException(nameof(workers));
        _capacity = capacity;
        _limit = limit;
        _workers = Enumerable.Range(0, workers).Select(i => new Thread(Consume)
        { Name = "dx-job-worker-" + i, IsBackground = true }).ToArray();
        // Do not inherit the first RPC request's AsyncLocal job-response gate into long-lived workers.
        using (ExecutionContext.SuppressFlow())
            foreach (var worker in _workers) worker.Start();
    }

    public bool TryEnqueue(string group, Action run)
    {
        lock (_gate)
        {
            if (_closing || _queue.Count + _reserved >= _capacity) return false;
            _queue.Add(new Work(group, run));
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    /// <summary>
    /// 预留一个排队容量但不创建等待工作线程的任务。worker 插件先登记编号和容量，
    /// 只有原调用拿到合法句柄后才提交执行；预留超时/失败时必须释放，不能占着执行槽。
    /// </summary>
    public bool TryReserve()
    {
        lock (_gate)
        {
            if (_closing || _queue.Count + _reserved >= _capacity) return false;
            _reserved++;
            return true;
        }
    }

    public void ReleaseReservation()
    {
        lock (_gate)
        {
            if (_reserved > 0) _reserved--;
            Monitor.PulseAll(_gate);
        }
    }

    public bool TryEnqueueReserved(string group, Action run)
    {
        lock (_gate)
        {
            if (_closing || _reserved <= 0) return false;
            _reserved--;
            _queue.Add(new Work(group, run));
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    private void Consume()
    {
        while (true)
        {
            Work next;
            lock (_gate)
            {
                while (true)
                {
                    var index = _queue.FindIndex(w => _running.GetValueOrDefault(w.Group) < Math.Max(1, _limit(w.Group)));
                    if (index >= 0)
                    {
                        next = _queue[index];
                        _queue.RemoveAt(index);
                        _running[next.Group] = _running.GetValueOrDefault(next.Group) + 1;
                        break;
                    }
                    if (_closing && _queue.Count == 0) return;
                    Monitor.Wait(_gate);
                }
            }
            try { next.Run(); }
            catch (Exception e) { Store.Log("[任务调度] " + e.Message); }
            finally
            {
                lock (_gate)
                {
                    if (--_running[next.Group] == 0) _running.Remove(next.Group);
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) { _closing = true; Monitor.PulseAll(_gate); }
        foreach (var worker in _workers)
            if (Thread.CurrentThread != worker) worker.Join(TimeSpan.FromSeconds(2));
    }
}
