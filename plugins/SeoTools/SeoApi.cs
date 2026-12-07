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
        SeoAccountEndpoints.Map(api);
        api.MapGet("/bootstrap", BootstrapAsync);
        api.MapGet("/settings", static async (SeoStore store, CancellationToken cancellationToken) => Results.Json(await store.GetAsync(cancellationToken), SeoJson.Default.SeoSettings))
            .RequireCapability(SeoToolsPlugin.Manage);
        api.MapPut("/settings", SettingsAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/dashboard", static async (string? type, string? taxonomy, long? term, SeoContentAdmin admin, CancellationToken cancellationToken) =>
            Results.Json(await admin.DashboardAsync(type, taxonomy, term, cancellationToken))).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/assessment/{id:long}", ReadAssessmentAsync);
        api.MapGet("/links/{id:long}", ReadLinksAsync);
        api.MapPost("/links/rebuild", static async (HttpContext http) =>
        {
            _ = await SeoLinkBackfill.QueueAsync(http.RequestServices, http.RequestAborted);
            return Results.NoContent();
        }).RequireCapability(SeoToolsPlugin.Manage);
        api.MapPost("/assessment", PreviewAssessmentAsync);
        api.MapPost("/terms/{taxonomy}/{id:long}/assessment", SeoTermAdmin.PreviewAsync);
        api.MapGet("/bulk", static async (string? type, string? search, string? status, string? quality, string? readability, string? image, string? taxonomy, long? term,
            string? field, string? ids, int? page, SeoContentAdmin admin, CancellationToken cancellationToken) =>
            Results.Json(await admin.BulkListAsync(type, search, status, quality, readability, image, taxonomy, term, field, ids, Math.Clamp(page ?? 1, 1, 1000000), cancellationToken)))
            .RequireCapability(SeoToolsPlugin.Bulk);
        api.MapPost("/bulk", static async (HttpContext http, SeoContentAdmin admin) =>
            Results.Json(await admin.BulkSaveAsync(await ReadAsync(http, SeoJson.Default.SeoBulkRequest, ConfigurationLimit), http.RequestAborted))).RequireCapability(SeoToolsPlugin.Bulk);
        api.MapGet("/export", ExportAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapPost("/import/preview", static (HttpContext http, SeoTransfer transfer) => ImportAsync(http, transfer, true)).RequireCapability(SeoToolsPlugin.Manage);
        api.MapPost("/import", static (HttpContext http, SeoTransfer transfer) => ImportAsync(http, transfer, false)).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/robots", RobotsAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/llms/pages", LlmsPagesAsync).RequireCapability(SeoToolsPlugin.Manage);
        api.MapGet("/head", HeadAsync);
    }

    private static async Task<IResult> ReadAssessmentAsync(long id, HttpContext http, IContentStore contents, IContentTypeRegistry types,
        IContentAuthorizer authorizer, SeoAssessmentStore assessments, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return CapabilityEndpointExtensions.Unauthenticated();
        if (await contents.GetAsync(id, cancellationToken) is not { } content ||
            types.Find(content.Type) is not { } type || !SeoToolsPlugin.IsManagedType(type))
        {
            return Results.NotFound();
        }
        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
            return CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Edit, content.Type, content));
        return Results.Json(await assessments.GetAsync(content, cancellationToken), SeoJson.Default.SeoAssessment);
    }

    private static async Task<IResult> ReadLinksAsync(long id, HttpContext http, IContentStore contents, IContentTypeRegistry types,
        IContentAuthorizer authorizer, SeoLinkGraph links, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return CapabilityEndpointExtensions.Unauthenticated();
        if (await contents.GetAsync(id, cancellationToken) is not { } content
            || types.Find(content.Type) is not { } type || !SeoToolsPlugin.IsManagedType(type))
        {
            return Results.NotFound();
        }
        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
            return CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Edit, content.Type, content));
        return Results.Json(await links.ReadAsync(content, cancellationToken), SeoJson.Default.SeoLinkCounts);
    }

    private static async Task<IResult> PreviewAssessmentAsync(HttpContext http, IContentStore contents, IContentTypeRegistry types,
        IContentAuthorizer authorizer, ISiteInfo site, SeoAssessmentStore assessments, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return CapabilityEndpointExtensions.Unauthenticated();
        var draft = await ReadAsync(http, SeoJson.Default.SeoAssessmentInput, ConfigurationLimit);
        if (string.IsNullOrWhiteSpace(draft.Type) || types.Find(draft.Type) is not { } type || !SeoToolsPlugin.IsManagedType(type))
            return Results.NotFound();
        if (draft.Id < 0 || draft.FeaturedMediaId is <= 0 || draft.Body is null || draft.Body.Blocks is null || draft.Title is null || draft.Slug is null ||
            draft.SeoTitle is null || draft.Description is null || draft.Keyphrase is null)
        {
            throw new InvalidDataException("The analysis draft is invalid.");
        }

        Content snapshot;
        if (draft.Id == 0)
        {
            if (!await authorizer.CanCreateAsync(http.User, draft.Type, cancellationToken))
                return CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Create, draft.Type, null));
            draft.Locale = site.Current.Locale;
            var now = clock.GetUtcNow();
            snapshot = new Content
            {
                Id = 0,
                Uid = Guid.Empty,
                Type = draft.Type,
                Status = ContentStatus.Draft,
                Locale = draft.Locale,
                Slug = draft.Slug,
                Title = draft.Title,
                CreatedAt = now,
                UpdatedAt = now,
                Version = -1,
                CommentsOpen = false,
            };
        }
        else
        {
            if (await contents.GetAsync(draft.Id, cancellationToken) is not { } content || content.Type != draft.Type)
                return Results.NotFound();
            if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
                return CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Edit, content.Type, content));
            draft.Locale = content.Locale;
            snapshot = content;
            var saved = SeoAssessmentInput.From(content);
            var draftUrl = string.IsNullOrWhiteSpace(draft.FeaturedImageUrl) ? null : draft.FeaturedImageUrl.Trim();
            var draftAlt = draftUrl is null || string.IsNullOrWhiteSpace(draft.FeaturedImageAlt) ? null : draft.FeaturedImageAlt.Trim();
            if (saved.Title == draft.Title && Uri.UnescapeDataString(saved.Slug) == Uri.UnescapeDataString(draft.Slug) && saved.SeoTitle == draft.SeoTitle &&
                saved.Description == draft.Description && saved.Keyphrase == draft.Keyphrase && saved.Cornerstone == draft.Cornerstone &&
                saved.Body.Equals(draft.Body) && (!draft.HasFeaturedMediaId || saved.FeaturedMediaId == draft.FeaturedMediaId) &&
                (!draft.HasFeaturedImageUrl || saved.FeaturedImageUrl == draftUrl) &&
                (!draft.HasFeaturedImageAlt || saved.FeaturedImageAlt == draftAlt) &&
                (!draft.HasExcerpt || (saved.Excerpt ?? "") == (draft.Excerpt ?? "")) &&
                (!draft.HasTemplate || saved.Template == draft.Template))
            {
                return Results.Json(await assessments.GetAsync(content, cancellationToken), SeoJson.Default.SeoAssessment);
            }
        }
        var fields = new Dictionary<string, JsonElement>(snapshot.Fields, StringComparer.Ordinal)
        {
            [SeoFields.Title] = JsonSerializer.SerializeToElement(draft.SeoTitle, SeoJson.Default.String),
            [SeoFields.Description] = JsonSerializer.SerializeToElement(draft.Description, SeoJson.Default.String),
            [SeoFields.Keyphrase] = JsonSerializer.SerializeToElement(draft.Keyphrase, SeoJson.Default.String),
            [SeoFields.Cornerstone] = JsonSerializer.SerializeToElement(draft.Cornerstone, SeoJson.Default.Boolean),
        };
        var nextMediaId = draft.HasFeaturedMediaId ? draft.FeaturedMediaId : snapshot.FeaturedMediaId;
        var nextImageUrl = draft.HasFeaturedImageUrl
            ? (string.IsNullOrWhiteSpace(draft.FeaturedImageUrl) ? null : draft.FeaturedImageUrl.Trim())
            : snapshot.FeaturedImageUrl;
        var nextImageAlt = draft.HasFeaturedImageAlt
            ? (string.IsNullOrWhiteSpace(draft.FeaturedImageAlt) ? null : draft.FeaturedImageAlt.Trim())
            : snapshot.FeaturedImageAlt;
        if (draft.HasFeaturedMediaId && draft.FeaturedMediaId is > 0 && !draft.HasFeaturedImageUrl)
        {
            nextImageUrl = null;
            nextImageAlt = null;
        }
        else if (draft.HasFeaturedImageUrl && nextImageUrl is not null && !draft.HasFeaturedMediaId)
        {
            nextMediaId = null;
        }
        if (nextImageUrl is null)
            nextImageAlt = null;
        snapshot = snapshot with
        {
            Title = draft.Title,
            Slug = draft.Slug,
            Body = draft.Body,
            Fields = fields,
            Excerpt = draft.HasExcerpt ? draft.Excerpt : snapshot.Excerpt,
            FeaturedMediaId = nextMediaId,
            FeaturedImageUrl = nextImageUrl,
            FeaturedImageAlt = nextImageAlt,
            Template = draft.HasTemplate ? draft.Template : snapshot.Template,
        };
        return Results.Json(await assessments.PreviewAsync(draft, snapshot, cancellationToken), SeoJson.Default.SeoAssessment);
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
        IContentTypeRegistry types, ITaxonomyRegistry taxonomies,
        ICapabilityChecker checker, IStringLocalizerFactory localizers)
    {
        var cancellationToken = http.RequestAborted;
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        var manage = await checker.HasAsync(http.User, SeoToolsPlugin.Manage, cancellationToken);
        if (!manage && !await checker.HasAsync(http.User, SeoToolsPlugin.Bulk, cancellationToken))
            return CapabilityEndpointExtensions.Forbidden([SeoToolsPlugin.Manage, SeoToolsPlugin.Bulk]);

        var site = sites.Current;
        var reading = await options.ReadingAsync(cancellationToken);
        var settings = await store.GetAsync(cancellationToken);
        var typeItems = new JsonArray();
        var managed = types.All.Where(SeoToolsPlugin.IsManagedType).ToArray();
        foreach (var type in managed)
        {
            var rule = settings.ForType(type.Name);
            settings.ContentTypes.TryAdd(type.Name, rule);
            typeItems.Add(Item(type.Name, localizers.Create(type.PluginId, "")[type.Label].Value));
        }
        var taxonomyItems = new JsonArray();
        foreach (var taxonomy in taxonomies.All.Where(static taxonomy => taxonomy.IsPublic && taxonomy.Archive is not null))
        {
            settings.Taxonomies.TryAdd(taxonomy.Name, settings.ForTaxonomy(taxonomy.Name));
            var item = Item(taxonomy.Name, localizers.Create(taxonomy.PluginId, "")[taxonomy.Label].Value);
            item["types"] = new JsonArray(managed.Where(taxonomy.AppliesTo).Select(static type => (JsonNode?)type.Name).ToArray());
            taxonomyItems.Add(item);
        }

        var configuration = manage ? JsonSerializer.SerializeToNode(settings, SeoJson.Default.SeoSettings) : new JsonObject
        {
            ["features"] = new JsonObject
            {
                ["seoAnalysis"] = settings.Features.SeoAnalysis,
                ["metaKeywords"] = settings.Features.MetaKeywords,
            },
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
        });

        static JsonObject Item(string name, string label) => new() { ["name"] = name, ["label"] = label };
    }

    private static async Task<IResult> LlmsPagesAsync(string? search, int? page, SeoStore store, ISiteInfo sites, ISiteOptions options,
        IContentStore contents, IPermalinkRouter router, CancellationToken cancellationToken)
    {
        if (search?.Length > 250)
            throw new InvalidDataException("The content filter is invalid.");
        const int size = 25;
        var requested = Math.Clamp(page ?? 1, 1, 1000000);
        var offset = (requested - 1) * size;
        var settings = await store.GetAsync(cancellationToken);
        var reading = await options.ReadingAsync(cancellationToken);
        var site = sites.Current;
        var items = new JsonArray();
        var selected = new JsonArray();
        var total = 0;
        var query = ContentQuery.For("page").WithStatus(ContentStatus.Published).OrderBy(ContentOrder.TitleAscending) with { Search = search?.Trim() };
        for (var batch = 1; ; batch++)
        {
            var result = await contents.QueryAsync(query.Paged(batch, ContentQuery.MaxPageSize), cancellationToken);
            foreach (var content in result.Items)
            {
                if (Eligible(content) is not { } url)
                    continue;
                if (total >= offset && items.Count < size)
                    items.Add(Row(content.Id, content.Title, url));
                total++;
            }
            if (!result.HasNext || result.Items.Count == 0)
                break;
        }
        foreach (var id in settings.LlmsPages)
        {
            var content = await contents.GetAsync(id, cancellationToken);
            var readable = content is { Type: "page", IsPublished: true, IsProtected: false };
            selected.Add(Row(id, readable ? content!.Title : null, readable ? Eligible(content!) : null));
        }
        return Results.Json(new JsonObject { ["items"] = items, ["selected"] = selected, ["total"] = total, ["page"] = requested, ["pageSize"] = size });

        string? Eligible(Content content) => content.Type == "page" ? SeoDiscovery.IndexableContentUrl(content, settings, reading, site, router) : null;
        static JsonObject Row(long id, string? title, string? url) => new() { ["id"] = id, ["title"] = title, ["url"] = url, ["eligible"] = url is not null };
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
        return Results.Json(new JsonObject { ["rules"] = settings.RobotsRules, ["version"] = settings.Version, ["text"] = SeoDiscovery.Robots(sites.Current.ForPublic(), settings, visible) });
    }

    private static async Task<IResult> HeadAsync(long? id, string? url, SeoStore store, SeoMetadata metadata, IContentStore contents,
        ISiteInfo sites, IPermalinkRouter router, ISiteOptions options, CancellationToken cancellationToken)
    {
        if (!(await store.GetAsync(cancellationToken)).Features.MetadataApi)
            return Results.NotFound();
        var (content, page) = id is > 0 ? (await contents.GetAsync(id.Value, cancellationToken), 1)
            : await FindPublicAsync(url, contents, sites.Current, router, options, cancellationToken);
        if (content is null || await metadata.ForContentAsync(content, page, cancellationToken) is not { } resolved)
            return Results.NotFound();

        var head = resolved.Page;
        var html = new StringBuilder("<title>").Append(Html.Escape(head.Title)).Append("</title>\n");
        if (head.Description is { } description)
            html.Append("<meta name=\"description\" content=\"").Append(Html.Escape(description)).Append("\">\n");
        if (head.Canonical is { } canonical)
            html.Append("<link rel=\"canonical\" href=\"").Append(Html.Escape(canonical)).Append("\">\n");
        html.Append(head.Extra.Value);
        return Results.Json(new JsonObject { ["status"] = 200, ["html"] = html.ToString(), ["title"] = head.Title, ["description"] = head.Description, ["keywords"] = resolved.Keywords, ["canonical"] = head.Canonical });
    }

    private static async Task<(Content? Content, int Page)> FindPublicAsync(string? url, IContentStore contents, SiteInfo site,
        IPermalinkRouter router, ISiteOptions options, CancellationToken cancellationToken)
    {
        var publicSite = site.ForPublic();
        if (SeoText.Url(publicSite, url) is not { } address)
            return default;
        var target = new Uri(address);
        var authority = target.GetLeftPart(UriPartial.Authority);
        var matchesPublic = Uri.TryCreate(publicSite.Url, UriKind.Absolute, out var publicHome)
            && string.Equals(authority, publicHome.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
        var matchesPrimary = Uri.TryCreate(site.Url, UriKind.Absolute, out var primaryHome)
            && string.Equals(authority, primaryHome.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
        if (!matchesPublic && !matchesPrimary)
            return default;
        var query = new QueryCollection(QueryHelpers.ParseQuery(target.Query));
        var route = router.Match(target.AbsolutePath, query);
        if (route.Kind == RouteKind.FrontPage && (await options.ReadingAsync(cancellationToken)) is { FrontPage: FrontPageMode.Page, FrontPageId: { } id })
        {
            var page = int.TryParse(query["page"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0
                ? number : route.Page;
            return (await contents.GetAsync(id, cancellationToken), page);
        }
        if (route.Kind == RouteKind.Singular && route.ContentId is { } contentId)
        {
            var content = await contents.GetAsync(contentId, cancellationToken);
            return content is not null && route.Types.Contains(content.Type, StringComparer.Ordinal) ? (content, route.Page) : default;
        }
        if (route.Kind != RouteKind.Singular || string.IsNullOrEmpty(route.Slug))
            return default;
        foreach (var type in route.Types)
        {
            if (await contents.FindAsync(type, route.Slug, cancellationToken) is { IsPublished: true, IsProtected: false } item
                && router.PermalinkFor(item) is { } permalink)
            {
                var path = target.AbsolutePath.TrimEnd('/');
                var canonical = permalink.TrimEnd('/');
                if (string.Equals(path, canonical, StringComparison.Ordinal) || (route.Page > 1
                    && string.Equals(path, FormattableString.Invariant($"{canonical}/page/{route.Page}"), StringComparison.Ordinal)))
                {
                    return (item, route.Page);
                }
            }
        }
        return default;
    }

    internal static async Task<T> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> type, int limit) where T : class
    {
        if (!http.Request.HasJsonContentType())
            throw new BadHttpRequestException("The request must use application/json.", StatusCodes.Status415UnsupportedMediaType);
        if (http.Request.ContentLength > limit)
            throw new BadHttpRequestException("Request too large", StatusCodes.Status413PayloadTooLarge);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body && (body.MaxRequestBodySize is null || body.MaxRequestBodySize > limit))
            body.MaxRequestBodySize = limit;
        return await JsonSerializer.DeserializeAsync(http.Request.Body, type, http.RequestAborted) ?? throw new JsonException();
    }

    internal static IResult Error(HttpContext http, int statusCode, string detail)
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
