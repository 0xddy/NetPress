using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Modules.Sitemaps;

/// <summary>
/// 站点地图与 robots.txt：<c>/sitemap.xml</c> 是索引，列出每种公开内容类型的 <c>/sitemap-{type}.xml</c>（每页 200 条，第 2 页起 <c>/sitemap-{type}-{n}.xml</c>）
/// 与每个公开分类法的 <c>/sitemap-tax-{taxonomy}.xml</c>（第 2 页起 <c>/sitemap-tax-{taxonomy}/{n}.xml</c>）；<c>/robots.txt</c> 指向索引。在 <c>Request.Intercept</c> 里接管。
/// 「阅读」设置关掉对搜索引擎的可见性时，robots.txt 只出 <c>Disallow: /</c>，站点地图不再生成（WordPress 的 <c>wp_sitemaps_enabled</c> 跟着 <c>blog_public</c>）。
/// </summary>
public sealed class SitemapsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.Takeover(RequestHooks.Intercept, static (e, context) => SitemapHandler.TryHandleAsync(e.Request, context), id: "sitemap");
    }
}

/// <summary>站点地图路径的解析与生成。</summary>
internal static partial class SitemapHandler
{
    /// <summary>每页条数（内容查询的上限）。</summary>
    public const int PageSize = ContentQuery.MaxPageSize;

    private const string Namespace = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n";
    private const int MaxAge = 600;

    /// <summary>路径是站点地图或 robots.txt 就生成并接管。</summary>
    /// <param name="request">当前请求。</param>
    /// <param name="context">钩子上下文。</param>
    /// <returns>接管结果。</returns>
    public static async ValueTask<Takeover<IResult>> TryHandleAsync(IRequestContext request, HookContext context)
    {
        var path = request.Route.Path;
        var services = context.Services;
        var cancellationToken = context.CancellationToken;
        if (path == "/robots.txt")
        {
            string robots;
            if (await VisibleAsync(services, cancellationToken))
            {
                var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
                robots = $"User-agent: *\nDisallow: /admin/\nDisallow: /api/\nDisallow: /account/\n\nSitemap: {site.Url}/sitemap.xml\n";
            }
            else
            {
                robots = "User-agent: *\nDisallow: /\n";
            }

            return Takeover.Handled<IResult>(new StaticResult(robots, "text/plain; charset=utf-8", MaxAge));
        }

        // 站点不对搜索引擎可见：站点地图整套不生成，路径照常走到 404
        if (path.StartsWith("/sitemap", StringComparison.Ordinal) && !await VisibleAsync(services, cancellationToken))
        {
            return Takeover.Unhandled<IResult>();
        }

        if (path == "/sitemap.xml")
        {
            return Takeover.Handled(Sitemap(await IndexAsync(services, cancellationToken)));
        }

        if (TaxonomyPattern().Match(path) is { Success: true } taxonomyMatch)
        {
            var page = 1;
            if (taxonomyMatch.Groups[2] is { Success: true } number &&
                (!int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 2))
            {
                return Takeover.Unhandled<IResult>();
            }

            var xml = await TaxonomyAsync(taxonomyMatch.Groups[1].Value, page, services, cancellationToken);
            return xml is null ? Takeover.Unhandled<IResult>() : Takeover.Handled(Sitemap(xml));
        }

        if (ContentPattern().Match(path) is { Success: true } contentMatch)
        {
            var page = 1;
            if (contentMatch.Groups[2] is { Success: true } number &&
                (!int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 2))
            {
                return Takeover.Unhandled<IResult>();
            }

            var xml = await ContentAsync(contentMatch.Groups[1].Value, page, services, cancellationToken);
            return xml is null ? Takeover.Unhandled<IResult>() : Takeover.Handled(Sitemap(xml));
        }

        return Takeover.Unhandled<IResult>();

        IResult Sitemap(string xml) =>
            StaticResult.Sitemap(services.GetService<IHttpContextAccessor>()?.HttpContext, xml, MaxAge);
    }

    /// <summary>「阅读」设置里「对搜索引擎的可见性」；没有设置存储（裸壳）时按可见算。</summary>
    private static async ValueTask<bool> VisibleAsync(IServiceProvider services, CancellationToken cancellationToken)
        => services.GetService<ISiteOptions>() is not { } options || (await options.ReadingAsync(cancellationToken)).SearchEngineVisible;

    private static IEnumerable<ContentTypeDefinition> PublicTypes(IServiceProvider services)
        => services.GetRequiredService<IContentTypeRegistry>().All.Where(static t => t.IsPublic && t.Permalink is not null);

    private static async ValueTask<IEnumerable<TaxonomyDefinition>> PublicTaxonomiesAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var include = await services.GetRequiredService<IHooks>().ApplyAsync(SitemapHooks.IncludeTaxonomies, true, site, cancellationToken);
        return include ? services.GetRequiredService<ITaxonomyRegistry>().All.Where(static t => t.IsPublic && t.Archive is not null) : [];
    }

    private static async Task<string> IndexAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var contents = services.GetRequiredService<IContentStore>();
        var xml = new StringBuilder(Declaration).Append("<sitemapindex xmlns=\"").Append(Namespace).Append("\">\n");
        foreach (var type in PublicTypes(services))
        {
            var total = (await contents.QueryAsync(ContentQuery.For(type.Name).WithStatus(ContentStatus.Published).Paged(1, 1), cancellationToken)).Total;
            AppendPages($"/sitemap-{type.Name}", "-", total, PageSize);
        }

        foreach (var taxonomy in await PublicTaxonomiesAsync(services, cancellationToken))
        {
            var terms = services.GetRequiredService<ITermStore>();
            var total = (await terms.QueryAsync(TaxonomyQuery(taxonomy.Name).Paged(1, 1), cancellationToken)).Total;
            AppendPages($"/sitemap-tax-{taxonomy.Name}", "/", total, TermQuery.MaxPageSize);
        }

        return xml.Append("</sitemapindex>\n").ToString();

        void AppendPages(string prefix, string separator, int total, int size)
        {
            var pages = total == 0 ? 1 : 1 + (total - 1) / size;
            for (var page = 1; page <= pages; page++)
            {
                var suffix = page == 1 ? "" : separator + page.ToString(CultureInfo.InvariantCulture);
                xml.Append("  <sitemap><loc>").Append(Escape(site.Absolute(prefix + suffix + ".xml"))).Append("</loc></sitemap>\n");
            }
        }
    }

    private static async Task<string?> ContentAsync(string typeName, int page, IServiceProvider services, CancellationToken cancellationToken)
    {
        var types = PublicTypes(services).ToList();
        var type = types.Find(t => t.Name == typeName);
        if (type is null || page < 1)
        {
            return null;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var result = await services.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For(type.Name).WithStatus(ContentStatus.Published).OrderBy(ContentOrder.UpdatedDescending).Paged(page, PageSize), cancellationToken);
        if (page > 1 && result.Items.Count == 0)
        {
            return null;
        }

        var xml = new StringBuilder(Declaration).Append("<urlset xmlns=\"").Append(Namespace).Append("\">\n");
        if (page == 1 && types[0].Name == type.Name)
        {
            // 首页跟着第一种公开类型走（WordPress 同样处理）
            Url(xml, site.Absolute(router.FrontPage()), result.Items.Count > 0 ? result.Items.Max(static c => c.UpdatedAt) : null);
        }

        var indexable = result.Items.Where(static c => !c.IsProtected).ToList();
        var permalinks = router is IBatchPermalinkRouter batchRouter
            ? await batchRouter.PermalinkForBatchAsync(indexable, cancellationToken)
            : null;
        for (var i = 0; i < indexable.Count; i++)
        {
            var content = indexable[i];
            var permalink = permalinks is not null ? permalinks[i] : router.PermalinkFor(content);
            if (permalink is not null)
            {
                Url(xml, site.Absolute(permalink), content.UpdatedAt);
            }
        }

        return xml.Append("</urlset>\n").ToString();
    }

    private static TermQuery TaxonomyQuery(string name) => TermQuery.For(name) with { HideEmpty = true, Order = TermOrder.Id };

    private static async Task<string?> TaxonomyAsync(string taxonomyName, int page, IServiceProvider services, CancellationToken cancellationToken)
    {
        var taxonomy = (await PublicTaxonomiesAsync(services, cancellationToken)).FirstOrDefault(t => t.Name == taxonomyName);
        if (taxonomy is null)
        {
            return null;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var terms = services.GetRequiredService<ITermStore>();
        var result = await terms.QueryAsync(TaxonomyQuery(taxonomy.Name).Paged(page, TermQuery.MaxPageSize), cancellationToken);
        if (page > 1 && result.Items.Count == 0)
            return null;

        var xml = new StringBuilder(Declaration).Append("<urlset xmlns=\"").Append(Namespace).Append("\">\n");
        foreach (var term in result.Items)
        {
            if (router.TermArchiveFor(taxonomy.Name, term.Slug) is { } archive)
            {
                Url(xml, site.Absolute(archive), null);
            }
        }

        return xml.Append("</urlset>\n").ToString();
    }

    private static void Url(StringBuilder xml, string loc, DateTimeOffset? lastModified)
    {
        xml.Append("  <url><loc>").Append(Escape(loc)).Append("</loc>");
        if (lastModified is { } modified)
        {
            xml.Append("<lastmod>").Append(modified.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture)).Append("</lastmod>");
        }

        xml.Append("</url>\n");
    }

    private static string Escape(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    sb.Append(ch).Append(value[i + 1]);
                    i++;
                }
                continue;
            }

            if (char.IsLowSurrogate(ch) || !System.Xml.XmlConvert.IsXmlChar(ch))
            {
                continue;
            }

            _ = ch switch
            {
                '&' => sb.Append("&amp;"),
                '<' => sb.Append("&lt;"),
                '>' => sb.Append("&gt;"),
                '"' => sb.Append("&quot;"),
                '\'' => sb.Append("&apos;"),
                _ => sb.Append(ch),
            };
        }

        return sb.ToString();
    }

    [GeneratedRegex("^/sitemap-tax-([a-z][a-z0-9_-]*)(?:/([1-9][0-9]*))?\\.xml$")]
    private static partial Regex TaxonomyPattern();

    [GeneratedRegex("^/sitemap-([a-z][a-z0-9_-]*?)(?:-([1-9][0-9]*))?\\.xml$")]
    private static partial Regex ContentPattern();
}
