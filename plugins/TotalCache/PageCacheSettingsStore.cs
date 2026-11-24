using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal sealed record PageCacheConfiguration
{
    public bool Enabled { get; set; }
    public int LifetimeSeconds { get; set; } = 3600;
    public string Storage { get; set; } = "memory";
    public bool CacheArchives { get; set; }
    public string[] ExcludedPaths { get; set; } = [];
    public bool PreloadEnabled { get; set; }
    public string SitemapPath { get; set; } = "/sitemap.xml";
    public int PreloadBatchSize { get; set; } = 20;
    public bool RegenerationEnabled { get; set; }
    public int RegenerationDelaySeconds { get; set; } = 60;
    public Guid Generation { get; set; }

    public string Tag => TotalCachePlugin.Id + ":" + Generation.ToString("N");
}

/// <summary>配置与清理共用站点锁。已提交的配置世代决定命中资格，回收旧条目属于存储维护。</summary>
internal sealed partial class PageCacheSettingsStore(ISettingStore settings, IDistributedLock writeLock, IServiceProvider services,
    ILogger<PageCacheSettingsStore> logger, IEnumerable<CacheStoreRegistration<IOutputCacheStore>> stores)
{
    internal const string Key = TotalCachePlugin.Id + ".page-cache";
    private PageCacheConfiguration? _snapshot;

    public async Task<PageCacheConfiguration> ReadAsync(CancellationToken cancellationToken) =>
        _snapshot ??= await ReadStoredAsync(cancellationToken);

    private async Task<PageCacheConfiguration> ReadStoredAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(Key, TotalCacheJson.Default.PageCacheConfiguration, cancellationToken) ?? new PageCacheConfiguration();

    public string[] AvailableStorage() => stores.Where(static store => store.IsConfigured).Select(static store => store.Name)
        .Prepend("memory").Distinct(StringComparer.Ordinal).Where(name => Output(name) is not null).ToArray();

    public IOutputCacheStore? Output(string storage)
    {
        if (storage == "memory")
            return services.GetService<IOutputCacheStore>();
        return stores.Any(store => store.Name == storage && store.IsConfigured)
            ? services.GetKeyedService<IOutputCacheStore>(storage) : null;
    }

    public async Task<PageCacheConfiguration> UpdateAsync(PageCacheEdit? edit, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await ReadStoredAsync(cancellationToken);
        var next = previous with
        {
            Enabled = edit?.Enabled ?? previous.Enabled,
            LifetimeSeconds = edit?.LifetimeSeconds ?? previous.LifetimeSeconds,
            Storage = edit?.Storage ?? previous.Storage,
            CacheArchives = edit?.CacheArchives ?? previous.CacheArchives,
            ExcludedPaths = edit?.ExcludedPaths ?? previous.ExcludedPaths,
            PreloadEnabled = edit?.PreloadEnabled ?? previous.PreloadEnabled,
            SitemapPath = edit?.SitemapPath ?? previous.SitemapPath,
            PreloadBatchSize = edit?.PreloadBatchSize ?? previous.PreloadBatchSize,
            RegenerationEnabled = edit?.RegenerationEnabled ?? previous.RegenerationEnabled,
            RegenerationDelaySeconds = edit?.RegenerationDelaySeconds ?? previous.RegenerationDelaySeconds,
        };
        if (edit is not null && (next with { ExcludedPaths = previous.ExcludedPaths }) == previous
            && next.ExcludedPaths.SequenceEqual(previous.ExcludedPaths, StringComparer.Ordinal))
        {
            return _snapshot = previous;
        }

        next.Generation = Guid.NewGuid();
        await settings.SaveAsync(Key, JsonSerializer.SerializeToElement(next, TotalCacheJson.Default.PageCacheConfiguration),
            TotalCachePlugin.Id, cancellationToken);
        if (previous.Generation != Guid.Empty && Output(previous.Storage) is { } output)
        {
            try
            {
                await output.EvictByTagAsync(previous.Tag, cancellationToken);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                CleanupFailed(logger, error);
            }
        }
        return _snapshot = next;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "页面缓存已更新失效版本，旧条目的物理回收失败。")]
    private static partial void CleanupFailed(ILogger logger, Exception error);
}

internal sealed class SitePagePolicy(PageCacheSettingsStore settings, ReadCacheSettingsStore reads,
    AssetDeliverySettingsStore assets, ResourceDeliverySettingsStore delivery) : IPublicPageCachePolicy
{
    public async ValueTask<PublicPageCacheRule?> EvaluateAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || config.Generation == Guid.Empty || config.LifetimeSeconds is < 1 or > 86400)
            return null;
        if (CachePathRules.IsExcluded(http.Request.Path.Value ?? "/", config.ExcludedPaths))
            return new PublicPageCacheRule(TimeSpan.Zero);
        var groups = await reads.ReadAsync(cancellationToken);
        var variant = RequestCacheGroups.Select(http, groups.Groups);
        if (variant.Bypass)
            return new PublicPageCacheRule(TimeSpan.Zero);
        var vary = SiteReadPolicy.Vary(http, groups.Groups);
        var partition = $"{config.Tag}:{groups.Generation:N}:{variant.Partition}";
        var assetGeneration = (await assets.ReadAsync(cancellationToken)).Generation;
        if (assetGeneration != Guid.Empty)
        {
            partition += $":{assetGeneration:N}";
        }
        var deliveryGeneration = (await delivery.ReadAsync(cancellationToken)).Generation;
        if (deliveryGeneration != Guid.Empty)
        {
            partition += $":{deliveryGeneration:N}";
        }
        http.Items[typeof(SitePagePolicy)] = config;
        return new PublicPageCacheRule(TimeSpan.FromSeconds(config.LifetimeSeconds), partition)
        {
            StoreKey = config.Storage == "memory" ? null : config.Storage,
            PublicCookies = variant.Cookies,
            VaryByHeaders = vary,
            KeepDuringEditorialChanges = PageRegeneration.IsEnabled(config) && variant.Partition.Length == 0
                && !http.Request.PathBase.HasValue && http.Request.Headers.Authorization.Count == 0
                && http.User.Identity?.IsAuthenticated != true && !http.Request.QueryString.HasValue
                && SitemapPreloadAddress.ValidatePath(http.Request.Path.ToUriComponent(), config.ExcludedPaths) is not null
                && SitemapPreloadAddress.Resolve(http.RequestServices) is not null,
        };
    }
}

internal sealed record PageCacheEdit
{
    public bool? Enabled { get; set; }
    public int? LifetimeSeconds { get; set; }
    public string? Storage { get; set; }
    public bool? CacheArchives { get; set; }
    public string[]? ExcludedPaths { get; set; }
    public bool? PreloadEnabled { get; set; }
    public string? SitemapPath { get; set; }
    public int? PreloadBatchSize { get; set; }
    public bool? RegenerationEnabled { get; set; }
    public int? RegenerationDelaySeconds { get; set; }
}

internal sealed record PageCacheView(bool Enabled, int LifetimeSeconds, bool CanConfigure, bool CanPurge, string Storage,
    string[] AvailableStorage, bool CacheArchives, string[] ExcludedPaths, bool PreloadEnabled, string SitemapPath, int PreloadBatchSize,
    bool PreloadAvailable, bool RegenerationEnabled, int RegenerationDelaySeconds, bool RegenerationAvailable);

internal sealed record PreloadJobView(long Id, string Status);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(PageCacheConfiguration))]
[JsonSerializable(typeof(PageCacheEdit))]
[JsonSerializable(typeof(PageCacheView))]
[JsonSerializable(typeof(PreloadJobView))]
[JsonSerializable(typeof(RegenerationJobPayload))]
[JsonSerializable(typeof(RegenerationQueueView))]
[JsonSerializable(typeof(RegenerationQueueChange))]
[JsonSerializable(typeof(ObjectCacheConfiguration))]
[JsonSerializable(typeof(ObjectCacheEdit))]
[JsonSerializable(typeof(ObjectCacheView))]
[JsonSerializable(typeof(ReadCacheConfiguration))]
[JsonSerializable(typeof(ReadCacheView))]
[JsonSerializable(typeof(AssetDeliverySettings))]
[JsonSerializable(typeof(AssetDeliveryEdit))]
[JsonSerializable(typeof(AssetDeliveryView))]
internal sealed partial class TotalCacheJson : JsonSerializerContext;
