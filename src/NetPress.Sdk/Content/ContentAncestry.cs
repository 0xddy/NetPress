namespace NetPress.Contents;

/// <summary>不含正文的祖先路径，按根到最近父级排序。</summary>
/// <param name="Items">经过查询权限和表达式钩子过滤的可读祖先，不包含起点。</param>
/// <param name="IsComplete">是否到达根且无环、缺失、过滤断层或超过 256 层的情况。</param>
public sealed record ContentAncestorPath(IReadOnlyList<ContentOutline> Items, bool IsComplete);

/// <summary>内容存储可选的祖先投影能力，避免逐层读取完整文章或扫描全站目录。</summary>
public interface IContentAncestryStore : IContentStore
{
    /// <summary>读取起点的祖先；保留查询过滤、权限、钩子、身份缓存与 NoCache，忽略排序和分页。</summary>
    /// <param name="contentId">起点内容 ID；不包含在结果内。</param>
    /// <param name="query">祖先的可见范围与过滤意图。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>至多 256 个可读祖先及路径完整性。</returns>
    Task<ContentAncestorPath> QueryAncestorsAsync(long contentId, ContentQuery query, CancellationToken cancellationToken = default);
}
