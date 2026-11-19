namespace NetPress.Comments;

/// <summary>批量定位评论在其所属内容的哪一页。</summary>
/// <param name="CommentIds">至多 500 个目标 ID，重复和非正数自动忽略。</param>
/// <param name="PageSize">每页数量，0 表示不分页。</param>
/// <param name="Order">显示顺序。</param>
public sealed record CommentLocationQuery(IReadOnlyList<long> CommentIds, int PageSize = 0, CommentOrder Order = CommentOrder.OldestFirst)
{
    /// <summary>按时间从旧到新固定页号，仅反转页内顺序。</summary>
    public bool ChronologicalPages { get; init; }

    /// <summary>定位到顶层祖先所在页；关闭时按评论自身定位。</summary>
    public bool Threaded { get; init; } = true;

    /// <summary>页号同时计入当前登录用户或已验证凭据可见的本人待审评论；不放宽其他状态。</summary>
    public bool IncludeOwnPending { get; init; }

    /// <summary>循环外原生评论链接：可见父链不完整时沿同文章祖先元数据按日期回退；缺失或环仍无结果，不读取隐藏正文。</summary>
    public bool UseAncestorDateFallback { get; init; }
}

/// <summary>可见评论的所属内容和页号；环、缺失或当前访问者不可见的父链没有定位结果。</summary>
/// <param name="CommentId">评论 ID。</param>
/// <param name="ContentId">所属内容 ID。</param>
/// <param name="Page">页号。</param>
public sealed record CommentLocation(long CommentId, long ContentId, int Page);

/// <summary>可选的批量评论位置读取，不逐条加载评论树或正文。</summary>
public interface ICommentLocationStore : ICommentStore
{
    /// <summary>一次读取全部目标的位置，保留与评论树一致的同时间 ID 次序及分页规则。</summary>
    /// <param name="query">目标、页额、排序和嵌套规则。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可显示目标的 ID 到位置映射。</returns>
    Task<IReadOnlyDictionary<long, CommentLocation>> LocateAsync(CommentLocationQuery query, CancellationToken cancellationToken = default);
}
