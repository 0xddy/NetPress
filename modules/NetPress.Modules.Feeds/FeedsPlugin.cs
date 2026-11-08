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
/// 在 <c>Request.Intercept</c> 里接管；<c>{% head %}</c> 里出 <c>&lt;link rel="alternate"&gt;</c>。设置存 <c>netpress.feeds</c>。
/// </summary>
public sealed class FeedsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.Takeover(RequestHooks.Intercept, static (e, context) => FeedHandler.TryHandleAsync(e.Request, context), id: "feed");
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, request, context) => new ValueTask<Html>(new Html(html.Value + FeedHandler.HeadLinks(request, context))), id: "links");
    }
}

/// <summary>feed 路径的解析与生成。</summary>
internal static class FeedHandler
{
    private const string RssSuffix = "/feed";
    private const string AtomSuffix = "/feed/atom";

    /// <summary>路径是 feed 就生成并接管；不是或对应的列表不存在就不管（照常 404）。</summary>
    /// <param name="request">当前请求。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>接管结果。</returns>
    public static async ValueTask<Takeover<IResult>> TryHandleAsync(IRequestContext request, HookContext context)
    {
        var path = request.Route.Path;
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
        else
        {
            return Takeover.Unhandled<IResult>();
        }

        var services = context.Services;
        var cancellationToken = context.CancellationToken;
        var router = services.GetRequiredService<IPermalinkRouter>();
        var target = router.Match(prefix.Length == 0 ? "/" : prefix);
        if (target.Kind is not (RouteKind.FrontPage or RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive))
        {
            return Takeover.Unhandled<IResult>();
        }

        var settings = await services.GetRequiredService<ISettingStore>().GetAsync(FeedSettings.Key, FeedJsonContext.Default.FeedSettings, cancellationToken) ?? new FeedSettings();
        var query = ContentQuery.FromRoute(target with { Page = 1 }).OrderBy(ContentOrder.PublishedDescending).Paged(1, Math.Clamp(settings.ItemCount, 1, 100));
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
                break;
            case RouteKind.Archive:
                subtitle = target.Type is { } type ? services.GetRequiredService<IContentTypeRegistry>().Find(type)?.Label : null;
                break;
            default:
                break;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current;
        var page = await services.GetRequiredService<IContentStore>().QueryAsync(query, cancellationToken);
        var hasProtected = page.Items.Any(static content => content.IsProtected);
        var items = await ItemsAsync(page.Items, settings.FullText, site, router, services, cancellationToken);
        var updated = items.Count > 0 ? items.Max(static i => i.Updated) : services.GetRequiredService<TimeProvider>().GetUtcNow();
        var channel = new FeedChannel(
            subtitle is null ? site.Name : $"{site.Name} » {subtitle}",
            site.Absolute(prefix.Length == 0 ? "/" : prefix),
            site.Absolute(path),
            site.Description,
            site.Locale,
            updated,
            items);
        var xml = atom ? FeedWriter.Atom(channel) : FeedWriter.Rss(channel);
        var cacheControl = hasProtected || settings.FullText ? "private, no-store" : "public,max-age=300";
        return Takeover.Handled<IResult>(new StaticResult(xml, atom ? "application/atom+xml; charset=utf-8" : "application/rss+xml; charset=utf-8", cacheControl, varyByCookie: hasProtected));
    }

    /// <summary><c>&lt;head&gt;</c> 里的 feed 链接：站点 feed，列表页再加本列表的 feed。</summary>
    /// <param name="request">当前请求。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>HTML。</returns>
    public static string HeadLinks(IRequestContext request, HookContext context)
    {
        var site = context.Services.GetRequiredService<ISiteInfo>().Current;
        var router = context.Services.GetRequiredService<IPermalinkRouter>();
        var html = new StringBuilder();
        Link(html, $"{site.Name} » Feed", RssSuffix);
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
        else if (request.IsArchive && request.Route.Type is { } type)
        {
            archive = router.ArchiveFor(type);
            name = context.Services.GetRequiredService<IContentTypeRegistry>().Find(type)?.Label ?? type;
        }

        if (archive is not null)
        {
            Link(html, $"{site.Name} » {name} Feed", archive.TrimEnd('/') + RssSuffix);
        }

        return html.ToString();
    }

    private static async Task<List<FeedItem>> ItemsAsync(IReadOnlyList<Content> contents, bool fullText, SiteInfo site, IPermalinkRouter router, IServiceProvider services, CancellationToken cancellationToken)
    {
        var authors = await services.GetRequiredService<IUserDirectory>().ForIdsAsync(contents.Where(static c => c.AuthorId is not null).Select(static c => c.AuthorId!.Value).Distinct().ToList(), cancellationToken);
        var terms = await services.GetRequiredService<ITermStore>().ForContentsAsync(contents.Select(static c => c.Id).ToList(), cancellationToken);
        var passwordGate = services.GetService<IContentPasswordGate>();
        var blocks = fullText ? services.GetRequiredService<IBlockRenderer>() : null;
        var items = new List<FeedItem>(contents.Count);
        foreach (var content in contents)
        {
            var link = site.Absolute(router.PermalinkFor(content) ?? "/");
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

            items.Add(new FeedItem(content.Title, link, content.PublishedAt ?? content.CreatedAt, content.UpdatedAt, author, categories, summary, string.IsNullOrWhiteSpace(body) ? null : body));
        }

        return items;
    }

    private static string? Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var plain = new StringBuilder(text.Length);
        var inTag = false;
        foreach (var c in text)
        {
            if (c == '<')
            {
                inTag = true;
            }
            else if (c == '>')
            {
                inTag = false;
            }
            else if (!inTag)
            {
                plain.Append(c);
            }
        }

        var result = WebUtility.HtmlDecode(plain.ToString()).Trim();
        return result.Length == 0 ? null : result;
    }

    private static void Link(StringBuilder html, string title, string href)
        => html.Append("<link rel=\"alternate\" type=\"application/rss+xml\" title=\"").Append(WebUtility.HtmlEncode(title)).Append("\" href=\"").Append(WebUtility.HtmlEncode(href)).Append("\">\n");
}
