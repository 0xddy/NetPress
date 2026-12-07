using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Seo;

/// <summary>按页面类型生成 <c>&lt;head&gt;</c> 里的 SEO 片段：robots、Open Graph / Twitter 卡片、JSON-LD。核心已经出 title、description、canonical，这里不重复。</summary>
internal static partial class SeoHead
{
    private const int DescriptionLength = 200;

    /// <summary>生成片段（每个标签一行）。</summary>
    /// <param name="request">当前请求。</param>
    /// <param name="defaults">前置钩子微调后的页面默认元数据。</param>
    /// <param name="context">钩子上下文（请求作用域的服务）。</param>
    /// <returns>HTML。</returns>
    public static async ValueTask<string> BuildAsync(IRequestContext request, PageMetadata defaults, HookContext context)
    {
        var services = context.Services;
        var cancellationToken = context.CancellationToken;
        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var settings = await services.GetRequiredService<ISettingStore>().GetAsync(SeoSettings.Key, SeoJsonContext.Default.SeoSettings, cancellationToken) ?? new SeoSettings();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var html = new StringBuilder();

        // 「阅读」设置关掉对搜索引擎的可见性：每页都 noindex,nofollow，盖掉下面按页面类型的规则（WordPress 的 blog_public = 0）
        if (!await VisibleAsync(services, cancellationToken))
        {
            Meta(html, "name", "robots", "noindex,nofollow");
        }
        else if (request.Is404 || (request.IsSearch && settings.NoIndexSearch) || (request.Page > 1 && settings.NoIndexPaged))
        {
            Meta(html, "name", "robots", "noindex,follow");
        }

        if (request.Is404)
        {
            return html.ToString();
        }

        var facts = await DescribeAsync(request, defaults, site, settings, router, services, cancellationToken);
        if (settings.OpenGraph)
        {
            Meta(html, "property", "og:site_name", site.Name);
            Meta(html, "property", "og:type", facts.Type);
            Meta(html, "property", "og:title", facts.Title);
            if (facts.Description is { Length: > 0 })
            {
                Meta(html, "property", "og:description", facts.Description);
            }

            Meta(html, "property", "og:url", facts.Url);
            if (facts.Image is not null)
            {
                Meta(html, "property", "og:image", facts.Image);
            }

            Meta(html, "property", "og:locale", site.Locale.Replace('-', '_'));
            if (facts.Published is { } published)
            {
                Meta(html, "property", "article:published_time", Iso(published));
            }

            if (facts.Modified is { } modified)
            {
                Meta(html, "property", "article:modified_time", Iso(modified));
            }

            Meta(html, "name", "twitter:card", facts.Image is null ? "summary" : "summary_large_image");
            if (settings.TwitterSite is { Length: > 0 } twitter)
            {
                Meta(html, "name", "twitter:site", twitter);
            }
        }

        if (settings.StructuredData && facts.JsonLd is { } jsonLd)
        {
            html.Append("<script type=\"application/ld+json\">").Append(jsonLd).Append("</script>\n");
        }

        return html.ToString();
    }

    /// <summary>去标签、合并空白、截断的纯文本描述；没有为 <see langword="null"/>。</summary>
    internal static string? Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var plain = Whitespace().Replace(WebUtility.HtmlDecode(Tags().Replace(text, " ")), " ").Trim();
        if (plain.Length == 0)
        {
            return null;
        }

        return plain.Length <= DescriptionLength ? plain : plain[..DescriptionLength].TrimEnd() + "…";
    }

    /// <summary>「阅读」设置里「对搜索引擎的可见性」；没有设置存储（裸壳）时按可见算。</summary>
    private static async ValueTask<bool> VisibleAsync(IServiceProvider services, CancellationToken cancellationToken)
        => services.GetService<ISiteOptions>() is not { } options || (await options.ReadingAsync(cancellationToken)).SearchEngineVisible;

    private static string ResolvedUrl(string? defaultCanonical, string fallback) =>
        string.IsNullOrWhiteSpace(defaultCanonical) ? fallback : defaultCanonical.Trim();

    private static string? CleanTitle(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string ResolvedTitle(string? defaultTitle, string fallback, string untouchedTitle)
    {
        var normalized = CleanTitle(defaultTitle);
        return normalized is null || string.Equals(normalized, CleanTitle(untouchedTitle), StringComparison.Ordinal)
            ? fallback
            : normalized;
    }

    private static async Task<PageFacts> DescribeAsync(IRequestContext request, PageMetadata defaults, SiteInfo site, SeoSettings settings, IPermalinkRouter router, IServiceProvider services, CancellationToken cancellationToken)
    {
        var defaultImage = settings.DefaultImage is { Length: > 0 } image ? site.Absolute(image) : null;
        if (request.IsSingular && request.Content is { } content)
        {
            var url = ResolvedUrl(defaults.Canonical, site.Absolute(router.PermalinkFor(content) ?? request.Route.Path));
            var isLocked = content.IsProtected && (services.GetService<IContentPasswordGate>()?.IsLocked(content) ?? true);
            var featured = defaultImage;
            if (!isLocked)
            {
                FeaturedImage? resolved;
                if (services.GetService<IFeaturedImageResolver>() is { } resolver)
                {
                    resolved = await resolver.ResolveAsync(content, cancellationToken: cancellationToken);
                }
                else
                {
                    var loaded = content.FeaturedMediaId is { } mediaId && services.GetService<IMediaLibrary>() is { } library
                        ? await library.GetAsync(mediaId, cancellationToken)
                        : null;
                    resolved = FeaturedImage.From(content, loaded);
                }

                if (resolved is not null)
                {
                    featured = site.Absolute(resolved.Url);
                }
            }
            var contentAuthor = content.AuthorId is { } authorId ? await services.GetRequiredService<IUserDirectory>().GetAsync(authorId, cancellationToken) : null;
            // 文章类：进首页列表或有摘要的类型（文章、活动……）；页面这类结构性内容是 WebPage
            var isArticle = services.GetRequiredService<IContentTypeRegistry>().Find(content.Type) is { } definition && (definition.ShowOnFrontPage || definition.Has(ContentFeature.Excerpt));
            var title = ResolvedTitle(defaults.Title, content.Title, $"{content.Title} · {site.Name}");
            var description = isLocked ? null : Plain(defaults.Description);
            return new PageFacts(title, description, url, isArticle ? "article" : "website", featured, content.PublishedAt, content.UpdatedAt,
                JsonLd(writer =>
                {
                    writer.WriteString("@type", isArticle ? "Article" : "WebPage");
                    writer.WriteString("headline", title);
                    writer.WriteString("url", url);
                    writer.WriteString("mainEntityOfPage", url);
                    if (description is not null)
                    {
                        writer.WriteString("description", description);
                    }

                    if (featured is not null)
                    {
                        writer.WriteString("image", featured);
                    }

                    if (content.PublishedAt is { } published)
                    {
                        writer.WriteString("datePublished", Iso(published));
                    }

                    writer.WriteString("dateModified", Iso(content.UpdatedAt));
                    if (contentAuthor is not null)
                    {
                        writer.WriteStartObject("author");
                        writer.WriteString("@type", "Person");
                        writer.WriteString("name", contentAuthor.DisplayName);
                        writer.WriteString("url", site.Absolute(router.AuthorArchiveFor(contentAuthor.Slug)));

                        writer.WriteEndObject();
                    }

                    writer.WriteStartObject("publisher");
                    writer.WriteString("@type", "Organization");
                    writer.WriteString("name", site.Name);
                    writer.WriteString("url", site.Url);
                    writer.WriteEndObject();
                }));
        }

        if (request.IsTermArchive && request.Term is { } term)
        {
            var url = ResolvedUrl(defaults.Canonical, site.Absolute(router.TermArchiveFor(term.Taxonomy, term.Slug, request.Page) ?? request.Route.Path));
            var title = ResolvedTitle(defaults.Title, term.Name, $"{term.Name} · {site.Name}");
            var description = Plain(defaults.Description);
            return new PageFacts(title, description, url, "website", defaultImage, null, null, CollectionPage(title, url));
        }

        if (request.IsAuthorArchive && request.Author is { } author)
        {
            var url = ResolvedUrl(defaults.Canonical, site.Absolute(router.AuthorArchiveFor(author.Slug, request.Page) ?? request.Route.Path));
            var title = ResolvedTitle(defaults.Title, author.DisplayName, $"{author.DisplayName} · {site.Name}");
            var description = Plain(defaults.Description);
            return new PageFacts(title, description, url, "profile", defaultImage, null, null, CollectionPage(title, url));
        }

        if (request.IsSearch)
        {
            var url = ResolvedUrl(defaults.Canonical, site.Absolute(request.Route.Path));
            var translator = services.GetService<IStringLocalizer>() ?? I18n.Source;
            var untouchedSearchTitle = $"{string.Format(CultureInfo.InvariantCulture, translator["Theming.SearchTitle"], request.Route.Search)} · {site.Name}";
            var title = ResolvedTitle(defaults.Title, site.Name, untouchedSearchTitle);
            return new PageFacts(title, Plain(defaults.Description), url, "website", defaultImage, null, null, null);
        }

        var homeUrl = ResolvedUrl(defaults.Canonical, site.Absolute(request.IsFrontPage ? router.FrontPage(request.Page) : request.Route.Path));
        var homeTitle = CleanTitle(defaults.Title) ?? site.Name;
        var homeDescription = Plain(defaults.Description);
        return new PageFacts(homeTitle, homeDescription, homeUrl, "website", defaultImage, null, null,
            request.IsFrontPage && request.Page == 1
                ? JsonLd(writer =>
                {
                    writer.WriteString("@type", "WebSite");
                    writer.WriteString("name", site.Name);
                    writer.WriteString("url", site.Url);
                    if (homeDescription is not null)
                    {
                        writer.WriteString("description", homeDescription);
                    }

                    writer.WriteStartObject("potentialAction");
                    writer.WriteString("@type", "SearchAction");
                    writer.WriteString("target", site.Url + "/search?q={search_term_string}");
                    writer.WriteString("query-input", "required name=search_term_string");
                    writer.WriteEndObject();
                })
                : null);
    }

    private static string CollectionPage(string name, string url) => JsonLd(writer =>
    {
        writer.WriteString("@type", "CollectionPage");
        writer.WriteString("name", name);
        writer.WriteString("url", url);
    });

    private static string JsonLd(Action<Utf8JsonWriter> write)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("@context", "https://schema.org");
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());   // 默认编码器把 < > & 转成 \u00XX，放在 script 里安全
    }

    private static void Meta(StringBuilder html, string attribute, string name, string content)
        => html.Append("<meta ").Append(attribute).Append("=\"").Append(name).Append("\" content=\"").Append(WebUtility.HtmlEncode(content)).Append("\">\n");

    private static string Iso(DateTimeOffset value) => value.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private sealed record PageFacts(string Title, string? Description, string Url, string Type, string? Image, DateTimeOffset? Published, DateTimeOffset? Modified, string? JsonLd);
}
