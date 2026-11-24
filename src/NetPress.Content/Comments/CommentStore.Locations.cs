using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace NetPress.Comments;

public sealed partial class CommentStore
{
    private readonly Dictionary<string, Task<IReadOnlyDictionary<long, CommentLocation>>> _locationReads = [];

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<long, CommentLocation>> LocateAsync(CommentLocationQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(query.CommentIds);
        var ids = query.CommentIds.Where(id => id > 0).Distinct().Order().ToArray();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Length, CommentQuery.MaxPageSize);
        if (ids.Length == 0)
            return Task.FromResult<IReadOnlyDictionary<long, CommentLocation>>(new Dictionary<long, CommentLocation>());
        var normalized = query with { CommentIds = ids, PageSize = Math.Clamp(query.PageSize, 0, CommentQuery.MaxPageSize) };
        var identity = PendingReader(query.IncludeOwnPending);
        var key = string.Join(',', ids) + $":{normalized.PageSize}:{normalized.Order}:{normalized.Threaded}:{normalized.ChronologicalPages}:{normalized.UseAncestorDateFallback}:{identity.UserId}:{identity.CommentId}:{identity.ContentId}";
        if (!_locationReads.TryGetValue(key, out var read) || read.IsFaulted || read.IsCanceled)
        {
            read = ReadLocationsAsync(normalized, identity.UserId, identity.CommentId, identity.ContentId, cancellationToken);
            _locationReads[key] = read;
        }
        return read;
    }

    private async Task<IReadOnlyDictionary<long, CommentLocation>> ReadLocationsAsync(CommentLocationQuery query, long userId, long commentId, long contentId, CancellationToken cancellationToken)
    {
        var direction = query.Order == CommentOrder.NewestFirst && !query.ChronologicalPages ? "DESC" : "ASC";
        var ids = string.Join(',', Enumerable.Range(7, query.CommentIds.Count).Select(value => "{" + value.ToString(CultureInfo.InvariantCulture) + "}"));
        var text = """
            WITH RECURSIVE target_owners AS MATERIALIZED (
                SELECT DISTINCT content_id FROM comments WHERE id IN (TARGETS) AND NOT is_editor_note
            ), visible AS (
                SELECT id, content_id, parent_id, created_at FROM comments
                WHERE content_id IN (SELECT content_id FROM target_owners) AND NOT is_editor_note
                AND (status = {0} OR (status = {2} AND (({3} > 0 AND user_id = {3}) OR ({4} > 0 AND id = {4} AND content_id = {5}))))
            ), chain(comment_id, content_id, id, parent_id) AS (
                SELECT id, content_id, id, parent_id FROM visible WHERE id IN (TARGETS)
                UNION
                SELECT child.comment_id, child.content_id, parent.id, parent.parent_id FROM chain AS child
                JOIN visible AS parent ON parent.id = child.parent_id
                WHERE parent.content_id = child.content_id AND {1}
            ), roots AS (
                SELECT comment_id, content_id, id FROM chain WHERE parent_id IS NULL OR NOT {1}
            ), fallback_chain(comment_id, content_id, id, parent_id, created_at) AS (
                SELECT id, content_id, id, parent_id, created_at FROM visible
                WHERE {6} AND id IN (TARGETS) AND id NOT IN (SELECT comment_id FROM roots)
                UNION
                SELECT child.comment_id, child.content_id, parent.id, parent.parent_id, parent.created_at
                FROM fallback_chain AS child JOIN comments AS parent ON parent.id = child.parent_id
                WHERE parent.content_id = child.content_id AND NOT parent.is_editor_note AND {1}
            ), fallback_roots AS (
                SELECT comment_id, content_id, id, created_at FROM fallback_chain WHERE parent_id IS NULL
            ), fallback_events AS (
                SELECT content_id, id, created_at, 1 AS marker_order, 1 AS is_root FROM visible
                WHERE parent_id IS NULL AND EXISTS (SELECT 1 FROM fallback_roots)
                UNION ALL
                SELECT DISTINCT content_id, id, created_at, 0 AS marker_order, 0 AS is_root FROM fallback_roots
            ), fallback_positions AS (
                SELECT content_id, id, marker_order, SUM(is_root) OVER (
                    PARTITION BY content_id ORDER BY created_at, marker_order ROWS UNBOUNDED PRECEDING
                ) AS position FROM fallback_events
            ), ranked AS (
                SELECT candidate.id, ROW_NUMBER() OVER (
                    PARTITION BY candidate.content_id ORDER BY candidate.created_at DIRECTION, candidate.id DIRECTION
                ) - 1 AS position
                FROM visible AS candidate JOIN (SELECT DISTINCT content_id FROM roots) AS owners ON owners.content_id = candidate.content_id
                WHERE candidate.parent_id IS NULL OR NOT {1}
            )
            """.Replace("TARGETS", ids, StringComparison.Ordinal).Replace("DIRECTION", direction, StringComparison.Ordinal);
        text += query.PageSize == 0
            ? " SELECT roots.comment_id AS \"CommentId\", roots.content_id AS \"ContentId\", CAST(0 AS BIGINT) AS \"Position\" FROM roots"
            : " SELECT roots.comment_id AS \"CommentId\", roots.content_id AS \"ContentId\", ranked.position AS \"Position\" FROM roots JOIN ranked ON roots.id = ranked.id";
        text += query.PageSize == 0
            ? " UNION ALL SELECT comment_id AS \"CommentId\", content_id AS \"ContentId\", CAST(0 AS BIGINT) AS \"Position\" FROM fallback_roots"
            : " UNION ALL SELECT fallback.comment_id AS \"CommentId\", fallback.content_id AS \"ContentId\", positions.position AS \"Position\" FROM fallback_roots AS fallback JOIN fallback_positions AS positions ON positions.content_id = fallback.content_id AND positions.id = fallback.id AND positions.marker_order = 0";
        text = _db.Dialect.PrepareRecursiveQuery(text);
        var parameters = new object[query.CommentIds.Count + 7];
        parameters[0] = CommentStatus.Approved;
        parameters[1] = query.Threaded;
        parameters[2] = CommentStatus.Pending;
        parameters[3] = userId;
        parameters[4] = commentId;
        parameters[5] = contentId;
        parameters[6] = query.UseAncestorDateFallback;
        for (var index = 0; index < query.CommentIds.Count; index++)
            parameters[index + 7] = query.CommentIds[index];
        var rows = await _db.Database.SqlQuery<LocationRow>(FormattableStringFactory.Create(text, parameters)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(value => value.CommentId, value => new CommentLocation(value.CommentId, value.ContentId,
            query.PageSize == 0 ? 1 : checked((int)(value.Position / query.PageSize + 1))));
    }

    private sealed class LocationRow
    {
        public long CommentId { get; set; }
        public long ContentId { get; set; }
        public long Position { get; set; }
    }
}
