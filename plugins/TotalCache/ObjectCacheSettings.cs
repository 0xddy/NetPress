using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal sealed record ObjectCacheConfiguration
{
    public bool Enabled { get; set; }
    public int LifetimeSeconds { get; set; } = 180;
    public string[] NonPersistentGroups { get; set; } = [];
    public Guid Generation { get; set; }
}

internal sealed record ObjectCacheEdit
{
    public bool? Enabled { get; set; }
    public int? LifetimeSeconds { get; set; }
    public string[]? NonPersistentGroups { get; set; }
}

internal sealed record ObjectCacheView(bool Enabled, int LifetimeSeconds, string[] NonPersistentGroups, string[] Groups,
    string? Provider, string BackendStatus, bool CanConfigure, bool CanPurge);

/// <summary>复用请求组读取已提交的设置。作用域之间独立，设置变更后新请求使用新分区。</summary>
internal sealed class SiteObjectCachePolicy(IServiceProvider services) : ISharedObjectCachePolicy
{
    internal static readonly ObjectCacheGroup<ObjectCacheConfiguration> SettingsGroup =
        new(TotalCachePlugin.Id, "object-settings", ObjectCacheScope.Request, TimeSpan.FromHours(1));

    public async ValueTask<SharedObjectCacheRule?> EvaluateAsync(string groupId, CancellationToken cancellationToken)
    {
        var cache = services.GetRequiredService<IGroupedObjectCache>();
        var config = await cache.GetOrCreateAsync(SettingsGroup, "site", cancellationToken);
        var shared = config.Enabled && !config.NonPersistentGroups.Contains(groupId, StringComparer.Ordinal);
        return new SharedObjectCacheRule(shared ? TimeSpan.FromSeconds(config.LifetimeSeconds) : TimeSpan.Zero,
            config.Generation == Guid.Empty ? "" : config.Generation.ToString("N"));
    }
}

internal sealed partial class ObjectCacheSettingsStore(ISettingStore settings, IDistributedLock writeLock, IGroupedObjectCache cache,
    ISharedObjectCacheControl control, IEnumerable<IObjectCacheGroup> groups, IServiceProvider services, ILogger<ObjectCacheSettingsStore> logger) : IObjectCacheLoader<ObjectCacheConfiguration>
{
    private const string SettingsKey = TotalCachePlugin.Id + ".object-cache";

    public string? Provider => control.Provider;

    private IEnumerable<IObjectCacheGroup> SharedGroups => groups.Where(static group => group.Scope == ObjectCacheScope.SiteShared);

    public string[] GroupIds() => SharedGroups.Select(static group => group.Id).Order(StringComparer.Ordinal).ToArray();

    private Task<ObjectCacheConfiguration?> StoredAsync(CancellationToken cancellationToken) =>
        settings.GetAsync(SettingsKey, TotalCacheJson.Default.ObjectCacheConfiguration, cancellationToken);

    public async Task<ObjectCacheConfiguration> ReadAsync(CancellationToken cancellationToken) =>
        await StoredAsync(cancellationToken) ?? new ObjectCacheConfiguration { Enabled = cache.SharedEnabled };

    public ValueTask<ObjectCacheConfiguration> LoadAsync(string key, CancellationToken cancellationToken) => new(ReadAsync(cancellationToken));

    public async Task<ObjectCacheConfiguration> SaveAsync(bool enabled, int? lifetime, string[]? excluded, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(SettingsKey, cancellationToken);
        var stored = await StoredAsync(cancellationToken);
        var before = stored ?? new ObjectCacheConfiguration();
        var nextLifetime = lifetime ?? before.LifetimeSeconds;
        var nextGroups = excluded ?? before.NonPersistentGroups;
        if (stored is not null && before.Enabled == enabled && before.LifetimeSeconds == nextLifetime && before.NonPersistentGroups.SequenceEqual(nextGroups, StringComparer.Ordinal))
            return before;

        var next = new ObjectCacheConfiguration
        {
            Enabled = enabled,
            LifetimeSeconds = nextLifetime,
            NonPersistentGroups = nextGroups,
            Generation = Guid.NewGuid(),
        };
        await settings.SaveAsync(SettingsKey, JsonSerializer.SerializeToElement(next, TotalCacheJson.Default.ObjectCacheConfiguration),
            TotalCachePlugin.Id, cancellationToken);
        await cache.SetAsync(SiteObjectCachePolicy.SettingsGroup, "site", next, cancellationToken: cancellationToken);
        return next;
    }

    public async Task<string> BackendStatusAsync(CancellationToken cancellationToken)
    {
        if (Provider is not { } provider || services.GetKeyedService<IDistributedCache>(provider) is not { } storage)
            return "unconfigured";
        try
        {
            await storage.GetAsync("netpress:objects:health", cancellationToken);
            return "available";
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            BackendFailed(logger, error);
            return "unavailable";
        }
    }

    public async Task<bool> PurgeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await control.InvalidateAsync(cancellationToken);
            return true;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            BackendFailed(logger, error);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "共享对象缓存后端操作失败。")]
    private static partial void BackendFailed(ILogger logger, Exception error);
}
