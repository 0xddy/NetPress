using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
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
        if (edit?.Enabled is null || edit.LifetimeSeconds is null or < 1 or > 86400)
            return Results.BadRequest();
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
        return Results.Json(new PageCacheView(configuration.Enabled, configuration.LifetimeSeconds, canConfigure, canPurge), TotalCacheJson.Default.PageCacheView);
    }
}
