using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Assets;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

internal static class AssetDeliveryApi
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/assets", ReadAsync).RequireCapability();
        api.MapPut("/assets", SaveAsync).RequireCapability(TotalCachePlugin.Manage);
        api.MapPost("/assets/purge", static async (AssetDeliverySettingsStore settings, CancellationToken token) =>
        {
            await settings.PurgeAsync(token);
            return Results.NoContent();
        }).RequireCapability(TotalCachePlugin.Purge);
    }

    private static Task<IResult> ReadAsync(HttpContext http, AssetDeliverySettingsStore settings,
        PageCacheSettingsStore pages, IAssetRegistry assets, ICapabilityChecker capabilities) =>
        ViewAsync(http, settings, pages, assets, capabilities);

    private static async Task<IResult> SaveAsync(HttpContext http, AssetDeliverySettingsStore settings, PageCacheSettingsStore pages,
        IAssetRegistry assets, ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        var token = http.RequestAborted;
        AssetDeliveryEdit? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(TotalCacheJson.Default.AssetDeliveryEdit, token);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (edit is null || edit.MinifyMode is not null and not ("auto" or "manual")
            || (edit.Storage is { } storage && pages.Output(storage) is null)
            || !ValidAge(edit.Assets) || !ValidAge(edit.Documents) || !ValidAge(edit.Media))
        {
            return Results.BadRequest();
        }

        var saved = await settings.SaveAsync(edit, assets, token);
        return saved is null ? Results.BadRequest() : await ViewAsync(http, settings, pages, assets, capabilities, saved);
    }

    private static bool ValidAge(AssetBrowserEdit? group) => group?.MaxAgeSeconds is not (< 0 or > AssetBrowserSettings.MaximumAgeSeconds);

    private static async Task<IResult> ViewAsync(HttpContext http, AssetDeliverySettingsStore settings, PageCacheSettingsStore pages,
        IAssetRegistry assets, ICapabilityChecker capabilities, AssetDeliverySettings? config = null)
    {
        var token = http.RequestAborted;
        var canConfigure = await capabilities.HasAsync(http.User, TotalCachePlugin.Manage, token);
        var canPurge = await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, token);
        if (!canConfigure && !canPurge)
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        config ??= await settings.ReadAsync(token);
        return Results.Json(new AssetDeliveryView(config.MinifyEnabled, config.MinifyMode, config.MinifyCss, config.MinifyJavaScript,
            config.MinifyHtml, config.MinifyInlineCss, config.MinifyInlineJavaScript, config.IncludedHandles, config.ExcludedHandles,
            config.Storage, config.BrowserEnabled, config.Assets, config.Documents, config.Media, pages.AvailableStorage(),
            assets.All.Select(static asset => asset.Handle).Order(StringComparer.Ordinal).ToArray(), canConfigure, canPurge),
            TotalCacheJson.Default.AssetDeliveryView);
    }
}
