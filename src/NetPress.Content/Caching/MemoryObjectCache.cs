using System.Collections.Concurrent;

namespace NetPress.Caching;

/// <summary>
/// <see cref="IObjectCache"/> 的进程内实现，每个 Shell 一份（Shell 切换即整体丢弃）。键 → 条目、标签 → 键集合两张并发字典；
/// 过期条目在读取时忽略、在条目变多时顺手清扫。没有做并发建值的合并（同键同时未命中会各建一次），分布式 L2 随多节点部署加入。
/// </summary>
public sealed class MemoryObjectCache : IObjectCache
{
    private static readonly System.Diagnostics.ActivitySource Activities = new("NetPress.Cache");

    private const int SweepThreshold = 2048;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _tags = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly TimeSpan _defaultTtl;
    private readonly TimeSpan _sweepInterval = TimeSpan.FromMinutes(1);
    private long _lastSweepTicks;

    /// <summary>创建缓存。</summary>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="defaultTtl">默认存活时间；缺省 5 分钟。</param>
    public MemoryObjectCache(TimeProvider timeProvider, TimeSpan? defaultTtl = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
        _defaultTtl = defaultTtl ?? TimeSpan.FromMinutes(5);
    }

    /// <inheritdoc />
    public int Count
    {
        get
        {
            Sweep(_time.GetUtcNow().UtcTicks, force: true);
            return _entries.Count;
        }
    }

    /// <inheritdoc />
    public async ValueTask<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, ValueTask<T>> factory, IReadOnlyList<string> tags, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(tags);
        using var activity = Activities.StartActivity("cache.read");
        var now = _time.GetUtcNow().UtcTicks;
        if (_entries.TryGetValue(key, out var existing) && existing.ExpiresAt > now && existing.Value is T hit)
        {
            activity?.SetTag("netpress.cache.result", "hit");
            return hit;
        }

        activity?.SetTag("netpress.cache.result", "miss");
        var value = await factory(cancellationToken);
        var entry = new Entry(value, now + (ttl ?? _defaultTtl).Ticks);
        _entries[key] = entry;
        foreach (var tag in tags)
        {
            _tags.GetOrAdd(tag, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal)).TryAdd(key, 0);
        }

        Sweep(now, force: false);
        return value;
    }

    /// <inheritdoc />
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _entries.TryRemove(key, out _);
    }

    /// <inheritdoc />
    public void RemoveByTag(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        if (_tags.TryRemove(tag, out var keys))
        {
            foreach (var key in keys.Keys)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        _entries.Clear();
        _tags.Clear();
    }

    private void Sweep(long now, bool force)
    {
        if (!force && (_entries.Count < SweepThreshold || now - Volatile.Read(ref _lastSweepTicks) < _sweepInterval.Ticks))
        {
            return;
        }

        Volatile.Write(ref _lastSweepTicks, now);
        foreach (var (key, entry) in _entries)
        {
            if (entry.ExpiresAt <= now)
            {
                _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
            }
        }

        foreach (var (tag, keys) in _tags)
        {
            foreach (var key in keys.Keys)
            {
                if (!_entries.ContainsKey(key))
                {
                    keys.TryRemove(key, out _);
                }
            }

            if (keys.IsEmpty)
            {
                _tags.TryRemove(new KeyValuePair<string, ConcurrentDictionary<string, byte>>(tag, keys));
            }
        }
    }

    private sealed record Entry(object? Value, long ExpiresAt);
}
