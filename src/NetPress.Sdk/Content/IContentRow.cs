using System.Security.Claims;
using NetPress.Hooks;

namespace NetPress.Contents;

/// <summary>
/// 内容行在查询表达式层的样子：<c>Query.Expression</c> 钩子拿到的是 <see cref="IQueryable{T}"/> 的它，插件追加 LINQ 条件，由 EF 翻译成 SQL；
/// 不能拼 SQL 字符串，也不依赖具体数据库（17「查询」）。
/// </summary>
public interface IContentRow
{
    /// <summary>内部主键。</summary>
    long Id { get; }

    /// <summary>内容类型。</summary>
    string Type { get; }

    /// <summary>状态。</summary>
    string Status { get; }

    /// <summary>slug。</summary>
    string Slug { get; }

    /// <summary>标题。</summary>
    string Title { get; }

    /// <summary>摘要。</summary>
    string? Excerpt { get; }

    /// <summary>手动排序值。</summary>
    int SortOrder { get; }

    /// <summary>置顶。</summary>
    bool Sticky { get; }

    /// <summary>作者用户 ID。</summary>
    long? AuthorId { get; }

    /// <summary>父内容 ID。</summary>
    long? ParentId { get; }

    /// <summary>区域性。</summary>
    string Locale { get; }

    /// <summary>发布时间（UTC）。</summary>
    DateTime? PublishedAt { get; }

    /// <summary>创建时间（UTC）。</summary>
    DateTime CreatedAt { get; }

    /// <summary>最后更新时间（UTC）。</summary>
    DateTime UpdatedAt { get; }
}

/// <summary><c>Query.Expression</c> 的参数。</summary>
/// <param name="Query">查询意图。</param>
/// <param name="User">当前访客。</param>
public sealed record QueryExpressionArgs(ContentQuery Query, ClaimsPrincipal User);

/// <summary>内容查询的表达式层钩子。</summary>
public static class ContentQueryHooks
{
    /// <summary>给内容查询的 <see cref="IQueryable{T}"/> 追加条件（相当于 <c>posts_where</c>，但类型安全）。在意图过滤之后、分页之前。</summary>
    public static readonly FilterHook<IQueryable<IContentRow>, QueryExpressionArgs> Expression = new("query.expression");
}

/// <summary>字段索引的回填（任务用）。</summary>
public interface IContentIndexer
{
    /// <summary>重算某个内容类型全部内容的字段索引行（字段从「不可查询」改成「可查询」之后用）。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>处理的内容数。</returns>
    Task<int> ReindexAsync(string type, CancellationToken cancellationToken = default);
}
