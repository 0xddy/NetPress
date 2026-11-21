using System.Text.Json;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal sealed record ResourceDeliverySettings
{
    public bool WebpEnabled { get; set; }
    public bool AvifEnabled { get; set; }
    public int ImageQuality { get; set; } = 80;
    public string ImageStorage { get; set; } = "disk";
    public bool LazyImages { get; set; }
    public bool LazyBackgrounds { get; set; }
    public int LazyEagerCount { get; set; } = 1;
    public string[] LazyExclusions { get; set; } = [];
    public bool CdnEnabled { get; set; }
    public string CdnOrigin { get; set; } = "";
    public string CdnProvider { get; set; } = CdnProviders.Mirror;
    public string CdnFullSiteProvider { get; set; } = CdnProviders.None;
    public int CdnFullSiteTtlSeconds { get; set; } = 300;
    public int CdnSyncIntervalMinutes { get; set; }
    public bool CdnThemeAssets { get; set; } = true;
    public bool CdnPluginAssets { get; set; } = true;
    public bool CdnMedia { get; set; } = true;
    public Guid Generation { get; set; }
    public Guid CdnGeneration { get; set; }

    internal bool EncodesImages => WebpEnabled || AvifEnabled;
}

internal sealed record ResourceDeliveryEdit
{
    public bool? WebpEnabled { get; set; }
    public bool? AvifEnabled { get; set; }
    public int? ImageQuality { get; set; }
    public string? ImageStorage { get; set; }
    public bool? LazyImages { get; set; }
    public bool? LazyBackgrounds { get; set; }
    public int? LazyEagerCount { get; set; }
    public string[]? LazyExclusions { get; set; }
    public bool? CdnEnabled { get; set; }
    public string? CdnOrigin { get; set; }
    public string? CdnProvider { get; set; }
    public string? CdnFullSiteProvider { get; set; }
    public int? CdnFullSiteTtlSeconds { get; set; }
    public int? CdnSyncIntervalMinutes { get; set; }
    public bool? CdnThemeAssets { get; set; }
    public bool? CdnPluginAssets { get; set; }
    public bool? CdnMedia { get; set; }

    internal ResourceDeliverySettings Apply(ResourceDeliverySettings current) => current with
    {
        WebpEnabled = WebpEnabled ?? current.WebpEnabled,
        AvifEnabled = AvifEnabled ?? current.AvifEnabled,
        ImageQuality = ImageQuality ?? current.ImageQuality,
        ImageStorage = ImageStorage ?? current.ImageStorage,
        LazyImages = LazyImages ?? current.LazyImages,
        LazyBackgrounds = LazyBackgrounds ?? current.LazyBackgrounds,
        LazyEagerCount = LazyEagerCount ?? current.LazyEagerCount,
        LazyExclusions = LazyExclusions?.Select(static rule => rule.Trim()).Where(static rule => rule.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? current.LazyExclusions,
        CdnEnabled = CdnEnabled ?? current.CdnEnabled,
        CdnOrigin = CdnOrigin ?? current.CdnOrigin,
        CdnProvider = CdnProvider ?? current.CdnProvider,
        CdnFullSiteProvider = CdnFullSiteProvider ?? current.CdnFullSiteProvider,
        CdnFullSiteTtlSeconds = CdnFullSiteTtlSeconds ?? current.CdnFullSiteTtlSeconds,
        CdnSyncIntervalMinutes = CdnSyncIntervalMinutes ?? current.CdnSyncIntervalMinutes,
        CdnThemeAssets = CdnThemeAssets ?? current.CdnThemeAssets,
        CdnPluginAssets = CdnPluginAssets ?? current.CdnPluginAssets,
        CdnMedia = CdnMedia ?? current.CdnMedia,
    };
}

internal sealed class ResourceDeliverySettingsStore(ISettingStore settings, IDistributedLock writeLock, CdnDeployment deployment)
{
    internal const string Key = TotalCachePlugin.Id + ".delivery";
    private ResourceDeliverySettings? _snapshot;

    internal async Task<ResourceDeliverySettings> ReadAsync(CancellationToken cancellationToken) =>
        _snapshot ??= await ReadStoredAsync(cancellationToken);

    internal async Task<ResourceDeliverySettings?> SaveAsync(ResourceDeliveryEdit edit, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await ReadStoredAsync(cancellationToken);
        var next = edit.Apply(previous);
        if (CdnProviders.Find(next.CdnProvider) is not { Static: true } provider ||
            next.CdnFullSiteProvider.Length > 0 && CdnProviders.Find(next.CdnFullSiteProvider) is not { FullSite: true })
        {
            return null;
        }
        if (next.CdnOrigin.Length > 0)
        {
            if (!CdnDeployment.TryPublicBase(next.CdnOrigin, provider.Push, out var origin))
                return null;
            next.CdnOrigin = origin.AbsoluteUri.TrimEnd('/');
        }
        if (next.CdnEnabled && next.CdnOrigin.Length == 0)
            return null;
        if (next.CdnEnabled && provider.Push && deployment.Resolve(provider.Id, next.CdnOrigin) is null)
            return null;
        if (next.CdnFullSiteProvider.Length > 0 && (deployment.SiteAddress is not { } site ||
            deployment.Resolve(next.CdnFullSiteProvider, site.AbsoluteUri, fullSite: true) is null ||
            next.CdnEnabled && next.CdnProvider == next.CdnFullSiteProvider && next.CdnOrigin == site.AbsoluteUri.TrimEnd('/')))
        {
            return null;
        }
        if (JsonElement.DeepEquals(ToJson(previous), ToJson(next)))
            return _snapshot = previous;
        if ((previous.CdnProvider, previous.CdnOrigin, previous.CdnEnabled) != (next.CdnProvider, next.CdnOrigin, next.CdnEnabled))
            next.CdnGeneration = Guid.NewGuid();
        return await WriteRevisionAsync(next, cancellationToken);
    }

    internal async Task PurgeImagesAsync(CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        await WriteRevisionAsync(await ReadStoredAsync(cancellationToken), cancellationToken);
    }

    private async Task<ResourceDeliverySettings> ReadStoredAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(Key, ResourceDeliveryJson.Default.ResourceDeliverySettings, cancellationToken) ?? new();

    private async Task<ResourceDeliverySettings> WriteRevisionAsync(ResourceDeliverySettings settingsToWrite, CancellationToken cancellationToken)
    {
        settingsToWrite.Generation = Guid.NewGuid();
        await settings.SaveAsync(Key, ToJson(settingsToWrite), TotalCachePlugin.Id, cancellationToken);
        return _snapshot = settingsToWrite;
    }

    private static JsonElement ToJson(ResourceDeliverySettings value) =>
        JsonSerializer.SerializeToElement(value, ResourceDeliveryJson.Default.ResourceDeliverySettings);
}
