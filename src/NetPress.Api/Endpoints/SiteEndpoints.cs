using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/settings/site</c>（站点设置）、<c>/api/v1/blocks</c>（区块类型与服务端预览）、<c>/api/v1/search</c>（跨公开类型搜索）。</summary>
public static class SiteEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var settings = api.MapGroup("/settings").WithTags("设置");
        settings.MapGet("/site", GetSite).WithName("GetSiteSettings");
        settings.MapPut("/site", UpdateSiteAsync).WithName("UpdateSiteSettings").RequireCapability(Capabilities.SiteSettings);
        SettingsPageEndpoints.Map(settings);

        var blocks = api.MapGroup("/blocks").WithTags("区块");
        blocks.MapGet("/", Types).WithName("ListBlockTypes");
        blocks.MapPost("/render", RenderAsync).WithName("RenderBlocks").WithSummary("服务端预览：清洗后渲染成 HTML（要登录）");

        api.MapGet("/search", SearchAsync).WithTags("搜索").WithName("Search").WithSummary("跨公开类型搜索已发布内容：q、page、pageSize");
    }

    private static IResult GetSite(SiteSnapshotProvider site)
    {
        var current = site.Current;
        return Results.Ok(new SiteSettingsResponse(current.Name, current.Description, current.PrimaryUrl, current.Locale, current.TimeZone, current.IsInstalled));
    }

    private static async Task<IResult> UpdateSiteAsync(SiteSettingsRequest body, SiteStore store, SiteSnapshotProvider site, CancellationToken cancellationToken)
    {
        var current = site.Current;
        var url = body.Url ?? current.PrimaryUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            return Problems.BadRequest("站点地址必须是 http(s) 绝对地址", ["url"]);
        }

        var timeZone = body.TimeZone ?? current.TimeZone;
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
        {
            return Problems.BadRequest($"时区 {timeZone} 不存在", ["timeZone"]);
        }

        var saved = await store.SaveAsync(body.Name ?? current.Name, url, body.Locale ?? current.Locale, timeZone, body.Description ?? current.Description, cancellationToken);
        site.Refresh();
        return Results.Ok(new SiteSettingsResponse(saved.Name, saved.Description, saved.PrimaryUrl, saved.Locale, saved.TimeZone, saved.IsInstalled));
    }

    private static IResult Types(IBlockRenderer renderer) => Results.Ok(new BlockTypesResponse(renderer.SupportedTypes));

    private static async Task<IResult> RenderAsync(HttpContext http, BlockRenderRequest body, IBlockRenderer renderer, IBlockSanitizer sanitizer, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var tree = sanitizer.Sanitize(body.Body ?? BlockTree.Empty, new SanitizeContext(await checker.HasAsync(http.User, Capabilities.HtmlUnfiltered, cancellationToken)));
        return Results.Ok(new BlockRenderResponse(renderer.Render(tree).ToString()));
    }

    private static async Task<IResult> SearchAsync(HttpContext http, IContentTypeRegistry types, IContentStore contents, IPermalinkRouter router, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = ContentEndpoints.Value(http.Request.Query["q"]) ?? ContentEndpoints.Value(http.Request.Query["search"]);
        if (string.IsNullOrWhiteSpace(q))
        {
            return Problems.BadRequest("要给搜索词 q");
        }

        var (page, size) = Paging.Read(http, ContentQuery.DefaultPageSize, options.MaxPageSize);
        var publicTypes = types.All.Where(static t => t.IsPublic).Select(static t => t.Name).ToList();
        if (publicTypes.Count == 0)
        {
            return Results.Ok(new PageResponse<SearchHit>([], page, size, 0));
        }

        var result = await contents.QueryAsync(new ContentQuery { Types = publicTypes, Statuses = [ContentStatus.Published], Search = q, Page = page, PageSize = size }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<SearchHit>([.. result.Items.Select(c => Mappers.ToHit(c, router))], result.Page, result.PageSize, result.Total));
    }
}
