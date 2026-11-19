using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Jobs;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

internal static class TotalCacheApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });
        api.MapGet("/settings", static (HttpContext http, PageCacheSettingsStore settings, ICapabilityChecker capabilities) =>
            ViewAsync(http, settings, capabilities)).RequireCapability();
        api.MapPut("/settings", SaveAsync).RequireCapability(TotalCachePlugin.Manage);
        api.MapPost("/purge", static async (PageCacheSettingsStore settings, CancellationToken cancellationToken) =>
        {
            await settings.UpdateAsync(null, cancellationToken);
            return Results.NoContent();
        }).RequireCapability(TotalCachePlugin.Purge);
        api.MapPost("/preload", StartPreloadAsync).RequireCapability(TotalCachePlugin.Manage);
        api.MapGet("/preload/{id:long}", PreloadStatusAsync).RequireCapability(TotalCachePlugin.Manage);
        ObjectCacheApi.Map(api);
        ReadCacheApi.Map(api);
        RegenerationApi.Map(api);
        AssetDeliveryApi.Map(api);
        ResourceDeliveryApi.Map(api);
    }

    private static async Task<IResult> SaveAsync(HttpContext http, PageCacheSettingsStore settings, ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        PageCacheEdit? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(TotalCacheJson.Default.PageCacheEdit, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (edit?.Enabled is null || edit.LifetimeSeconds is null or < 1 or > 86400 || edit.PreloadBatchSize is < 1 or > 50
            || edit.RegenerationDelaySeconds is < 1 or > 3600
            || (edit.Storage is { } storage && settings.Output(storage) is null)
            || (edit.SitemapPath is { } sitemap && (!CachePathRules.IsSitePath(sitemap) || sitemap.Contains('*', StringComparison.Ordinal)))
            || (edit.ExcludedPaths is { } paths && (paths.Length > 64 || paths.Any(static path => !CachePathRules.IsExclusion(path)))))
        {
            return Results.BadRequest();
        }
        if (edit.ExcludedPaths is { } rules)
            edit.ExcludedPaths = rules.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var updated = await settings.UpdateAsync(edit, http.RequestAborted);
        return await ViewAsync(http, settings, capabilities, updated);
    }

    private static async Task<IResult> ViewAsync(HttpContext http, PageCacheSettingsStore settings, ICapabilityChecker capabilities,
        PageCacheConfiguration? configuration = null)
    {
        var canConfigure = await capabilities.HasAsync(http.User, TotalCachePlugin.Manage, http.RequestAborted);
        var canPurge = await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, http.RequestAborted);
        if (!canConfigure && !canPurge)
            return CapabilityEndpointExtensions.Forbidden([]);
        configuration ??= await settings.ReadAsync(http.RequestAborted);
        var available = SitemapPreloadAddress.Resolve(http.RequestServices) is not null;
        return Results.Json(new PageCacheView(configuration.Enabled, configuration.LifetimeSeconds, canConfigure, canPurge,
            configuration.Storage, settings.AvailableStorage(), configuration.CacheArchives, configuration.ExcludedPaths,
            configuration.PreloadEnabled, configuration.SitemapPath, configuration.PreloadBatchSize, available,
            configuration.RegenerationEnabled, configuration.RegenerationDelaySeconds, available), TotalCacheJson.Default.PageCacheView);
    }

    private static async Task<IResult> StartPreloadAsync(HttpContext http, PageCacheSettingsStore settings, IJobQueue queue)
    {
        var config = await settings.ReadAsync(http.RequestAborted);
        if (!config.Enabled || settings.Output(config.Storage) is null || SitemapPreloadAddress.Resolve(http.RequestServices) is null)
            return Results.Conflict();
        var job = await SitemapPreload.EnqueueAsync(queue, config, http.RequestAborted);
        return Results.Json(new PreloadJobView(job.Id, job.Status), TotalCacheJson.Default.PreloadJobView, statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> PreloadStatusAsync(long id, IJobQueue queue, CancellationToken cancellationToken)
    {
        var job = await queue.GetAsync(id, cancellationToken);
        return job is { PluginId: TotalCachePlugin.Id, Type: SitemapPreload.DiscoverJob or SitemapPreload.BatchJob }
            ? Results.Json(new PreloadJobView(job.Id, job.Status), TotalCacheJson.Default.PreloadJobView)
            : Results.NotFound();
    }
}
