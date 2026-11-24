using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

internal static class ObjectCacheApi
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/object-cache", static (HttpContext http, ObjectCacheSettingsStore settings, ICapabilityChecker capabilities) =>
            ViewAsync(http, settings, capabilities)).RequireCapability();
        api.MapPut("/object-cache", SaveAsync).RequireCapability(TotalCachePlugin.Manage);
        api.MapPost("/purge/object", static (ObjectCacheSettingsStore objects, CancellationToken cancellationToken) =>
            PurgeAsync(objects, null, null, null, null, null, cancellationToken)).RequireCapability(TotalCachePlugin.Purge);
        api.MapPost("/purge/all", static (ObjectCacheSettingsStore objects, PageCacheSettingsStore pages, ReadCacheSettingsStore reads,
            AssetDeliverySettingsStore assets, ResourceDeliverySettingsStore delivery, CdnFullSiteDelivery fullSite, CancellationToken cancellationToken) =>
            PurgeAsync(objects, pages, reads, assets, delivery, fullSite, cancellationToken)).RequireCapability(TotalCachePlugin.Purge);
    }

    private static async Task<IResult> SaveAsync(HttpContext http, ObjectCacheSettingsStore settings, ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        ObjectCacheEdit? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(TotalCacheJson.Default.ObjectCacheEdit, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (edit?.Enabled is not { } enabled || edit.LifetimeSeconds is < 1 or > 86400
            || edit.PurgeSchedule?.IsValid() == false || edit.NonPersistentGroups?.Any(static id => !IsGroupId(id)) == true)
        {
            return Results.BadRequest();
        }
        if (enabled && settings.Provider is null)
            return Results.Conflict();
        var excluded = edit.NonPersistentGroups?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var config = await settings.SaveAsync(enabled, edit.LifetimeSeconds, excluded, edit.PurgeSchedule, http.RequestAborted);
        return await ViewAsync(http, settings, capabilities, config);
    }

    private static bool IsGroupId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        var slash = id.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < id.Length - 1 && id.LastIndexOf('/') == slash && !id.Any(char.IsControl);
    }

    private static async Task<IResult> ViewAsync(HttpContext http, ObjectCacheSettingsStore settings, ICapabilityChecker capabilities,
        ObjectCacheConfiguration? configuration = null)
    {
        var token = http.RequestAborted;
        var canConfigure = await capabilities.HasAsync(http.User, TotalCachePlugin.Manage, token);
        var canPurge = await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, token);
        if (!canConfigure && !canPurge)
            return CapabilityEndpointExtensions.Forbidden([]);
        configuration ??= await settings.ReadAsync(token);
        return Results.Json(new ObjectCacheView(configuration.Enabled, configuration.LifetimeSeconds, configuration.NonPersistentGroups,
            settings.GroupIds(), settings.Provider, await settings.BackendStatusAsync(token), canConfigure, canPurge,
            configuration.PurgeSchedule, settings.TimeZone, await settings.NextPurgeAtAsync(configuration, token)),
            TotalCacheJson.Default.ObjectCacheView);
    }

    private static async Task<IResult> PurgeAsync(ObjectCacheSettingsStore objects, PageCacheSettingsStore? pages, ReadCacheSettingsStore? reads,
        AssetDeliverySettingsStore? assets, ResourceDeliverySettingsStore? delivery, CdnFullSiteDelivery? fullSite, CancellationToken cancellationToken)
    {
        var objectFailed = false;
        if ((await objects.ReadAsync(cancellationToken)).Enabled)
        {
            if (objects.Provider is null || !await objects.PurgeAsync(cancellationToken))
            {
                if (pages is null)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                objectFailed = true;
            }
        }
        else if (pages is null)
        {
            return Results.Conflict();
        }
        if (pages is not null)
            await pages.UpdateAsync(null, cancellationToken);
        if (reads is not null)
            await reads.SaveAsync(null, cancellationToken);
        if (assets is not null)
            await assets.PurgeAsync(cancellationToken);
        if (delivery is not null)
            await delivery.PurgeImagesAsync(cancellationToken);
        if (fullSite is not null)
            await fullSite.EnqueueInvalidationAsync(cancellationToken);
        return objectFailed ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : Results.NoContent();
    }
}
