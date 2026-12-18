using System.Text;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Kernel.Search;
using NetPress.Search;

namespace NetPress.Contents.Search;

/// <summary>
/// 宿主内置的三库原生倒排全文搜索引擎（SQLite FTS5 / PostgreSQL <c>tsvector</c> + GIN / MySQL 8.4 InnoDB <c>FULLTEXT</c>）。
/// 与内容事务共享数据库，支持零延迟同事务同步写入与单机/多实例一致查询。
/// </summary>
public sealed class DatabaseSearchProvider(
    NetPressDbContext db,
    ISearchTokenizer tokenizer,
    TimeProvider timeProvider) : IHostSearchProvider, ISearchStagingProvider
{
    private const int MaxPlainTextStored = 32_768;

    /// <summary>提供者标准名。</summary>
    public const string ProviderName = "database";

    internal SearchIndexRuntimeState? RuntimeState { get; set; }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; } = new()
    {
        SupportsTransactionalIndexing = true,
        SupportsSnippets = true,
        SupportsSuggestions = true,
        SupportsTypoTolerance = false,
        SupportsPrivateVisibility = true,
        UsesHostTokenizer = true,
    };

    /// <inheritdoc />
    public Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default) =>
        IndexCoreAsync(documents, respectVersionGuard: true, markIncrementalReady: true, cancellationToken);

    private async Task IndexCoreAsync(IReadOnlyList<SearchDocument> documents, bool respectVersionGuard, bool markIncrementalReady, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        if (documents.Count == 0)
        {
            return;
        }

        var toDelete = new List<long>();
        var toUpsert = new List<SearchDocument>(documents.Count);
        foreach (var doc in documents)
        {
            if (doc.Excluded || !SearchDocumentBuilder.IsIndexableStatus(doc.Status))
            {
                toDelete.Add(doc.ContentId);
            }
            else
            {
                toUpsert.Add(doc);
            }
        }

        if (toDelete.Count > 0)
        {
            await DeleteAsync(toDelete, cancellationToken);
        }

        if (toUpsert.Count == 0)
        {
            return;
        }

        var ids = toUpsert.Select(static d => d.ContentId).Distinct().ToArray();
        var existing = await db.SearchDocuments
            .Where(r => ids.Contains(r.ContentId))
            .ToDictionaryAsync(static r => r.ContentId, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        try
        {
            foreach (var doc in toUpsert)
            {
                var titleTokens = MultilingualSearchTokenizer.EncodeForDatabaseIndex(tokenizer, doc.Title, doc.Locale, "title");
                var termsText = JoinTermsAndAuthor(doc);
                var termsTokens = MultilingualSearchTokenizer.EncodeForDatabaseIndex(tokenizer, termsText, doc.Locale, "terms");
                var excerptTokens = doc.IsProtected ? "" : MultilingualSearchTokenizer.EncodeForDatabaseIndex(tokenizer, doc.Excerpt, doc.Locale, "excerpt");
                var bodyText = doc.IsProtected ? "" : JoinBodyAndExtra(doc);
                var bodyTokens = doc.IsProtected ? "" : MultilingualSearchTokenizer.EncodeForDatabaseIndex(tokenizer, bodyText, doc.Locale, "body");
                var plainText = doc.IsProtected ? "" : BuildPlainPreview(doc, bodyText, termsText);

                if (existing.TryGetValue(doc.ContentId, out var row))
                {
                    if (respectVersionGuard && row.ContentVersion > doc.Version)
                    {
                        // 已存在更新版本的索引记录，跳过旧快照覆盖避免并发保存倒退。
                        continue;
                    }

                    row.Type = Truncate(doc.Type, 64);
                    row.Status = Truncate(doc.Status, 32);
                    row.Locale = Truncate(doc.Locale, 32);
                    row.Slug = Truncate(doc.Slug, 200);
                    row.Title = Truncate(doc.Title, 500);
                    row.AuthorId = doc.AuthorId;
                    row.IsProtected = doc.IsProtected;
                    row.Sticky = doc.Sticky;
                    row.PublishedAt = doc.PublishedAt?.UtcDateTime;
                    row.UpdatedAt = doc.UpdatedAt.UtcDateTime;
                    row.ContentVersion = doc.Version;
                    row.TitleTokens = titleTokens;
                    row.TermsTokens = termsTokens;
                    row.ExcerptTokens = excerptTokens;
                    row.BodyTokens = bodyTokens;
                    row.PlainText = plainText;
                    row.IndexedAt = now;
                }
                else
                {
                    row = new SearchDocumentRecord
                    {
                        ContentId = doc.ContentId,
                        Type = Truncate(doc.Type, 64),
                        Status = Truncate(doc.Status, 32),
                        Locale = Truncate(doc.Locale, 32),
                        Slug = Truncate(doc.Slug, 200),
                        Title = Truncate(doc.Title, 500),
                        AuthorId = doc.AuthorId,
                        IsProtected = doc.IsProtected,
                        Sticky = doc.Sticky,
                        PublishedAt = doc.PublishedAt?.UtcDateTime,
                        UpdatedAt = doc.UpdatedAt.UtcDateTime,
                        ContentVersion = doc.Version,
                        TitleTokens = titleTokens,
                        TermsTokens = termsTokens,
                        ExcerptTokens = excerptTokens,
                        BodyTokens = bodyTokens,
                        PlainText = plainText,
                        IndexedAt = now,
                    };
                    db.SearchDocuments.Add(row);
                    existing[doc.ContentId] = row;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            if (markIncrementalReady)
            {
                RuntimeState?.MarkLocalIndexInitializedFromIncremental();
            }
        }
        finally
        {
            foreach (var entry in db.ChangeTracker.Entries<SearchDocumentRecord>().ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <inheritdoc />
    public async Task<ISearchStagingSession> BeginRebuildAsync(CancellationToken cancellationToken = default)
    {
        RuntimeState?.BeginLocalRebuild();
        var initialMaxId = await db.SearchDocuments.AsNoTracking()
            .MaxAsync(static r => (long?)r.ContentId, cancellationToken) ?? 0L;
        return new DatabaseStagingSession(this, db, initialMaxId);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);
        if (contentIds.Count == 0)
        {
            return;
        }

        var distinct = contentIds.Distinct().ToArray();
        await db.SearchDocuments
            .Where(r => distinct.Contains(r.ContentId))
            .ExecuteDeleteAsync(cancellationToken);
        RuntimeState?.MarkLocalIndexInitializedFromIncremental();
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await db.SearchDocuments.ExecuteDeleteAsync(cancellationToken);
        RuntimeState?.MarkLocalIndexCleared();
    }

    /// <inheritdoc />
    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = Math.Max(request.Page, 1);
        var size = Math.Clamp(request.PageSize, 1, ContentQuery.MaxPageSize);

        var parsed = tokenizer.ParseQuery(request.Query);
        if (parsed.Terms.Count == 0)
        {
            return SearchResult.Empty(page, size, Name);
        }

        var encodedTerms = new List<DatabaseFullTextTerm>(parsed.Terms.Count);
        var positiveFlat = new List<string>();
        var symbolPatterns = new List<string>();
        var hasPositive = false;
        foreach (var term in parsed.Terms)
        {
            var rawTokens = tokenizer.Tokenize(term.Text, new SearchTokenizeContext(request.Locale, Mode: SearchTokenizeMode.Query));
            var encoded = rawTokens
                .Select(MultilingualSearchTokenizer.EncodeDatabaseToken)
                .Where(static t => t.Length > 0)
                .ToArray();
            if (encoded.Length == 0)
            {
                continue;
            }

            if (!term.IsExcluded)
            {
                hasPositive = true;
                positiveFlat.AddRange(encoded);
                if (HasSignificantSymbol(term.Text))
                {
                    symbolPatterns.Add("%" + DatabaseDialect.EscapeLike(term.Text.ToLowerInvariant()) + "%");
                }
            }

            encodedTerms.Add(new DatabaseFullTextTerm(encoded, term.IsPhrase, term.IsExcluded));
        }

        if (!hasPositive)
        {
            return SearchResult.Empty(page, size, Name);
        }

        var dbQuery = new DatabaseFullTextQuery
        {
            Terms = encodedTerms,
            PhraseBoostTokens = positiveFlat.Count is >= 2 and <= 12 ? positiveFlat : [],
            SymbolLikePatterns = symbolPatterns,
            Types = request.Types,
            Statuses = request.Statuses,
            Visibility = request.Visibility,
            ExcludeIds = request.ExcludeIds,
            AuthorIds = request.AuthorIds,
            ExcludeAuthorIds = request.ExcludeAuthorIds,
            RequiredTermGroups = request.RequiredTermGroups,
            ExcludedTermIds = request.ExcludedTermIds,
            ExcludeProtected = request.ExcludeProtected,
            StickyFirst = request.StickyFirst,
            PublishedFromUtc = request.PublishedFrom?.UtcDateTime,
            PublishedUntilUtc = request.PublishedUntil?.UtcDateTime,
            Locale = request.Locale,
            Order = request.Order,
            Page = page,
            PageSize = size,
            Offset = request.Offset,
            IncludePlainText = request.IncludeSnippets,
        };

        var dbResult = await db.Dialect.QueryFullTextAsync(db, dbQuery, cancellationToken);
        var hits = dbResult.Hits.Select(hit => new SearchDocumentHit(
            hit.ContentId,
            hit.Score,
            request.IncludeSnippets && !hit.IsProtected ? SearchSnippetBuilder.Build(hit.PlainText, parsed) : null)).ToArray();
        return new SearchResult(hits, dbResult.Total, page, size, Name);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(SearchSuggestRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return [];
        }

        var rawTokens = tokenizer.TokenizeForQuery(request.Query);
        if (rawTokens.Count == 0)
        {
            return [];
        }

        var lastRaw = rawTokens[^1];
        var lastSupportsPrefix = lastRaw.Length >= 2 && !lastRaw.Any(MultilingualSearchTokenizer.IsCjk);
        var encoded = rawTokens
            .Select(MultilingualSearchTokenizer.EncodeDatabaseToken)
            .Where(static t => t.Length > 0)
            .ToArray();
        if (encoded.Length == 0)
        {
            return [];
        }

        var dbSuggest = new DatabaseFullTextSuggestQuery(encoded, lastSupportsPrefix, request.Types, Math.Clamp(request.Limit, 1, 50));
        return await db.Dialect.SuggestFullTextAsync(db, dbSuggest, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SearchProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        var count = await db.SearchDocuments.AsNoTracking().LongCountAsync(cancellationToken);
        return new SearchProviderHealth(Name, Healthy: true, DocumentCount: count);
    }

    private static string JoinTermsAndAuthor(SearchDocument doc)
    {
        if (doc.TermNames.Count == 0 && string.IsNullOrWhiteSpace(doc.AuthorName))
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (var name in doc.TermNames)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(name);
        }

        if (!string.IsNullOrWhiteSpace(doc.AuthorName))
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(doc.AuthorName);
        }

        return sb.ToString();
    }

    private static string JoinBodyAndExtra(SearchDocument doc)
    {
        if (doc.ExtraText.Count == 0)
        {
            return doc.Body;
        }

        var sb = new StringBuilder(doc.Body.Length + 128);
        if (!string.IsNullOrWhiteSpace(doc.Body))
        {
            sb.Append(doc.Body);
        }

        foreach (var value in doc.ExtraText.Values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(value);
        }

        return sb.ToString();
    }

    private static string BuildPlainPreview(SearchDocument doc, string bodyWithExtra, string termsText)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(doc.Excerpt))
        {
            sb.Append(doc.Excerpt.Trim());
        }

        if (!string.IsNullOrWhiteSpace(bodyWithExtra))
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(bodyWithExtra);
        }

        if (!string.IsNullOrWhiteSpace(termsText) && sb.Length < MaxPlainTextStored)
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(termsText);
        }

        return Truncate(sb.ToString(), MaxPlainTextStored);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static bool HasSignificantSymbol(string text)
    {
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch) && !MultilingualSearchTokenizer.IsWordChar(ch) && !MultilingualSearchTokenizer.IsCjk(ch))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 内置三库零停机重建会话：先分批原位写入（受版本守卫保护，在线索引全程不清空），
    /// 全部完成后清理早于本次重建边界的孤儿行；若中途异常中断，在线索引保持原样无白板窗口。
    /// </summary>
    private sealed class DatabaseStagingSession(
        DatabaseSearchProvider owner,
        NetPressDbContext db,
        long initialMaxId) : ISearchStagingSession
    {
        private readonly HashSet<long> _seenIds = [];

        public async Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(documents);
            foreach (var doc in documents)
            {
                if (!doc.Excluded && SearchDocumentBuilder.IsIndexableStatus(doc.Status))
                {
                    _seenIds.Add(doc.ContentId);
                }
            }

            await owner.IndexCoreAsync(documents, respectVersionGuard: true, markIncrementalReady: false, cancellationToken);
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            if (initialMaxId > 0)
            {
                const int scanBatch = 1000;
                var cursor = 0L;
                while (true)
                {
                    var existingIds = await db.SearchDocuments.AsNoTracking()
                        .Where(r => r.ContentId > cursor && r.ContentId <= initialMaxId)
                        .OrderBy(static r => r.ContentId)
                        .Take(scanBatch)
                        .Select(static r => r.ContentId)
                        .ToListAsync(cancellationToken);
                    if (existingIds.Count == 0)
                    {
                        break;
                    }

                    var orphans = existingIds.Where(id => !_seenIds.Contains(id)).ToArray();
                    if (orphans.Length > 0)
                    {
                        await db.SearchDocuments
                            .Where(r => orphans.Contains(r.ContentId))
                            .ExecuteDeleteAsync(cancellationToken);
                    }

                    cursor = existingIds[^1];
                }
            }

            owner.RuntimeState?.MarkLocalRebuildCommitted();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
