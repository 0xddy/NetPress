using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    /// <inheritdoc />
    public Task<ContentAncestorPath> QueryAncestorsAsync(long contentId, ContentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (contentId <= 0)
            return Task.FromResult(new ContentAncestorPath([], false));
        return CachedQueryAsync(query, "ancestors:" + contentId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":",
            (database, intent, user, visitor, terms, ct) => ExecuteAncestorsAsync(database, contentId, intent, user, visitor, terms, ct), PublicQueryJson.Default.ContentAncestorPath, cancellationToken);
    }

    private async Task<ContentAncestorPath> ExecuteAncestorsAsync(NetPressDbContext database, long contentId, ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor,
        IReadOnlyList<IReadOnlyList<long>> termIds, CancellationToken cancellationToken)
    {
        // UNION 按边去重使环终止；外层 LIMIT 同时限制深链的递归工作和物化内存。
        var text = """
            WITH RECURSIVE ancestry(id, parent_id) AS (
                SELECT id, parent_id FROM contents WHERE id = {0}
                UNION
                SELECT parent.id, parent.parent_id FROM contents AS parent
                JOIN ancestry AS child ON parent.id = child.parent_id
                RECURSION_LIMIT
            )
            SELECT id AS "Id", parent_id AS "ParentId" FROM ancestry LIMIT {1}
            """;
        text = database.Dialect.PrepareRecursiveQuery(text, limitParameterIndex: 1);
        var edges = await database.Database.SqlQuery<AncestorEdge>(FormattableStringFactory.Create(text, contentId, AncestorTraversal.MaximumDepth + 2)).ToListAsync(cancellationToken);
        var byId = edges.ToDictionary(static value => value.Id);
        var (chain, complete) = AncestorTraversal.Read(contentId, edges.ToDictionary(static value => value.Id, static value => value.ParentId));
        if (chain.Count == 0)
            return new ContentAncestorPath([], complete);
        var ids = chain.ToArray();
        // 强制路径成员约束放在查询钩子之后，钩子替换查询不能混入不在路径上的文章。
        var allowRawExcerptSearch = !query.SearchBody && !string.IsNullOrWhiteSpace(query.Search) && await CanSearchRawExcerptAsync(query, user, visitor, cancellationToken);
        var values = await BuildRows(database, query, user, termIds, applyStatuses: true, ParseBodySearch(query), visitor, allowRawExcerptSearch).Where(value => ids.Contains(value.Id))
            .Select(value => new ContentOutline(value.Id, value.ParentId, value.Type, value.Slug, value.Title)).ToListAsync(cancellationToken);
        var allowed = values.DistinctBy(static value => value.Id).ToDictionary(static value => value.Id);
        complete &= chain.All(id => allowed.TryGetValue(id, out var value) && byId[id].ParentId == value.ParentId);
        chain.Reverse();
        return new ContentAncestorPath([.. chain.Where(allowed.ContainsKey).Select(id => allowed[id])], complete);
    }

    private sealed class AncestorEdge
    {
        public long Id { get; set; }
        public long? ParentId { get; set; }
    }
}
