using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using NetPress.Caching;

namespace NetPress.Contents.Taxonomies;

public sealed partial class TermStore
{
    /// <inheritdoc />
    public async Task<TermAncestorPath> QueryAncestorsAsync(long termId, string taxonomy, bool noCache = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        if (termId <= 0 || _taxonomies.Find(taxonomy) is null)
            return new TermAncestorPath([], false);
        if (noCache)
            return await ReadAncestorsAsync(termId, taxonomy, cancellationToken).ConfigureAwait(false);
        return await _cache.GetOrCreateAsync("terms:ancestors:" + taxonomy + ":" + termId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ct => new ValueTask<TermAncestorPath>(ReadAncestorsAsync(termId, taxonomy, ct)), [CacheTags.Terms], TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
    }

    private async Task<TermAncestorPath> ReadAncestorsAsync(long termId, string taxonomy, CancellationToken cancellationToken)
    {
        var text = """
            WITH RECURSIVE ancestry(id, parent_id, taxonomy, slug, name) AS (
                SELECT id, parent_id, taxonomy, slug, name FROM terms WHERE id = {0} AND taxonomy = {1}
                UNION
                SELECT parent.id, parent.parent_id, parent.taxonomy, parent.slug, parent.name FROM terms AS parent
                JOIN ancestry AS child ON parent.id = child.parent_id WHERE parent.taxonomy = {1}
                RECURSION_LIMIT
            )
            SELECT id AS "Id", parent_id AS "ParentId", taxonomy AS "Taxonomy", slug AS "Slug", name AS "Name"
            FROM ancestry LIMIT {2}
            """;
        text = _db.Dialect.PrepareRecursiveQuery(text, limitParameterIndex: 2);
        var rows = await _db.Database.SqlQuery<TermAncestorEdge>(FormattableStringFactory.Create(text, termId, taxonomy, AncestorTraversal.MaximumDepth + 2))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byId = rows.ToDictionary(static value => value.Id);
        var (chain, complete) = AncestorTraversal.Read(termId, rows.ToDictionary(static value => value.Id, static value => value.ParentId));
        chain.Reverse();
        return new TermAncestorPath([.. chain.Select(id =>
        {
            var value = byId[id];
            return new TermOutline(value.Id, value.ParentId, value.Taxonomy, value.Slug, value.Name);
        })], complete);
    }

    private sealed class TermAncestorEdge
    {
        public long Id { get; set; }
        public long? ParentId { get; set; }
        public string Taxonomy { get; set; } = "";
        public string Slug { get; set; } = "";
        public string Name { get; set; } = "";
    }
}
