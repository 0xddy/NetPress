using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api;
using NetPress.Caching;
using NetPress.Users;

namespace NetPress.Plugins.TurboCache;

internal static class TurboApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });

        api.MapGet("/overview", OverviewAsync).RequireCapability();
        api.MapGet("/settings", GetSettingsAsync).RequireCapability();
        api.MapPut("/settings", SaveSettingsAsync).RequireCapability(TurboCachePlugin.Manage);
        api.MapPost("/preset/{name}", ApplyPresetAsync).RequireCapability(TurboCachePlugin.Manage);
        api.MapPost("/purge", PurgeAsync).RequireCapability(TurboCachePlugin.Purge);
        api.MapGet("/inspect", InspectAsync).RequireCapability();
        api.MapPost("/warm", WarmAsync).RequireCapability(TurboCachePlugin.Manage);
        api.MapPost("/cdn/purge", PurgeCdnAsync).RequireCapability(TurboCachePlugin.Purge);
    }

    private static async Task<IResult> OverviewAsync(
        HttpContext http,
        TurboSettingsStore settings,
        TurboEdgeEngine edge,
        ICapabilityChecker capabilities)
    {
        if (!await HasAnyAccessAsync(http, capabilities))
            return CapabilityEndpointExtensions.Forbidden([]);

        var config = await settings.ReadAsync(http.RequestAborted);
        return Results.Json(edge.GetOverview(config), TurboCacheJson.Default.TurboOverviewView);
    }

    private static async Task<IResult> GetSettingsAsync(
        HttpContext http,
        TurboSettingsStore settings,
        TurboCdnService cdn,
        ISharedObjectCacheControl? objectControl,
        IEnumerable<IObjectCacheGroup> groups,
        ICapabilityChecker capabilities)
    {
        var canConfigure = await capabilities.HasAsync(http.User, TurboCachePlugin.Manage, http.RequestAborted);
        var canPurge = await capabilities.HasAsync(http.User, TurboCachePlugin.Purge, http.RequestAborted);
        if (!canConfigure && !canPurge)
            return CapabilityEndpointExtensions.Forbidden([]);

        var config = await settings.ReadAsync(http.RequestAborted);
        return BuildSettingsResult(config, settings, cdn, objectControl, groups, canConfigure, canPurge);
    }

    private static async Task<IResult> SaveSettingsAsync(
        HttpContext http,
        TurboSettingsStore settings,
        TurboCdnService cdn,
        ISharedObjectCacheControl? objectControl,
        IEnumerable<IObjectCacheGroup> groups,
        ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        TurboSettingsEdit? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(TurboCacheJson.Default.TurboSettingsEdit, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (edit is null || !ValidateEdit(edit, settings))
            return Results.BadRequest();

        if (edit.ExcludedPaths is { } paths)
            edit.ExcludedPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (edit.ExcludedQueryPaths is { } queryPaths)
            edit.ExcludedQueryPaths = queryPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var updated = await settings.UpdateAsync(edit, http.RequestAborted);
        var canPurge = await capabilities.HasAsync(http.User, TurboCachePlugin.Purge, http.RequestAborted);
        return BuildSettingsResult(updated, settings, cdn, objectControl, groups, canConfigure: true, canPurge);
    }

    private static async Task<IResult> ApplyPresetAsync(
        string name,
        HttpContext http,
        TurboSettingsStore settings,
        TurboCdnService cdn,
        ISharedObjectCacheControl? objectControl,
        IEnumerable<IObjectCacheGroup> groups,
        ICapabilityChecker capabilities)
    {
        if (name is not ("safe" or "balanced" or "extreme"))
            return Results.BadRequest();

        var updated = await settings.ApplyPresetAsync(name, http.RequestAborted);
        var canPurge = await capabilities.HasAsync(http.User, TurboCachePlugin.Purge, http.RequestAborted);
        return BuildSettingsResult(updated, settings, cdn, objectControl, groups, canConfigure: true, canPurge);
    }

    private static async Task<IResult> PurgeAsync(
        HttpContext http,
        TurboSettingsStore settings,
        TurboCdnService cdn,
        CancellationToken cancellationToken)
    {
        try
        {
            var updated = await settings.PurgeAllAsync(cancellationToken);
            if (updated.CdnAutoPurgeOnClear && !string.Equals(updated.CdnProvider, "none", StringComparison.Ordinal))
            {
                _ = await cdn.PurgeAsync(updated, null, cancellationToken);
            }

            return Results.NoContent();
        }
        catch (TurboPurgeFailedException error)
        {
            var localizer = http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(TurboCachePlugin.Id, "");
            var detail = localizer is not null && localizer[error.Message] is { ResourceNotFound: false } found ? found.Value : error.Message;
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                detail: detail,
                extensions: error.ErrorCode is null ? null : new Dictionary<string, object?> { ["errorCode"] = error.ErrorCode });
        }
    }

    private static async Task<IResult> InspectAsync(
        string? path,
        HttpContext http,
        TurboSettingsStore settings,
        TurboEdgeEngine edge,
        ICapabilityChecker capabilities)
    {
        if (!await HasAnyAccessAsync(http, capabilities))
            return CapabilityEndpointExtensions.Forbidden([]);

        var target = string.IsNullOrWhiteSpace(path) ? "/" : path.Trim();
        if (!TurboPathRules.IsSitePath(target))
            return Results.BadRequest();

        var config = await settings.ReadAsync(http.RequestAborted);
        return Results.Json(edge.Inspect(target, config), TurboCacheJson.Default.TurboUrlInspectView);
    }

    private static async Task<IResult> WarmAsync(HttpContext http, TurboWarmer warmer, CancellationToken cancellationToken)
    {
        var (result, executed) = await warmer.TryWarmSiteAsync(cancellationToken);
        http.Response.Headers["X-NetPress-Long-Op"] = executed ? "1" : "0";
        return Results.Json(result, TurboCacheJson.Default.TurboWarmResultView);
    }

    private static async Task<IResult> PurgeCdnAsync(
        HttpContext http,
        TurboSettingsStore settings,
        TurboCdnService cdn)
    {
        TurboCdnPurgeRequest? payload = null;
        if (http.Request.HasJsonContentType() && http.Request.ContentLength != 0)
        {
            try
            {
                payload = await http.Request.ReadFromJsonAsync(TurboCacheJson.Default.TurboCdnPurgeRequest, http.RequestAborted);
            }
            catch (JsonException)
            {
                var localizer = http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(TurboCachePlugin.Id, "");
                const string key = "Invalid JSON payload for CDN purge.";
                var message = localizer is not null && localizer[key] is { ResourceNotFound: false } found ? found.Value : key;
                return Results.BadRequest(new TurboCdnPurgeView(false, "none", message));
            }
        }

        var config = await settings.ReadAsync(http.RequestAborted);
        var result = await cdn.PurgeAsync(config, payload?.Paths, http.RequestAborted);
        return result.Accepted
            ? Results.Json(result, TurboCacheJson.Default.TurboCdnPurgeView)
            : Results.BadRequest(result);
    }

    private static IResult BuildSettingsResult(
        TurboConfiguration config,
        TurboSettingsStore settings,
        TurboCdnService cdn,
        ISharedObjectCacheControl? objectControl,
        IEnumerable<IObjectCacheGroup> groups,
        bool canConfigure,
        bool canPurge)
    {
        var provider = TurboSettingsStore.NormalizeCdnProvider(config.CdnProvider);
        var tokenSaved = !string.IsNullOrWhiteSpace(config.ProtectedCdnApiToken);
        var tokenFromConfig = cdn.HasDeploymentToken(provider, config.CdnWebhookUrl);
        var tokenConfigured = tokenSaved || tokenFromConfig;
        var safeConfig = config with
        {
            CdnProvider = provider,
            CdnResourceId = TurboCdnService.EffectiveResourceId(config),
            ProtectedCdnApiToken = null,
        };

        return Results.Json(new TurboSettingsView
        {
            Settings = safeConfig,
            AvailableStorage = settings.AvailableStorage(),
            ObjectProvider = objectControl?.Provider,
            ObjectGroups = [.. groups.Where(static g => g.Scope == ObjectCacheScope.SiteShared).Select(static g => g.Id).Order(StringComparer.Ordinal)],
            CdnTokenSaved = tokenSaved,
            CdnTokenFromConfig = tokenFromConfig,
            CdnTokenConfigured = tokenConfigured,
            CloudflareTokenConfigured = cdn.HasDeploymentToken("cloudflare") || (provider == "cloudflare" && tokenSaved),
            CanConfigure = canConfigure,
            CanPurge = canPurge,
        }, TurboCacheJson.Default.TurboSettingsView);
    }

    private static async Task<bool> HasAnyAccessAsync(HttpContext http, ICapabilityChecker capabilities) =>
        await capabilities.HasAsync(http.User, TurboCachePlugin.Manage, http.RequestAborted)
        || await capabilities.HasAsync(http.User, TurboCachePlugin.Purge, http.RequestAborted);

    private static bool ValidateEdit(TurboSettingsEdit edit, TurboSettingsStore settings)
    {
        if (edit.LifetimeSeconds is < 1 or > 86400
            || edit.SwrGraceSeconds is < 0 or > 86400
            || edit.MaxMemoryMb is < 8 or > 1024
            || edit.BrowserMaxAgeSeconds is < 0 or > 86400
            || edit.AssetMaxAgeSeconds is < 0 or > 31536000
            || edit.LazyEagerCount is < 0 or > 12
            || edit.ImageQuality is < 40 or > 100
            || edit.ReadLifetimeSeconds is < 1 or > 86400
            || edit.ObjectLifetimeSeconds is < 1 or > 86400)
        {
            return false;
        }

        if (edit.Storage is { } storage && settings.Output(storage) is null)
            return false;

        if (edit.SpeculationMode is { } mode && mode is not ("off" or "prefetch" or "prerender"))
            return false;

        if (edit.ExcludedPaths is { } paths && (paths.Length > 64 || paths.Any(static path => !TurboPathRules.IsExclusion(path))))
            return false;

        if (edit.ExcludedQueryPaths is { } qPaths && (qPaths.Length > 64 || qPaths.Any(static path => !TurboPathRules.IsExclusion(path))))
            return false;

        if (edit.RequestGroups is { } groups && !RequestCacheGroups.Valid(groups))
            return false;

        if (edit.CdnOrigin is { Length: > 0 } origin
            && !IsAllowedExternalOrigin(origin))
        {
            return false;
        }

        if (edit.CdnProvider is { } provider && !TurboCdnService.IsSupportedProvider(provider))
            return false;

        if (edit.CdnResourceId is { } resourceId && !IsValidResourceId(resourceId))
            return false;

        if (edit.CloudflareZoneId is { } zoneId && !IsValidResourceId(zoneId))
            return false;

        if (edit.CdnApiToken is { } token && (token.Length > 4096 || token.Any(char.IsControl)))
            return false;

        if (edit.ClearCdnApiToken == true && !string.IsNullOrWhiteSpace(edit.CdnApiToken))
            return false;

        if (edit.CdnWebhookUrl is { Length: > 0 } webhook
            && (webhook.Length > 2048 || !IsAllowedExternalOrigin(webhook)))
        {
            return false;
        }

        return true;
    }

    private static bool IsAllowedExternalOrigin(string value)
    {
        var trimmed = value.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            && uri.UserInfo.Length == 0;
    }

    private static bool IsValidResourceId(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= 128
            && !trimmed.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '?' or '#' or '&');
    }
}
