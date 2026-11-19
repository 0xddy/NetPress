namespace NetPress.Contents;

/// <summary>用于目录与层级选择的内容投影，不读取正文、扩展字段或术语。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="ParentId">父内容 ID。</param>
/// <param name="Type">内容类型。</param>
/// <param name="Slug">固定链接标识。</param>
/// <param name="Title">纯文本标题。</param>
public sealed record ContentOutline(long Id, long? ParentId, string Type, string Slug, string Title);

/// <summary>按完整内容查询的过滤、排序和分页规则取得的一页目录投影。</summary>
/// <param name="Items">本页条目。</param>
/// <param name="Page">从 1 开始的页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record ContentOutlinePage(IReadOnlyList<ContentOutline> Items, int Page, int PageSize, int Total)
{
    /// <summary>总页数。</summary>
    public int TotalPages => Total == 0 ? 0 : (int)(((long)Total + PageSize - 1) / PageSize);

    /// <summary>是否有下一页。</summary>
    public bool HasNext => Page < TotalPages;
}

/// <summary>内容存储可选的目录投影能力；必须保留查询权限、表达式钩子和按身份隔离的缓存语义。</summary>
public interface IContentOutlineStore : IContentStore
{
    /// <summary>只读取目录列，过滤、排序、分页及 NoCache 与完整内容查询一致。</summary>
    /// <param name="query">查询意图。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>不含正文、扩展字段和术语的一页目录条目。</returns>
    Task<ContentOutlinePage> QueryOutlineAsync(ContentQuery query, CancellationToken cancellationToken = default);
}
