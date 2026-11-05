namespace NetPress.Comments;

/// <summary>评论顶层分页意图；默认仅已通过，可显式补受信的本人待审；回复不占顶层页额。</summary>
/// <param name="ContentId">所属内容。</param>
/// <param name="Page">页码；默认越界夹到有效范围，显式关闭 ClampPage 时保留正数页号。</param>
/// <param name="PageSize">每页顶层数量，0 表示不分页，正数受评论查询上限约束。</param>
/// <param name="Order">顶层顺序。</param>
public sealed record CommentThreadQuery(long ContentId, int Page = 1, int PageSize = 0, CommentOrder Order = CommentOrder.OldestFirst)
{
    /// <summary>按时间从旧到新固定页号，仅在页内应用显示顺序（原生评论分页）。</summary>
    public bool ChronologicalPages { get; init; }

    /// <summary>按顶层分页并带回复；关闭时每条评论各占一条页额。</summary>
    public bool Threaded { get; init; } = true;

    /// <summary>仅补当前登录用户或当前已验证短期凭据的待审评论；身份由存储解析，调用方不能指定别人的 ID。</summary>
    public bool IncludeOwnPending { get; init; }

    /// <summary>传统主题遍历：在对应尾端页追加不可达根的可见回复，按上级分桶平铺；不占根页额。区块查询保持关闭。</summary>
    public bool IncludeOrphans { get; init; }

    /// <summary>默认将越界页夹到有效范围；传统主题对显式 cpage 可关闭以保留原生遍历的空页和孤立回复行为。</summary>
    public bool ClampPage { get; init; } = true;
}

/// <summary>一页可见顶层及其回复，不读取其他页正文；本人待审仅在显式请求并经身份校验后包含。</summary>
/// <param name="Items">顶层评论及回复。</param>
/// <param name="Page">归一后的页码。</param>
/// <param name="PageSize">归一后的顶层页额，0 表示不分页。</param>
/// <param name="Total">当前请求可见的顶层数量。</param>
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
