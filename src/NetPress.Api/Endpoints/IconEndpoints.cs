using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Icons;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>编辑器图标目录：具备任一内容类型编辑能力才可读取；仅返回已登记和已清洗的 SVG。</summary>
public static class IconEndpoints
{
    /// <summary>映射图标及集合的只读目录。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/icons", ListAsync).WithName("ListIcons").WithTags("图标"); // i18n: ignore
        api.MapGet("/icons/{collection}", ListAsync).WithName("ListCollectionIcons").WithTags("图标"); // i18n: ignore
        api.MapGet("/icons/{collection}/{icon}", GetAsync).WithName("GetIcon").WithTags("图标"); // i18n: ignore
        api.MapGet("/icon-collections", CollectionsAsync).WithName("ListIconCollections").WithTags("图标"); // i18n: ignore
        api.MapGet("/icon-collections/{slug}", CollectionAsync).WithName("GetIconCollection").WithTags("图标"); // i18n: ignore
    }

    private static async Task<IResult> ListAsync(HttpContext http, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (await PermissionAsync(http, cancellationToken) is { } denied)
            return denied;
        var registry = http.RequestServices.GetService<IIconRegistry>();
        var collection = (http.Request.RouteValues["collection"]?.ToString() ?? http.Request.Query["collection"].ToString()).Trim();
        if (collection.Length > 0 && registry?.FindCollection(collection) is null)
            return Problems.NotFound("IconLibrary.CollectionMissing", collection);
        var search = http.Request.Query["search"].ToString().Trim();
        var values = registry?.All ?? [];
        return Results.Ok(values.Where(value => collection.Length == 0 || value.Collection == collection)
            .Select(value => Response(value, factory))
            .Where(value => search.Length == 0 || value.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || value.Label.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToArray());
    }

    private static async Task<IResult> GetAsync(HttpContext http, string collection, string icon, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (await PermissionAsync(http, cancellationToken) is { } denied)
            return denied;
        var value = http.RequestServices.GetService<IIconRegistry>()?.Find(collection + "/" + icon);
        return value is null ? Problems.NotFound("IconLibrary.IconMissing", collection + "/" + icon) : Results.Ok(Response(value, factory));
    }

    private static async Task<IResult> CollectionsAsync(HttpContext http, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (await PermissionAsync(http, cancellationToken) is { } denied)
            return denied;
        return Results.Ok((http.RequestServices.GetService<IIconRegistry>()?.Collections ?? []).Select(value => Response(value, factory)).ToArray());
    }

    private static async Task<IResult> CollectionAsync(HttpContext http, string slug, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        if (await PermissionAsync(http, cancellationToken) is { } denied)
            return denied;
        var value = http.RequestServices.GetService<IIconRegistry>()?.FindCollection(slug);
        return value is null ? Problems.NotFound("IconLibrary.CollectionMissing", slug) : Results.Ok(Response(value, factory));
    }

    private static async Task<IResult?> PermissionAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
            return CapabilityEndpointExtensions.Unauthenticated();
        var types = http.RequestServices.GetRequiredService<NetPress.Contents.IContentTypeRegistry>();
        var required = types.All.Select(static type => Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit)).Distinct(StringComparer.Ordinal).ToArray();
        var granted = await http.RequestServices.GetRequiredService<ICapabilityChecker>().CapabilitiesAsync(http.User, cancellationToken);
        return required.Any(granted.Contains) ? null : CapabilityEndpointExtensions.Forbidden(required);
    }

    private static IconResponse Response(IconDefinition value, IStringLocalizerFactory factory) => new()
    {
        Name = value.Name,
        Label = ApiText.Translate(factory.Create(value.PluginId, string.Empty), value.Label),
        Content = value.Content,
        Collection = value.Collection,
    };

    private static IconCollectionResponse Response(IconCollectionDefinition value, IStringLocalizerFactory factory) => new()
    {
        Slug = value.Slug,
        Label = ApiText.Translate(factory.Create(value.PluginId, string.Empty), value.Label),
        Description = ApiText.Translate(factory.Create(value.PluginId, string.Empty), value.Description),
    };
}
