using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/settings/site</c>（站点设置）、<c>/api/v1/blocks</c>（区块定义、主题预设与服务端预览）、
/// <c>/api/v1/embeds</c>（地址 → 嵌入）、<c>/api/v1/search</c>（跨公开类型搜索）。
/// </summary>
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
        settings.MapGet("/general", GetGeneralAsync).WithName("GetGeneralSettings")
            .WithSummary("常规设置：管理员邮箱、注册开关、新用户默认角色、日期与时间格式、一周开始于（要 settings:site）")
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapPut("/general", UpdateGeneralAsync).WithName("UpdateGeneralSettings")
            .WithSummary("改常规设置：只改给了的字段；角色要存在，日期 / 时间格式要能用，weekStart 是 0–6（要 settings:site）")
            .RequireCapability(Capabilities.SiteSettings);
        SettingsPageEndpoints.Map(settings);

        var blocks = api.MapGroup("/blocks").WithTags("区块");
        blocks.MapGet("/", Definitions).WithName("ListBlockDefinitions").WithSummary("全部区块定义：编辑器按它生成 schema 与控件");
        blocks.MapGet("/palette", Palette).WithName("GetBlockPalette").WithSummary("当前主题的颜色、字号、间距预设：编辑器的对应控件按它出选项（要登录）");
        blocks.MapPost("/render", RenderAsync).WithName("RenderBlocks").WithSummary("服务端预览：整棵树（tree）或单个区块（block + context），清洗后渲染成 HTML 与缓存标签（要登录）");

        api.MapPost("/embeds", ResolveEmbedAsync).WithTags("区块").WithName("ResolveEmbed")
            .WithSummary("把地址解析成嵌入：只认白名单里的提供者，不认识的 422（要 media:upload）")
            .RequireCapability(Capabilities.MediaUpload);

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

    private static async Task<IResult> GetGeneralAsync(IGeneralSettings general, CancellationToken cancellationToken) =>
        Results.Ok(Mapped(await general.GetAsync(cancellationToken)));

    /// <summary>
    /// 改常规设置：只改给了的字段，校验与后台常规选项页一致——角色要存在、日期与时间格式要能用来写时间、<c>weekStart</c> 是 0–6；
    /// 管理员邮箱给空串表示不单独指定（通知发给第一个管理员）。
    /// </summary>
    private static async Task<IResult> UpdateGeneralAsync(GeneralSettingsRequest body, IGeneralSettings general, IRoleDirectory roles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var current = await general.GetAsync(cancellationToken);
        var adminEmail = body.AdminEmail is null ? current.AdminEmail : body.AdminEmail.Trim() is { Length: > 0 } given ? given : null;
        if (adminEmail is { Length: > 0 } && (!MailAddress.TryCreate(adminEmail, out var address) || address.Address != adminEmail))
        {
            return Problems.BadRequest("邮箱不合法", ["adminEmail"]);
        }

        var defaultRole = body.DefaultRole?.Trim() is { Length: > 0 } role ? role : current.DefaultRole;
        if (await roles.FindAsync(defaultRole, cancellationToken) is null)
        {
            return Problems.BadRequest($"角色 {defaultRole} 不存在", ["defaultRole"]);
        }

        var dateFormat = body.DateFormat ?? current.DateFormat;
        if (!IsValidFormat(dateFormat))
        {
            return Problems.BadRequest("日期格式不对", ["dateFormat"]);
        }

        var timeFormat = body.TimeFormat ?? current.TimeFormat;
        if (!IsValidFormat(timeFormat))
        {
            return Problems.BadRequest("时间格式不对", ["timeFormat"]);
        }

        var weekStart = body.WeekStart ?? (int)current.WeekStart;
        if (weekStart is < 0 or > 6)
        {
            return Problems.BadRequest("一周开始于要是 0–6", ["weekStart"]);
        }

        var saved = current with
        {
            AdminEmail = adminEmail,
            Membership = body.Membership ?? current.Membership,
            DefaultRole = defaultRole,
            DateFormat = dateFormat,
            TimeFormat = timeFormat,
            WeekStart = (DayOfWeek)weekStart,
        };
        await general.SaveAsync(saved, cancellationToken);
        return Results.Ok(Mapped(saved));
    }

    private static GeneralSettingsResponse Mapped(GeneralSettings settings) =>
        new(settings.AdminEmail, settings.Membership, settings.DefaultRole, settings.DateFormat, settings.TimeFormat, (int)settings.WeekStart);

    private static bool IsValidFormat(string? format) => GeneralSettings.IsValidFormat(format);

    /// <summary>
    /// 全部区块定义（要登录）。响应带内容哈希的强 ETag：注册表随 Shell 冻结，所以同一个 Shell 下这份 JSON 不会变，
    /// 编辑器带 <c>If-None-Match</c> 回来就是 304。重建 Shell（装插件、换主题）后哈希自然变，所以不让中间层缓存。
    /// </summary>
    private static IResult Definitions(HttpContext http, IBlockRegistry blocks, IBlockStyleRegistry styles, IReadOnlyList<PluginContext> plugins)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var payload = new BlockDefinitionsResponse { Items = [.. blocks.All.Select(d => BlockMappers.ToResponse(d, styles, plugins))] };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, ApiJsonContext.Default.BlockDefinitionsResponse);
        var etag = Etags.OfContent(json);
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.ETag = etag;
        return Etags.NotModified(http, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Bytes(json, "application/json; charset=utf-8");
    }

    /// <summary>
    /// 当前主题合并后的颜色、字号、间距预设（要登录）。和 <c>/blocks</c> 一样带内容哈希的强 ETag：
    /// 预设随 Shell（主题、变体、用户覆盖层）固定，重建 Shell 后哈希自然变。
    /// </summary>
    /// <remarks>主题子系统还没把 <see cref="IThemePalette"/> 注册进来的站点返回三个空数组，而不是 500。</remarks>
    private static IResult Palette(HttpContext http)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var palette = http.RequestServices.GetService<IThemePalette>();
        var payload = new BlockPaletteResponse
        {
            Colors = Presets(palette?.Colors),
            FontSizes = Presets(palette?.FontSizes),
            Spacing = Presets(palette?.Spacing),
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, ApiJsonContext.Default.BlockPaletteResponse);
        var etag = Etags.OfContent(json);
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.ETag = etag;
        return Etags.NotModified(http, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Bytes(json, "application/json; charset=utf-8");
    }

    private static IReadOnlyList<ThemePresetResponse> Presets(IReadOnlyList<ThemePreset>? presets) =>
        presets is null ? [] : [.. presets.Select(static p => new ThemePresetResponse(p.Slug, p.Name, p.Value))];

    /// <summary>
    /// 服务端预览（要登录）：给 <c>block</c> 就只渲染那一个区块并回它的缓存标签，否则渲染整棵树（<c>tree</c>，旧名字 <c>body</c>）。
    /// 两条路都按调用者的 <c>html:unfiltered</c> 能力先清洗，再以预览方式渲染（不走区块缓存、不排队资源）。
    /// </summary>
    private static async Task<IResult> RenderAsync(HttpContext http, BlockRenderRequest body, IBlockRenderer renderer, IBlockSanitizer sanitizer, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var clean = new SanitizeContext(await checker.HasAsync(http.User, Capabilities.HtmlUnfiltered, cancellationToken));
        if (body.Block is { } block)
        {
            var sanitized = sanitizer.Sanitize(new BlockTree { Blocks = [block] }, clean);
            var options = new BlockRenderOptions { Preview = true, Context = RenderContext(body.Context) };
            var single = await renderer.RenderBlockAsync(sanitized.Blocks.Count > 0 ? sanitized.Blocks[0] : block, options, cancellationToken);
            return Results.Ok(new BlockRenderResponse(single.Html.ToString(), single.CacheTags));
        }

        var tree = sanitizer.Sanitize(body.Tree ?? body.Body ?? BlockTree.Empty, clean);
        var html = await renderer.RenderAsync(tree, new BlockRenderOptions { Preview = true }, cancellationToken);
        return Results.Ok(new BlockRenderResponse(html.ToString(), []));
    }

    private static Dictionary<string, object?> RenderContext(BlockRenderContextRequest? context)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (context?.ContentId is { } id)
        {
            map["contentId"] = id;
        }

        if (context?.ContentType is { Length: > 0 } type)
        {
            map["contentType"] = type;
        }

        return map;
    }

    /// <summary>把一个地址解析成嵌入：白名单之外的地址 422。结果由编辑器写进 <c>core/embed</c> 的属性，前台渲染时再按同样规则重新生成。</summary>
    private static async Task<IResult> ResolveEmbedAsync(EmbedRequest body, IEmbedResolver resolver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (string.IsNullOrWhiteSpace(body.Url))
        {
            return Problems.BadRequest("要给地址 url", ["url"]);
        }

        if (await resolver.ResolveAsync(body.Url, cancellationToken) is not { } embed)
        {
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "不支持这个地址", detail: "不支持这个地址：只认哔哩哔哩、YouTube、Vimeo 的视频地址");
        }

        return Results.Ok(new EmbedResponse(embed.Provider, embed.Html.ToString(), embed.Title, embed.Url));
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
