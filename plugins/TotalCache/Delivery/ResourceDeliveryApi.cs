using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Jobs;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

internal sealed record ResourceDeliveryView(bool WebpEnabled, bool AvifEnabled, int ImageQuality, string ImageStorage,
    bool LazyImages, bool LazyBackgrounds, int LazyEagerCount, string[] LazyExclusions, bool CdnEnabled, string CdnOrigin,
    bool CdnThemeAssets, bool CdnPluginAssets, bool CdnMedia, string[] AvailableStorage, bool CanConfigure, bool CanPurge,
    bool CdnPurgeAvailable)
{
    public string CdnProvider { get; set; } = CdnProviders.Mirror;
    public string CdnFullSiteProvider { get; set; } = CdnProviders.None;
    public int CdnFullSiteTtlSeconds { get; set; }
    public int CdnSyncIntervalMinutes { get; set; }
    [JsonPropertyName("cdnProviders")]
    public IReadOnlyList<CdnProvider> ProviderOptions { get; set; } = [];
    public bool CdnProbeAvailable { get; set; }
    public bool CdnFullSiteAvailable { get; set; }
    public bool CdnSyncAvailable { get; set; }
    public bool CdnPurgeAllAvailable { get; set; }
}

internal sealed record CdnPurgeRequest
{
    [JsonRequired]
    public string? Path { get; set; }
    public bool FullSite { get; set; }
}

internal sealed record CdnProbeRequest
{
    public bool FullSite { get; set; }
}

internal sealed record CdnOperationView(string State, long? Id = null);
internal sealed record CdnSyncView(long Id, string Status);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ResourceDeliverySettings))]
[JsonSerializable(typeof(ResourceDeliveryEdit))]
[JsonSerializable(typeof(ResourceDeliveryView))]
[JsonSerializable(typeof(CdnPurgeRequest))]
[JsonSerializable(typeof(CdnProbeRequest))]
[JsonSerializable(typeof(CdnOperationView))]
[JsonSerializable(typeof(CdnSyncRequest))]
[JsonSerializable(typeof(CdnSyncView))]
[JsonSerializable(typeof(CdnPublishedFiles))]
internal sealed partial class ResourceDeliveryJson : JsonSerializerContext;

internal static class ResourceDeliveryApi
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/delivery");
        group.MapGet("", ViewAsync).RequireCapability();
        group.MapPut("", SaveAsync).RequireCapability(TotalCachePlugin.Manage);
        group.MapPost("/images/purge", static async (ResourceDeliverySettingsStore settings, CancellationToken token) =>
        {
            await settings.PurgeImagesAsync(token);
            return Results.NoContent();
        }).RequireCapability(TotalCachePlugin.Purge);
        group.MapPost("/cdn/purge", PurgeCdnAsync).RequireCapability(TotalCachePlugin.Purge);
        group.MapPost("/cdn/test", TestCdnAsync).RequireCapability(TotalCachePlugin.Manage);
        group.MapPost("/cdn/sync", SyncCdnAsync).RequireCapability(TotalCachePlugin.Manage);
        group.MapGet("/cdn/sync/{id:long}", SyncStatusAsync).RequireCapability();
    }

    private static Task<IResult> ViewAsync(HttpContext http, ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
        CdnPurgeService cdn, CdnPushSync sync, ICapabilityChecker capabilities) =>
        RespondAsync(http, settings, pages, cdn, sync, capabilities);

    private static async Task<IResult> SaveAsync(HttpContext http, ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
        CdnPurgeService cdn, CdnPushSync sync, CdnFullSiteDelivery fullSite, ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        var token = http.RequestAborted;
        ResourceDeliveryEdit? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(ResourceDeliveryJson.Default.ResourceDeliveryEdit, token);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (edit is null || edit.ImageQuality is < 1 or > 100 || edit.LazyEagerCount is < 0 or > 20
            || edit.CdnFullSiteTtlSeconds is < 30 or > 3600 || edit.CdnSyncIntervalMinutes is not (null or 0 or (>= 15 and <= 1440))
            || edit.ImageStorage is { } storage && pages.Output(storage) is null
            || edit.LazyExclusions is { } rules && (rules.Length > 64 || rules.Any(static rule =>
                rule is null || rule.Length > 200 || rule.Any(char.IsControl))))
        {
            return Results.BadRequest();
        }

        var previous = await settings.ReadAsync(token);
        var saved = await settings.SaveAsync(edit, token);
        if (saved is null)
            return Results.BadRequest();
        if ((previous.CdnFullSiteProvider, previous.CdnFullSiteTtlSeconds) != (saved.CdnFullSiteProvider, saved.CdnFullSiteTtlSeconds))
            await fullSite.InvalidateAsync(token, previous);
        if (edit.CdnProvider is not null || edit.CdnSyncIntervalMinutes is not null)
            await sync.ScheduleAsync(saved, null, token);
        return await RespondAsync(http, settings, pages, cdn, sync, capabilities, saved);
    }

    private static async Task<IResult> RespondAsync(HttpContext http, ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
        CdnPurgeService cdn, CdnPushSync sync, ICapabilityChecker capabilities, ResourceDeliverySettings? config = null)
    {
        var token = http.RequestAborted;
        var canConfigure = await capabilities.HasAsync(http.User, TotalCachePlugin.Manage, token);
        var canPurge = await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, token);
        if (!canConfigure && !canPurge)
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        config ??= await settings.ReadAsync(token);
        var canSync = sync.CanSync(config);
        var canPurgeAll = cdn.CanPurge(config, false);
        var view = new ResourceDeliveryView(config.WebpEnabled, config.AvifEnabled, config.ImageQuality, config.ImageStorage,
            config.LazyImages, config.LazyBackgrounds, config.LazyEagerCount, config.LazyExclusions, config.CdnEnabled, config.CdnOrigin,
            config.CdnThemeAssets, config.CdnPluginAssets, config.CdnMedia, pages.AvailableStorage(), canConfigure, canPurge,
            canPurgeAll || canSync)
        {
            CdnProvider = config.CdnProvider,
            CdnFullSiteProvider = config.CdnFullSiteProvider,
            CdnFullSiteTtlSeconds = config.CdnFullSiteTtlSeconds,
            CdnSyncIntervalMinutes = config.CdnSyncIntervalMinutes,
            ProviderOptions = CdnProviders.All,
            CdnProbeAvailable = cdn.CanProbe(config),
            CdnFullSiteAvailable = cdn.CanPurge(config, true),
            CdnSyncAvailable = canSync,
            CdnPurgeAllAvailable = canPurgeAll,
        };
        return Results.Json(view, ResourceDeliveryJson.Default.ResourceDeliveryView);
    }

    private static async Task<IResult> PurgeCdnAsync(HttpContext http, CdnPurgeService cdn, CdnPushSync sync,
        DeliveryAddress address, ResourceDeliverySettingsStore settings, CancellationToken token)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        CdnPurgeRequest? request;
        try
        {
            request = await http.Request.ReadFromJsonAsync(ResourceDeliveryJson.Default.CdnPurgeRequest, token);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (request is null || request.Path is { } path && !(request.FullSite ? SitemapPreloadAddress.ValidatePath(path) is not null : IsExactPath(path)))
        {
            return Results.BadRequest();
        }

        var config = await settings.ReadAsync(token);
        if (!request.FullSite && request.Path is { } exact && sync.CanSync(config))
        {
            if (address.PurgePath(exact) is not { } asset || !address.CanDistribute(asset, config))
                return Results.BadRequest();
            var job = await sync.EnqueueAsync(config, "file", [asset], force: true, token);
            return Accepted(job.Id);
        }
        return Operation(await cdn.PurgeAsync(config, request.Path, request.FullSite, token));
    }

    private static async Task<IResult> TestCdnAsync(HttpContext http, ResourceDeliverySettingsStore settings, CdnPurgeService cdn, CancellationToken token)
    {
        if (!http.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        try
        {
            var request = await http.Request.ReadFromJsonAsync(ResourceDeliveryJson.Default.CdnProbeRequest, token);
            return request is null ? Results.BadRequest() : Operation(await cdn.ProbeAsync(await settings.ReadAsync(token), request.FullSite, token));
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
    }

    private static async Task<IResult> SyncCdnAsync(HttpContext http, ResourceDeliverySettingsStore settings, DeliveryAddress address, CdnPushSync sync,
        CancellationToken token)
    {
        if (!http.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        CdnSyncRequest? request;
        try
        {
            request = await http.Request.ReadFromJsonAsync(ResourceDeliveryJson.Default.CdnSyncRequest, token);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (request is null || request.Scope is not ("all" or "theme" or "plugin" or "media") ||
            request.Paths is { } entries && (entries.Length > 100 || entries.Any(path => path is null || !IsExactPath(path) || address.PurgePath(path) is null)))
        {
            return Results.BadRequest();
        }
        var config = await settings.ReadAsync(token);
        if (!sync.CanSync(config))
            return Results.Conflict();
        var paths = request.Paths?.Select(address.PurgePath).OfType<string>().Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (paths.Any(path => !address.CanDistribute(path, config)))
            return Results.BadRequest();
        var job = await sync.EnqueueAsync(config, request.Scope, paths, force: false, token);
        return Accepted(job.Id);
    }

    private static async Task<IResult> SyncStatusAsync(long id, HttpContext http, ICapabilityChecker capabilities, IJobQueue jobs, CancellationToken token)
    {
        if (!await capabilities.HasAsync(http.User, TotalCachePlugin.Manage, token) && !await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, token))
            return CapabilityEndpointExtensions.Forbidden([]);
        return await jobs.GetAsync(id, token) is { Type: CdnPushSync.JobType, PluginId: TotalCachePlugin.Id } job
            ? Results.Json(new CdnSyncView(job.Id, job.Status), ResourceDeliveryJson.Default.CdnSyncView) : Results.NotFound();
    }

    private static IResult Accepted(long? id = null) => Results.Json(new CdnOperationView("accepted", id),
        ResourceDeliveryJson.Default.CdnOperationView, statusCode: StatusCodes.Status202Accepted);

    private static IResult Operation(CdnPurgeOutcome result) => result switch
    {
        CdnPurgeOutcome.Completed => Results.NoContent(),
        CdnPurgeOutcome.Accepted => Accepted(),
        CdnPurgeOutcome.Disabled => Results.Conflict(),
        CdnPurgeOutcome.InvalidPath => Results.BadRequest(),
        _ => Results.StatusCode(StatusCodes.Status502BadGateway),
    };

    private static bool IsExactPath(string path)
    {
        if (path.Length > 1024 || path.Contains("%2f", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var decoded = Uri.UnescapeDataString(path);
        return CachePathRules.IsSitePath(decoded) && !decoded.EndsWith('/') && !decoded.Contains('*', StringComparison.Ordinal);
    }
}
