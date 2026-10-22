namespace NetPress.Kernel.Hooks;

/// <summary>插件被标记为故障的事件参数。</summary>
/// <param name="pluginId">插件 ID。</param>
/// <param name="errorsInWindow">时间窗内的错误次数。</param>
public sealed class PluginFaultedEventArgs(string pluginId, int errorsInWindow) : EventArgs
{
    /// <summary>插件 ID。</summary>
    public string PluginId { get; } = pluginId;

    /// <summary>时间窗内的错误次数。</summary>
    public int ErrorsInWindow { get; } = errorsInWindow;
}

/// <summary>
/// 熔断计数：同一插件在时间窗内出错达到阈值即标记为「故障」并触发 <see cref="Faulted"/>。
/// 内核据此通知管理员，开启自动暂停时用不含该插件的描述重建 Shell（阶段 5）。
/// </summary>
public sealed class PluginFaultTracker
{
    private readonly Dictionary<string, Queue<long>> _recent = new(StringComparer.Ordinal);
    private readonly HashSet<string> _faulted = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly int _threshold;
    private readonly long _windowTicks;
    private readonly TimeProvider _time;

    /// <summary>创建计数器。</summary>
    /// <param name="threshold">阈值。</param>
    /// <param name="window">时间窗。</param>
    /// <param name="timeProvider">时钟。</param>
    public PluginFaultTracker(int threshold, TimeSpan window, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threshold);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(window.Ticks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _threshold = threshold;
        _windowTicks = window.Ticks;
        _time = timeProvider;
    }

    /// <summary>某个插件刚被标记为故障。只在跨过阈值的那一次触发，直到 <see cref="Reset"/>。</summary>
    public event EventHandler<PluginFaultedEventArgs>? Faulted;

    /// <summary>当前处于故障状态的插件。</summary>
    public IReadOnlyCollection<string> FaultedPlugins
    {
        get
        {
            lock (_lock)
            {
                return [.. _faulted];
            }
        }
    }

    /// <summary>记一次错误。</summary>
    /// <param name="pluginId">出错的插件。</param>
    /// <returns>本次记录是否让该插件跨过阈值、刚被标记为故障。</returns>
    public bool Record(string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        var now = _time.GetUtcNow().UtcTicks;
        int count;
        lock (_lock)
        {
            if (!_recent.TryGetValue(pluginId, out var queue))
            {
                queue = new Queue<long>();
                _recent[pluginId] = queue;
            }

            queue.Enqueue(now);
            while (queue.Count > 0 && now - queue.Peek() > _windowTicks)
            {
                queue.Dequeue();
            }

            count = queue.Count;
            if (count < _threshold || !_faulted.Add(pluginId))
            {
                return false;
            }
        }

        Faulted?.Invoke(this, new PluginFaultedEventArgs(pluginId, count));
        return true;
    }

    /// <summary>某个插件在时间窗内的错误数（诊断用）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>次数。</returns>
    public int CountInWindow(string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        var now = _time.GetUtcNow().UtcTicks;
        lock (_lock)
        {
            return _recent.TryGetValue(pluginId, out var queue) ? queue.Count(t => now - t <= _windowTicks) : 0;
        }
    }

    /// <summary>插件是否处于故障状态。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>故障为 <see langword="true"/>。</returns>
    public bool IsFaulted(string pluginId)
    {
        lock (_lock)
        {
            return _faulted.Contains(pluginId);
        }
    }

    /// <summary>清除某个插件的故障标记与计数（管理员手动恢复或 Shell 重建后）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    public void Reset(string pluginId)
    {
        lock (_lock)
        {
            _faulted.Remove(pluginId);
            _recent.Remove(pluginId);
        }
    }
}
