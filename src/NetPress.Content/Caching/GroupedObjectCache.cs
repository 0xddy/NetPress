using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Logging;

namespace NetPress.Caching;

internal sealed partial class GroupedObjectCache(IServiceProvider services, IServiceScopeFactory scopes, HybridCache cache,
    SharedObjectCache shared, ILogger<GroupedObjectCache> logger) : IGroupedObjectCache
{
    private static readonly HybridCacheEntryOptions ReadOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCache | HybridCacheEntryFlags.DisableUnderlyingData,
    };

    private static readonly HybridCacheEntryOptions MergeOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCache | HybridCacheEntryFlags.DisableDistributedCache,
    };

    public bool SharedEnabled => shared.Storage is not null && shared.Site.Current.Uid != Guid.Empty;

    public async ValueTask<CacheLookup<T>> TryGetAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default)
    {
        var local = Local(group);
        var physical = await KeyAsync(group, key, local, create: false, bestEffort: true, sourceVersion: null, cancellationToken);
        if (physical is null)
            return default;
        if (local is not null)
            return local.Get<T>(physical);

        return await cache.GetOrCreateAsync<CacheLookup<T>>(physical, static _ => ValueTask.FromResult(default(CacheLookup<T>)),
            ReadOnly, cancellationToken: cancellationToken);
    }

    public async ValueTask<T> GetOrCreateAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default)
    {
        var local = Local(group);
        var physical = await KeyAsync(group, key, local, create: true, bestEffort: true, sourceVersion: null, cancellationToken);
        if (physical is null)
            return (await LoadAsync<T>(scopes, group.Id, key, cancellationToken)).Value!;
        if (local is not null)
        {
            if (local.Get<T>(physical) is { Found: true } hit)
                return hit.Value!;
            var result = await cache.GetOrCreateAsync(physical, (scopes, group.Id, key, local, physical, group.DefaultTtl),
                static async (state, token) =>
                {
                    var value = state.local.Get<T>(state.physical);
                    if (!value.Found)
                    {
                        value = await LoadAsync<T>(state.scopes, state.Id, state.key, token);
                        token.ThrowIfCancellationRequested();
                        state.local.Set(state.physical, value, state.DefaultTtl);
                    }
                    return new LocalFill<T>(value);
                }, MergeOnly, cancellationToken: cancellationToken);
            return result.Entry.Value!;
        }

        var sharedValue = await cache.GetOrCreateAsync(physical, (scopes, group.Id, key),
            static (state, token) => LoadAsync<T>(state.scopes, state.Id, state.key, token),
            SharedOptions(group.DefaultTtl), cancellationToken: cancellationToken);
        return sharedValue.Value!;
    }

    public async ValueTask SetAsync<T>(ObjectCacheGroup<T> group, string key, T value, TimeSpan? ttl = null, string? sourceVersion = null,
        CancellationToken cancellationToken = default)
    {
        var local = Local(group);
        var lifetime = ttl ?? group.DefaultTtl;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero, nameof(ttl));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lifetime, group.MaximumTtl, nameof(ttl));
        if (group.ReadVersion is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersion);
        }

        var physical = await KeyAsync(group, key, local, create: true, bestEffort: true, sourceVersion, cancellationToken);
        if (physical is null)
            return;
        var entry = new CacheLookup<T>(true, value);
        if (local is not null)
        {
            local.Set(physical, entry, lifetime);
        }
        else
        {
            await cache.SetAsync(physical, entry, SharedOptions(lifetime), cancellationToken: cancellationToken);
        }
    }

    public async ValueTask RemoveAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default)
    {
        var local = Local(group);
        var physical = await KeyAsync(group, key, local, create: false, bestEffort: false, sourceVersion: null, cancellationToken);
        if (physical is null)
            return;
        if (local is not null)
        {
            local.Remove(physical);
        }
        else
        {
            await cache.RemoveAsync(physical, cancellationToken);
        }
    }

    public async ValueTask InvalidateGroupAsync<T>(ObjectCacheGroup<T> group, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var local = Local(group);
        if (Prefix(group, local) is not { } prefix)
            return;

        if (local is not null)
        {
            local.Invalidate(prefix);
        }
        else
        {
            await shared.Storage!.SetAsync(prefix, Guid.NewGuid().ToByteArray(), new DistributedCacheEntryOptions(), cancellationToken);
        }
    }

    private LocalObjectCache? Local<T>(ObjectCacheGroup<T> group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!ReferenceEquals(group, services.GetKeyedService<ObjectCacheGroup<T>>(group.Id)))
            throw new InvalidOperationException($"Object cache group '{group.Id}' must use the registered handle.");
        return group.Scope == ObjectCacheScope.SiteShared ? null : services.GetRequiredKeyedService<LocalObjectCache>(group.Scope);
    }

    private string? Prefix<T>(ObjectCacheGroup<T> group, LocalObjectCache? local)
    {
        var key = FormattableString.Invariant($"{Hash(group.Id)}:{group.ContractVersion}");
        if (local is not null)
            return $"{local.Id}:{key}";
        var site = shared.Storage is null ? Guid.Empty : shared.Site.Current.Uid;
        return site == Guid.Empty ? null : FormattableString.Invariant($"{shared.Prefix}:{site:N}:{key}");
    }

    private async ValueTask<string?> KeyAsync<T>(ObjectCacheGroup<T> group, string key, LocalObjectCache? local,
        bool create, bool bestEffort, string? sourceVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();
        if (Prefix(group, local) is not { } prefix)
            return null;

        var generation = local is not null ? local.Generation(prefix)
            : await SharedGenerationAsync(prefix, create, bestEffort, cancellationToken);
        if (generation is null)
            return null;

        var version = group.ReadVersion is { } read ? sourceVersion ?? await read(services, cancellationToken) : "";
        return version is null ? null : FormattableString.Invariant($"{prefix}:{generation:N}:{Hash(version)}:{Hash(key)}");
    }

    private async ValueTask<Guid?> SharedGenerationAsync(string prefix, bool create, bool bestEffort, CancellationToken cancellationToken)
    {
        var store = shared.Storage!;
        try
        {
            if (await store.GetAsync(prefix, cancellationToken) is { Length: 16 } bytes)
                return new Guid(bytes);
            if (!create)
                return null;
            // 缺失时总是发布一个新命名空间。并发初始化可能各缓存一次，旧命名空间不会重新启用。
            var generation = Guid.NewGuid();
            await store.SetAsync(prefix, generation.ToByteArray(), new DistributedCacheEntryOptions(), cancellationToken);
            return generation;
        }
        catch (Exception error) when (bestEffort && !cancellationToken.IsCancellationRequested)
        {
            LogStorageUnavailable(logger, error);
            return null;
        }
    }

    private static async ValueTask<CacheLookup<T>> LoadAsync<T>(IServiceScopeFactory scopes, string group, string key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var loader = scope.ServiceProvider.GetRequiredKeyedService<IObjectCacheLoader<T>>(group);
        return new CacheLookup<T>(true, await loader.LoadAsync(key, cancellationToken));
    }

    private static HybridCacheEntryOptions SharedOptions(TimeSpan ttl) =>
        new() { Expiration = ttl, Flags = HybridCacheEntryFlags.DisableLocalCache };

    internal static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // 只合并加载，无需序列化作用域内已经缓存的对象。
    [ImmutableObject(true)]
    private sealed record LocalFill<T>(CacheLookup<T> Entry);

    [LoggerMessage(Level = LogLevel.Warning, Message = "对象缓存后端暂不可用。")]
    private static partial void LogStorageUnavailable(ILogger logger, Exception error);
}

internal sealed class LocalObjectCache(TimeProvider time) : IDisposable
{
    private readonly MemoryCache _entries = new(new MemoryCacheOptions { SizeLimit = 4096, Clock = new CacheClock(time) });
    private readonly ConcurrentDictionary<string, Guid> _generations = new(StringComparer.Ordinal);

    public string Id { get; } = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    public Guid Generation(string prefix) => _generations.GetOrAdd(prefix, static _ => Guid.NewGuid());

    public void Invalidate(string prefix) => _generations[prefix] = Guid.NewGuid();

    public CacheLookup<T> Get<T>(string key) => _entries.TryGetValue(key, out CacheLookup<T> entry) ? entry : default;

    public void Set<T>(string key, CacheLookup<T> value, TimeSpan ttl) =>
        _entries.Set(key, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = 1 });

    public void Remove(string key) => _entries.Remove(key);

    public void Dispose() => _entries.Dispose();

    private sealed class CacheClock(TimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}
