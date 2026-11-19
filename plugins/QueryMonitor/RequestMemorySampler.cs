namespace NetPress.Plugins.QueryMonitor;

/// <summary>在至少有一个授权请求时，每次只读取一次进程托管堆并分发给当前请求。</summary>
internal sealed class RequestMemorySampler : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(25);
    private readonly Lock _gate = new();
    private readonly HashSet<RequestTrace> _active = [];
    private readonly ITimer _timer;
    private bool _disposed;

    public RequestMemorySampler(TimeProvider clock)
    {
        // 即使 Shell 由后台请求触发重建，计时器也不能捕获其 HttpContext。
        using var flow = ExecutionContext.IsFlowSuppressed() ? default : ExecutionContext.SuppressFlow();
        _timer = clock.CreateTimer(static state => ((RequestMemorySampler)state!).Sample(), this,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal void Start(RequestTrace trace)
    {
        lock (_gate)
        {
            if (!_disposed && _active.Add(trace) && _active.Count == 1)
                _timer.Change(Interval, Interval);
        }
    }

    internal void Stop(RequestTrace trace)
    {
        lock (_gate)
        {
            if (!_disposed && _active.Remove(trace) && _active.Count == 0)
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void Sample()
    {
        lock (_gate)
        {
            if (_active.Count == 0)
                return;
            var bytes = GC.GetTotalMemory(forceFullCollection: false);
            foreach (var request in _active)
                request.ObserveManagedHeap(bytes);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _active.Clear();
            _timer.Dispose();
        }
    }
}
