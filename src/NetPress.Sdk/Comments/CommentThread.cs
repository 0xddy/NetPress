namespace NetPress.Comments;

/// <summary>已通过评论的顶层分页意图；回复不占顶层页额，回复始终按旧到新排序。</summary>
/// <param name="ContentId">所属内容。</param>
/// <param name="Page">页码，越界时夹到有效范围。</param>
/// <param name="PageSize">每页顶层数量，0 表示不分页，正数受评论查询上限约束。</param>
/// <param name="Order">顶层顺序。</param>
public sealed record CommentThreadQuery(long ContentId, int Page = 1, int PageSize = 0, CommentOrder Order = CommentOrder.OldestFirst)
{
    /// <summary>按时间从旧到新固定页号，仅在页内应用显示顺序（原生评论分页）。</summary>
    public bool ChronologicalPages { get; init; }

    /// <summary>按顶层分页并带回复；关闭时每条评论各占一条页额。</summary>
    public bool Threaded { get; init; } = true;
}

/// <summary>一页顶层评论与该页的全部已通过回复，不读取其他页的正文。</summary>
/// <param name="Items">顶层评论及回复。</param>
/// <param name="Page">归一后的页码。</param>
/// <param name="PageSize">归一后的顶层页额，0 表示不分页。</param>
/// <param name="Total">已通过顶层数量。</param>
/// <param name="ApprovedCount">该内容全部已通过评论数量，含回复。</param>
public sealed record CommentThreadPage(IReadOnlyList<CommentNode> Items, int Page, int PageSize, int Total, int ApprovedCount);

/// <summary>评论存储可选的数据库顶层分页能力，供主题与区块共用同一请求内的结果。</summary>
public interface ICommentThreadStore : ICommentStore
{
    /// <summary>先在数据库分页顶层，再一次读取本页回复；不逐层查询，不读取其他页正文。</summary>
    /// <param name="query">顶层分页和排序。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>评论树、顶层总数和已通过总数。</returns>
    Task<CommentThreadPage> QueryThreadAsync(CommentThreadQuery query, CancellationToken cancellationToken = default);
}
