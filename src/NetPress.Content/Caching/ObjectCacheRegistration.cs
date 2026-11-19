using System.Buffers.Binary;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Plugins;

namespace NetPress.Caching;

internal sealed record SharedObjectCache(IDistributedCache? Storage, string? Provider, string Prefix, SiteSnapshotProvider Site,
    IDistributedLock Gate, TimeProvider Clock) : ISharedObjectCacheControl
{
    public string? SitePrefix
    {
        get
        {
            var site = Storage is null ? Guid.Empty : Site.Current.Uid;
            return site == Guid.Empty ? null : $"{Prefix}:{site:N}";
        }
    }

    public ValueTask InvalidateAsync(CancellationToken cancellationToken = default) => RotateAsync(null, cancellationToken);

    public ValueTask InvalidateIfOlderAsync(DateTimeOffset requestedAt, CancellationToken cancellationToken = default) =>
        RotateAsync(requestedAt, cancellationToken);

    // 初次填充使用随机 v4。只有实际清理写 v7，使重复投递能从同一个 16 字节版本键识别已完成的失效。
    public async ValueTask<Guid> InitializeAsync(string prefix, CancellationToken cancellationToken)
    {
        await using var lease = await Gate.AcquireAsync(prefix, cancellationToken);
        if (await Storage!.GetAsync(prefix, cancellationToken) is { Length: 16 } bytes)
            return new Guid(bytes);
        var generation = Guid.NewGuid();
        await Storage.SetAsync(prefix, generation.ToByteArray(), new DistributedCacheEntryOptions(), cancellationToken);
        return generation;
    }

    private async ValueTask RotateAsync(DateTimeOffset? requestedAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (SitePrefix is not { } prefix)
            return;
        await using var lease = await Gate.AcquireAsync(prefix, cancellationToken);
        if (requestedAt is { } cutoff && await Storage!.GetAsync(prefix, cancellationToken) is { Length: 16 } bytes)
        {
            var current = new Guid(bytes);
            if (current.Version == 7 && (long)(BinaryPrimitives.ReadUInt64BigEndian(current.ToByteArray(bigEndian: true)) >> 16) >= cutoff.ToUnixTimeMilliseconds())
                return;
        }
        var now = Clock.GetUtcNow();
        var generation = Guid.CreateVersion7(requestedAt > now ? requestedAt.Value : now);
        await Storage!.SetAsync(prefix, generation.ToByteArray(), new DistributedCacheEntryOptions(), cancellationToken);
    }
}

internal static class ObjectCacheRegistration
{
    private const string RedisProvider = "core.redis";

    // HybridCache 明确忽略与 L1 重复的 MemoryDistributedCache。用这个具名服务隔开宿主的非具名缓存。
    private static readonly object LocalOnly = new();

    internal static void Register(IServiceCollection shell, ShellBuildContext context)
    {
        var configuration = context.HostServices.GetService<IConfiguration>();
        var selected = configuration?["ObjectCache:Provider"]?.Trim();
        var instance = configuration?["ObjectCache:Instance"] ?? "default";
        if (configuration?.GetConnectionString("redis") is { Length: > 0 } connection)
        {
            shell.AddKeyedSingleton<IDistributedCache>(RedisProvider, (_, _) =>
                new RedisCache(Options.Create(new RedisCacheOptions { Configuration = connection })));
        }

        if (configuration?.GetConnectionString("memcached") is { } endpoint && !string.IsNullOrWhiteSpace(endpoint))
            MemcachedStorage.Register(shell, endpoint, instance);

        shell.AddKeyedSingleton<IDistributedCache, MemoryDistributedCache>(LocalOnly);
        shell.AddSingleton(sp =>
        {
            var provider = SelectProvider(shell, selected, context.IsSafeMode);
            var storage = provider is null ? null : sp.GetRequiredKeyedService<IDistributedCache>(provider);
            var prefix = $"netpress:objects:v1:{GroupedObjectCache.Hash(instance)}:{GroupedObjectCache.Hash(provider ?? "")}";
            return new SharedObjectCache(storage, provider, prefix, sp.GetRequiredService<SiteSnapshotProvider>(),
                sp.GetRequiredService<IDistributedLock>(), sp.GetRequiredService<TimeProvider>());
        });
        shell.AddSingleton<ISharedObjectCacheControl>(static sp => sp.GetRequiredService<SharedObjectCache>());
        shell.AddHybridCache();
        shell.AddOptions<HybridCacheOptions>()
            .Configure<SharedObjectCache>(static (options, shared) =>
                options.DistributedCacheServiceKey = (object?)shared.Provider ?? LocalOnly)
            .ValidateOnStart();
        shell.AddKeyedScoped<LocalObjectCache>(ObjectCacheScope.Request);
        shell.AddKeyedSingleton<LocalObjectCache>(ObjectCacheScope.Shell);
        shell.AddScoped<IGroupedObjectCache, GroupedObjectCache>();
    }

    private static string? SelectProvider(IServiceCollection shell, string? selected, bool safeMode)
    {
        if (string.IsNullOrEmpty(selected))
            return null;

        var count = shell.Count(descriptor => descriptor.ServiceType == typeof(IDistributedCache) &&
            descriptor.IsKeyedService && Equals(descriptor.ServiceKey, selected));
        if (count == 1)
            return selected;
        if (safeMode)
            return null;

        throw new InvalidOperationException($"ObjectCache:Provider '{selected}' requires one keyed IDistributedCache registration, found {count}.");
    }
}
