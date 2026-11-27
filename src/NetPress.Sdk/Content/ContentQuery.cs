using System.Globalization;
using System.Text.Json.Serialization;
using NetPress.Routing;

namespace NetPress.Contents;

/// <summary>字段过滤的比较符。</summary>
public enum FieldOp
{
    /// <summary>等于。</summary>
    Equal,

    /// <summary>不等于。</summary>
    NotEqual,

    /// <summary>大于。</summary>
    Greater,

    /// <summary>大于等于。</summary>
    GreaterOrEqual,

    /// <summary>小于。</summary>
    Less,

    /// <summary>小于等于。</summary>
    LessOrEqual,

    /// <summary>文本包含。</summary>
    Contains,

    /// <summary>文本以此开头。</summary>
    StartsWith,
}

/// <summary>一条字段过滤：对可查询字段的索引值比较。值按字段的索引类型解释：文本、数字（可给数字或可解析的字符串）、时间（<see cref="DateTimeOffset"/> 或 ISO 8601 字符串）、引用（整数）。</summary>
/// <param name="Field">字段名。</param>
/// <param name="Op">比较符。</param>
/// <param name="Value">比较值。</param>
public sealed record FieldFilter(string Field, FieldOp Op, string Value)
{
    /// <summary>构造。</summary>
    /// <param name="field">字段名。</param>
    /// <param name="op">比较符。</param>
    /// <param name="value">比较值：字符串、数字、布尔、时间或整数。</param>
    /// <returns>过滤。</returns>
    public static FieldFilter Of(string field, FieldOp op, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(value);
        var text = value switch
        {
            string s => s,
            bool b => b ? "1" : "0",
            DateTimeOffset d => d.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateTime d => new DateTimeOffset(d.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : d).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
        return new FieldFilter(field, op, text);
    }
}

/// <summary>按字段排序。</summary>
/// <param name="Field">字段名。</param>
/// <param name="Descending">是否倒序。</param>
public sealed record FieldOrder(string Field, bool Descending);

/// <summary>按插件已有关系数据中的整数排序。缺失值排在末尾，同值按发布时间与 ID 倒序。</summary>
/// <param name="Projection">插件代码提供的可组合 SELECT。返回唯一的 <c>content_id</c>、可空的 <c>content_version</c> 和整数 <c>sort_value</c>。SQL 标识符来自插件，值使用参数。</param>
/// <param name="Descending">数值是否倒序。</param>
/// <param name="PublicOnly">是否只为已发布且无密码的内容采用排序值。</param>
public sealed record ContentNumericOrder(FormattableString Projection, bool Descending, bool PublicOnly = false);

/// <summary>按插件文档的版本化索引标记筛选内容。文档键为内容 ID，索引格式为「内容版本:标记:其他标记:」。</summary>
/// <param name="PluginId">文档所属的插件。</param>
/// <param name="Collection">文档集合。</param>
/// <param name="Slot">文档登记的索引槽位，从 1 到 3。</param>
/// <param name="Token">完整标记，不含冒号。</param>
/// <param name="Exclude">是否只查询当前版本文档缺少标记的内容。</param>
public sealed record ContentDocumentFilter(string PluginId, string Collection, int Slot, string Token, bool Exclude = false);

/// <summary>发布时间排序的定位点；时间相同再比较内容 ID，不包含定位点本身。</summary>
/// <param name="PublishedAt">发布时间；未发布内容按创建时间。</param>
/// <param name="Id">内容 ID。</param>
public sealed record ContentCursor(DateTimeOffset PublishedAt, long Id);

/// <summary>一条术语过滤：按分类法下的术语（slug 或 ID，任一命中）包含或排除内容；分层分类法默认连后代术语一起算。多条过滤之间是「都满足」。</summary>
/// <param name="Taxonomy">分类法。</param>
/// <param name="Slugs">术语 slug。</param>
/// <param name="Ids">术语 ID。</param>
/// <param name="IncludeChildren">分层分类法是否包含后代术语。</param>
public sealed record TermFilter(string Taxonomy, IReadOnlyList<string> Slugs, IReadOnlyList<long> Ids, bool IncludeChildren = true)
{
    /// <summary>排除命中任一术语的内容；未解析到术语时不排除任何内容。缺省为只保留命中的内容。</summary>
    public bool Exclude { get; init; }

    /// <summary>同时匹配该分类法未关联任何术语的内容；与术语命中做或运算，再应用排除开关。</summary>
    public bool MatchUnassigned { get; init; }
}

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

    /// <summary>标题倒序。</summary>
    TitleDescending,

    /// <summary>前台搜索相关性，再按发布时间倒序。</summary>
    SearchRelevance,

    /// <summary>别名正序。</summary>
    SlugAscending,

    /// <summary>别名倒序。</summary>
    SlugDescending,

    /// <summary>作者 ID 正序。</summary>
    AuthorAscending,

    /// <summary>作者 ID 倒序。</summary>
    AuthorDescending,

    /// <summary>父内容 ID 正序。</summary>
    ParentAscending,

    /// <summary>父内容 ID 倒序。</summary>
    ParentDescending,

    /// <summary>关闭讨论的内容在前。</summary>
    DiscussionAscending,

    /// <summary>开放讨论的内容在前。</summary>
    DiscussionDescending,

    /// <summary>更新时间正序。</summary>
    UpdatedAscending,

    /// <summary>手动排序值倒序，再按标题倒序。</summary>
    SortOrderDescending,
}

/// <summary>
/// 内容查询的意图：类型、状态、slug、分页、排序、字段与术语过滤。不可变，每个方法返回新实例。
/// 插件通过 <c>Query.Building</c> 过滤器改意图（如主查询是搜索时排除某类型），通过 <c>Query.Expression</c> 给表达式追加条件。
/// 结果按意图与当前用户缓存（标签失效），<see cref="NoCache"/> 跳过。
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

    /// <summary>精确匹配内容显式选择的模板名。</summary>
    public string? Template { get; init; }

    /// <summary>只要这些 ID。</summary>
    public IReadOnlyList<long> Ids { get; init; } = [];

    /// <summary>排除这些 ID；先过滤，再计数和分页。</summary>
    public IReadOnlyList<long> ExcludeIds { get; init; } = [];

    /// <summary>父内容；<see langword="null"/> 不限。</summary>
    public long? ParentId { get; init; }

    /// <summary>匹配任一父内容；空不限制，零匹配无父内容，与 <see cref="ParentId"/> 叠加。</summary>
    public IReadOnlyList<long> ParentIds { get; init; } = [];

    /// <summary>作者；<see langword="null"/> 不限。</summary>
    public long? AuthorId { get; init; }

    /// <summary>匹配任一作者；空不限制，与 <see cref="AuthorId"/> 叠加。</summary>
    public IReadOnlyList<long> AuthorIds { get; init; } = [];

    /// <summary>排除这些作者，保留未分配作者的内容。</summary>
    public IReadOnlyList<long> ExcludeAuthorIds { get; init; } = [];

    /// <summary>仅把私密状态限制为该作者；其他状态不受影响。空为不限，调用方仍须结合状态及权限决定查询范围。</summary>
    public long? PrivateAuthorId { get; init; }

    /// <summary>前台列表从仅已发布的查询扩展为当前登录者可读的私密内容，并按当前密码授权搜索正文。</summary>
    public bool VisitorVisibility { get; init; }

    /// <summary>在数据库计数与分页前排除带密码保护的内容。</summary>
    public bool ExcludeProtected { get; init; }

    /// <summary>搜索词。缺省按字面匹配标题和摘要。</summary>
    public string? Search { get; init; }

    /// <summary>启用前台分词搜索，匹配标题、摘要与区块正文，并排除密码保护的内容。</summary>
    public bool SearchBody { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>在分页前跳过的条数；负数按零处理，总条数不含跳过的内容。</summary>
    public int Offset { get; init; }

    /// <summary>排序。</summary>
    public ContentOrder Order { get; init; } = ContentOrder.PublishedDescending;

    /// <summary>字段过滤（全部满足）。</summary>
    public IReadOnlyList<FieldFilter> FieldFilters { get; init; } = [];

    /// <summary>插件文档索引过滤（全部满足），仅匹配该内容的当前保存版本。</summary>
    public IReadOnlyList<ContentDocumentFilter> DocumentFilters { get; init; } = [];

    /// <summary>按字段排序；给出时优先于 <see cref="Order"/>（<see cref="Order"/> 作为次序）。</summary>
    public FieldOrder? OrderByField { get; init; }

    /// <summary>在数据库分页前从插件关系数据取得排序值。版本列非空时须匹配当前版本。此排序绕过缓存和读副本，只能由可信代码指定。</summary>
    [JsonIgnore]
    public ContentNumericOrder? OrderByNumber { get; init; }

    /// <summary>术语过滤（全部满足）。</summary>
    public IReadOnlyList<TermFilter> TermFilters { get; init; } = [];

    /// <summary>发布时间不晚于此（定时发布任务用）。</summary>
    public DateTimeOffset? PublishedBefore { get; init; }

    /// <summary>目录日期下限（含），无发布时间时用创建时间。</summary>
    public DateTimeOffset? PublicationFrom { get; init; }

    /// <summary>目录日期上限（不含），无发布时间时用创建时间。</summary>
    public DateTimeOffset? PublicationUntil { get; init; }

    /// <summary>发布时间与 ID 严格位于此游标之前；不改变 <see cref="Order"/>，可用于稳定的上一篇查询。</summary>
    public ContentCursor? PublishedBeforeCursor { get; init; }

    /// <summary>发布时间与 ID 严格位于此游标之后；不改变 <see cref="Order"/>，可用于稳定的下一篇查询。</summary>
    public ContentCursor? PublishedAfterCursor { get; init; }

    /// <summary>只要这一年发布的（按站点时区；发布时间缺失时回退创建时间，日期归档用）。</summary>
    public int? Year { get; init; }

    /// <summary>只要这一月发布的（1–12，按站点时区）；要配 <see cref="Year"/>。</summary>
    public int? Month { get; init; }

    /// <summary>只要这一天发布的（1–31，按站点时区）；要配 <see cref="Year"/> 与 <see cref="Month"/>。</summary>
    public int? Day { get; init; }

    /// <summary>指定日历年内的原生 MySQL 周号（0–53）；必须同时指定 Year。</summary>
    public int? Week { get; init; }

    /// <summary>周号使用的一周起始日；空时由存储读取站点常规设置。</summary>
    public DayOfWeek? WeekStart { get; init; }

    /// <summary>最后更新时间早于此（回收站清理用）。</summary>
    public DateTimeOffset? UpdatedBefore { get; init; }

    /// <summary>跳过查询缓存（任务、依赖请求状态的表达式钩子、管理列表用）。</summary>
    public bool NoCache { get; init; }

    /// <summary>只要置顶的（<see langword="true"/>）/ 只要没置顶的（<see langword="false"/>）/ 不管（<see langword="null"/>）。</summary>
    public bool? Sticky { get; init; }

    /// <summary>置顶的排最前（首页用；其余排序不变）。按字段排序时忽略。</summary>
    public bool StickyFirst { get; init; }

    /// <summary>某些类型的内容。</summary>
    /// <param name="types">类型。</param>
    /// <returns>查询。</returns>
    public static ContentQuery For(params IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return new ContentQuery { Types = [.. types] };
    }

    /// <summary>由路由值构造主查询：单页按类型与 slug，首页 / 归档按类型分页，日期归档按年月日，搜索按搜索词；都只取已发布的。</summary>
    /// <param name="route">路由值。</param>
    /// <returns>查询；404 路由给出一个匹配不到任何内容的查询。</returns>
    public static ContentQuery FromRoute(RouteValues route)
    {
        ArgumentNullException.ThrowIfNull(route);
        var query = new ContentQuery { Types = route.Types, Statuses = [ContentStatus.Published], Page = route.Page };
        return route.Kind switch
        {
            RouteKind.Singular => query with { Slug = route.Slug, Ids = route.ContentId is { } id ? [id] : [], PageSize = 1, Page = 1 },
            RouteKind.FrontPage => query with { StickyFirst = true },
            RouteKind.Archive => query,
            RouteKind.TermArchive when route.Taxonomy is { } taxonomy && route.Term is { } term => query with { TermFilters = [new TermFilter(taxonomy, [term], [])] },
            RouteKind.AuthorArchive => query,   // 作者 ID 由前端控制器按 slug 查到后填入
            RouteKind.DateArchive => query with { Year = route.Year, Month = route.Month, Day = route.Day, Week = route.Week is > 0 ? route.Week : null },
            RouteKind.Search => query with { Search = route.Search, SearchBody = true, Order = ContentOrder.SearchRelevance },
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

    /// <summary>按可查询字段过滤（17：<c>.WhereField("starts_at", FieldOp.GreaterOrEqual, now)</c>）。</summary>
    /// <param name="field">字段名。</param>
    /// <param name="op">比较符。</param>
    /// <param name="value">比较值。</param>
    /// <returns>查询。</returns>
    public ContentQuery WhereField(string field, FieldOp op, object value) => this with { FieldFilters = [.. FieldFilters, FieldFilter.Of(field, op, value)] };

    /// <summary>按可查询字段排序。</summary>
    /// <param name="field">字段名。</param>
    /// <param name="descending">是否倒序。</param>
    /// <returns>查询。</returns>
    public ContentQuery OrderByFieldValue(string field, bool descending = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return this with { OrderByField = new FieldOrder(field, descending) };
    }

    /// <summary>挂着某术语（分层分类法含后代）的内容。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="slug">术语 slug。</param>
    /// <param name="includeChildren">分层分类法是否包含后代术语。</param>
    /// <returns>查询。</returns>
    public ContentQuery InTerm(string taxonomy, string slug, bool includeChildren = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return this with { TermFilters = [.. TermFilters, new TermFilter(taxonomy, [slug], [], includeChildren)] };
    }

    /// <summary>挂着这些术语之一的内容。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="slugs">术语 slug。</param>
    /// <returns>查询。</returns>
    public ContentQuery InTerms(string taxonomy, params IReadOnlyList<string> slugs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        ArgumentNullException.ThrowIfNull(slugs);
        return this with { TermFilters = [.. TermFilters, new TermFilter(taxonomy, [.. slugs], [])] };
    }

    /// <summary>挂着这些术语（按 ID）之一的内容。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="ids">术语 ID。</param>
    /// <returns>查询。</returns>
    public ContentQuery InTermIds(string taxonomy, params IReadOnlyList<long> ids)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        ArgumentNullException.ThrowIfNull(ids);
        return this with { TermFilters = [.. TermFilters, new TermFilter(taxonomy, [], [.. ids])] };
    }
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
