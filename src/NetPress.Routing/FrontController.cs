using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Http;
using NetPress.Kernel.Search;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Search;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Routing;

/// <summary>
/// 前端控制器：路径 → 路由值 → 主查询 → 请求上下文 → 旧 slug 跳转 / 拦截 → 渲染 → 收尾，每一步都有钩子（13「前端控制器」）。
/// 请求作用域，由 Shell 管线的兜底中间件调用。
/// </summary>
public sealed class FrontController : IPublicRequestDispatcher
{
    private readonly IPermalinkRouter _router;
    private readonly IContentStore _contents;
    private readonly ITermStore _terms;
    private readonly IUserDirectory _users;
    private readonly RequestContext _request;
    private readonly IPageRenderer _renderer;
    private readonly IHooks _hooks;
    private readonly IContentTypeRegistry _types;
    private readonly ISiteOptions? _siteOptions;
    private readonly AttachmentPageAccess _attachmentPages;
    private readonly IContentAuthorizer? _authorizer;
    private int _depth;

    /// <summary>创建前端控制器。</summary>
    /// <param name="router">固定链接路由器。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="request">请求上下文。</param>
    /// <param name="renderer">页面渲染器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="types">内容类型（猜旧链接时找公开的类型）。</param>
    /// <param name="siteOptions">站点选项（「阅读」设置：静态首页、文章页、每页篇数）；没有就按缺省。</param>
    /// <param name="media">媒体库（附件页要媒体的文件信息）；没有媒体子系统时附件页只有内容行。</param>
    /// <param name="authorizer">普通地址访问未发布内容的授权。</param>
    public FrontController(IPermalinkRouter router, IContentStore contents, ITermStore terms, IUserDirectory users, RequestContext request, IPageRenderer renderer, IHooks hooks, IContentTypeRegistry types, ISiteOptions? siteOptions = null, IMediaLibrary? media = null, IContentAuthorizer? authorizer = null)
    {
        ArgumentNullException.ThrowIfNull(types);
        _types = types;
        _siteOptions = siteOptions;
        _attachmentPages = new AttachmentPageAccess(contents, media, authorizer);
        _authorizer = authorizer;
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(hooks);
        _router = router;
        _contents = contents;
        _terms = terms;
        _users = users;
        _request = request;
        _renderer = renderer;
        _hooks = hooks;
    }

    /// <summary>按路径最后一段找唯一一篇已发布的、别名正好相同的公开内容；它的固定链接和请求的不一样就跳过去。</summary>
    private async Task<string?> GuessAsync(RouteValues route, HttpContext http, CancellationToken cancellationToken)
    {
        var slug = route.Slug ?? http.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        var types = _types.All.Where(static t => t.IsPublic && t.Permalink is not null).Select(static t => t.Name).ToList();
        if (string.IsNullOrEmpty(slug) || types.Count == 0)
        {
            return null;
        }

        var found = await _contents.QueryAsync(new ContentQuery { Types = types, Statuses = [ContentStatus.Published], Slug = slug, PageSize = 2 }, cancellationToken);
        if (found.Items.Count != 1 || _router.PermalinkFor(found.Items[0]) is not { } permalink)
        {
            return null;
        }

        var requested = (http.Request.Path.Value ?? "/").TrimEnd('/');
        return string.Equals(permalink.TrimEnd('/'), requested, StringComparison.Ordinal) ? null : permalink + http.Request.QueryString.Value;
    }

    /// <summary>
    /// 「阅读」设置改写路由（同 WordPress 的 show_on_front / page_on_front / page_for_posts）：首页选了静态页面就把 <c>/</c> 变成那一页（仍算首页，模板先找 front-page）；
    /// 选了文章页的那一页变成文章归档（模板先找 home），分页 <c>/{slug}/page/2</c> 照常。
    /// </summary>
    private async Task<RouteValues> ApplyReadingAsync(RouteValues route, ReadingSettings reading, IQueryCollection query, CancellationToken cancellationToken)
    {
        if (reading.FrontPage != FrontPageMode.Page)
        {
            return route;
        }

        if (route.Kind == RouteKind.FrontPage && reading.FrontPageId is { } frontId)
        {
            // 路由器在尚不知道阅读设置时把根路径视为列表；静态首页改为单篇后恢复正文页码。
            var page = PermalinkRouter.QueryPage(query, "paged") ?? PermalinkRouter.QueryPage(query, "page") ?? route.Page;
            return route with { Kind = RouteKind.Singular, ContentId = frontId, Slug = null, Types = ["page"], StaticFrontPage = true, Page = page };
        }

        if (route.Kind == RouteKind.Singular && route.Types.Contains("page", StringComparer.Ordinal) && reading.PostsPageId is { } postsId &&
            await _contents.GetAsync(postsId, cancellationToken) is { Type: "page", IsPublished: true } postsPage)
        {
            var matches = route.ContentId == postsId || (route.ContentId is null && route.Slug is { } slug && string.Equals(slug, postsPage.Slug, StringComparison.Ordinal));
            if (matches)
            {
                return route with
                {
                    Kind = RouteKind.Archive,
                    Types = [PermalinkSettings.PostType],
                    Slug = postsPage.Slug,
                    ContentId = postsId,
                    PostsPage = true,
                    Page = PermalinkRouter.ListingPage(route.Path, query)
                };
            }
        }

        return route;
    }

    private async Task<ContentPage> ReadMainAsync(RouteValues route, ContentQuery query, CancellationToken cancellationToken)
    {
        var promote = (route.Kind == RouteKind.FrontPage || route.PostsPage) && query.StickyFirst && query.OrderByField is null;
        var window = await _contents.QueryAsync(promote ? query with { StickyFirst = false } : query, cancellationToken);
        if (!promote || query.Page != 1 || query.Sticky == false || window.Items.Count == 0)
            return window;

        // 原版只在首屏提前已入页的置顶，并插入页外置顶，普通文章的分页窗口保持原顺序。
        var present = window.Items.Select(static item => item.Id).ToHashSet();
        var pinned = window.Items.Where(static item => item.Sticky).ToList();
        var candidates = query with { Sticky = true, StickyFirst = false, Offset = 0, Page = 1, PageSize = ContentQuery.MaxPageSize };
        while (true)
        {
            var batch = await _contents.QueryAsync(candidates, cancellationToken);
            pinned.AddRange(batch.Items.Where(item => present.Add(item.Id)));
            if (!batch.HasNext)
                break;
            candidates = candidates with { Page = candidates.Page + 1 };
        }

        return pinned.Count == 0 ? window : window with { Items = [.. pinned, .. window.Items.Where(static item => !item.Sticky)] };
    }

    /// <summary>处理一个前台请求。</summary>
    /// <param name="http">请求。</param>
    /// <returns>完成任务。</returns>
    public async Task HandleAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        _depth++;
        try
        {
            if (_depth > 8)
            {
                http.Response.StatusCode = StatusCodes.Status508LoopDetected;
                return;
            }

            var starting = await _hooks.TakeoverAsync(RequestHooks.Starting, http, http.RequestAborted);
            if (starting.Handled && starting.Value is { } result)
                await result.ExecuteAsync(http);
            else
                await HandleCoreAsync(http);

            if (_depth == 1)
                await _hooks.DoAsync(RequestHooks.Completed, new RequestCompleted(_request, http.Response.StatusCode), http.RequestAborted);
        }
        finally
        {
            _depth--;
        }
    }

    /// <inheritdoc />
    public async Task DispatchAsync(HttpContext http, PathString path, QueryString query)
    {
        ArgumentNullException.ThrowIfNull(http);
        var value = path.Value ?? "";
        if (!value.StartsWith('/') || value.StartsWith("//", StringComparison.Ordinal) || value.IndexOfAny(['\\', '?', '#']) >= 0 || value.Any(char.IsControl))
            throw new ArgumentException("内部重写必须使用站内公开页面路径。", nameof(path)); // i18n: ignore
        if (http.Response.HasStarted)
            throw new InvalidOperationException("响应开始后不能重新分派请求。"); // i18n: ignore

        var originalPath = http.Request.Path;
        var originalQuery = http.Request.QueryString;
        try
        {
            http.Request.Path = path;
            http.Request.QueryString = query;
            http.Features.Get<IPageCacheFeature>()?.Exclude();
            _request.Reset();
            await HandleAsync(http);
        }
        finally
        {
            http.Request.Path = originalPath;
            http.Request.QueryString = originalQuery;
        }
    }

    private async Task HandleCoreAsync(HttpContext http)
    {
        var cancellationToken = http.RequestAborted;

        // 1. 解析
        var matched = _router.Match(http.Request.Path, http.Request.Query);
        var route = _hooks.Apply(RequestHooks.Routing, matched, http);
        var reading = _siteOptions is null ? new ReadingSettings() : await _siteOptions.ReadingAsync(cancellationToken);
        route = await ApplyReadingAsync(route, reading, http.Request.Query, cancellationToken);

        // 2. 主查询（术语归档先找术语、作者归档先找作者，找不到就是 404，不查内容）
        var contents = ContentPage.Empty;
        Term? term = null;
        User? author = null;
        if (route.Kind == RouteKind.TermArchive && route.Taxonomy is { } taxonomy && route.Term is { } slug)
        {
            term = await _terms.FindAsync(taxonomy, slug, cancellationToken);
        }
        else if (route.Kind == RouteKind.AuthorArchive && route.Author is { } authorSlug)
        {
            author = await _users.FindBySlugAsync(authorSlug, cancellationToken);
        }

        var resolvable = route.Kind switch
        {
            RouteKind.NotFound => false,
            RouteKind.TermArchive => term is not null,
            RouteKind.AuthorArchive => author is not null,
            _ => true,
        };
        if (resolvable)
        {
            var query = ContentQuery.FromRoute(route) with
            {
                VisitorVisibility = route.Kind is RouteKind.FrontPage or RouteKind.Archive or RouteKind.TermArchive or
                    RouteKind.AuthorArchive or RouteKind.DateArchive or RouteKind.Search,
            };
            if (route.PostsPage)
                query = query with { StickyFirst = true };
            if (author is not null)
            {
                query = query with { AuthorId = author.Id };
            }

            // 「阅读」设置的每页篇数：列表类路由都用它（单页的 PageSize 是 1）
            if (route.Kind is not RouteKind.Singular && query.PageSize == ContentQuery.DefaultPageSize)
            {
                query = query with { PageSize = reading.PostsPerPage };
            }

            query = _hooks.Apply(QueryHooks.Building, query, new QueryBuildArgs(route, IsMain: true));
            if (query.VisitorVisibility)
                SetVisitorCacheHeaders(http);
            if (route.Kind == RouteKind.Search && (_hooks.HasHandlers(SearchHooks.Document) || _hooks.HasHandlers(SearchHooks.Hit)))
                http.Features.Get<IPageCacheFeature>()?.Exclude();
            if (query.NoCache)
                http.Features.Get<IPageCacheFeature>()?.Exclude();
            contents = await ReadMainAsync(route, query, cancellationToken);
            if (route.Kind == RouteKind.Search && contents.Items.Count > 0 && _hooks.HasHandlers(SearchHooks.Hit))
                contents = await ApplySearchHitHooksAsync(http, route.Search, contents, cancellationToken);
            if (contents.Items.Count == 0 && matched.Kind == RouteKind.Singular && route.Kind == RouteKind.Singular &&
                !route.StaticFrontPage && query.Statuses is [ContentStatus.Published])
            {
                contents = await ReadUnpublishedAsync(http, matched, query, cancellationToken);
            }
        }

        // 2b. 单页没查到：slug 改过的话 301 到新地址
        string? redirect = null;
        if (reading.FrontPage == FrontPageMode.Page && route.Kind == RouteKind.Singular && contents.Items.Count > 0 &&
            contents.Items[0] is { Type: "page" } resolvedPage && resolvedPage.Id == reading.FrontPageId)
        {
            route = route with { StaticFrontPage = true };
            if (route.Page > BlockContentPagination.CountPages(resolvedPage.Body))
            {
                var remaining = http.Request.Query.Where(static arg =>
                    !arg.Key.Equals("page", StringComparison.OrdinalIgnoreCase) &&
                    !arg.Key.Equals("paged", StringComparison.OrdinalIgnoreCase) &&
                    !arg.Key.Equals("page_id", StringComparison.OrdinalIgnoreCase));
                redirect = _router.FrontPage() + QueryString.Create(remaining).Value;
            }
        }
        else if (matched.ContentId is null && route.Kind == RouteKind.Singular && contents.Items is [var singular] &&
            singular.IsPublished && !route.StaticFrontPage && !MatchesPermalink(http.Request, route.Page, singular) &&
            _router.PermalinkFor(singular) is { } canonicalPermalink)
        {
            redirect = canonicalPermalink + http.Request.QueryString.Value;
        }
        if (route.Kind == RouteKind.Singular && contents.Items.Count == 0 && route.Slug is { } oldSlug)
        {
            var moved = await _contents.FindBySlugHistoryAsync(route.Types, oldSlug, cancellationToken);
            if (moved is { IsPublished: true } && _router.PermalinkFor(moved) is { } permalink &&
                (moved.Type != MediaContentType.Name || await ReadVisibleAttachmentAsync(http, moved.Id, cancellationToken) is not null))
            {
                redirect = permalink + http.Request.QueryString.Value;
            }
        }

        // 2c. 附件页：媒体的文件信息（地址、类型、尺寸、说明）随请求上下文给模板
        MediaItem? attachment = null;
        if (route.Kind == RouteKind.Singular && contents.Items is [var mediaContent, ..] && mediaContent.Type == MediaContentType.Name)
        {
            var page = await ReadVisibleAttachmentAsync(http, mediaContent.Id, cancellationToken);
            if (page is null)
            {
                contents = ContentPage.Empty;
            }
            else
            {
                attachment = page.File;
                var enabled = _siteOptions is null || (await _siteOptions.MediaAsync(cancellationToken)).AttachmentPagesEnabled;
                if (!await _hooks.ApplyAsync(RequestHooks.AttachmentPages, enabled, mediaContent.Ref, cancellationToken))
                    redirect = attachment.Url;
                else if (page.ParentStatus is not (ContentStatus.Published or ContentStatus.Private))
                    contents = contents with { Items = [mediaContent with { CommentsOpen = false }] };
            }
        }

        // 3. 请求上下文就绪
        if (contents.Items.Any(static item => item.IsProtected))
            SetVisitorCacheHeaders(http, passwordProtected: true);
        _request.SetMain(route, contents, term, author, attachment);
        var resolved = new RequestResolved(_request);
        await _hooks.DoAsync(RequestHooks.Resolved, resolved, cancellationToken);

        // 4. 跳转或拦截
        var intercepted = await _hooks.TakeoverAsync(RequestHooks.Intercept, resolved, cancellationToken);
        if (intercepted.Handled && intercepted.Value is { } result)
        {
            await SendInterceptedAsync(http, result, cancellationToken);
        }
        else if (redirect is not null)
        {
            http.Response.Redirect(redirect, permanent: true);
        }
        else
        {
            // 订阅等明确入口先接管请求，再尝试用最后一段猜旧固定链接。
            if (contents.Items.Count == 0 && route.Kind is RouteKind.Singular or RouteKind.NotFound &&
                !route.Types.Contains(MediaContentType.Name, StringComparer.Ordinal))
            {
                redirect = await GuessAsync(route, http, cancellationToken);
            }
            if (redirect is not null)
            {
                http.Response.Redirect(redirect, permanent: true);
            }
            else
            {
                // 登录后同一普通地址需要按身份重新解析，匿名 404 也不缓存。
                if (matched.Kind == RouteKind.Singular && route.Kind == RouteKind.Singular && contents.Items.Count == 0)
                    http.Response.Headers.CacheControl = "no-store";
                // 5–6. 选模板并渲染
                await _renderer.RenderAsync(http, _request, cancellationToken);
            }
        }
    }

    private static async Task SendInterceptedAsync(HttpContext http, IResult result, CancellationToken cancellationToken)
    {
        // 订阅和站点地图明确生成公开的 200 XML。保留其他接管响应的原行为。
        if (result is not ContentHttpResult { StatusCode: StatusCodes.Status200OK, ResponseContent: { } body } content ||
            !IsPublicDocument(http.Request.Path, content.ContentType) ||
            http.Response.GetTypedHeaders().CacheControl?.Public != true)
        {
            await result.ExecuteAsync(http);
            return;
        }

        var rule = await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Document, cancellationToken);
        if (rule is { ETag: true } && !http.Response.Headers.ContainsKey(HeaderNames.ETag))
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
            var bytes = Encoding.UTF8.GetBytes(body);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            // 不用生成时刻冒充源文档的 Last-Modified。
            result = Results.File(bytes, content.ContentType, entityTag: new EntityTagHeaderValue($"\"{hash}\"", isWeak: true));
        }
        else if (HttpMethods.IsHead(http.Request.Method))
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = content.ContentType;
            http.Response.ContentLength = Encoding.UTF8.GetByteCount(body);
            await PublicResponseDelivery.ExecuteAsync(http, rule, static _ => Task.CompletedTask, variesByIdentity: true);
            return;
        }
        await PublicResponseDelivery.ExecuteAsync(http, rule, result.ExecuteAsync, variesByIdentity: true);
    }

    private static bool IsPublicDocument(PathString path, string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaType) ||
            mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var type = mediaType.MediaType.Value;
        if (string.Equals(type, "application/rss+xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type, "application/atom+xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (string.Equals(type, "application/xml", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "text/xml", StringComparison.OrdinalIgnoreCase)) &&
            path.Value is { } value && (value == "/sitemap.xml" ||
                value.StartsWith("/sitemap-", StringComparison.Ordinal) && value.EndsWith(".xml", StringComparison.Ordinal) &&
                value.LastIndexOf('/') == 0);
    }

    private static void SetVisitorCacheHeaders(HttpContext http, bool passwordProtected = false)
    {
        var headers = http.Response.Headers;
        var vary = headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (!vary.Contains("*", StringComparer.Ordinal))
        {
            if (!vary.Contains(HeaderNames.Cookie, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
            if (!vary.Contains(HeaderNames.Authorization, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Authorization);
        }

        if (passwordProtected || http.User.Identities.Any(static identity => identity.IsAuthenticated) || http.Request.Headers.ContainsKey(HeaderNames.Authorization))
        {
            if (!headers.GetCommaSeparatedValues(HeaderNames.CacheControl).Contains("no-store", StringComparer.OrdinalIgnoreCase))
                headers.CacheControl = "private, no-store";
            http.Features.Get<IPageCacheFeature>()?.Exclude();
        }
    }

    private async Task<ContentPage> ApplySearchHitHooksAsync(HttpContext http, string? searchQuery, ContentPage page, CancellationToken cancellationToken)
    {
        SetVisitorCacheHeaders(http);
        var passwords = http.RequestServices.GetService<IContentPasswordGate>();
        var items = new List<Content>(page.Items.Count);
        foreach (var item in page.Items)
        {
            var initial = new SearchHitText(item.Title, item.IsProtected ? null : item.Excerpt);
            var filtered = await _hooks.ApplyAsync(SearchHooks.Hit, initial, new SearchHitArgs(item, searchQuery, IsSuggestion: false, http), cancellationToken);
            if (filtered is null || filtered.Excluded)
            {
                continue;
            }

            var locked = item.IsProtected && (passwords is null || passwords.IsLocked(item));
            var excerpt = locked ? null : filtered.Excerpt;
            var clearBody = string.IsNullOrWhiteSpace(excerpt)
                && (_hooks.HasHandlers(SearchHooks.Document) || !ReferenceEquals(filtered, initial) || !string.IsNullOrWhiteSpace(item.Excerpt));
            items.Add(item with
            {
                Title = filtered.Title ?? item.Title,
                Excerpt = excerpt,
                Body = clearBody ? BlockTree.Empty : item.Body,
            });
        }

        var adjustedTotal = SearchPagination.AdjustTotal(page.Total, page.Page, page.PageSize, page.Items.Count, items.Count);
        return page with { Items = items, Total = adjustedTotal };
    }

    /// <summary>附件路由沿用父内容的可见性，公开媒体文件仍由媒体服务提供。</summary>
    private async Task<AttachmentPage?> ReadVisibleAttachmentAsync(HttpContext http, long id, CancellationToken cancellationToken)
    {
        http.Features.Get<IPageCacheFeature>()?.Exclude();
        SetVisitorCacheHeaders(http);
        if (await _attachmentPages.FindAsync(id, http.User, cancellationToken) is not { } attachment)
            return null;
        if (attachment.ParentStatus != ContentStatus.Published)
            http.Response.Headers["X-Robots-Tag"] = "noindex";
        return attachment;
    }

    private async Task<ContentPage> ReadUnpublishedAsync(HttpContext http, RouteValues matched, ContentQuery query, CancellationToken cancellationToken)
    {
        if (_authorizer is null || !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) ||
            !http.User.Identities.Any(static identity => identity.IsAuthenticated))
        {
            return ContentPage.Empty;
        }

        var candidates = await _contents.QueryAsync(query with
        {
            Statuses = [ContentStatus.Private, ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Scheduled],
            NoCache = true,
        }, cancellationToken);
        if (candidates.Items is not [var content, ..] || _types.Find(content.Type)?.IsPublic != true ||
            !matched.Types.Contains(content.Type, StringComparer.Ordinal) ||
            (matched.ContentId is { } id && content.Id != id) ||
            (matched.Slug is { } slug && !string.Equals(content.Slug, slug, StringComparison.Ordinal)) ||
            !MatchesPermalink(http.Request, matched.Page, content))
        {
            return ContentPage.Empty;
        }

        var operation = content.Status == ContentStatus.Private ? ContentOperation.Read : ContentOperation.Edit;
        if (!await _authorizer.CanAsync(http.User, operation, content, cancellationToken))
            return ContentPage.Empty;

        http.Features.Get<IPageCacheFeature>()?.Exclude();
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        return new ContentPage([content], 1, 1, 1);
    }

    private bool MatchesPermalink(HttpRequest request, int page, Content content)
    {
        if (_router.PermalinkFor(content) is not { } permalink)
            return false;

        // 路由模式可匹配任意日期段；未发布内容只接受它实际的固定链接。
        var parts = permalink.Split('?', 2);
        var canonicalPath = PathString.FromUriComponent(parts[0]).Value!.TrimEnd('/');
        var requestedPath = request.Path.Value?.TrimEnd('/');
        var pagedPath = canonicalPath + "/page/" + page.ToString(CultureInfo.InvariantCulture);
        return (string.Equals(requestedPath, canonicalPath, StringComparison.Ordinal) ||
                string.Equals(requestedPath, pagedPath, StringComparison.Ordinal)) &&
            (parts.Length == 1 || QueryHelpers.ParseQuery(parts[1]).All(pair =>
                request.Query.TryGetValue(pair.Key, out var actual) && actual.SequenceEqual(pair.Value)));
    }
}
