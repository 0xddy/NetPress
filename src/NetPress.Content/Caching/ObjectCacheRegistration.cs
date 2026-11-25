using System.Buffers.Binary;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Plugins;

namespace NetPress.Caching;

internal sealed record SharedObjectCache(IDistributedCache? Storage, string? ServiceKey, string Prefix, SiteSnapshotProvider Site,
    IDistributedLock Gate, TimeProvider Clock, CacheStoreRegistration<IDistributedCache>? Registration) : ISharedObjectCacheControl
{
    public string? Provider => Registration is { IsConfigured: false } ? null : ServiceKey;

    public string? SitePrefix
    {
        get
        {
            var site = Provider is null ? Guid.Empty : Site.Current.Uid;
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

internal static partial class ObjectCacheRegistration
{
    // HybridCache 明确忽略与 L1 重复的 MemoryDistributedCache。用这个具名服务隔开宿主的非具名缓存。
    private static readonly object LocalOnly = new();

    internal static void Register(IServiceCollection shell, ShellBuildContext context)
    {
        var configuration = context.HostServices.GetService<IConfiguration>();
        var selected = configuration?["ObjectCache:Provider"]?.Trim();
        var instance = configuration?["ObjectCache:Instance"] ?? "default";
        var localSizeLimit = configuration?.GetValue<int?>("ObjectCache:LocalSizeLimit") ?? LocalObjectCache.DefaultSizeLimit;
        shell.AddKeyedSingleton<IDistributedCache, MemoryDistributedCache>(LocalOnly);
        shell.AddSingleton(sp =>
        {
            var registrations = sp.GetServices<CacheStoreRegistration<IDistributedCache>>().ToArray();
            if (string.IsNullOrEmpty(selected) && registrations.Length > 1)
            {
                var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("NetPress.Caching.ObjectCacheRegistration");
                if (logger is not null)
                    LogMultipleProvidersWarning(logger, string.Join(", ", registrations.Select(static r => r.Name)));
            }
            var preferred = string.IsNullOrEmpty(selected) && registrations.Length == 1 ? registrations[0].Name : selected;
            var provider = SelectProvider(shell, preferred, context.IsSafeMode);
            var storage = provider is null ? null : sp.GetRequiredKeyedService<IDistributedCache>(provider);
            var prefix = $"netpress:objects:v1:{GroupedObjectCache.Hash(instance)}:{GroupedObjectCache.Hash(provider ?? "")}";
            return new SharedObjectCache(storage, provider, prefix, sp.GetRequiredService<SiteSnapshotProvider>(),
                sp.GetRequiredService<IDistributedLock>(), sp.GetRequiredService<TimeProvider>(),
                registrations.SingleOrDefault(registration => registration.Name == provider));
        });
        shell.AddSingleton<ISharedObjectCacheControl>(static sp => sp.GetRequiredService<SharedObjectCache>());
        shell.AddHybridCache();
        shell.AddOptions<HybridCacheOptions>()
            .Configure<SharedObjectCache>(static (options, shared) =>
                options.DistributedCacheServiceKey = (object?)shared.ServiceKey ?? LocalOnly)
            .ValidateOnStart();
        shell.AddKeyedScoped(ObjectCacheScope.Request, (sp, _) => new LocalObjectCache(sp.GetRequiredService<TimeProvider>(), localSizeLimit));
        shell.AddKeyedSingleton(ObjectCacheScope.Shell, (sp, _) => new LocalObjectCache(sp.GetRequiredService<TimeProvider>(), localSizeLimit));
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
        // 卸载或停用可选提供方后，本节点的共享组回源。
        if (count == 0 || safeMode)
            return null;

        throw new InvalidOperationException($"ObjectCache:Provider '{selected}' requires one keyed IDistributedCache registration, found {count}.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "检测到多个共享对象缓存提供方（{Providers}），但未配置 ObjectCache:Provider；共享对象缓存将保持禁用。")]
    private static partial void LogMultipleProvidersWarning(ILogger logger, string providers);
}
