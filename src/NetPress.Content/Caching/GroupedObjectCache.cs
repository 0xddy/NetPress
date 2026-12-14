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
    SharedObjectCache shared, IEnumerable<ISharedObjectCachePolicy> policies, ILogger<GroupedObjectCache> logger) : IGroupedObjectCache
{
    private static readonly HybridCacheEntryOptions ReadOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCache | HybridCacheEntryFlags.DisableUnderlyingData,
    };

    private static readonly HybridCacheEntryOptions MergeOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCache | HybridCacheEntryFlags.DisableDistributedCache,
    };

    public bool SharedEnabled => shared.SitePrefix is not null;

    public async ValueTask<CacheLookup<T>> TryGetAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default)
    {
        var (physical, local, _) = await EntryAsync(group, key, null, create: false, bestEffort: true, sourceVersion: null, cancellationToken);
        if (physical is null)
            return default;
        if (local is not null)
            return local.Get<T>(physical);

        return await cache.GetOrCreateAsync<CacheLookup<T>>(physical, static _ => ValueTask.FromResult(default(CacheLookup<T>)),
            ReadOnly, cancellationToken: cancellationToken);
    }

    public async ValueTask<T> GetOrCreateAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default)
    {
        var (physical, local, lifetime) = await EntryAsync(group, key, null, create: true, bestEffort: true, sourceVersion: null, cancellationToken);
        if (physical is null)
            return (await LoadAsync<T>(scopes, group.Id, key, cancellationToken)).Value!;
        if (local is not null)
        {
            if (local.Get<T>(physical) is { Found: true } hit)
                return hit.Value!;
            var result = await cache.GetOrCreateAsync(physical, (scopes, group.Id, key, local, physical, lifetime),
                static async (state, token) =>
                {
                    var value = state.local.Get<T>(state.physical);
                    if (!value.Found)
                    {
                        value = await LoadAsync<T>(state.scopes, state.Id, state.key, token);
                        token.ThrowIfCancellationRequested();
                        state.local.Set(state.physical, value, state.lifetime);
                    }
                    return new LocalFill<T>(value);
                }, MergeOnly, cancellationToken: cancellationToken);
            return result.Entry.Value!;
        }

        var sharedValue = await cache.GetOrCreateAsync(physical, (scopes, group.Id, key),
            static (state, token) => LoadAsync<T>(state.scopes, state.Id, state.key, token),
            SharedOptions(lifetime), cancellationToken: cancellationToken);
        return sharedValue.Value!;
    }

    public async ValueTask SetAsync<T>(ObjectCacheGroup<T> group, string key, T value, TimeSpan? ttl = null, string? sourceVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (ttl is { } requested)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(requested, TimeSpan.Zero, nameof(ttl));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(requested, group.MaximumTtl, nameof(ttl));
        }
        if (group.ReadVersion is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersion);
        }

        var (physical, local, lifetime) = await EntryAsync(group, key, ttl, create: true, bestEffort: true, sourceVersion, cancellationToken);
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
        var (physical, local, _) = await EntryAsync(group, key, null, create: false, bestEffort: true, sourceVersion: null, cancellationToken);
        if (physical is null)
            return;
        if (local is not null)
        {
            local.Remove(physical);
        }
        else
        {
            try
            {
                await cache.RemoveAsync(physical, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
            {
                LogFailure(logger, error);
            }
        }
    }

    public async ValueTask InvalidateGroupAsync<T>(ObjectCacheGroup<T> group, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var local = Local(group);
        if ((local?.Id ?? shared.SitePrefix) is not { } scope)
            return;
        var prefix = Prefix(group, scope);

        if (local is not null)
        {
            local.Invalidate(prefix);
        }
        else
        {
            if (policies.Any())
            {
                var request = services.GetRequiredKeyedService<LocalObjectCache>(ObjectCacheScope.Request);
                request.Invalidate(Prefix(group, request.Id));
            }
            try
            {
                await shared.Storage!.SetAsync(prefix, Guid.NewGuid().ToByteArray(), new DistributedCacheEntryOptions(), cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
            {
                LogFailure(logger, error);
            }
        }
    }

    private LocalObjectCache? Local<T>(ObjectCacheGroup<T> group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!ReferenceEquals(group, services.GetKeyedService<ObjectCacheGroup<T>>(group.Id)))
            throw new InvalidOperationException($"Object cache group '{group.Id}' must use the registered handle.");
        return group.Scope == ObjectCacheScope.SiteShared ? null : services.GetRequiredKeyedService<LocalObjectCache>(group.Scope);
    }

    private static string Prefix<T>(ObjectCacheGroup<T> group, string scope) =>
        FormattableString.Invariant($"{scope}:{Hash(group.Id)}:{group.ContractVersion}");

    private async ValueTask<(string? Key, LocalObjectCache? Local, TimeSpan Lifetime)> EntryAsync<T>(ObjectCacheGroup<T> group, string key, TimeSpan? ttl,
        bool create, bool bestEffort, string? sourceVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();
        var local = Local(group);
        var lifetime = ttl ?? group.DefaultTtl;
        if ((local?.Id ?? shared.SitePrefix) is not { } scope)
            return (null, local, lifetime);

        List<string>? partitions = null;
        if (local is null)
        {
            foreach (var policy in policies)
            {
                if (await policy.EvaluateAsync(group.Id, cancellationToken) is not { } rule)
                    continue;
                if (rule.MaximumLifetime <= TimeSpan.Zero)
                {
                    local = services.GetRequiredKeyedService<LocalObjectCache>(ObjectCacheScope.Request);
                }
                else if (rule.MaximumLifetime < lifetime)
                {
                    lifetime = rule.MaximumLifetime;
                }
                if (rule.Partition.Length > 0)
                    (partitions ??= []).Add(Uri.EscapeDataString(rule.Partition));
            }
        }

        // 站点和组各使用一个稳定的版本键。清理只切换其值，逐条缓存仍由 TTL 回收；共享后端并发读取两者以减少一次往返等待。
        var prefix = Prefix(group, local?.Id ?? scope);
        Guid? siteGeneration = null;
        Guid? generation;
        if (local is not null)
        {
            generation = local.Generation(prefix);
        }
        else
        {
            var siteTask = SharedGenerationAsync(scope, create, bestEffort, cancellationToken, site: true).AsTask();
            var groupTask = SharedGenerationAsync(prefix, create, bestEffort, cancellationToken).AsTask();
            await Task.WhenAll(siteTask, groupTask);
            siteGeneration = await siteTask;
            generation = await groupTask;
            if (siteGeneration is null || generation is null)
                return (null, local, lifetime);
        }

        var version = group.ReadVersion is { } read ? sourceVersion ?? await read(services, cancellationToken) : "";
        var partition = partitions is null ? "" : ":" + Hash(string.Join(',', partitions));
        var siteVersion = siteGeneration is { } current ? $":{current:N}" : "";
        var physical = version is null ? null : FormattableString.Invariant($"{prefix}{siteVersion}:{generation:N}:{Hash(version)}{partition}:{Hash(key)}");
        return (physical, local, lifetime);
    }

    private async ValueTask<Guid?> SharedGenerationAsync(string prefix, bool create, bool bestEffort, CancellationToken cancellationToken, bool site = false)
    {
        var store = shared.Storage!;
        try
        {
            if (await store.GetAsync(prefix, cancellationToken) is { Length: 16 } bytes)
                return new Guid(bytes);
            if (!create)
                return null;
            if (site)
                return await shared.InitializeAsync(prefix, cancellationToken);
            // 缺失时总是发布一个新命名空间。并发初始化可能各缓存一次，旧命名空间不会重新启用。
            var generation = Guid.NewGuid();
            await store.SetAsync(prefix, generation.ToByteArray(), new DistributedCacheEntryOptions(), cancellationToken);
            return generation;
        }
        catch (Exception error) when (bestEffort && !cancellationToken.IsCancellationRequested && error is not OperationCanceledException and not CacheStoreStrictException and not OutOfMemoryException)
        {
            LogFailure(logger, error);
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

    private static void LogFailure(ILogger logger, Exception error)
    {
        if (error is CacheStoreUnavailableException { IsCircuitOpen: true })
            LogStorageBypassed(logger, error.Message);
        else
            LogStorageUnavailable(logger, error);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "对象缓存后端暂不可用。")]
    private static partial void LogStorageUnavailable(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "对象缓存后端已熔断旁路：{Message}")]
    private static partial void LogStorageBypassed(ILogger logger, string message);
}

internal sealed class LocalObjectCache(TimeProvider time, int sizeLimit = LocalObjectCache.DefaultSizeLimit) : IDisposable
{
    internal const int DefaultSizeLimit = 4096;
    internal const int MinimumSizeLimit = 256;

    private readonly MemoryCache _entries = new(new MemoryCacheOptions { SizeLimit = Math.Max(MinimumSizeLimit, sizeLimit), Clock = new CacheClock(time) });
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
