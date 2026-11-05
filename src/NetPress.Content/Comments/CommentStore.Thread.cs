using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace NetPress.Comments;

public sealed partial class CommentStore
{
    private readonly Dictionary<CommentThreadQuery, Task<CommentThreadPage>> _threadReads = [];

    /// <inheritdoc />
    public Task<CommentThreadPage> QueryThreadAsync(CommentThreadQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var size = Math.Clamp(query.PageSize, 0, CommentQuery.MaxPageSize);
        var normalized = query with { Page = size == 0 ? 1 : Math.Max(1, query.Page), PageSize = size };
        if (!_threadReads.TryGetValue(normalized, out var read))
            _threadReads[normalized] = read = ReadThreadAsync(normalized, cancellationToken);
        return read;
    }

    private async Task<CommentThreadPage> ReadThreadAsync(CommentThreadQuery query, CancellationToken cancellationToken)
    {
        var counts = await _db.Comments.AsNoTracking().Where(value => value.ContentId == query.ContentId && value.Status == CommentStatus.Approved)
            .GroupBy(_ => 1).Select(group => new { Approved = group.Count(), Roots = group.Count(value => !query.Threaded || value.ParentId == null) })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var total = counts?.Roots ?? 0;
        var page = query.PageSize == 0 ? 1 : Math.Clamp(query.Page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)query.PageSize)));
        if (total == 0)
            return new CommentThreadPage([], page, query.PageSize, 0, counts?.Approved ?? 0);
        var limit = query.PageSize == 0 ? int.MaxValue : query.PageSize;
        var offset = (long)(page - 1) * limit;
        // 排序方向仅从枚举生成；全部数据值仍是参数，两种数据库使用同一递归查询。
        var direction = query.Order == CommentOrder.NewestFirst && !query.ChronologicalPages ? "DESC" : "ASC";
        var sql = FormattableStringFactory.Create("""
            WITH RECURSIVE roots(id) AS (
                SELECT id FROM comments WHERE content_id = {0} AND status = {1} AND (parent_id IS NULL OR NOT {4})
                ORDER BY created_at DIRECTION, id DIRECTION LIMIT {2} OFFSET {3}
            ), thread(id) AS (
                SELECT id FROM roots
                UNION
                SELECT child.id FROM comments AS child JOIN thread ON child.parent_id = thread.id
                WHERE child.content_id = {0} AND child.status = {1} AND {4}
            )
            SELECT comment.* FROM comments AS comment JOIN thread ON thread.id = comment.id
            """.Replace("DIRECTION", direction, StringComparison.Ordinal), query.ContentId, CommentStatus.Approved, limit, offset, query.Threaded);
        var rows = await _db.Comments.FromSqlInterpolated(sql).AsNoTracking().OrderBy(value => value.CreatedAt).ThenBy(value => value.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var nodes = rows.ToDictionary(value => value.Id, value => new CommentNode(Map(value), new List<CommentNode>()));
        var roots = new List<CommentNode>();
        foreach (var value in rows)
        {
            var node = nodes[value.Id];
            if (query.Threaded && value.ParentId is { } parent && nodes.TryGetValue(parent, out var owner))
                ((List<CommentNode>)owner.Replies).Add(node);
            else if (!query.Threaded || value.ParentId is null)
                roots.Add(node);
        }
        if (query.Order == CommentOrder.NewestFirst)
            roots.Reverse();
        return new CommentThreadPage(roots, page, query.PageSize, total, counts?.Approved ?? 0);
    }
}
