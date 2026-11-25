using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using NetPress.Data;

namespace NetPress.Caching;

/// <summary>
/// <see cref="IObjectCache"/> 的进程内实现，每个 Shell 一份（Shell 切换即整体丢弃）。读取已缓存的条目不加锁，写入和标签变更一起生效；
/// 同代版本下的同键并发未命中会合并为一次建值（单个等待方取消不影响其余等待方），过期条目在读取时忽略并在条目变多时顺手清扫。
/// </summary>
public sealed class MemoryObjectCache : IObjectCache
{
    private static readonly System.Diagnostics.ActivitySource Activities = new("NetPress.Cache");
    private static readonly AsyncLocal<HashSet<string>?> ActiveBuildKeys = new();

    private const int SweepThreshold = 2048;
    private const int MaxEntries = 4096;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Key, long Revision), Inflight> _inflight = new();
    private readonly Dictionary<string, HashSet<string>> _tags = new(StringComparer.Ordinal);
    private readonly Lock _changes = new();
    private long _revision;
    private readonly DatabaseCacheRevision? _database;
    private readonly IHttpContextAccessor? _http;
    private long _databaseGeneration;
    private readonly TimeProvider _time;
    private readonly TimeSpan _defaultTtl;
    private readonly TimeSpan _sweepInterval = TimeSpan.FromMinutes(1);
    private long _lastSweepTicks;

    /// <summary>创建缓存。</summary>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="defaultTtl">默认存活时间；缺省 5 分钟。</param>
    public MemoryObjectCache(TimeProvider timeProvider, TimeSpan? defaultTtl = null)
        : this(timeProvider, null, null, defaultTtl)
    {
    }

    internal MemoryObjectCache(TimeProvider timeProvider, DatabaseCacheRevision? database, IHttpContextAccessor? http, TimeSpan? defaultTtl)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
        _database = database;
        _http = http;
        _defaultTtl = defaultTtl ?? TimeSpan.FromMinutes(5);
    }

    /// <inheritdoc />
    public int Count
    {
        get
        {
            lock (_changes)
            {
                Sweep(_time.GetUtcNow().UtcTicks, force: true);
                return _entries.Count;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, ValueTask<T>> factory, IReadOnlyList<string> tags, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(tags);
        using var activity = Activities.StartActivity("cache.read");
        if (_http?.HttpContext?.Features.Get<IPageCacheFeature>() is { } page)
        {
            foreach (var tag in tags)
                page.AddTag(tag);
        }
        if (_database is not null)
            Observe(await _database.ReadAsync(cancellationToken));
        var now = _time.GetUtcNow().UtcTicks;
        var revision = Volatile.Read(ref _revision);
        if (_entries.TryGetValue(key, out var existing) && existing.ExpiresAt > now && existing.Value is T hit)
        {
            activity?.SetTag("netpress.cache.result", "hit");
            return hit;
        }

        activity?.SetTag("netpress.cache.result", "miss");

        // 同一异步流重入同键建值时直接回源，避免自等待死锁。
        if (ActiveBuildKeys.Value?.Contains(key) == true)
        {
            return await BuildAndStoreAsync(key, revision, now, factory, tags, ttl, cancellationToken);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentNow = _time.GetUtcNow().UtcTicks;
            revision = Volatile.Read(ref _revision);
            if (_entries.TryGetValue(key, out var latest) && latest.ExpiresAt > currentNow && latest.Value is T cachedHit)
            {
                return cachedHit;
            }

            var flightKey = (key, revision);
            if (_inflight.TryGetValue(flightKey, out var active))
            {
                if (active.ValueType != typeof(T))
                {
                    // 已有同键不同泛型类型的在途建值：不合并，直接独立建值。
                    return await BuildAndStoreAsync(key, revision, currentNow, factory, tags, ttl, cancellationToken);
                }

                var outcome = await active.WaitAsync(cancellationToken);
                if (outcome.Succeeded)
                {
                    return (T)outcome.Value!;
                }

                // 领跑者已取消并安全退出其请求作用域；当前等待方回到循环重新查缓存或以自身作用域接任领跑者。
                continue;
            }

            var created = new Inflight(typeof(T));
            if (_inflight.TryAdd(flightKey, created))
            {
                return await RunLeaderFlightAsync(flightKey, created, currentNow, factory, tags, ttl, cancellationToken);
            }
        }
    }

    private async ValueTask<T> RunLeaderFlightAsync<T>(
        (string Key, long Revision) flightKey,
        Inflight flight,
        long startedAtTicks,
        Func<CancellationToken, ValueTask<T>> factory,
        IReadOnlyList<string> tags,
        TimeSpan? ttl,
        CancellationToken cancellationToken)
    {
        var previousKeys = ActiveBuildKeys.Value;
        var nextKeys = previousKeys is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(previousKeys, StringComparer.Ordinal);
        nextKeys.Add(flightKey.Key);
        ActiveBuildKeys.Value = nextKeys;
        try
        {
            var value = await BuildAndStoreAsync(flightKey.Key, flightKey.Revision, startedAtTicks, factory, tags, ttl, cancellationToken);
            _inflight.TryRemove(new KeyValuePair<(string, long), Inflight>(flightKey, flight));
            flight.Complete(value);
            return value;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _inflight.TryRemove(new KeyValuePair<(string, long), Inflight>(flightKey, flight));
            flight.CancelLeader();
            throw;
        }
        catch (Exception ex)
        {
            _inflight.TryRemove(new KeyValuePair<(string, long), Inflight>(flightKey, flight));
            flight.Fail(ex);
            throw;
        }
        finally
        {
            ActiveBuildKeys.Value = previousKeys;
        }
    }

    private async ValueTask<T> BuildAndStoreAsync<T>(
        string key,
        long revision,
        long now,
        Func<CancellationToken, ValueTask<T>> factory,
        IReadOnlyList<string> tags,
        TimeSpan? ttl,
        CancellationToken cancellationToken)
    {
        var value = await factory(cancellationToken);
        if (_database is not null)
            Observe(await _database.ReadAsync(cancellationToken));
        lock (_changes)
        {
            // 建值期间发生过删除、清空或领跑者已取消，仍向原调用方返回结果，但不能把旧数据写回缓存。
            if (revision != _revision || cancellationToken.IsCancellationRequested)
                return value;
            RemoveEntry(key);
            var entry = new Entry(value, now + (ttl ?? _defaultTtl).Ticks, [.. tags]);
            foreach (var tag in entry.Tags)
            {
                if (!_tags.TryGetValue(tag, out var keys))
                {
                    keys = new HashSet<string>(StringComparer.Ordinal);
                    _tags.Add(tag, keys);
                }
                keys.Add(key);
            }
            _entries[key] = entry;
            Sweep(now, force: false);
        }
        return value;
    }

    /// <inheritdoc />
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_changes)
        {
            ++_revision;
            RemoveEntry(key);
        }
    }

    /// <inheritdoc />
    public void RemoveByTag(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        lock (_changes)
        {
            ++_revision;
            if (_tags.Remove(tag, out var keys))
            {
                foreach (var key in keys)
                    RemoveEntry(key);
            }
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_changes)
        {
            ++_revision;
            _entries.Clear();
            _tags.Clear();
        }
    }

    private void Sweep(long now, bool force)
    {
        if (!force && _entries.Count < MaxEntries && (_entries.Count < SweepThreshold || now - _lastSweepTicks < _sweepInterval.Ticks))
        {
            return;
        }

        _lastSweepTicks = now;
        foreach (var (key, entry) in _entries)
        {
            if (entry.ExpiresAt <= now)
            {
                RemoveEntry(key);
            }
        }

        if (_entries.Count >= MaxEntries)
        {
            var excess = _entries.Count - MaxEntries + (MaxEntries / 8);
            foreach (var candidate in _entries.OrderBy(static pair => pair.Value.ExpiresAt).Take(excess).Select(static pair => pair.Key).ToList())
            {
                RemoveEntry(candidate);
            }
        }
    }

    private void Observe(long generation)
    {
        if (generation <= Volatile.Read(ref _databaseGeneration))
            return;
        lock (_changes)
        {
            if (generation <= _databaseGeneration)
                return;
            _databaseGeneration = generation;
            ++_revision;
            _entries.Clear();
            _tags.Clear();
        }
    }

    private void RemoveEntry(string key)
    {
        if (!_entries.TryRemove(key, out var entry))
            return;
        foreach (var tag in entry.Tags)
        {
            if (_tags.TryGetValue(tag, out var keys) && keys.Remove(key) && keys.Count == 0)
                _tags.Remove(tag);
        }
    }

    private sealed record Entry(object? Value, long ExpiresAt, string[] Tags);

    /// <summary>同键同代并发建值的领跑单飞控制器：领跑者在自身请求作用域内同步执行工厂，避免取消后泄露已释放的 scoped 服务。</summary>
    private sealed class Inflight(Type valueType)
    {
        private readonly TaskCompletionSource<FlightOutcome> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Type ValueType { get; } = valueType;

        public ValueTask<FlightOutcome> WaitAsync(CancellationToken cancellationToken) =>
            new(_tcs.Task.WaitAsync(cancellationToken));

        public void Complete(object? value) => _tcs.TrySetResult(FlightOutcome.Success(value));

        public void CancelLeader() => _tcs.TrySetResult(FlightOutcome.LeaderCanceled);

        public void Fail(Exception error) => _tcs.TrySetException(error);
    }

    private readonly record struct FlightOutcome(bool Succeeded, object? Value)
    {
        public static FlightOutcome LeaderCanceled => default;

        public static FlightOutcome Success(object? value) => new(true, value);
    }
}
