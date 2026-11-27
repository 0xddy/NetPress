using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Feeds;

/// <summary>
/// RSS / Atom：<c>/feed</c>（首页列表）、<c>/feed/atom</c>，以及任何列表页加 <c>/feed</c>（<c>/category/tech/feed</c>、<c>/author/alice/feed/atom</c>）。
/// 单篇与 <c>/comments/feed</c> 提供评论订阅。在 <c>Request.Intercept</c> 里接管，<c>{% head %}</c> 里出发现链接。
/// </summary>
public sealed class FeedsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.Takeover(RequestHooks.Intercept, static (e, context) => FeedHandler.TryHandleAsync(e.Request, context), id: "feed");
        shell.Hooks.FilterAsync(RenderHooks.Head, static async (html, request, context) => new Html(html.Value + await FeedHandler.HeadLinksAsync(request, context)), id: "links");
    }
}

/// <summary>feed 路径的解析与生成。</summary>
internal static partial class FeedHandler
{
    internal const string RssSuffix = "/feed";
    internal const string AtomSuffix = "/feed/atom";
    private const string Rss2Suffix = "/feed/rss2";

    /// <summary>路径是 feed 就生成并接管；不是或对应的列表不存在就不管（照常 404）。</summary>
    /// <param name="request">当前请求。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>接管结果。</returns>
    public static async ValueTask<Takeover<IResult>> TryHandleAsync(IRequestContext request, HookContext context)
    {
        var path = request.Route.Path.TrimEnd('/');
        var services = context.Services;
        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        if (http is not null && !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)))
            return Takeover.Unhandled<IResult>();

        var requestQuery = http?.Request.Query;
        var queryFeed = requestQuery?["feed"].ToString();
        var queryOnly = false;
        var queryComments = queryFeed is "comments-rss2" or "comments-atom";
        bool atom;
        string prefix;
        if (path.EndsWith(AtomSuffix, StringComparison.Ordinal))
        {
            atom = true;
            prefix = path[..^AtomSuffix.Length];
        }
        else if (path.EndsWith(RssSuffix, StringComparison.Ordinal))
        {
            atom = false;
            prefix = path[..^RssSuffix.Length];
        }
        else if (path.EndsWith(Rss2Suffix, StringComparison.Ordinal))
        {
            atom = false;
            prefix = path[..^Rss2Suffix.Length];
        }
        else if (queryFeed is "rss2" or "rss" or "feed" or "atom" or "comments-rss2" or "comments-atom")
        {
            atom = queryFeed is "atom" or "comments-atom";
            prefix = path;
            queryOnly = true;
        }
        else
        {
            return Takeover.Unhandled<IResult>();
        }

        var cancellationToken = context.CancellationToken;
        var router = services.GetRequiredService<IPermalinkRouter>();
        var target = router.Match(prefix.Length == 0 ? "/" : prefix, requestQuery);
        if (prefix.Length == 0 && requestQuery is not null && CommentFeeds.QueryTarget(requestQuery) is { } singular)
            target = singular;
        if ((!queryOnly && prefix == CommentFeeds.SitePrefix) ||
            (queryOnly && queryComments && prefix.Length == 0 && requestQuery?.Count == 1 && target.Kind == RouteKind.FrontPage))
        {
            return await CommentFeeds.HandleAsync(null, atom, context);
        }
        if (target.Kind == RouteKind.Singular)
            return await CommentFeeds.HandleAsync(target, atom, context);
        if (queryOnly && queryComments)
            return Takeover.Unhandled<IResult>();

        if (target.Kind is not (RouteKind.FrontPage or RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive or RouteKind.Search or RouteKind.DateArchive))
        {
            return Takeover.Unhandled<IResult>();
        }

        if (!await services.GetRequiredService<IHooks>().ApplyAsync(FeedHooks.Available, true, target, cancellationToken))
        {
            return Takeover.Handled<IResult>(new DisabledFeedResult());
        }

        var settings = await services.GetRequiredService<ISettingStore>().GetAsync(FeedSettings.Key, FeedJsonContext.Default.FeedSettings, cancellationToken) ?? new FeedSettings();
        var query = (ContentQuery.FromRoute(target) with { VisitorVisibility = true })
            .OrderBy(ContentOrder.PublishedDescending).Paged(1, Math.Clamp(settings.ItemCount, 1, 100));
        var pageUrl = target.Path;
        string? subtitle = null;
        switch (target.Kind)
        {
            case RouteKind.AuthorArchive:
                if (await services.GetRequiredService<IUserDirectory>().FindBySlugAsync(target.Author ?? "", cancellationToken) is not { } author)
                {
                    return Takeover.Unhandled<IResult>();
                }

                query = query with { AuthorId = author.Id };
                subtitle = author.DisplayName;
                break;
            case RouteKind.TermArchive:
                if (await services.GetRequiredService<ITermStore>().FindAsync(target.Taxonomy ?? "", target.Term ?? "", cancellationToken) is not { } term)
                {
                    return Takeover.Unhandled<IResult>();
                }

                subtitle = term.Name;
                if (router.Match(target.Path).Kind == RouteKind.FrontPage)
                    pageUrl = router.TermArchiveFor(term.Taxonomy, term.Slug) ?? pageUrl;
                break;
            case RouteKind.Archive:
                subtitle = target.Type is { } type ? services.GetRequiredService<IContentTypeRegistry>().Find(type)?.Label : null;
                break;
            case RouteKind.Search:
                subtitle = SearchTitle(target);
                pageUrl = SearchPage(target, requestQuery);
                break;
            case RouteKind.DateArchive when target.Year is { } year:
                var date = new DateArchive(year, target.Month, target.Day);
                subtitle = DateTitle(date, target.Week);
                pageUrl = DatePage(router, target, date, requestQuery);
                break;
            default:
                break;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var page = await services.GetRequiredService<IContentStore>().QueryAsync(query, cancellationToken);
        var hasRestricted = page.Items.Any(static content => content.IsProtected || !content.IsPublished);
        var items = await ItemsAsync(page.Items, settings.FullText, site, router, services, cancellationToken);
        var updated = items.Count > 0 ? items.Max(static i => i.Updated) : services.GetRequiredService<TimeProvider>().GetUtcNow();
        var channel = new FeedChannel(
            subtitle is null ? site.Name : $"{site.Name} » {subtitle}",
            site.Absolute(pageUrl),
            site.Absolute(FeedUrl(pageUrl, atom ? AtomSuffix : RssSuffix)),
            site.Description,
            site.Locale,
            updated,
            items);
        var xml = atom ? FeedWriter.Atom(channel) : FeedWriter.Rss(channel);
        if (hasRestricted || settings.FullText)
            http?.Features.Get<NetPress.Caching.IPageCacheFeature>()?.Exclude();
        var cacheControl = hasRestricted || settings.FullText ? "private, no-store" : "public,max-age=300";
        return Takeover.Handled(StaticResult.Create(http, xml, atom ? "application/atom+xml; charset=utf-8" : "application/rss+xml; charset=utf-8", cacheControl));
    }

    /// <summary><c>&lt;head&gt;</c> 里的 feed 链接：站点 feed，列表页再加本列表的 feed。</summary>
    /// <param name="request">当前请求。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>HTML。</returns>
    public static async ValueTask<string> HeadLinksAsync(IRequestContext request, HookContext context)
    {
        var site = context.Services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var router = context.Services.GetRequiredService<IPermalinkRouter>();
        var html = new StringBuilder();
        Link(html, $"{site.Name} » Feed", RssSuffix);
        await CommentFeeds.AppendHeadLinksAsync(html, request, site, router, context);
        string? archive = null;
        string? name = null;
        if (request.IsTermArchive && request.Term is { } term)
        {
            archive = router.TermArchiveFor(term.Taxonomy, term.Slug);
            name = term.Name;
        }
        else if (request.IsAuthorArchive && request.Author is { } author)
        {
            archive = router.AuthorArchiveFor(author.Slug);
            name = author.DisplayName;
        }
        else if (request.IsDateArchive && request.Date is { } date)
        {
            var query = context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Query;
            archive = DatePage(router, request.Route, date, query);
            name = DateTitle(date, request.Route.Week);
        }
        else if (request.IsSearch)
        {
            var query = context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Query;
            archive = SearchPage(request.Route, query);
            name = SearchTitle(request.Route);
        }
        else if (request.IsArchive && request.Route.Type is { } type)
        {
            archive = router.ArchiveFor(type);
            name = context.Services.GetRequiredService<IContentTypeRegistry>().Find(type)?.Label ?? type;
        }

        if (archive is not null && await context.Services.GetRequiredService<IHooks>()
            .ApplyAsync(FeedHooks.Discovery, true, request.Route, context.CancellationToken))
        {
            Link(html, $"{site.Name} » {name} Feed", FeedUrl(archive, RssSuffix));
        }

        return html.ToString();
    }

    // 只把路由实际采用的搜索条件放进链接，翻页参数和无关参数不属于订阅。
    private static string SearchPage(RouteValues route, IQueryCollection? requestQuery)
    {
        var query = QueryString.Create("q", route.Search ?? "");
        if (route.Type is { } type && string.Equals(requestQuery?["post_type"].ToString(), type, StringComparison.Ordinal))
            query = query.Add("post_type", type);
        return "/search" + query;
    }

    private static string SearchTitle(RouteValues route)
        => route.Search is { } term ? $"Search Results for “{term}”" : "Search Results";

    private static string DatePage(IPermalinkRouter router, RouteValues route, DateArchive date, IQueryCollection? requestQuery)
    {
        if (router.Match(route.Path).Kind == RouteKind.DateArchive)
            return router.DateArchiveFor(date);

        // 只保留路由实际采用的日期范围，忽略已回退的无效月份和日期。
        var encoded = requestQuery?["m"].ToString();
        var query = string.IsNullOrEmpty(encoded)
            ? QueryString.Create("year", date.Year.ToString("D4", CultureInfo.InvariantCulture))
            : QueryString.Create("m", encoded);
        if (string.IsNullOrEmpty(encoded) && date.Month is { } month)
        {
            query = query.Add("monthnum", month.ToString(CultureInfo.InvariantCulture));
            if (date.Day is { } day)
                query = query.Add("day", day.ToString(CultureInfo.InvariantCulture));
        }
        if (route.Week is { } week)
            query = query.Add("w", week.ToString(CultureInfo.InvariantCulture));
        return router.FrontPage() + query;
    }

    private static string DateTitle(DateArchive date, int? week)
    {
        var title = date.Year.ToString("D4", CultureInfo.InvariantCulture);
        if (date.Month is { } month)
            title = string.Create(CultureInfo.InvariantCulture, $"{title}-{month:D2}");
        if (date.Day is { } day)
            title = string.Create(CultureInfo.InvariantCulture, $"{title}-{day:D2}");
        return week is { } number ? string.Create(CultureInfo.InvariantCulture, $"{title} Week {number}") : title;
    }

    internal static string FeedUrl(string page, string suffix)
    {
        var queryStart = page.IndexOf('?');
        return queryStart < 0
            ? page.TrimEnd('/') + suffix
            : page[..queryStart].TrimEnd('/') + suffix + page[queryStart..];
    }

    private static async Task<List<FeedItem>> ItemsAsync(IReadOnlyList<Content> contents, bool fullText, SiteInfo site, IPermalinkRouter router, IServiceProvider services, CancellationToken cancellationToken)
    {
        var authors = await services.GetRequiredService<IUserDirectory>().ForIdsAsync(contents.Where(static c => c.AuthorId is not null).Select(static c => c.AuthorId!.Value).Distinct().ToList(), cancellationToken);
        var terms = await services.GetRequiredService<ITermStore>().ForContentsAsync(contents.Select(static c => c.Id).ToList(), cancellationToken);
        var permalinks = router is IBatchPermalinkRouter batchRouter
            ? await batchRouter.PermalinkForBatchAsync(contents, cancellationToken)
            : null;
        var passwordGate = services.GetService<IContentPasswordGate>();
        var hooks = services.GetRequiredService<IHooks>();
        var blocks = fullText ? services.GetRequiredService<IBlockRenderer>() : null;
        var items = new List<FeedItem>(contents.Count);
        for (var i = 0; i < contents.Count; i++)
        {
            var content = contents[i];
            var link = site.Absolute((permalinks is not null ? permalinks[i] : router.PermalinkFor(content)) ?? "/");
            var categories = terms.TryGetValue(content.Id, out var byTaxonomy) ? byTaxonomy.Values.SelectMany(static t => t).Select(static t => t.Name).ToList() : [];
            var author = content.AuthorId is { } authorId && authors.TryGetValue(authorId, out var user) ? user.DisplayName : null;
            var locked = content.IsProtected && (passwordGate?.IsLocked(content) ?? true);
            var summary = locked ? null : Plain(content.Excerpt);
            string? body = null;
            if (!locked && blocks is not null)
            {
                var options = new BlockRenderOptions
                {
                    Context = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        [BlockContextKeys.ContentId] = content.Id,
                        [BlockContextKeys.ContentType] = content.Type,
                    },
                };
                body = (await blocks.RenderAsync(content.Body, options, cancellationToken: cancellationToken)).Value;
            }

            var text = new FeedEntryText(summary, string.IsNullOrWhiteSpace(body) ? null : body);
            if (!content.IsProtected)
                text = await hooks.ApplyAsync(FeedHooks.Entry, text, new FeedEntryArgs(content, link, author), cancellationToken);
            items.Add(new FeedItem(content.Title, link, content.PublishedAt ?? content.CreatedAt, content.UpdatedAt, author, categories, text.Summary, text.Body)
            {
                SummaryIsHtml = text.SummaryIsHtml,
            });
        }

        return items;
    }

    private sealed class DisabledFeedResult : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.ContentLength = 0;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Robots-Tag"] = "noindex";
            return Task.CompletedTask;
        }
    }

    internal static string? Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var stripped = text.Contains('<', StringComparison.Ordinal) ? HtmlTagPattern().Replace(text, "") : text;
        var result = WebUtility.HtmlDecode(stripped).Trim();
        return result.Length == 0 ? null : result;
    }

    [global::System.Text.RegularExpressions.GeneratedRegex("</?[a-zA-Z!/?][^>]*>", global::System.Text.RegularExpressions.RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial global::System.Text.RegularExpressions.Regex HtmlTagPattern();

    internal static void Link(StringBuilder html, string title, string href)
        => html.Append("<link rel=\"alternate\" type=\"application/rss+xml\" title=\"").Append(WebUtility.HtmlEncode(title)).Append("\" href=\"").Append(WebUtility.HtmlEncode(href)).Append("\">\n");
}
