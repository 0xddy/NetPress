using NetPress.Contents;

namespace NetPress.Search;

/// <summary>已登录访客在全文检索中的可见范围：始终可见公开内容，并对授权的私有类型或本人私有内容放行。</summary>
/// <param name="UserId">当前登录用户 ID。</param>
/// <param name="PublicTypes">当前查询涉及的公开内容类型。</param>
/// <param name="PrivateTypes">当前用户拥有私有阅读能力的内容类型。</param>
public sealed record SearchVisibility(long UserId, IReadOnlyList<string> PublicTypes, IReadOnlyList<string> PrivateTypes);

/// <summary>结构化字段过滤比较符。</summary>
public enum SearchFieldOperator
{
    /// <summary>等于。</summary>
    Equal,

    /// <summary>不等于。</summary>
    NotEqual,

    /// <summary>大于。</summary>
    GreaterThan,

    /// <summary>大于等于。</summary>
    GreaterThanOrEqual,

    /// <summary>小于。</summary>
    LessThan,

    /// <summary>小于等于。</summary>
    LessThanOrEqual,

    /// <summary>包含于多值集合。</summary>
    In,
}

/// <summary>针对 <see cref="SearchDocument.Attributes"/> 的结构化筛选条件。</summary>
/// <param name="Field">属性字段名。</param>
/// <param name="Operator">比较运算符。</param>
/// <param name="Value">比较目标值。</param>
public sealed record SearchFieldFilter(string Field, SearchFieldOperator Operator, SearchFieldValue Value);

/// <summary>分面聚合请求项。</summary>
/// <param name="Field">需要聚合计数的字段名。</param>
/// <param name="MaxValues">最多返回的分面桶数量。</param>
public sealed record SearchFacetRequest(string Field, int MaxValues = 20);

/// <summary>分面聚合返回的单个分桶计数。</summary>
/// <param name="Value">分面取值。</param>
/// <param name="Count">命中文档数。</param>
public sealed record SearchFacetBucket(string Value, int Count);

/// <summary>全文检索结果排序方式。</summary>
public enum SearchSortOrder
{
    /// <summary>按相关性得分降序，同分按发布时间与 ID 降序。</summary>
    Relevance,

    /// <summary>按发布时间降序。</summary>
    PublishedDescending,

    /// <summary>按发布时间升序。</summary>
    PublishedAscending,

    /// <summary>按更新时间降序。</summary>
    UpdatedDescending,

    /// <summary>按更新时间升序。</summary>
    UpdatedAscending,
}

/// <summary>发送给 <see cref="ISearchProvider.SearchAsync"/> 的结构化检索请求。</summary>
public sealed record SearchRequest
{
    /// <summary>用户原始检索词。</summary>
    public required string Query { get; init; }

    /// <summary>限定内容类型；空集合表示不限类型。</summary>
    public IReadOnlyList<string> Types { get; init; } = [];

    /// <summary>限定状态集合；默认仅查询已发布内容（fail-closed），设置了 <see cref="Visibility"/> 时优先按可见范围计算。</summary>
    public IReadOnlyList<string> Statuses { get; init; } = DefaultPublishedStatuses;

    /// <summary>已登录访客的私有内容可见范围；匿名检索为 <see langword="null"/>。</summary>
    public SearchVisibility? Visibility { get; init; }

    /// <summary>排除的内容 ID 列表。</summary>
    public IReadOnlyList<long> ExcludeIds { get; init; } = [];

    /// <summary>限定的作者 ID 列表。</summary>
    public IReadOnlyList<long> AuthorIds { get; init; } = [];

    /// <summary>排除的作者 ID 列表。</summary>
    public IReadOnlyList<long> ExcludeAuthorIds { get; init; } = [];

    /// <summary>必须命中的术语分组：外层为 AND，每个内层分组为 OR。</summary>
    public IReadOnlyList<IReadOnlyList<long>> RequiredTermGroups { get; init; } = [];

    /// <summary>必须排除的术语 ID 列表。</summary>
    public IReadOnlyList<long> ExcludedTermIds { get; init; } = [];

    /// <summary>是否排除受密码保护的内容。</summary>
    public bool ExcludeProtected { get; init; }

    /// <summary>是否置顶优先。</summary>
    public bool StickyFirst { get; init; }

    /// <summary>发布时间下界（含）。</summary>
    public DateTimeOffset? PublishedFrom { get; init; }

    /// <summary>发布时间上界（不含）。</summary>
    public DateTimeOffset? PublishedUntil { get; init; }

    /// <summary>可选区域性过滤。</summary>
    public string? Locale { get; init; }

    /// <summary>排序方式，默认相关性优先。</summary>
    public SearchSortOrder Order { get; init; } = SearchSortOrder.Relevance;

    /// <summary>页码（从 1 开始）。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = 10;

    /// <summary>额外跳过条数。</summary>
    public int Offset { get; init; }

    /// <summary>是否请求提供者返回命中摘要片段。</summary>
    public bool IncludeSnippets { get; init; }

    /// <summary>可选的结构化属性筛选条件（需提供者声明 <see cref="SearchCapabilities.SupportsFieldFilters"/>）。</summary>
    public IReadOnlyList<SearchFieldFilter> FieldFilters { get; init; } = [];

    /// <summary>可选的分面聚合请求（需提供者声明 <see cref="SearchCapabilities.SupportsFacets"/>）。</summary>
    public IReadOnlyList<SearchFacetRequest> Facets { get; init; } = [];

    /// <summary>可选的引擎扩展提示参数（如混合检索权重、语义重排开关等，由具体提供者按需读取）。</summary>
    public IReadOnlyDictionary<string, string> Extensions { get; init; } = EmptyExtensions;

    private static readonly string[] DefaultPublishedStatuses = [ContentStatus.Published];

    private static readonly IReadOnlyDictionary<string, string> EmptyExtensions =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>单条全文检索命中记录。</summary>
/// <param name="ContentId">命中的内容 ID。</param>
/// <param name="Score">相关性得分（越大越相关）。</param>
/// <param name="Snippet">可选的命中纯文本摘要片段。</param>
public sealed record SearchDocumentHit(long ContentId, double Score = 0, string? Snippet = null)
{
    /// <summary>可选的按字段划分的高亮或裁剪片段（键如 <c>title</c>、<c>excerpt</c>、<c>body</c>）。</summary>
    public IReadOnlyDictionary<string, string>? Highlights { get; init; }
}

/// <summary>全文检索结果页。</summary>
/// <param name="Hits">当前页有序命中记录。</param>
/// <param name="Total">命中总数（扣减 <see cref="SearchRequest.Offset"/> 后）。</param>
/// <param name="Page">当前页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Provider">实际执行本次检索的提供者名称。</param>
public sealed record SearchResult(IReadOnlyList<SearchDocumentHit> Hits, int Total, int Page, int PageSize, string Provider)
{
    /// <summary>指示 <see cref="Total"/> 是否为引擎估算值（例如 Meilisearch <c>estimatedTotalHits</c> 或 Elasticsearch 截断计数）。</summary>
    public bool IsTotalEstimated { get; init; }

    /// <summary>可选的分面聚合结果（键为字段名）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<SearchFacetBucket>> Facets { get; init; } = EmptyFacets;

    /// <summary>创建空检索结果。</summary>
    /// <param name="page">页码。</param>
    /// <param name="pageSize">每页条数。</param>
    /// <param name="provider">提供者名称。</param>
    /// <returns>空结果。</returns>
    public static SearchResult Empty(int page, int pageSize, string provider) =>
        new([], 0, page, pageSize, provider);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SearchFacetBucket>> EmptyFacets =
        new Dictionary<string, IReadOnlyList<SearchFacetBucket>>(StringComparer.Ordinal);
}

/// <summary>前缀或联想建议查询请求。</summary>
/// <param name="Query">用户输入的关键词前缀。</param>
/// <param name="Types">限定的公开内容类型。</param>
/// <param name="Limit">最多返回条数。</param>
public sealed record SearchSuggestRequest(string Query, IReadOnlyList<string> Types, int Limit = 10);

/// <summary>单条搜索建议。</summary>
/// <param name="ContentId">内容 ID。</param>
/// <param name="Type">内容类型。</param>
/// <param name="Title">标题。</param>
/// <param name="Slug">别名。</param>
public sealed record SearchSuggestion(long ContentId, string Type, string Title, string Slug);
