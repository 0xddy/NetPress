using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using NetPress.Users;

namespace NetPress.Comments;

public sealed partial class CommentStore
{
    private readonly Dictionary<(CommentThreadQuery Query, long UserId, long CommentId, long ContentId), Task<CommentThreadPage>> _threadReads = [];

    /// <inheritdoc />
    public Task<CommentThreadPage> QueryThreadAsync(CommentThreadQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var size = Math.Clamp(query.PageSize, 0, CommentQuery.MaxPageSize);
        var normalized = query with { Page = size == 0 ? 1 : Math.Max(1, query.Page), PageSize = size, IncludeOrphans = query.IncludeOrphans && query.Threaded };
        var identity = PendingReader(query.IncludeOwnPending);
        var key = (normalized, identity.UserId, identity.CommentId, identity.ContentId);
        if (!_threadReads.TryGetValue(key, out var read) || read.IsFaulted || read.IsCanceled)
        {
            read = ReadThreadAsync(normalized, identity.UserId, identity.ContentId == query.ContentId ? identity.CommentId : 0, cancellationToken);
            _threadReads[key] = read;
        }
        return read;
    }

    private async Task<CommentThreadPage> ReadThreadAsync(CommentThreadQuery query, long userId, long commentId, CancellationToken cancellationToken)
    {
        var counts = await _db.Comments.AsNoTracking().Where(value => value.ContentId == query.ContentId && (value.Status == CommentStatus.Approved ||
                value.Status == CommentStatus.Pending && (userId > 0 && value.UserId == userId || commentId > 0 && value.Id == commentId)))
            .GroupBy(_ => 1).Select(group => new { Approved = group.Count(value => value.Status == CommentStatus.Approved), Roots = group.Count(value => !query.Threaded || value.ParentId == null) })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var total = counts?.Roots ?? 0;
        var pages = query.PageSize == 0 ? 1 : Math.Max(1, (int)Math.Ceiling(total / (double)query.PageSize));
        var page = query.ClampPage ? Math.Clamp(query.Page, 1, pages) : query.Page;
        var appendOrphans = query.IncludeOrphans && (query.PageSize == 0 || (query.ChronologicalPages && query.Order == CommentOrder.NewestFirst ? page == 1 : page >= pages));
        if (counts is null || total == 0 && !appendOrphans)
            return new CommentThreadPage([], page, query.PageSize, 0, counts?.Approved ?? 0);
        var limit = query.PageSize == 0 ? int.MaxValue : query.PageSize;
        var offset = (long)(page - 1) * limit;
        // 排序方向仅从枚举生成；全部数据值仍是参数，两种数据库使用同一递归查询。
        var direction = query.Order == CommentOrder.NewestFirst && !query.ChronologicalPages ? "DESC" : "ASC";
        var text = """
            WITH RECURSIVE visible AS (
                SELECT id, parent_id, created_at FROM comments WHERE content_id = {0} AND NOT is_editor_note
                AND (status = {1} OR (status = {5} AND (({6} > 0 AND user_id = {6}) OR ({7} > 0 AND id = {7}))))
            ), roots(id) AS (
                SELECT id FROM visible WHERE parent_id IS NULL OR NOT {4}
                ORDER BY created_at DIRECTION, id DIRECTION LIMIT {2} OFFSET {3}
            ), thread(id) AS (
                SELECT id FROM roots
                UNION
                SELECT child.id FROM visible AS child JOIN thread ON child.parent_id = thread.id WHERE {4}
            )
            """;
        if (appendOrphans)
        {
            // 必须减去所有根可达的元数据，不能把未选中页的正常回复误升成孤立回复。
            text += """
                , reachable(id) AS (
                    SELECT id FROM visible WHERE parent_id IS NULL
                    UNION
                    SELECT child.id FROM visible AS child JOIN reachable ON child.parent_id = reachable.id
                )
                SELECT comment.* FROM comments AS comment WHERE comment.id IN (
                    SELECT id FROM thread UNION SELECT id FROM visible WHERE id NOT IN (SELECT id FROM reachable)
                )
                """;
        }
        else
        {
            text += "SELECT comment.* FROM comments AS comment JOIN thread ON thread.id = comment.id";
        }

        var sql = FormattableStringFactory.Create(text.Replace("DIRECTION", direction, StringComparison.Ordinal), query.ContentId, CommentStatus.Approved, limit, offset, query.Threaded, CommentStatus.Pending, userId, commentId);
        var rows = await _db.Comments.FromSqlInterpolated(sql).AsNoTracking().OrderBy(value => value.CreatedAt).ThenBy(value => value.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var nodes = rows.ToDictionary(value => value.Id, value => new CommentNode(Map(value), new List<CommentNode>()));
        var roots = new List<CommentNode>();
        HashSet<long>? connected = null;
        if (appendOrphans)
        {
            connected = [];
            var children = rows.Where(value => value.ParentId.HasValue).ToLookup(value => value.ParentId!.Value);
            var pending = new Stack<long>(rows.Where(value => value.ParentId is null).Select(value => value.Id));
            while (pending.TryPop(out var id))
            {
                if (!connected.Add(id))
                    continue;
                foreach (var child in children[id])
                    pending.Push(child.Id);
            }
        }
        foreach (var value in rows)
        {
            if (connected is not null && !connected.Contains(value.Id))
                continue;
            var node = nodes[value.Id];
            if (query.Threaded && value.ParentId is { } parent && nodes.TryGetValue(parent, out var owner))
                ((List<CommentNode>)owner.Replies).Add(node);
            else if (!query.Threaded || value.ParentId is null)
                roots.Add(node);
        }
        if (query.Order == CommentOrder.NewestFirst)
            roots.Reverse();
        if (connected is not null)
        {
            // Walker 按首次出现的上级桶追加，桶内按原时序；孤立链本身也平铺在第一层。
            foreach (var group in rows.Where(value => !connected.Contains(value.Id)).GroupBy(value => value.ParentId))
                roots.AddRange(group.Select(value => nodes[value.Id]));
        }
        return new CommentThreadPage(roots, page, query.PageSize, total, counts?.Approved ?? 0);
    }

    private (long UserId, long CommentId, long ContentId) PendingReader(bool enabled)
    {
        if (!enabled)
            return (0, 0, 0);
        var principal = _currentUser.Principal;
        var user = principal.Identities.Any(static identity => identity.IsAuthenticated) ? principal.GetUserId() ?? 0 : 0;
        var grant = _pendingAccess?.Read();
        return (user, grant?.Id ?? 0, grant?.ContentId ?? 0);
    }
}
