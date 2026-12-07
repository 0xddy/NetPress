using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Liquid;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Plugins.SeoTools;

internal sealed record SeoCrumb(string Name, string Url);

/// <summary>可见路径与 JSON-LD 共用同一份面包屑。</summary>
internal sealed class SeoBreadcrumbs(SeoStore store, ISiteInfo sites, IPermalinkRouter router, IContentStore contents, ITermStore terms,
    IStringLocalizerFactory? localizers = null)
{
    public async Task<IReadOnlyList<SeoCrumb>> ForAsync(SeoPage page, SeoSettings settings, CancellationToken cancellationToken)
    {
        var site = sites.Current.ForPublic();
        if (page.Preview || page.Home || page.Content is { IsProtected: true } or { IsPublished: false })
            return [];

        var localizer = localizers?.Create(SeoToolsPlugin.Id, string.Empty);
        var home = new SeoCrumb(SeoText.Plain(settings.BreadcrumbHome) ?? Localize(localizer, "Home", site.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "首页" : "Home"), site.Absolute(router.FrontPage()));
        var trail = new List<SeoCrumb> { home };
        if (page.Content is { } content)
            await ContentParentsAsync(content, settings, site, trail, cancellationToken);
        else if (page.Term is { ParentId: { } termParent })
            await TermParentsAsync(termParent, site, trail, cancellationToken);

        var current = page.Content?.Fields.GetText(SeoFields.Breadcrumb) ?? page.Term?.Fields.GetText(SeoFields.Breadcrumb);
        var name = SeoText.Plain(current) ?? SeoText.Plain(page.Content?.Title ?? page.Term?.Name ?? page.Author?.DisplayName ?? page.Attachment?.Title ?? page.Defaults.Title);
        if (page.NotFound)
        {
            name = SeoText.Plain(settings.BreadcrumbNotFound)
                ?? Localize(localizer, "Page not found", site.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "未找到页面" : "Page not found");
        }
        else if (page.Search && SeoText.Plain(settings.BreadcrumbSearchPrefix) is { } search)
        {
            name = search + " " + (page.Route.Search ?? name);
        }
        else if (page.Route.Kind is RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive or RouteKind.DateArchive
            && SeoText.Plain(settings.BreadcrumbArchivePrefix) is { } prefix && name is not null)
        {
            name = prefix + " " + name;
        }
        var url = site.Absolute(SeoMetadata.Address(page, router) ?? page.Route.Path);
        if (name is { Length: > 0 } && !trail.Exists(crumb => string.Equals(crumb.Url, url, StringComparison.Ordinal)))
            trail.Add(new SeoCrumb(name, url));
        return trail.Count > 1 ? trail : [];
    }

    private async Task ContentParentsAsync(Content content, SeoSettings settings, SiteInfo site, List<SeoCrumb> trail, CancellationToken cancellationToken)
    {
        var parents = new List<SeoCrumb>();
        for (var parentId = content.ParentId; parents.Count < 20 && parentId is { } id;)
        {
            var parent = await contents.GetAsync(id, cancellationToken);
            if (parent is not { IsPublished: true, IsProtected: false } || router.PermalinkFor(parent) is not { } path)
                break;
            parents.Add(new SeoCrumb(SeoText.Plain(parent.Fields.GetText(SeoFields.Breadcrumb)) ?? parent.Title, site.Absolute(path)));
            parentId = parent.ParentId;
        }
        parents.Reverse();
        trail.AddRange(parents.Where(crumb => !string.Equals(crumb.Url, trail[0].Url, StringComparison.Ordinal)));

        if (parents.Count == 0 && settings.BreadcrumbTaxonomy.Length > 0 && content.Terms.TryGetValue(settings.BreadcrumbTaxonomy, out var ids) && ids.Count > 0)
            await TermParentsAsync(SeoPrimaryTerms.Choose(content, settings.BreadcrumbTaxonomy, ids[0]), site, trail, cancellationToken);
    }

    private async Task TermParentsAsync(long id, SiteInfo site, List<SeoCrumb> trail, CancellationToken cancellationToken)
    {
        var parents = new List<SeoCrumb>();
        for (long? cursor = id; parents.Count < 20 && cursor is { } termId;)
        {
            var term = await terms.GetAsync(termId, cancellationToken);
            if (term is null || router.TermArchiveFor(term.Taxonomy, term.Slug) is not { } path)
                break;
            parents.Add(new SeoCrumb(SeoText.Plain(term.Fields.GetText(SeoFields.Breadcrumb)) ?? term.Name, site.Absolute(path)));
            cursor = term.ParentId;
        }
        parents.Reverse();
        trail.AddRange(parents);
    }

    public static ValueTask<string> TagAsync(LiquidArguments _, LiquidContext context) =>
        context.Services is { } services && context.Request is { } request
            ? services.GetRequiredService<SeoBreadcrumbs>().RenderAsync(request, context.CancellationToken)
            : ValueTask.FromResult("");

    public async ValueTask<string> RenderAsync(IRequestContext request, CancellationToken cancellationToken, string wrapper = "")
    {
        var settings = await store.GetAsync(cancellationToken);
        if (!request.IsResolved || !settings.Features.Breadcrumbs)
            return "";
        var defaultTitle = request.Date?.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? request.Route.Search ?? sites.Current.Name;
        var crumbs = await ForAsync(new SeoPage(request.Route, new PageMetadata(defaultTitle, null, null, Html.Empty), request.Content, request.Term, request.Author, request.Attachment)
        {
            NotFound = request.Is404,
            Home = request.IsFrontPage,
            Search = request.IsSearch,
        }, settings, cancellationToken);
        if (crumbs.Count == 0)
            return "";

        var localizer = localizers?.Create(SeoToolsPlugin.Id, string.Empty);
        var label = Localize(localizer, "Breadcrumbs", sites.Current.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "面包屑" : "Breadcrumbs");
        var html = new StringBuilder("<nav").Append(wrapper).Append(" aria-label=\"").Append(Html.Escape(label)).Append("\">");
        if (SeoText.Plain(settings.BreadcrumbPrefix) is { } prefix)
        {
            html.Append("<span class=\"np-seo-trail-prefix\">").Append(Html.Escape(prefix)).Append("</span> ");
        }
        html.Append("<ol class=\"np-seo-trail\">");
        for (var i = 0; i < crumbs.Count; i++)
        {
            if (i > 0)
                html.Append("<li aria-hidden=\"true\" class=\"np-seo-separator\">").Append(Html.Escape(settings.BreadcrumbSeparator)).Append("</li>");
            var crumb = crumbs[i];
            if (i < crumbs.Count - 1)
                html.Append("<li><a href=\"").Append(Html.Escape(crumb.Url)).Append("\">").Append(Html.Escape(crumb.Name)).Append("</a></li>");
            else if (settings.BreadcrumbBoldLast)
                html.Append("<li aria-current=\"page\"><strong>").Append(Html.Escape(crumb.Name)).Append("</strong></li>");
            else
                html.Append("<li aria-current=\"page\">").Append(Html.Escape(crumb.Name)).Append("</li>");
        }
        return html.Append("</ol></nav>").ToString();
    }

    private static string Localize(IStringLocalizer? localizer, string key, string fallback) =>
        localizer is not null && localizer[key] is { ResourceNotFound: false } found ? found.Value : fallback;
}
