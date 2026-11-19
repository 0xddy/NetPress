namespace NetPress.Contents.Taxonomies;

/// <summary>仅供目录与链接使用的术语元数据，不读取描述、计数或扩展字段。</summary>
/// <param name="Id">术语 ID。</param>
/// <param name="ParentId">父术语 ID。</param>
/// <param name="Taxonomy">分类法。</param>
/// <param name="Slug">固定链接标识。</param>
/// <param name="Name">显示名称。</param>
public sealed record TermOutline(long Id, long? ParentId, string Taxonomy, string Slug, string Name);

/// <summary>按根到最近父级排序的术语祖先路径。</summary>
/// <param name="Items">不含起点的祖先。</param>
/// <param name="IsComplete">是否没有缺失、跨分类法、环或超过 256 层。</param>
public sealed record TermAncestorPath(IReadOnlyList<TermOutline> Items, bool IsComplete);

/// <summary>术语存储可选的精简祖先读取；可见性与 ITermStore 相同，调用方负责限定公开分类法。</summary>
public interface ITermAncestryStore : ITermStore
{
    /// <summary>在同一分类法中读取祖先，不逐层查询；不读取描述、计数及字段。</summary>
    /// <param name="termId">起点术语 ID。</param>
    /// <param name="taxonomy">分类法标识。</param>
    /// <param name="noCache">跳过路径缓存。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>至多 256 层祖先及完整性。</returns>
    Task<TermAncestorPath> QueryAncestorsAsync(long termId, string taxonomy, bool noCache = false, CancellationToken cancellationToken = default);
}
