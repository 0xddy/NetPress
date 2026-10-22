using NetPress.Routing;

namespace NetPress.Contents;

/// <summary>排序。</summary>
public enum ContentOrder
{
    /// <summary>发布时间倒序（未发布的按创建时间）。</summary>
    PublishedDescending,

    /// <summary>发布时间正序。</summary>
    PublishedAscending,

    /// <summary>更新时间倒序。</summary>
    UpdatedDescending,

    /// <summary>标题正序。</summary>
    TitleAscending,

    /// <summary>手动排序值，再按标题。</summary>
    SortOrder,
}

/// <summary>
/// 内容查询的意图：类型、状态、slug、分页、排序。不可变，每个方法返回新实例。
/// 插件通过 <c>Query.Building</c> 过滤器改意图（如主查询是搜索时排除某类型）；按字段、术语过滤随阶段 3 加入。
/// </summary>
public sealed record ContentQuery
{
    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 10;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 200;

    /// <summary>内容类型；空表示不限。</summary>
    public IReadOnlyList<string> Types { get; init; } = [];

    /// <summary>状态；空表示不限。</summary>
    public IReadOnlyList<string> Statuses { get; init; } = [];

    /// <summary>精确匹配 slug。</summary>
    public string? Slug { get; init; }

    /// <summary>只要这些 ID。</summary>
    public IReadOnlyList<long> Ids { get; init; } = [];

    /// <summary>父内容；<see langword="null"/> 不限。</summary>
    public long? ParentId { get; init; }

    /// <summary>作者；<see langword="null"/> 不限。</summary>
    public long? AuthorId { get; init; }

    /// <summary>搜索词（标题与摘要包含）；全文检索随阶段 3 的搜索接口加入。</summary>
    public string? Search { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>排序。</summary>
    public ContentOrder Order { get; init; } = ContentOrder.PublishedDescending;

    /// <summary>某些类型的内容。</summary>
    /// <param name="types">类型。</param>
    /// <returns>查询。</returns>
    public static ContentQuery For(params IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return new ContentQuery { Types = [.. types] };
    }

    /// <summary>由路由值构造主查询：单页按类型与 slug，首页 / 归档按类型分页，搜索按搜索词；都只取已发布的。</summary>
    /// <param name="route">路由值。</param>
    /// <returns>查询；404 路由给出一个匹配不到任何内容的查询。</returns>
    public static ContentQuery FromRoute(RouteValues route)
    {
        ArgumentNullException.ThrowIfNull(route);
        var query = new ContentQuery { Types = route.Types, Statuses = [ContentStatus.Published], Page = route.Page };
        return route.Kind switch
        {
            RouteKind.Singular => query with { Slug = route.Slug, PageSize = 1 },
            RouteKind.FrontPage or RouteKind.Archive => query,
            RouteKind.Search => query with { Search = route.Search },
            _ => query with { Ids = [-1], PageSize = 1 },
        };
    }

    /// <summary>只要这些状态。</summary>
    /// <param name="statuses">状态。</param>
    /// <returns>查询。</returns>
    public ContentQuery WithStatus(params IReadOnlyList<string> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return this with { Statuses = [.. statuses] };
    }

    /// <summary>排除某些类型。</summary>
    /// <param name="types">类型。</param>
    /// <returns>查询。</returns>
    public ContentQuery ExcludeTypes(params IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return this with { Types = [.. Types.Where(t => !types.Contains(t, StringComparer.Ordinal))] };
    }

    /// <summary>分页。</summary>
    /// <param name="page">页码，从 1 起。</param>
    /// <param name="size">每页条数。</param>
    /// <returns>查询。</returns>
    public ContentQuery Paged(int page, int size = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return this with { Page = page, PageSize = Math.Min(size, MaxPageSize) };
    }

    /// <summary>排序。</summary>
    /// <param name="order">排序。</param>
    /// <returns>查询。</returns>
    public ContentQuery OrderBy(ContentOrder order) => this with { Order = order };
}

/// <summary>一页查询结果。</summary>
/// <param name="Items">本页内容。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record ContentPage(IReadOnlyList<Content> Items, int Page, int PageSize, int Total)
{
    /// <summary>空结果。</summary>
    public static ContentPage Empty { get; } = new([], 1, ContentQuery.DefaultPageSize, 0);

    /// <summary>总页数。</summary>
    public int TotalPages => Total == 0 ? 0 : (Total + PageSize - 1) / PageSize;

    /// <summary>是否有下一页。</summary>
    public bool HasNext => Page < TotalPages;

    /// <summary>是否有上一页。</summary>
    public bool HasPrevious => Page > 1;
}
