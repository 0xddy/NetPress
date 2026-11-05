namespace NetPress.Routing;

/// <summary>前台请求解析出来的种类。</summary>
public enum RouteKind
{
    /// <summary>什么都没匹配到。</summary>
    NotFound,

    /// <summary>首页：首页类型的内容列表。</summary>
    FrontPage,

    /// <summary>单个内容。</summary>
    Singular,

    /// <summary>类型归档。</summary>
    Archive,

    /// <summary>搜索结果。</summary>
    Search,

    /// <summary>术语归档：挂着某个术语的内容列表。</summary>
    TermArchive,

    /// <summary>作者归档：某个用户的内容列表。</summary>
    AuthorArchive,

    /// <summary>端点自己渲染的页面（账户页等）：模板名在 <see cref="RouteValues.Template"/>。</summary>
    Custom,

    /// <summary>日期归档：某年 / 某月 / 某日发布的内容列表（<c>/2026</c>、<c>/2026/10</c>、<c>/2026/10/26</c>，按站点时区）。</summary>
    DateArchive,
}

/// <summary>
/// 固定链接路由器把路径匹配成的路由值（相当于 WordPress 的查询变量）。
/// </summary>
public sealed record RouteValues
{
    /// <summary>种类。</summary>
    public required RouteKind Kind { get; init; }

    /// <summary>请求路径（不含查询串）。</summary>
    public required string Path { get; init; }

    /// <summary>候选内容类型：单页时是共用同一固定链接模式的全部类型，归档时是一个，首页时是进首页列表的全部类型。</summary>
    public IReadOnlyList<string> Types { get; init; } = [];

    /// <summary>slug（单页）。</summary>
    public string? Slug { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>搜索词（搜索）。</summary>
    public string? Search { get; init; }

    /// <summary>自定义页面的模板名（<see cref="RouteKind.Custom"/>），如 <c>account-login</c>。</summary>
    public string? Template { get; init; }

    /// <summary>分类法（术语归档）。</summary>
    public string? Taxonomy { get; init; }

    /// <summary>术语 slug（术语归档）。</summary>
    public string? Term { get; init; }

    /// <summary>作者 slug（作者归档）。</summary>
    public string? Author { get; init; }

    /// <summary>年（日期归档）。</summary>
    public int? Year { get; init; }

    /// <summary>月，1–12（日期归档；只按年时为 <see langword="null"/>）。</summary>
    public int? Month { get; init; }

    /// <summary>日，1–31（日期归档；只按年或月时为 <see langword="null"/>）。</summary>
    public int? Day { get; init; }

    /// <summary>原生日期查询的周号（0–53）；0 保留 URL，但依 WordPress 仅按日历年过滤。</summary>
    public int? Week { get; init; }

    /// <summary>内容 ID（单页按 ID 找：固定链接结构里有 <c>%post_id%</c> 而没有 <c>%postname%</c>，或「朴素」的 <c>/?p=123</c>）。</summary>
    public long? ContentId { get; init; }

    /// <summary>这是「阅读」设置里选的静态首页（Kind 是 Singular，但请求仍算首页：模板先找 front-page）。</summary>
    public bool StaticFrontPage { get; init; }

    /// <summary>这是「阅读」设置里选的文章页（Kind 是 Archive，模板先找 home）。</summary>
    public bool PostsPage { get; init; }

    /// <summary>只有一个候选类型时的类型名。</summary>
    public string? Type => Types.Count == 1 ? Types[0] : null;

    /// <summary>404。</summary>
    /// <param name="path">路径。</param>
    /// <returns>路由值。</returns>
    public static RouteValues NotFound(string path) => new() { Kind = RouteKind.NotFound, Path = path };
}
