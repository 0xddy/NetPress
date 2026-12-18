using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;

namespace NetPress.Search;

/// <summary>结构化搜索属性值类型。</summary>
public enum SearchFieldValueKind
{
    /// <summary>文本值。</summary>
    Text,

    /// <summary>数值（统一双精度表示，兼容整数与浮点范围过滤）。</summary>
    Number,

    /// <summary>布尔值。</summary>
    Boolean,

    /// <summary>UTC 时间值。</summary>
    DateTime,

    /// <summary>多值文本集合（适用于标签、多选属性与分面聚合）。</summary>
    TextList,
}

/// <summary>
/// 面向 AOT 与源生成 JSON 友好的强类型搜索属性值，供自定义字段筛选、范围过滤与分面聚合使用。
/// </summary>
public sealed record SearchFieldValue
{
    /// <summary>值类型标识。</summary>
    public SearchFieldValueKind Kind { get; init; }

    /// <summary>文本值（当 <see cref="Kind"/> 为 <see cref="SearchFieldValueKind.Text"/> 时有效）。</summary>
    public string? TextValue { get; init; }

    /// <summary>数值（当 <see cref="Kind"/> 为 <see cref="SearchFieldValueKind.Number"/> 时有效）。</summary>
    public double? NumberValue { get; init; }

    /// <summary>布尔值（当 <see cref="Kind"/> 为 <see cref="SearchFieldValueKind.Boolean"/> 时有效）。</summary>
    public bool? BooleanValue { get; init; }

    /// <summary>时间值（当 <see cref="Kind"/> 为 <see cref="SearchFieldValueKind.DateTime"/> 时有效）。</summary>
    public DateTimeOffset? DateTimeValue { get; init; }

    /// <summary>多值文本集合（当 <see cref="Kind"/> 为 <see cref="SearchFieldValueKind.TextList"/> 时有效）。</summary>
    public IReadOnlyList<string>? TextListValue { get; init; }

    /// <summary>构造文本属性值。</summary>
    /// <param name="value">文本值。</param>
    /// <returns>属性值。</returns>
    public static SearchFieldValue FromText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new() { Kind = SearchFieldValueKind.Text, TextValue = value };
    }

    /// <summary>构造数值属性值。</summary>
    /// <param name="value">数值。</param>
    /// <returns>属性值。</returns>
    public static SearchFieldValue FromNumber(double value) =>
        new() { Kind = SearchFieldValueKind.Number, NumberValue = value };

    /// <summary>构造布尔属性值。</summary>
    /// <param name="value">布尔值。</param>
    /// <returns>属性值。</returns>
    public static SearchFieldValue FromBoolean(bool value) =>
        new() { Kind = SearchFieldValueKind.Boolean, BooleanValue = value };

    /// <summary>构造 UTC 时间属性值。</summary>
    /// <param name="value">时间值。</param>
    /// <returns>属性值。</returns>
    public static SearchFieldValue FromDateTime(DateTimeOffset value) =>
        new() { Kind = SearchFieldValueKind.DateTime, DateTimeValue = value.ToUniversalTime() };

    /// <summary>构造多值文本属性值。</summary>
    /// <param name="values">文本集合。</param>
    /// <returns>属性值。</returns>
    public static SearchFieldValue FromTexts(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new() { Kind = SearchFieldValueKind.TextList, TextListValue = values };
    }
}

/// <summary>进入全文搜索引擎的标准文档快照（主题与具体引擎无关）。</summary>
public sealed record SearchDocument
{
    /// <summary>内容主键 ID。</summary>
    public required long ContentId { get; init; }

    /// <summary>内容类型（如 <c>post</c>、<c>page</c>）。</summary>
    public required string Type { get; init; }

    /// <summary>内容状态（默认仅索引 <c>published</c> 与 <c>private</c>）。</summary>
    public required string Status { get; init; }

    /// <summary>区域性标识（如 <c>zh-CN</c>）。</summary>
    public required string Locale { get; init; }

    /// <summary>URL 别名。</summary>
    public required string Slug { get; init; }

    /// <summary>标题。</summary>
    public required string Title { get; init; }

    /// <summary>摘要；受密码保护的内容必须为空，禁止进入全文索引。</summary>
    public string? Excerpt { get; init; }

    /// <summary>提取后的纯文本正文；受密码保护的内容必须为空，禁止进入全文索引。</summary>
    public string Body { get; init; } = "";

    /// <summary>作者用户 ID。</summary>
    public long? AuthorId { get; init; }

    /// <summary>作者公开显示名。</summary>
    public string? AuthorName { get; init; }

    /// <summary>关联术语名称（分类、标签等公开术语）。</summary>
    public IReadOnlyList<string> TermNames { get; init; } = [];

    /// <summary>关联术语 ID 列表。</summary>
    public IReadOnlyList<long> TermIds { get; init; } = [];

    /// <summary>是否受访问密码保护。</summary>
    public bool IsProtected { get; init; }

    /// <summary>是否置顶。</summary>
    public bool Sticky { get; init; }

    /// <summary>创建时间（UTC）；无发布时间的私有内容可按此参与日期排序与范围过滤。</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>发布时间（UTC）。</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>最后更新时间（UTC）。</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>内容并发版本号，用于防止过期异步索引任务覆盖较新版本。</summary>
    public int Version { get; init; }

    /// <summary>插件通过 <see cref="SearchHooks.Document"/> 注入的附加可检索文本字段。</summary>
    public IReadOnlyDictionary<string, string> ExtraText { get; init; } = EmptyExtraText;

    /// <summary>插件通过 <see cref="SearchHooks.Document"/> 注入的结构化可筛选/可分面属性（受密码保护内容须由插件自行避免泄露敏感字段）。</summary>
    public IReadOnlyDictionary<string, SearchFieldValue> Attributes { get; init; } = EmptyAttributes;

    /// <summary>为 <see langword="true"/> 时跳过索引并从索引中移除该文档（例如 <c>noindex</c> 内容）。</summary>
    public bool Excluded { get; init; }

    private static readonly IReadOnlyDictionary<string, string> EmptyExtraText =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, SearchFieldValue> EmptyAttributes =
        new Dictionary<string, SearchFieldValue>(StringComparer.Ordinal);
}

/// <summary><see cref="SearchHooks.Document"/> 钩子上下文参数。</summary>
/// <param name="Content">原始已保存内容快照。</param>
/// <param name="Terms">内容关联的术语列表。</param>
public sealed record SearchDocumentArgs(Content Content, IReadOnlyList<Term> Terms);

/// <summary><see cref="SearchHooks.Querying"/> 钩子上下文参数。</summary>
/// <param name="ProviderName">当前准备执行的搜索提供者名称。</param>
/// <param name="Services">当前请求作用域服务提供者。</param>
public sealed record SearchQueryArgs(string ProviderName, IServiceProvider Services);

/// <summary>对外公开展示的单条搜索命中文本载荷。</summary>
/// <param name="Title">展示标题。</param>
/// <param name="Excerpt">
/// 展示摘要（为 <see langword="null"/> 时 REST 接口不输出摘要；
/// 在注册了 <see cref="SearchHooks.Document"/> 的 SSR 搜索页清空摘要时，宿主同时抑制从原始正文自动截取兜底摘要）。
/// </param>
/// <param name="Snippet">可选的命中高亮或纯文本摘要片段（来源搜索引擎；插件可在 <see cref="SearchHooks.Hit"/> 中脱敏或置 <see langword="null"/>，输出侧按纯文本处理）。</param>
public sealed record SearchHitText(string Title, string? Excerpt, string? Snippet = null)
{
    /// <summary>
    /// 为 <see langword="true"/> 时在本次响应中隐藏该命中条目。
    /// 全局稳定排除应优先在 <see cref="SearchHooks.Document"/> 完成；此处用于按请求权限做兜底剔除，当后续分页仍有候选时分页总数维持上界避免误截断。
    /// </summary>
    public bool Excluded { get; init; }
}

/// <summary><see cref="SearchHooks.Hit"/> 钩子上下文参数。</summary>
/// <param name="Content">命中的内容实体。</param>
/// <param name="Query">调用方传入的原始搜索关键词。</param>
/// <param name="IsSuggestion">是否为搜索建议模式（<c>suggestions=true</c>）。</param>
/// <param name="Http">当前 HTTP 请求上下文（可能为 <see langword="null"/>，仅限本次请求同步检查权限与认证状态，禁止跨请求缓存引用）。</param>
public sealed record SearchHitArgs(
    Content Content,
    string? Query,
    bool IsSuggestion,
    HttpContext? Http);

/// <summary>全文搜索生命周期钩子：允许插件扩展索引文档字段、排除指定内容或调整查询参数。</summary>
public static class SearchHooks
{
    /// <summary>索引文档组装完成后触发：插件可追加 <see cref="SearchDocument.ExtraText"/> 或标记 <see cref="SearchDocument.Excluded"/>。</summary>
    public static readonly AsyncFilterHook<SearchDocument, SearchDocumentArgs> Document = new("search.document");

    /// <summary>执行全文检索前触发：插件可改写查询条件、过滤类型或开启摘要片段。</summary>
    public static readonly AsyncFilterHook<SearchRequest, SearchQueryArgs> Querying = new("search.querying");

    /// <summary>公开搜索命中映射输出前触发（覆盖 <c>/api/v1/search</c> 检索与建议路径以及 SSR <c>/search</c> 主查询，多处理器按注册顺序串联）：插件可脱敏摘要或片段，或标记 <see cref="SearchHitText.Excluded"/> 隐藏条目。</summary>
    public static readonly AsyncFilterHook<SearchHitText, SearchHitArgs> Hit = new("search.hit");
}
