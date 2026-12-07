using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    IContentStore contents, IMediaLibrary media, IUserDirectory users, SeoBreadcrumbs breadcrumbs, IHttpContextAccessor http,
    IContentTypeRegistry types, SeoAccounts accounts, ITermStore terms, IFeaturedImageResolver? featuredImages = null)
{
    private readonly Dictionary<long, SeoAuthorFacts?> _authors = [];

    public async Task<PageMetadata> ForPageAsync(PageMetadataArgs args, CancellationToken cancellationToken)
    {
        var request = args.Request;
        var current = request.Content;
        if (current is null && request.IsPostsPage && request.Route.ContentId is { } postsId)
            current = await contents.GetAsync(postsId, cancellationToken);
        return (await BuildResultAsync(new SeoPage(request.Route, args.Defaults, current, request.Term, request.Author, request.Attachment)
        {
            NotFound = request.Is404,
            Home = request.IsFrontPage,
            Search = request.IsSearch,
            ArchiveHasContent = request.Contents.Total > 0,
            Preview = http.HttpContext?.Request.Path.StartsWithSegments(ContentPreview.Prefix.TrimEnd('/')) == true,
        }, cancellationToken)).Page;
    }

    public async Task<SeoResolvedMetadata?> ForContentAsync(Content content, int page, CancellationToken cancellationToken)
    {
        var reading = await options.ReadingAsync(cancellationToken);
        return CreateContentPage(content, page, reading, sites.Current.ForPublic()) is { } target
            ? await BuildResultAsync(target, cancellationToken)
            : null;
    }

    /// <summary>为公开分片生成与前台相同的 Schema 节点。</summary>
    public async Task<JsonArray?> SchemaForContentAsync(Content content, SeoSettings settings, ReadingSettings reading, SiteInfo site, CancellationToken cancellationToken)
    {
        if (CreateContentPage(content, 1, reading, site) is not { } page)
            return null;

        var rule = Rule(page, settings);
        var tags = await TagsAsync(content, rule, content.Fields, cancellationToken);
        var presentation = Describe(page, settings, site, rule, primaryCategory: await PrimaryCategoryAsync(content, cancellationToken), tags: tags);
        var image = await ImageAsync(page, settings, site, cancellationToken);
        return await BuildGraphAsync(page, settings, site, rule, presentation, image, cancellationToken);
    }

    private SeoPage? CreateContentPage(Content content, int page, ReadingSettings reading, SiteInfo site)
    {
        if (!content.IsPublished || content.IsProtected || content.Type == MediaContentType.Name
            || page <= 0 || page > BlockContentPagination.CountPages(content.Body) || router.PermalinkFor(content) is not { } path)
        {
            return null;
        }
        var staticReading = content.Type == "page" && reading.FrontPage == FrontPageMode.Page;
        var home = staticReading && reading.FrontPageId == content.Id;
        var postsPage = staticReading && !home && reading.PostsPageId == content.Id;
        path = home ? router.FrontPage() : path;
        var route = new RouteValues
        {
            Kind = postsPage ? RouteKind.Archive : RouteKind.Singular,
            Path = path,
            Types = [postsPage ? "post" : content.Type],
            ContentId = content.Id,
            Slug = content.Slug,
            Page = page,
            PostsPage = postsPage,
            StaticFrontPage = home,
        };
        var title = postsPage ? types.Find("post")?.Label ?? "post" : content.Title;
        var defaults = new PageMetadata($"{title} · {site.Name}", content.Excerpt, site.Absolute(path), Html.Empty);
        return new SeoPage(route, defaults, content, null, null, null) { Home = home };
    }

    private async Task<SeoResolvedMetadata> BuildResultAsync(SeoPage page, CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken);
        var site = sites.Current.ForPublic();
        var visible = (await options.ReadingAsync(cancellationToken)).SearchEngineVisible;
        var responseNoIndex = http.HttpContext is { } ctx && HasUnqualifiedNoIndex(ctx.Response.Headers["X-Robots-Tag"]);
        if (page.Preview || page.Content is { IsPublished: false } or { IsProtected: true } || page.Route.Kind == RouteKind.Custom
            || responseNoIndex)
        {
            return new SeoResolvedMetadata(page.Defaults with { Description = null, Canonical = null, Extra = new Html("<meta name=\"robots\" content=\"noindex,nofollow\">\n") }, null);
        }

        var rule = Rule(page, settings);
        var fields = page.Content?.Fields ?? page.Term?.Fields;
        var authorProfile = page.Author is { } author
            ? (await accounts.ReadAsync(author.Id, cancellationToken)).Author : null;
        var primaryCategory = await PrimaryCategoryAsync(page.Content, cancellationToken);
        var tags = await TagsAsync(page.Content, rule, fields, cancellationToken);
        var presentation = Describe(page, settings, site, rule, authorProfile, primaryCategory, tags);
        var (title, description, url, siteName, excerpt, _, expand) = presentation;
        var index = visible && !page.NotFound && !page.Search && (!settings.NoIndexPaged || page.Route.Page <= 1)
            && (page.Route.Kind != RouteKind.AuthorArchive || page.ArchiveHasContent || settings.IndexEmptyAuthorArchive)
            && authorProfile?.NoIndex != true
            && SeoFields.Indexable(fields, rule);
        var follow = visible && fields?.GetText(SeoFields.Follow) != "nofollow";
        var html = new StringBuilder();
        Meta(html, "name", "robots", Robots(fields, index, follow));
        if (page.NotFound)
            return new SeoResolvedMetadata(new PageMetadata(title, description, null, new Html(html.ToString())), null);

        var keywords = settings.Features.MetaKeywords && index ? presentation.Keywords : null;
        Meta(html, "name", "keywords", keywords);

        if (page.Home && page.Route.Page == 1)
        {
            foreach (var (service, tag) in SeoText.VerificationTags)
                Meta(html, "name", tag, settings.Verification.GetValueOrDefault(service));
        }

        var image = await ImageAsync(page, settings, site, cancellationToken);
        var ogTitle = expand(fields?.GetText(SeoFields.OpenGraphTitle)) ?? expand(rule.SocialTitle) ?? title;
        var ogDescription = expand(fields?.GetText(SeoFields.OpenGraphDescription)) ?? expand(rule.SocialDescription) ?? description ?? excerpt ?? SeoText.Plain(site.Description);
        var ogImage = SeoText.Url(site, fields?.GetText(SeoFields.OpenGraphImage)) ?? SeoText.Url(site, rule.SocialImage) ?? image;
        var ogType = page is { Content.Type: "post", Route.PostsPage: false, Home: false } ? "article" : page.Author is not null ? "profile" : "website";
        var articleAuthor = ogType == "article" && (settings.Features.OpenGraph || settings.Features.Twitter)
            && page.Content?.AuthorId is { } byline
            ? await AuthorFactsAsync(byline, null, null, site, settings, cancellationToken) : null;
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
                Meta(html, "property", "article:author", articleAuthor?.Facebook);
                Meta(html, "property", "article:published_time", Iso(article.PublishedAt));
                Meta(html, "property", "article:modified_time", Iso(article.UpdatedAt));
            }
        }

        if (settings.Features.Twitter)
        {
            var representative = await RepresentativeAsync(settings, site, cancellationToken);
            var account = representative?.XHandle ?? settings.TwitterSite;
            Meta(html, "name", "twitter:card", "summary_large_image");
            Meta(html, "name", "twitter:site", account);
            if (ogType == "article")
                Meta(html, "name", "twitter:creator", articleAuthor?.XHandle ?? account);
            Twitter(html, "title", expand(fields?.GetText(SeoFields.TwitterTitle)), settings.Features.OpenGraph ? ogTitle : title, settings.Features.OpenGraph);
            Twitter(html, "description", expand(fields?.GetText(SeoFields.TwitterDescription)), settings.Features.OpenGraph ? ogDescription : description ?? excerpt, settings.Features.OpenGraph);
            Twitter(html, "image", SeoText.Url(site, fields?.GetText(SeoFields.TwitterImage)), settings.Features.OpenGraph ? ogImage : image, settings.Features.OpenGraph);
        }

        if (settings.Features.Schema)
        {
            var graph = await BuildGraphAsync(page, settings, site, rule, presentation, image, cancellationToken, authorProfile);
            var document = new JsonObject { ["@context"] = SeoGraph.ContextUrl, ["@graph"] = graph };
            html.Append("<script type=\"application/ld+json\">").Append(document.ToJsonString()).Append("</script>\n");
        }
        return new SeoResolvedMetadata(new PageMetadata(title, description, index ? url : null, new Html(html.ToString())), keywords);
    }

    internal (string Title, string? Description, string? Url) TermSearch(Term term, SeoSettings settings, SiteInfo site)
    {
        var path = router.TermArchiveFor(term.Taxonomy, term.Slug);
        var route = new RouteValues { Kind = RouteKind.TermArchive, Path = path ?? "/", Taxonomy = term.Taxonomy, Term = term.Slug };
        var defaults = new PageMetadata($"{term.Name} · {site.Name}", term.Description, null, Html.Empty);
        var page = new SeoPage(route, defaults, null, term, null, null);
        var presentation = Describe(page, settings, site, settings.ForTaxonomy(term.Taxonomy));
        return (presentation.Title, presentation.Description, SeoText.Url(site, path, canonical: true));
    }

    private async Task<string?> PrimaryCategoryAsync(Content? content, CancellationToken cancellationToken)
    {
        var id = content is null ? 0 : SeoPrimaryTerms.Choose(content, "category", 0);
        return id > 0 ? (await terms.GetAsync(id, cancellationToken))?.Name : null;
    }

    private async Task<string?> TagsAsync(Content? content, SeoRule rule, IReadOnlyDictionary<string, JsonElement>? fields, CancellationToken cancellationToken)
    {
        if (content is null || !content.Terms.TryGetValue("tag", out var ids) || ids.Count == 0 || !UsesTagsToken(rule, fields))
            return null;
        var assigned = await terms.ForContentAsync(content.Id, cancellationToken);
        if (!assigned.TryGetValue("tag", out var items) || items.Count == 0)
            return null;
        var names = items.Select(static term => SeoText.Plain(term.Name)).Where(static name => name is { Length: > 0 }).ToArray();
        return names.Length > 0 ? string.Join(", ", names) : null;
    }

    private static bool UsesTagsToken(SeoRule rule, IReadOnlyDictionary<string, JsonElement>? fields)
    {
        return ContainsTags(rule.Title) || ContainsTags(rule.Description) || ContainsTags(rule.Keywords)
            || ContainsTags(rule.SocialTitle) || ContainsTags(rule.SocialDescription)
            || ContainsTags(fields?.GetText(SeoFields.Title)) || ContainsTags(fields?.GetText(SeoFields.Description))
            || ContainsTags(fields?.GetText(SeoFields.Keywords)) || ContainsTags(fields?.GetText(SeoFields.OpenGraphTitle))
            || ContainsTags(fields?.GetText(SeoFields.OpenGraphDescription)) || ContainsTags(fields?.GetText(SeoFields.TwitterTitle))
            || ContainsTags(fields?.GetText(SeoFields.TwitterDescription));

        static bool ContainsTags(string? value) => value?.Contains("%%tags%%", StringComparison.OrdinalIgnoreCase) == true;
    }

    private SeoPresentation Describe(SeoPage page, SeoSettings settings, SiteInfo site, SeoRule rule,
        SeoAuthorProfile? author = null, string? primaryCategory = null, string? tags = null)
    {
        var fields = page.Content?.Fields ?? page.Term?.Fields;
        var siteName = SeoText.Plain(settings.SiteName) ?? site.Name;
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
            ["primary_category"] = primaryCategory,
            ["tags"] = tags,
            ["name"] = page.Author?.DisplayName,
            ["searchphrase"] = page.Route.Search,
            ["date"] = page.Content?.PublishedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ArchiveDate(page.Route),
        };

        string? Expand(string? pattern) => SeoText.Expand(pattern, variables, settings.Separator);
        var title = Expand(fields?.GetText(SeoFields.Title) ?? author?.Title) ?? Expand(rule.Title) ?? page.Defaults.Title;
        var description = Expand(fields?.GetText(SeoFields.Description) ?? author?.Description) ?? Expand(rule.Description);
        var keywords = SeoText.Keywords(Expand(fields?.GetText(SeoFields.Keywords) ?? author?.Keywords))
            ?? SeoText.Keywords(Expand(rule.Keywords));
        var address = SeoText.Url(site, Address(page, router), canonical: true) ?? site.Absolute(page.Route.Path);
        var url = SeoText.Url(site, fields?.GetText(SeoFields.Canonical), canonical: true) ?? address;
        return new SeoPresentation(title, description, url, siteName, excerpt, keywords, Expand);
    }

    private async Task<JsonArray> BuildGraphAsync(SeoPage page, SeoSettings settings, SiteInfo site, SeoRule rule,
        SeoPresentation presentation, string? image, CancellationToken cancellationToken, SeoAuthorProfile? authorProfile = null)
    {
        var authorId = page.Content?.AuthorId ?? page.Author?.Id;
        var author = authorId is { } id && (page.Author is not null || (!page.Route.PostsPage && SeoGraph.ArticleType(page, rule) != "None"))
            ? await AuthorFactsAsync(id, page.Author, authorProfile, site, settings, cancellationToken) : null;
        var representative = await RepresentativeAsync(settings, site, cancellationToken);
        var trail = await breadcrumbs.ForAsync(page, settings, cancellationToken);
        var portrait = settings.Representation == "person" ? SeoText.Url(site, settings.RepresentativeImage) ?? representative?.Image : null;
        var logo = portrait ?? SeoText.Url(site, settings.Logo) ?? (site.LogoId is { } logoId ? await ImageAsync(logoId, site, cancellationToken) : null);
        var publisher = SeoText.Plain(settings.DisplayName) ?? presentation.SiteName;
        var facts = new SeoGraphFacts(presentation.Url, presentation.Title, presentation.Description, presentation.SiteName,
            publisher, logo, image, author, representative, trail);
        return SeoGraph.Build(site, settings, page, rule, facts);
    }

    private Task<SeoAuthorFacts?> RepresentativeAsync(SeoSettings settings, SiteInfo site, CancellationToken cancellationToken) =>
        settings is { Representation: "person", RepresentativeUserId: { } id }
            ? AuthorFactsAsync(id, null, null, site, settings, cancellationToken) : Task.FromResult<SeoAuthorFacts?>(null);

    private async Task<SeoAuthorFacts?> AuthorFactsAsync(long id, User? author, SeoAuthorProfile? profile, SiteInfo site,
        SeoSettings settings, CancellationToken cancellationToken)
    {
        if (_authors.TryGetValue(id, out var cached))
            return cached;
        if (author?.Id != id)
            author = await users.GetAsync(id, cancellationToken);
        if (author is null)
            return _authors[id] = null;

        profile ??= (await accounts.ReadAsync(id, cancellationToken)).Author;
        var archive = settings.AuthorArchive ? SeoText.Url(site, router.AuthorArchiveFor(author.Slug)) : null;
        var x = SeoSocial.XHandle(profile.Social?.GetValueOrDefault("x"));
        var platformUrls = profile.Social?.Where(static item => item.Key != "x").Select(static item => item.Value) ?? [];
        var profiles = profile.Profiles.Concat(platformUrls).Prepend(author.Website)
            .Append(x is null ? null : "https://x.com/" + x[1..]).Select(value => SeoText.Url(site, value))
            .OfType<string>().Where(value => value != archive).Distinct(StringComparer.Ordinal).ToArray();
        var image = author.AvatarMediaId is { } mediaId ? await ImageAsync(mediaId, site, cancellationToken) : null;
        return _authors[id] = new SeoAuthorFacts(site.Absolute("/") + "#author-" + id.ToString(CultureInfo.InvariantCulture),
            SeoText.Plain(author.DisplayName) ?? "", archive, SeoText.Plain(author.Bio), SeoText.Plain(profile.Pronouns), image, profiles,
            SeoText.Url(site, profile.Social?.GetValueOrDefault("facebook")), x);
    }

    private static readonly HashSet<string> ParameterizedRobotsDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "max-snippet", "max-image-preview", "max-video-preview", "unavailable_after",
    };

    private static bool IsBotPrefix(string prefix)
    {
        if (prefix.Length == 0 || ParameterizedRobotsDirectives.Contains(prefix))
            return false;
        if (!char.IsAsciiLetter(prefix[0]))
            return false;
        foreach (var ch in prefix)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
                return false;
        }

        return true;
    }

    /// <summary>仅当响应的 <c>X-Robots-Tag</c> 包含未限定爬虫（全局）的 <c>noindex</c> / <c>none</c> 指令时返回 <see langword="true"/>。</summary>
    internal static bool HasUnqualifiedNoIndex(Microsoft.Extensions.Primitives.StringValues headerValues)
    {
        foreach (var raw in headerValues)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colon = part.IndexOf(':');
                if (colon >= 0)
                {
                    var prefix = part[..colon].Trim();
                    if (IsBotPrefix(prefix))
                        break;
                }

                var token = colon >= 0 ? part[..colon].Trim() : part;
                if (token.Equals("noindex", StringComparison.OrdinalIgnoreCase)
                    || token.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private sealed record SeoPresentation(string Title, string? Description, string Url, string SiteName, string? Excerpt, string? Keywords, Func<string?, string?> Expand);

    internal static string? Address(SeoPage page, IPermalinkRouter router) => page switch
    {
        { Home: true, Content: not null } => ContentAddress(router.FrontPage(), page.Route.Page),
        { Home: true } => router.FrontPage(page.Route.Page),
        { Content: { } content, Route: { PostsPage: true, Page: 1 } } => router.PermalinkFor(content),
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

    private async Task<string?> ImageAsync(SeoPage page, SeoSettings settings, SiteInfo site, CancellationToken cancellationToken)
    {
        if (page.Content is { } owner)
        {
            var resolved = featuredImages is not null
                ? await featuredImages.ResolveAsync(owner, new FeaturedImageResolveOptions { RequireImageMedia = true }, cancellationToken)
                : FeaturedImage.From(owner, owner.FeaturedMediaId is { } id ? await media.GetAsync(id, cancellationToken) : null, media.UrlFor, requireImageMedia: true);
            if (resolved is not null && SeoText.Url(site, resolved.Url) is { } featured)
                return featured;
        }
        if (page.Content is { } content && SeoText.BodyImages(content.Body.Blocks, site).FirstOrDefault() is { } image)
            return image;
        if (page.Author?.AvatarMediaId is { } avatar && await ImageAsync(avatar, site, cancellationToken) is { } portrait)
            return portrait;
        return SeoText.Url(site, page.Attachment?.Url) ?? SeoText.Url(site, settings.DefaultImage);
    }

    private async Task<string?> ImageAsync(long id, SiteInfo site, CancellationToken cancellationToken) =>
        await media.GetAsync(id, cancellationToken) is { } image && image.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            ? SeoText.Url(site, image.Url) : null;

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

internal sealed record SeoResolvedMetadata(PageMetadata Page, string? Keywords);

internal sealed record SeoPage(RouteValues Route, PageMetadata Defaults, Content? Content, Term? Term, User? Author, MediaItem? Attachment)
{
    public bool NotFound { get; init; }
    public bool Home { get; init; }
    public bool Search { get; init; }
    public bool ArchiveHasContent { get; init; } = true;
    public bool Preview { get; init; }
}
