using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Data;

namespace NetPress.Contents.Taxonomies;

public sealed partial class TermStore
{
    internal static readonly ObjectCacheGroup<TermAncestorPath> AncestorsCache = new("netpress", "term-ancestors", ObjectCacheScope.SiteShared, TimeSpan.FromMinutes(10))
    {
        ReadVersion = ReadAncestorsVersionAsync,
    };

    /// <inheritdoc />
    public async Task<TermAncestorPath> QueryAncestorsAsync(long termId, string taxonomy, bool noCache = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        if (termId <= 0 || _taxonomies.Find(taxonomy) is not { } definition)
            return new TermAncestorPath([], false);
        if (noCache || _db.Database.CurrentTransaction is not null || Transaction.Current is not null)
            return await ReadAncestorsAsync(_db, termId, taxonomy, cancellationToken).ConfigureAwait(false);

        var key = FormattableString.Invariant($"{taxonomy}:{termId}");
        if (definition.IsPublic && _groupedCache is { SharedEnabled: true } shared)
        {
            _http?.HttpContext?.Features.Get<IPageCacheFeature>()?.AddTag(CacheTags.Terms);
            return await shared.GetOrCreateAsync(AncestorsCache, key, cancellationToken).ConfigureAwait(false);
        }

        return await _cache.GetOrCreateAsync("terms:ancestors:" + key,
            ct => new ValueTask<TermAncestorPath>(ReadAncestorsAsync(_db, termId, taxonomy, ct)),
            [CacheTags.Terms], AncestorsCache.DefaultTtl, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<string?> ReadAncestorsVersionAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (services.GetKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider)) is not { } revision)
            return null;
        try
        {
            return (await revision.ReadAsync(cancellationToken)).ToString(CultureInfo.InvariantCulture);
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal sealed class AncestorsLoader(NetPressDbContext db) : IObjectCacheLoader<TermAncestorPath>
    {
        public ValueTask<TermAncestorPath> LoadAsync(string key, CancellationToken cancellationToken)
        {
            var separator = key.LastIndexOf(':');
            var termId = long.Parse(key.AsSpan(separator + 1), CultureInfo.InvariantCulture);
            return new(ReadAncestorsAsync(db, termId, key[..separator], cancellationToken));
        }
    }

    private static async Task<TermAncestorPath> ReadAncestorsAsync(NetPressDbContext db, long termId, string taxonomy, CancellationToken cancellationToken)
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
        text = db.Dialect.PrepareRecursiveQuery(text, limitParameterIndex: 2);
        var rows = await db.Database.SqlQuery<TermAncestorEdge>(FormattableStringFactory.Create(text, termId, taxonomy, AncestorTraversal.MaximumDepth + 2))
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
