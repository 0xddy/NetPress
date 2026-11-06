using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Routing;

/// <summary>
/// 前台请求上下文：路由值、主查询结果、条件标志（相当于 WordPress 的条件标签）。请求作用域；
/// 在 <c>Request.Resolved</c> 之后可用。
/// </summary>
public interface IRequestContext
{
    /// <summary>主请求是否已经解析（包括真实的空查询与 404）；默认实现兼容既有自定义请求上下文。</summary>
    bool IsResolved => Route.Kind != RouteKind.NotFound;

    /// <summary>路由值。</summary>
    RouteValues Route { get; }

    /// <summary>主查询的结果页；404 时为空页。</summary>
    ContentPage Contents { get; }

    /// <summary>单页时的当前内容。</summary>
    Content? Content { get; }

    /// <summary>术语归档时的当前术语。</summary>
    Term? Term { get; }

    /// <summary>作者归档时的作者。</summary>
    User? Author { get; }

    /// <summary>日期归档时的年 / 月 / 日；不是日期归档为 <see langword="null"/>。</summary>
    DateArchive? Date { get; }

    /// <summary>附件页（媒体的单页）时的媒体；不是附件页为 <see langword="null"/>。</summary>
    MediaItem? Attachment { get; }

    /// <summary>是否单个内容页。</summary>
    bool IsSingular { get; }

    /// <summary>是否归档（类型归档、术语归档、作者归档或日期归档）。</summary>
    bool IsArchive { get; }

    /// <summary>是否术语归档。</summary>
    bool IsTermArchive { get; }

    /// <summary>是否作者归档。</summary>
    bool IsAuthorArchive { get; }

    /// <summary>是否日期归档（相当于 <c>is_date()</c>；按年 / 月 / 日看 <see cref="Date"/>）。</summary>
    bool IsDateArchive { get; }

    /// <summary>是否附件页（媒体的单页，相当于 <c>is_attachment()</c>）。</summary>
    bool IsAttachment { get; }

    /// <summary>是否首页。</summary>
    bool IsFrontPage { get; }

    /// <summary>是不是「阅读」设置里选的文章页（文章列表页；首页显示最新文章时这里为假，用 <see cref="IsFrontPage"/>）。</summary>
    bool IsPostsPage { get; }

    /// <summary>是否搜索结果。</summary>
    bool IsSearch { get; }

    /// <summary>是否 404（没匹配到路由，或单页内容不存在 / 未发布）。</summary>
    bool Is404 { get; }

    /// <summary>页码。</summary>
    int Page { get; }

    /// <summary>是否某个类型的单页。</summary>
    /// <param name="type">内容类型。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    bool IsSingularOf(string type);

    /// <summary>是否某个类型的归档。</summary>
    /// <param name="type">内容类型。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    bool IsArchiveOf(string type);

    /// <summary>是否某个分类法的术语归档。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    bool IsTermArchiveOf(string taxonomy);

    /// <summary>端点交给模板的数据（自定义页面的 <c>page.*</c> 变量，如登录页的错误提示）。</summary>
    IReadOnlyDictionary<string, object?> Data { get; }
}
