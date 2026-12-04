using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace NetPress.Contents.Taxonomies;

public sealed partial class TermStore
{
    // 控制单条 UNION ALL 分支数，远低于 SQLite 500 路复合查询上限，常规站点（≤50 个分类法）仍为单条 SQL。
    private const int BatchTaxonomyChunkSize = 50;

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ForTaxonomiesAsync(
        IReadOnlyList<string> taxonomies,
        int limitPerTaxonomy = TermQuery.MaxPageSize,
        bool hideEmpty = false,
        CancellationToken cancellationToken = default)
    {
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

        var result = new Dictionary<string, IReadOnlyList<Term>>(distinct.Count, StringComparer.Ordinal);
        if (distinct.Count == 0)
        {
            return result;
        }

        var buckets = new Dictionary<string, List<Term>>(distinct.Count, StringComparer.Ordinal);
        foreach (var taxonomy in distinct)
        {
            buckets[taxonomy] = [];
        }

        var emptyPredicate = hideEmpty ? " AND s.count > 0" : string.Empty;
        for (var offset = 0; offset < distinct.Count; offset += BatchTaxonomyChunkSize)
        {
            var count = Math.Min(BatchTaxonomyChunkSize, distinct.Count - offset);
            // 单分类法（含尾块仅剩 1 个分类法）直接走简单 LIMIT 查询，避免多余连接且不触发额外的 COUNT(*)。
            if (count == 1)
            {
                var single = distinct[offset];
                var query = _db.Terms.AsNoTracking().Where(t => t.Taxonomy == single);
                if (hideEmpty)
                {
                    query = query.Where(static t => t.Count > 0);
                }

                var singleRows = await query.OrderBy(static t => t.Name).ThenBy(static t => t.Id)
                    .Take(limitPerTaxonomy)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                buckets[single].AddRange(singleRows.Select(Map));
                continue;
            }

            // 每分类法独立执行窄列 ORDER BY ... LIMIT {0}（触发三库 Top-N 堆排序，避免 ROW_NUMBER() 对大分类法全量排序），
            // 再经 UNION ALL 按主键回表并由外层 ORDER BY 保证跨库一致的 (Name ASC, Id ASC) 交付顺序。
            var branches = string.Join(
                " UNION ALL ",
                Enumerable.Range(1, count).Select(i =>
                    "SELECT r.id FROM (SELECT s.id FROM terms AS s WHERE s.taxonomy = {"
                    + i.ToString(CultureInfo.InvariantCulture)
                    + "}"
                    + emptyPredicate
                    + " ORDER BY s.name ASC, s.id ASC LIMIT {0}) AS r"));
            var text = """
                SELECT t.*
                FROM terms AS t
                JOIN (BRANCHES) AS picked ON picked.id = t.id
                ORDER BY t.taxonomy ASC, t.name ASC, t.id ASC
                """
                .Replace("BRANCHES", branches, StringComparison.Ordinal);

            var parameters = new object[count + 1];
            parameters[0] = limitPerTaxonomy;
            for (var i = 0; i < count; i++)
            {
                parameters[i + 1] = distinct[offset + i];
            }

            var rows = await _db.Terms
                .FromSqlInterpolated(FormattableStringFactory.Create(text, parameters))
                .AsNoTracking()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (buckets.TryGetValue(row.Taxonomy, out var list))
                {
                    list.Add(Map(row));
                }
            }
        }

        foreach (var (taxonomy, list) in buckets)
        {
            result[taxonomy] = list;
        }

        return result;
    }
}
