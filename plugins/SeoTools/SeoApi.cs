using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>SEO 管理 API 与公开元数据读取。Cookie 写请求沿用宿主 CSRF 验证。</summary>
internal static class SeoApi
{
    private const int ConfigurationLimit = 2 * 1024 * 1024;
    private const int ImportRequestLimit = 12 * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(HandleProblemsAsync);
        api.MapGet("/bootstrap", BootstrapAsync);
        api.MapGet("/settings", static async (SeoStore store, CancellationToken cancellationToken) => Results.Json(await store.GetAsync(cancellationToken), SeoJson.Default.SeoSettings))
            .RequireCapability(SeoToolsPlugin.Manage);
        api.MapPut("/settings", SettingsAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/dashboard", static async (string? type, string? taxonomy, long? term, SeoContentAdmin admin, CancellationToken cancellationToken) =>
            Results.Json(await admin.DashboardAsync(type, taxonomy, term, cancellationToken))).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/bulk", static async (string? type, string? search, string? status, string? quality, int? page, SeoContentAdmin admin, CancellationToken cancellationToken) =>
            Results.Json(await admin.BulkListAsync(type, search, status, quality, Math.Clamp(page ?? 1, 1, 1000000), cancellationToken))).RequireCapability(SeoToolsPlugin.Bulk);
        api.MapPost("/bulk", static async (HttpContext http, SeoContentAdmin admin) =>
            Results.Json(await admin.BulkSaveAsync(await ReadAsync(http, SeoJson.Default.SeoBulkRequest, ConfigurationLimit), http.RequestAborted))).RequireCapability(SeoToolsPlugin.Bulk);
        api.MapGet("/export", ExportAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapPost("/import/preview", static (HttpContext http, SeoTransfer transfer) => ImportAsync(http, transfer, true)).RequireCapability(SeoToolsPlugin.Manage);
        api.MapPost("/import", static (HttpContext http, SeoTransfer transfer) => ImportAsync(http, transfer, false)).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/robots", RobotsAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/head", HeadAsync);
    }

    private static async ValueTask<object?> HandleProblemsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "private, no-store";
        try
        {
            return await next(context);
        }
        catch (BadHttpRequestException error)
        {
            return Error(http, error.StatusCode, "The request is invalid or exceeds the size limit.");
        }
        catch (JsonException)
        {
            return Error(http, 400, "The request does not contain valid JSON.");
        }
        catch (SeoTransferConflictException error)
        {
            return Error(http, 409, error.Message);
        }
        catch (InvalidDataException error)
        {
            return Error(http, 400, error.Message);
        }
    }

    private static async Task<IResult> BootstrapAsync(HttpContext http, SeoStore store, ISiteInfo sites, ISiteOptions options,
        IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IContentStore contents, IPermalinkRouter router,
        ICapabilityChecker checker, IStringLocalizerFactory localizers)
    {
        var cancellationToken = http.RequestAborted;
        var manage = await checker.HasAsync(http.User, SeoToolsPlugin.Manage, cancellationToken);
        if (!manage && !await checker.HasAsync(http.User, SeoToolsPlugin.Bulk, cancellationToken))
            return CapabilityEndpointExtensions.Forbidden([SeoToolsPlugin.Manage, SeoToolsPlugin.Bulk]);

        var site = sites.Current;
        var reading = await options.ReadingAsync(cancellationToken);
        var settings = await store.GetAsync(cancellationToken);
        var typeItems = new JsonArray();
        foreach (var type in types.All.Where(SeoToolsPlugin.IsManagedType))
        {
            var rule = settings.ForType(type.Name);
            settings.ContentTypes.TryAdd(type.Name, rule);
            typeItems.Add(Item(type.Name, localizers.Create(type.PluginId, "")[type.Label].Value));
        }
        var taxonomyItems = new JsonArray();
        foreach (var taxonomy in taxonomies.All.Where(static taxonomy => taxonomy.IsPublic && taxonomy.Archive is not null))
        {
            settings.Taxonomies.TryAdd(taxonomy.Name, settings.ForTaxonomy(taxonomy.Name));
            taxonomyItems.Add(Item(taxonomy.Name, localizers.Create(taxonomy.PluginId, "")[taxonomy.Label].Value));
        }

        var pages = new JsonArray();
        if (manage && types.Find("page") is not null)
        {
            var result = await contents.QueryAsync(ContentQuery.For("page").WithStatus(ContentStatus.Published).OrderBy(ContentOrder.TitleAscending).Paged(1, 200), cancellationToken);
            foreach (var page in result.Items.Where(static item => !item.IsProtected))
                pages.Add(new JsonObject { ["id"] = page.Id, ["title"] = page.Title, ["url"] = router.PermalinkFor(page) });
        }

        var configuration = manage ? JsonSerializer.SerializeToNode(settings, SeoJson.Default.SeoSettings) : new JsonObject
        {
            ["features"] = new JsonObject { ["seoAnalysis"] = settings.Features.SeoAnalysis },
            ["contentTypes"] = new JsonObject(settings.ContentTypes.Select(static rule => KeyValuePair.Create<string, JsonNode?>(rule.Key, new JsonObject { ["controls"] = rule.Value.Controls }))),
        };
        return Results.Json(new JsonObject
        {
            ["settings"] = configuration,
            ["site"] = new JsonObject
            {
                ["name"] = site.Name,
                ["description"] = site.Description,
                ["url"] = site.Url,
                ["locale"] = site.Locale,
                ["indexable"] = reading.SearchEngineVisible,
                ["frontPageId"] = reading.FrontPage == FrontPageMode.Page ? reading.FrontPageId : null,
                ["postsPageId"] = reading.FrontPage == FrontPageMode.Page ? reading.PostsPageId : null,
            },
            ["types"] = typeItems,
            ["taxonomies"] = taxonomyItems,
            ["pages"] = pages,
        });

        static JsonObject Item(string name, string label) => new() { ["name"] = name, ["label"] = label };
    }

    private static async Task<IResult> SettingsAsync(HttpContext http, SeoStore store)
    {
        var settings = await ReadAsync(http, SeoJson.Default.SeoSettings, ConfigurationLimit);
        var updated = await store.SaveAsync(settings, http.RequestAborted);
        return updated is not null ? Results.Json(updated, SeoJson.Default.SeoSettings)
            : Error(http, 409, "SEO settings have changed. Reload this page and try again.");
    }

    private static async Task<IResult> ExportAsync(SeoStore store, CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken);
        var document = new JsonObject
        {
            ["format"] = "netpress-seo-settings",
            ["schemaVersion"] = 1,
            ["settings"] = JsonSerializer.SerializeToNode(settings, SeoJson.Default.SeoSettings),
        };
        return Results.File(Encoding.UTF8.GetBytes(document.ToJsonString()), "application/json; charset=utf-8", "netpress-seo-settings.json");
    }

    private static async Task<IResult> ImportAsync(HttpContext http, SeoTransfer transfer, bool preview)
    {
        var input = await ReadAsync(http, SeoJson.Default.SeoImportRequest, ImportRequestLimit);
        return Results.Json(await transfer.RunAsync(input.Format, input.Content, input.Token, preview, http.RequestAborted));
    }

    private static async Task<IResult> RobotsAsync(SeoStore store, ISiteInfo sites, ISiteOptions options, CancellationToken cancellationToken)
    {
        var visible = (await options.ReadingAsync(cancellationToken)).SearchEngineVisible;
        var settings = await store.GetAsync(cancellationToken);
        return Results.Json(new JsonObject { ["rules"] = settings.RobotsRules, ["version"] = settings.Version, ["text"] = SeoDiscovery.Robots(sites.Current, settings, visible) });
    }

    private static async Task<IResult> HeadAsync(long? id, string? url, SeoStore store, SeoMetadata metadata, IContentStore contents,
        ISiteInfo sites, IPermalinkRouter router, ISiteOptions options, CancellationToken cancellationToken)
    {
        if (!(await store.GetAsync(cancellationToken)).Features.MetadataApi)
            return Results.NotFound();
        var content = id is > 0 ? await contents.GetAsync(id.Value, cancellationToken)
            : await FindPublicAsync(url, contents, sites.Current, router, options, cancellationToken);
        if (content is null || await metadata.ForContentAsync(content, cancellationToken) is not { } head)
            return Results.NotFound();

        var html = new StringBuilder("<title>").Append(Html.Escape(head.Title)).Append("</title>\n");
        if (head.Description is { } description)
            html.Append("<meta name=\"description\" content=\"").Append(Html.Escape(description)).Append("\">\n");
        if (head.Canonical is { } canonical)
            html.Append("<link rel=\"canonical\" href=\"").Append(Html.Escape(canonical)).Append("\">\n");
        html.Append(head.Extra.Value);
        return Results.Json(new JsonObject { ["status"] = 200, ["html"] = html.ToString(), ["title"] = head.Title, ["description"] = head.Description, ["canonical"] = head.Canonical });
    }

    private static async Task<Content?> FindPublicAsync(string? url, IContentStore contents, SiteInfo site, IPermalinkRouter router, ISiteOptions options, CancellationToken cancellationToken)
    {
        if (SeoText.Url(site, url) is not { } address || !Uri.TryCreate(site.Url, UriKind.Absolute, out var home))
            return null;
        var target = new Uri(address);
        if (!string.Equals(target.GetLeftPart(UriPartial.Authority), home.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return null;
        var path = target.AbsolutePath;
        var route = router.Match(path, new QueryCollection(QueryHelpers.ParseQuery(target.Query)));
        if (route.Kind == RouteKind.FrontPage && (await options.ReadingAsync(cancellationToken)) is { FrontPage: FrontPageMode.Page, FrontPageId: { } id })
            return await contents.GetAsync(id, cancellationToken);
        if (route.Kind == RouteKind.Singular && route.ContentId is { } contentId)
            return await contents.GetAsync(contentId, cancellationToken);
        if (route.Kind != RouteKind.Singular || string.IsNullOrEmpty(route.Slug))
            return null;
        foreach (var type in route.Types)
        {
            if (await contents.FindAsync(type, route.Slug, cancellationToken) is { IsPublished: true, IsProtected: false } item &&
                string.Equals(router.PermalinkFor(item)?.TrimEnd('/'), path.TrimEnd('/'), StringComparison.Ordinal))
            {
                return item;
            }
        }
        return null;
    }

    private static async Task<T> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> type, int limit) where T : class
    {
        if (http.Request.ContentLength > limit)
            throw new BadHttpRequestException("Request too large", StatusCodes.Status413PayloadTooLarge);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body && (body.MaxRequestBodySize is null || body.MaxRequestBodySize > limit))
            body.MaxRequestBodySize = limit;
        return await JsonSerializer.DeserializeAsync(http.Request.Body, type, http.RequestAborted) ?? throw new JsonException();
    }

    private static IResult Error(HttpContext http, int statusCode, string detail)
    {
        var localizer = http.RequestServices.GetRequiredService<IStringLocalizerFactory>().Create(SeoToolsPlugin.Id, "");
        return Results.Problem(statusCode: statusCode, detail: localizer[detail].Value);
    }
}

internal sealed class SeoImportRequest
{
    public string Format { get; set; } = "";
    public string Content { get; set; } = "";
    public string? Token { get; set; }
}
