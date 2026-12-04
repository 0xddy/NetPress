namespace NetPress.Contents.Taxonomies;

/// <summary>
/// 术语存储可选的多分类法批量读取；可见性与 <see cref="ITermStore"/> 相同，调用方负责限定可访问的分类法。
/// 实现方须在访问底层存储前校验全部参数（拒绝空集合元素、空白分类法名与越界上限），按 <see cref="StringComparer.Ordinal"/> 去重，
/// 为无匹配项的分类法保留键并映射为空列表，并保证每组结果按名称与 ID 升序排列；分类法数量较大时允许分块执行。
/// 同时，实现方的 <see cref="TermOrder.CountDescending"/> 对同计数术语亦须沿用相同的名称与 ID 升序规则，以便调用方在未截断时于内存中无损推导热门排序。
/// </summary>
public interface ITermBatchStore : ITermStore
{
    /// <summary>按多个分类法批量读取候选项：每个分类法独立按名称与 ID 升序取前 <paramref name="limitPerTaxonomy"/> 条，互不挤占配额。</summary>
    /// <param name="taxonomies">分类法标识集合（按区分大小写去重）。</param>
    /// <param name="limitPerTaxonomy">每个分类法最多返回的条数（1 至 <see cref="TermQuery.MaxPageSize"/>）。</param>
    /// <param name="hideEmpty">为 <see langword="true"/> 时只保留自身内容数大于 0 的术语。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类法标识（<see cref="StringComparer.Ordinal"/>）到术语列表的映射；请求的分类法若无匹配项，仍保留键并映射为空列表。</returns>
    Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ForTaxonomiesAsync(
        IReadOnlyList<string> taxonomies,
        int limitPerTaxonomy = TermQuery.MaxPageSize,
        bool hideEmpty = false,
        CancellationToken cancellationToken = default);
}

/// <summary><see cref="ITermStore"/> 的扩展方法。</summary>
public static class TermStoreExtensions
{
    /// <summary>
    /// 按多个分类法批量读取候选项：存储实现 <see cref="ITermBatchStore"/> 时走批量查询（按名称与 ID 升序，超大批次允许分块）；
    /// 否则逐组回退到 <see cref="ITermStore.QueryAsync"/>（<see cref="TermOrder.Name"/>），同名术语的次级顺序由该存储实现决定。
    /// </summary>
    /// <param name="terms">术语存储。</param>
    /// <param name="taxonomies">分类法标识集合（按区分大小写去重）。</param>
    /// <param name="limitPerTaxonomy">每个分类法最多返回的条数（1 至 <see cref="TermQuery.MaxPageSize"/>）。</param>
    /// <param name="hideEmpty">为 <see langword="true"/> 时只保留自身内容数大于 0 的术语。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类法标识（<see cref="StringComparer.Ordinal"/>）到术语列表的映射；请求的分类法若无匹配项，仍保留键并映射为空列表。</returns>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ForTaxonomiesAsync(
        this ITermStore terms,
        IReadOnlyList<string> taxonomies,
        int limitPerTaxonomy = TermQuery.MaxPageSize,
        bool hideEmpty = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(taxonomies);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limitPerTaxonomy, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limitPerTaxonomy, TermQuery.MaxPageSize);

        var distinct = new List<string>(taxonomies.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var taxonomy in taxonomies)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy, nameof(taxonomies));
            if (seen.Add(taxonomy))
            {
                distinct.Add(taxonomy);
            }
        }

        if (distinct.Count == 0)
        {
            return new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
        }

        if (terms is ITermBatchStore batch)
        {
            return await batch.ForTaxonomiesAsync(distinct, limitPerTaxonomy, hideEmpty, cancellationToken).ConfigureAwait(false);
        }

        var result = new Dictionary<string, IReadOnlyList<Term>>(distinct.Count, StringComparer.Ordinal);
        foreach (var taxonomy in distinct)
        {
            var page = await terms.QueryAsync(
                new TermQuery { Taxonomy = taxonomy, PageSize = limitPerTaxonomy, HideEmpty = hideEmpty, Order = TermOrder.Name },
                cancellationToken).ConfigureAwait(false);
            result[taxonomy] = page.Items;
        }

        return result;
    }
}
