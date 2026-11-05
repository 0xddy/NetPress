using System.Globalization;

namespace NetPress.Routing;

/// <summary>从已解析的路由生成分页链接。</summary>
public static class PermalinkRouterExtensions
{
    /// <summary>周归档地址，保留原生 m/w 参数及本站分页路径。</summary>
    /// <param name="router">路由器。</param>
    /// <param name="year">日历年。</param>
    /// <param name="week">原生周号，0–53。</param>
    /// <param name="page">从 1 开始的页码。</param>
    /// <returns>站点相对地址。</returns>
    public static string WeekArchiveFor(this IPermalinkRouter router, int year, int week, int page = 1)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentOutOfRangeException.ThrowIfLessThan(year, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, 9999);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)week, 53U);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        return string.Create(CultureInfo.InvariantCulture, $"{router.FrontPage(page)}?m={year:0000}&w={week}");
    }
    /// <summary>归档、搜索或首页的指定页地址，使用站点现有的固定链接规则；单一搜索类型保留 <c>post_type</c> 限定。</summary>
    /// <param name="router">固定链接路由器。</param>
    /// <param name="route">当前路由。</param>
    /// <param name="page">目标页，从 1 起。</param>
    /// <returns>站点相对地址。</returns>
    public static string PageFor(this IPermalinkRouter router, RouteValues route, int page)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        return route.Kind switch
        {
            RouteKind.Archive when route.PostsPage && route.Slug is { } postsSlug => page == 1 ? "/" + postsSlug : string.Create(CultureInfo.InvariantCulture, $"/{postsSlug}/page/{page}"),
            RouteKind.Archive when route.Type is { } type => router.ArchiveFor(type, page) ?? "/",
            RouteKind.TermArchive when route.Taxonomy is { } taxonomy && route.Term is { } term => router.TermArchiveFor(taxonomy, term, page) ?? "/",
            RouteKind.AuthorArchive when route.Author is { } author => router.AuthorArchiveFor(author, page),
            RouteKind.DateArchive when route.Year is { } weekYear && route.Week is { } week => router.WeekArchiveFor(weekYear, week, page),
            RouteKind.DateArchive when route.Year is { } year => router.DateArchiveFor(new DateArchive(year, route.Month, route.Day), page),
            RouteKind.Search => string.Create(CultureInfo.InvariantCulture, $"/search{(page > 1 ? $"/page/{page}" : "")}?q={Uri.EscapeDataString(route.Search ?? "")}{(route.Type is { } searchType ? "&post_type=" + Uri.EscapeDataString(searchType) : "")}"),
            _ => router.FrontPage(page),
        };
    }
}
