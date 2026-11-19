using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>为主题与公开 API 生成同一份元数据。</summary>
internal sealed class SeoMetadata(SeoStore store, ISiteInfo sites, ISiteOptions options, IPermalinkRouter router,
    IContentStore contents, IMediaLibrary media, IUserDirectory users, SeoBreadcrumbs breadcrumbs, IHttpContextAccessor http)
{
    public async Task<PageMetadata> ForPageAsync(PageMetadataArgs args, CancellationToken cancellationToken)
    {
        var request = args.Request;
        var current = request.Content;
        if (current is null && request.IsPostsPage && request.Route.ContentId is { } postsId)
            current = await contents.GetAsync(postsId, cancellationToken);
        return await BuildAsync(new SeoPage(request.Route, args.Defaults, current, request.Term, request.Author, request.Attachment)
        {
            NotFound = request.Is404,
            Home = request.IsFrontPage,
            Search = request.IsSearch,
            ArchiveHasContent = request.Contents.Total > 0,
            Preview = http.HttpContext?.Request.Path.StartsWithSegments(ContentPreview.Prefix.TrimEnd('/')) == true,
        }, cancellationToken);
    }

    public async Task<PageMetadata?> ForContentAsync(Content content, int page, CancellationToken cancellationToken)
    {
        if (!content.IsPublished || content.IsProtected || content.Type == MediaContentType.Name
            || page <= 0 || page > BlockContentPagination.CountPages(content.Body) || router.PermalinkFor(content) is not { } path)
        {
            return null;
        }
        var reading = await options.ReadingAsync(cancellationToken);
        var home = reading.FrontPage == FrontPageMode.Page && reading.FrontPageId == content.Id;
        var postsPage = reading.FrontPage == FrontPageMode.Page && reading.PostsPageId == content.Id;
        path = home ? router.FrontPage() : path;
        var route = new RouteValues
        {
            Kind = RouteKind.Singular,
            Path = path,
            Types = [content.Type],
            Page = page,
            PostsPage = postsPage,
            StaticFrontPage = home,
        };
        var defaults = new PageMetadata(content.Title, content.Excerpt, sites.Current.Absolute(path), Html.Empty);
        return await BuildAsync(new SeoPage(route, defaults, content, null, null, null) { Home = home }, cancellationToken);
    }

    private async Task<PageMetadata> BuildAsync(SeoPage page, CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken);
        var site = sites.Current;
        var siteName = SeoText.Plain(settings.SiteName) ?? site.Name;
        var visible = (await options.ReadingAsync(cancellationToken)).SearchEngineVisible;
        if (page.Preview || page.Content is { IsPublished: false } or { IsProtected: true } || page.Route.Kind == RouteKind.Custom
            || (page.Attachment is not null && http.HttpContext?.Response.Headers["X-Robots-Tag"].ToString().Contains("noindex", StringComparison.OrdinalIgnoreCase) == true))
        {
            return page.Defaults with { Description = null, Canonical = null, Extra = new Html("<meta name=\"robots\" content=\"noindex,nofollow\">\n") };
        }

        var rule = Rule(page, settings);
        var fields = page.Content?.Fields ?? page.Term?.Fields;
        var name = page.Content?.Title ?? page.Term?.Name ?? page.Author?.DisplayName ?? page.Attachment?.Title ?? page.Defaults.Title;
        var excerpt = SeoText.Plain(page.Content?.Excerpt ?? page.Term?.Description ?? page.Author?.Bio ?? page.Attachment?.Description);
        var variables = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = name,
            ["sitename"] = siteName,
            ["sitedesc"] = site.Description,
            ["sep"] = settings.Separator,
            ["page"] = page.Route.Page > 1 ? page.Route.Page.ToString(CultureInfo.InvariantCulture) : null,
            ["excerpt"] = excerpt,
            ["excerpt_only"] = excerpt,
            ["term_title"] = page.Term?.Name,
            ["term_description"] = page.Term?.Description,
            ["name"] = page.Author?.DisplayName,
            ["searchphrase"] = page.Route.Search,
            ["date"] = page.Content?.PublishedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ArchiveDate(page.Route),
        };

        string? Expand(string? pattern) => SeoText.Expand(pattern, variables, settings.Separator);
        var title = Expand(fields?.GetText(SeoFields.Title)) ?? Expand(rule.Title) ?? page.Defaults.Title;
        var description = Expand(fields?.GetText(SeoFields.Description)) ?? Expand(rule.Description);
        var index = visible && !page.NotFound && !page.Search && (!settings.NoIndexPaged || page.Route.Page <= 1)
            && (page.Route.Kind != RouteKind.AuthorArchive || page.ArchiveHasContent || settings.IndexEmptyAuthorArchive)
            && SeoFields.Indexable(fields, rule);
        var follow = visible && fields?.GetText(SeoFields.Follow) != "nofollow";
        var address = SeoText.Url(site, Address(page, router), canonical: true) ?? site.Absolute(page.Route.Path);
        var url = SeoText.Url(site, fields?.GetText(SeoFields.Canonical), canonical: true) ?? address;
        var html = new StringBuilder();
        Meta(html, "name", "robots", Robots(fields, index, follow));
        if (page.NotFound)
            return new PageMetadata(title, description, null, new Html(html.ToString()));

        if (page.Home && page.Route.Page == 1)
        {
            foreach (var (service, tag) in SeoText.VerificationTags)
                Meta(html, "name", tag, settings.Verification.GetValueOrDefault(service));
        }

        var author = page.Author;
        if (page.Content?.AuthorId is { } authorId)
            author = await users.GetAsync(authorId, cancellationToken);
        var image = await ImageAsync(page, settings, cancellationToken);
        var ogTitle = Expand(fields?.GetText(SeoFields.OpenGraphTitle)) ?? Expand(rule.SocialTitle) ?? title;
        var ogDescription = Expand(fields?.GetText(SeoFields.OpenGraphDescription)) ?? Expand(rule.SocialDescription) ?? description ?? excerpt ?? SeoText.Plain(site.Description);
        var ogImage = SeoText.Url(site, fields?.GetText(SeoFields.OpenGraphImage)) ?? SeoText.Url(site, rule.SocialImage) ?? image;
        var ogType = page is { Content.Type: "post", Route.PostsPage: false, Home: false } ? "article" : page.Author is not null ? "profile" : "website";
        if (settings.Features.OpenGraph)
        {
            Meta(html, "property", "og:locale", site.Locale.Replace('-', '_'));
            Meta(html, "property", "og:type", ogType);
            Meta(html, "property", "og:site_name", siteName);
            Meta(html, "property", "og:title", ogTitle);
            Meta(html, "property", "og:description", ogDescription);
            Meta(html, "property", "og:url", url);
            Meta(html, "property", "og:image", ogImage);
            if (ogType == "article" && page.Content is { } article)
            {
                Meta(html, "property", "article:published_time", Iso(article.PublishedAt));
                Meta(html, "property", "article:modified_time", Iso(article.UpdatedAt));
            }
        }

        if (settings.Features.Twitter)
        {
            Meta(html, "name", "twitter:card", "summary_large_image");
            Meta(html, "name", "twitter:site", settings.TwitterSite);
            Twitter(html, "title", Expand(fields?.GetText(SeoFields.TwitterTitle)), settings.Features.OpenGraph ? ogTitle : title, settings.Features.OpenGraph);
            Twitter(html, "description", Expand(fields?.GetText(SeoFields.TwitterDescription)), settings.Features.OpenGraph ? ogDescription : description ?? excerpt, settings.Features.OpenGraph);
            Twitter(html, "image", SeoText.Url(site, fields?.GetText(SeoFields.TwitterImage)), settings.Features.OpenGraph ? ogImage : image, settings.Features.OpenGraph);
        }

        if (settings.Features.Schema)
        {
            var trail = await breadcrumbs.ForAsync(page, settings, cancellationToken);
            var logo = SeoText.Url(site, settings.Logo) ?? (site.LogoId is { } logoId ? await ImageAsync(logoId, cancellationToken) : null);
            var publisher = SeoText.Plain(settings.DisplayName) ?? siteName;
            var facts = new SeoGraphFacts(url, title, description, siteName, publisher, logo, image, author, trail);
            html.Append("<script type=\"application/ld+json\">").Append(SeoGraph.Build(site, settings, page, rule, facts)).Append("</script>\n");
        }
        return new PageMetadata(title, description, index ? url : null, new Html(html.ToString()));
    }

    internal static string? Address(SeoPage page, IPermalinkRouter router) => page switch
    {
        { Home: true, Content: not null } => ContentAddress(router.FrontPage(), page.Route.Page),
        { Home: true } => router.FrontPage(page.Route.Page),
        { Content: { } content, Route.PostsPage: false } => ContentAddress(router.PermalinkFor(content), page.Route.Page),
        { Term: { } term } => router.TermArchiveFor(term.Taxonomy, term.Slug, page.Route.Page),
        { Author: { } author } => router.AuthorArchiveFor(author.Slug, page.Route.Page),
        { Route.Kind: RouteKind.Archive or RouteKind.DateArchive or RouteKind.Search } => router.PageFor(page.Route, page.Route.Page),
        _ => page.Defaults.Canonical,
    };

    private static string? ContentAddress(string? path, int page) => path is not null && page > 1
        ? QueryHelpers.AddQueryString(path, "page", page.ToString(CultureInfo.InvariantCulture)) : path;

    private static SeoRule Rule(SeoPage page, SeoSettings settings) => page switch
    {
        { NotFound: true } => settings.NotFound,
        { Search: true } => settings.Search,
        { Attachment: not null } => settings.Media,
        { Content: { } content } => settings.ForType(content.Type),
        { Term: { } term } => settings.ForTaxonomy(term.Taxonomy),
        { Author: not null } => settings.Author,
        { Route.Kind: RouteKind.DateArchive } => settings.Date,
        { Home: true } => settings.Home,
        { Route.Type: { } type } => settings.ForType(type),
        _ => new SeoRule { Title = "" },
    };

    private async Task<string?> ImageAsync(SeoPage page, SeoSettings settings, CancellationToken cancellationToken)
    {
        if (page.Content?.FeaturedMediaId is { } id && await ImageAsync(id, cancellationToken) is { } featured)
            return featured;
        if (page.Content is { } content && SeoText.BodyImages(content.Body.Blocks, sites.Current).FirstOrDefault() is { } image)
            return image;
        return SeoText.Url(sites.Current, page.Attachment?.Url) ?? SeoText.Url(sites.Current, settings.DefaultImage);
    }

    private async Task<string?> ImageAsync(long id, CancellationToken cancellationToken) =>
        await media.GetAsync(id, cancellationToken) is { } image && image.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            ? SeoText.Url(sites.Current, image.Url) : null;

    private static string? ArchiveDate(RouteValues route) => route.Year is { } year
        ? string.Create(CultureInfo.InvariantCulture, $"{year:D4}{(route.Month is { } month ? $"-{month:D2}" : "")}{(route.Day is { } day ? $"-{day:D2}" : "")}") : null;

    private static string Robots(IReadOnlyDictionary<string, JsonElement>? fields, bool index, bool follow)
    {
        var directives = new List<string> { index ? "index" : "noindex", follow ? "follow" : "nofollow" };
        var requested = fields?.GetStrings(SeoFields.Robots) ?? [];
        if (index)
        {
            directives.AddRange(SeoFields.Directives.Where(requested.Contains));
            if (!requested.Contains("nosnippet", StringComparer.Ordinal))
                directives.Add("max-snippet:-1");
            if (!requested.Contains("noimageindex", StringComparer.Ordinal))
                directives.Add("max-image-preview:large");
            directives.Add("max-video-preview:-1");
        }
        return string.Join(", ", directives);
    }

    private static void Twitter(StringBuilder target, string name, string? custom, string? openGraph, bool ogEnabled)
    {
        if (!ogEnabled || (custom is not null && !string.Equals(custom, openGraph, StringComparison.Ordinal)))
            Meta(target, "name", "twitter:" + name, custom ?? openGraph);
    }

    private static void Meta(StringBuilder target, string attribute, string name, string? content)
    {
        if (!string.IsNullOrWhiteSpace(content))
            target.Append("<meta ").Append(attribute).Append("=\"").Append(name).Append("\" content=\"").Append(Html.Escape(content)).Append("\">\n");
    }

    private static string? Iso(DateTimeOffset? date) => date?.ToString("O", CultureInfo.InvariantCulture);
}

internal sealed record SeoPage(RouteValues Route, PageMetadata Defaults, Content? Content, Term? Term, User? Author, MediaItem? Attachment)
{
    public bool NotFound { get; init; }
    public bool Home { get; init; }
    public bool Search { get; init; }
    public bool ArchiveHasContent { get; init; } = true;
    public bool Preview { get; init; }
}
