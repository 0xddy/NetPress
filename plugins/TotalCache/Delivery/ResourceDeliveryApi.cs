using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

internal sealed record ResourceDeliveryView(bool WebpEnabled, bool AvifEnabled, int ImageQuality, string ImageStorage,
    bool LazyImages, bool LazyBackgrounds, int LazyEagerCount, string[] LazyExclusions, bool CdnEnabled, string CdnOrigin,
    bool CdnThemeAssets, bool CdnPluginAssets, bool CdnMedia, string[] AvailableStorage, bool CanConfigure, bool CanPurge,
    bool CdnPurgeAvailable);

internal sealed record CdnPurgeRequest
{
    [JsonRequired]
    public string? Path { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ResourceDeliverySettings))]
[JsonSerializable(typeof(ResourceDeliveryEdit))]
[JsonSerializable(typeof(ResourceDeliveryView))]
[JsonSerializable(typeof(CdnPurgeRequest))]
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
    }

    private static Task<IResult> ViewAsync(HttpContext http, ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
        CdnPurgeService cdn, ICapabilityChecker capabilities) =>
        RespondAsync(http, settings, pages, cdn, capabilities);

    private static async Task<IResult> SaveAsync(HttpContext http, ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
        CdnPurgeService cdn, ICapabilityChecker capabilities)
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
            || edit.ImageStorage is { } storage && pages.Output(storage) is null
            || edit.LazyExclusions is { } rules && (rules.Length > 64 || rules.Any(static rule =>
                rule is null || rule.Length > 200 || rule.Any(char.IsControl))))
        {
            return Results.BadRequest();
        }

        var saved = await settings.SaveAsync(edit, token);
        return saved is null ? Results.BadRequest() : await RespondAsync(http, settings, pages, cdn, capabilities, saved);
    }

    private static async Task<IResult> RespondAsync(HttpContext http, ResourceDeliverySettingsStore settings, PageCacheSettingsStore pages,
        CdnPurgeService cdn, ICapabilityChecker capabilities, ResourceDeliverySettings? config = null)
    {
        var token = http.RequestAborted;
        var canConfigure = await capabilities.HasAsync(http.User, TotalCachePlugin.Manage, token);
        var canPurge = await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, token);
        if (!canConfigure && !canPurge)
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        config ??= await settings.ReadAsync(token);
        return Results.Json(new ResourceDeliveryView(config.WebpEnabled, config.AvifEnabled, config.ImageQuality, config.ImageStorage,
            config.LazyImages, config.LazyBackgrounds, config.LazyEagerCount, config.LazyExclusions, config.CdnEnabled, config.CdnOrigin,
            config.CdnThemeAssets, config.CdnPluginAssets, config.CdnMedia, pages.AvailableStorage(), canConfigure, canPurge,
            cdn.IsConfigured), ResourceDeliveryJson.Default.ResourceDeliveryView);
    }

    private static async Task<IResult> PurgeCdnAsync(HttpContext http, CdnPurgeService cdn, CancellationToken token)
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

        if (request is null || request.Path is { } path && !IsExactPath(path))
        {
            return Results.BadRequest();
        }

        return await cdn.PurgeAsync(request.Path, token) switch
        {
            CdnPurgeOutcome.Completed => Results.NoContent(),
            CdnPurgeOutcome.Disabled => Results.Conflict(),
            CdnPurgeOutcome.InvalidPath => Results.BadRequest(),
            _ => Results.StatusCode(StatusCodes.Status502BadGateway),
        };
    }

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
