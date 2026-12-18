using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Contents.Search;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Search;
using NetPress.Search;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    private readonly record struct FullTextSearchOutcome(ContentPage? Page, bool Cacheable);

    private async Task<FullTextSearchOutcome> TryExecuteFullTextSearchAsync(
        NetPressDbContext database,
        ContentQuery query,
        ClaimsPrincipal user,
        VisitorScope? visitor,
        IReadOnlyList<IReadOnlyList<long>> termIds,
        CancellationToken cancellationToken)
    {
        if (!query.SearchBody || string.IsNullOrWhiteSpace(query.Search))
        {
            return new(null, Cacheable: true);
        }

        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, ContentQuery.MaxPageSize);
        var failClosed = HasDocumentSearchSanitizer;
        var provider = SearchProvider;
        if (provider is null)
        {
            if (failClosed)
            {
                SearchFailClosedWarning(_logger, "none", "provider-missing");
                return new(new ContentPage([], page, size, 0), Cacheable: false);
            }

            return new(null, Cacheable: true);
        }

        if (!failClosed && SearchFallbackState?.SkipProvider == true)
        {
            return new(null, Cacheable: true);
        }

        if (!CanUseSearchProvider(query, visitor, provider))
        {
            if (failClosed)
            {
                SearchFailClosedWarning(_logger, provider.Name, "query-ineligible");
                return new(new ContentPage([], page, size, 0), Cacheable: false);
            }

            return new(null, Cacheable: true);
        }

        var requiredTerms = new List<IReadOnlyList<long>>();
        var excludedTerms = new List<long>();
        for (var i = 0; i < query.TermFilters.Count; i++)
        {
            var filter = query.TermFilters[i];
            var resolved = termIds[i];
            if (filter.Exclude)
            {
                if (resolved.Count > 0)
                {
                    excludedTerms.AddRange(resolved);
                }
            }
            else
            {
                if (resolved.Count == 0)
                {
                    return new(new ContentPage([], page, size, 0), Cacheable: true);
                }

                requiredTerms.Add(resolved);
            }
        }

        IReadOnlyList<long> authorIds;
        if (query.AuthorId is { } singleAuthor && query.AuthorIds.Count > 0)
        {
            if (!query.AuthorIds.Contains(singleAuthor))
            {
                return new(new ContentPage([], page, size, 0), Cacheable: true);
            }

            authorIds = [singleAuthor];
        }
        else if (query.AuthorIds.Count > 0)
        {
            authorIds = query.AuthorIds;
        }
        else if (query.AuthorId is { } onlyAuthor)
        {
            authorIds = [onlyAuthor];
        }
        else
        {
            authorIds = [];
        }

        var sortOrder = query.Order switch
        {
            ContentOrder.PublishedDescending => SearchSortOrder.PublishedDescending,
            ContentOrder.PublishedAscending => SearchSortOrder.PublishedAscending,
            ContentOrder.UpdatedDescending => SearchSortOrder.UpdatedDescending,
            ContentOrder.UpdatedAscending => SearchSortOrder.UpdatedAscending,
            _ => SearchSortOrder.Relevance,
        };

        var effectiveExcludeProtected = query.ExcludeProtected || visitor is null;
        var initialVisibility = visitor is null ? null : new SearchVisibility(visitor.UserId, visitor.PublicTypes, visitor.PrivateTypes);

        var request = new SearchRequest
        {
            Query = query.Search,
            Types = query.Types,
            Statuses = query.Statuses,
            Visibility = initialVisibility,
            ExcludeIds = query.ExcludeIds,
            AuthorIds = authorIds,
            ExcludeAuthorIds = query.ExcludeAuthorIds,
            RequiredTermGroups = requiredTerms,
            ExcludedTermIds = excludedTerms.Count == 0 ? [] : [.. excludedTerms.Distinct()],
            ExcludeProtected = effectiveExcludeProtected,
            StickyFirst = query.StickyFirst,
            PublishedFrom = query.PublicationFrom,
            PublishedUntil = query.PublicationUntil,
            Order = sortOrder,
            Page = page,
            PageSize = size,
            Offset = Math.Max(query.Offset, 0),
        };

        if (SearchServices is not null)
        {
            var modified = await _hooks.ApplyAsync(SearchHooks.Querying, request, new SearchQueryArgs(provider.Name, SearchServices), cancellationToken);
            if (modified is not null)
            {
                // 安全不变量：SearchHooks.Querying 可以收紧筛选范围，但绝不能放宽宿主授权边界。
                request = modified with
                {
                    ExcludeProtected = effectiveExcludeProtected || modified.ExcludeProtected,
                    Visibility = initialVisibility,
                    Statuses = visitor is null ? query.Statuses : modified.Statuses,
                };
            }
        }

        SearchResult result;
        try
        {
            result = await provider.SearchAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (failClosed)
            {
                SearchFailClosedExceptionWarning(_logger, provider.Name, ex);
                return new(new ContentPage([], page, size, 0), Cacheable: false);
            }

            SearchFallbackWarning(_logger, provider.Name, ex);
            return new(null, Cacheable: true);
        }

        // 仅当内置索引尚未完成初始化（如老站点刚升级迁移后后台补建尚未完成）且索引表尚空时回退 SQL；
        // 已初始化的空索引（例如全部文章被 SearchHooks.Document 标为 Excluded）直接返回空页，绝不穿透排除规则。
        if (result.Total == 0 && SearchProviderGuards.IsLocalDatabaseProvider(provider))
        {
            var uninitialized = false;
            var localState = SearchRuntimeState?.LocalState ?? LocalSearchIndexState.Unknown;
            if (localState is LocalSearchIndexState.Cleared or LocalSearchIndexState.Rebuilding)
            {
                uninitialized = true;
            }
            else if (localState == LocalSearchIndexState.Unknown)
            {
                var hasIndexed = await database.SearchDocuments.AsNoTracking().AnyAsync(cancellationToken);
                if (hasIndexed)
                {
                    SearchRuntimeState?.MarkLocalIndexInitializedFromIncremental();
                }
                else
                {
                    var hasIndexable = await database.Contents.AsNoTracking()
                        .AnyAsync(static c => c.Status == ContentStatus.Published || c.Status == ContentStatus.Private, cancellationToken);
                    if (hasIndexable)
                    {
                        uninitialized = true;
                    }
                    else
                    {
                        SearchRuntimeState?.MarkLocalIndexInitializedFromIncremental();
                    }
                }
            }

            if (uninitialized)
            {
                if (failClosed)
                {
                    SearchFailClosedWarning(_logger, provider.Name, "index-uninitialized");
                    return new(new ContentPage([], page, size, 0), Cacheable: false);
                }

                return new(null, Cacheable: true);
            }
        }

        if (result.Hits.Count == 0)
        {
            return new(new ContentPage([], result.Page, result.PageSize, result.Total), Cacheable: true);
        }

        var hitIds = result.Hits.Select(static h => h.ContentId).Distinct().ToArray();
        IQueryable<IContentRow> hitRows = database.Contents.AsNoTracking().Where(c => hitIds.Contains(c.Id));
        if (_hooks.HasHandlers(ContentQueryHooks.Expression))
        {
            hitRows = _hooks.Apply(ContentQueryHooks.Expression, hitRows, new QueryExpressionArgs(query, user))
                ?? throw new ContentException("Query.Expression 钩子返回了 null");
        }

        var rowsById = (await hitRows.ToListAsync(cancellationToken))
            .Cast<ContentRecord>()
            .ToDictionary(static c => c.Id);

        var finalExcludeProtected = effectiveExcludeProtected || request.ExcludeProtected;
        var orderedRecords = new List<ContentRecord>(result.Hits.Count);
        foreach (var hit in result.Hits)
        {
            if (rowsById.TryGetValue(hit.ContentId, out var row)
                && MatchesVisibilityAfterSearch(row, query, request, visitor, finalExcludeProtected))
            {
                orderedRecords.Add(row);
            }
        }

        var adjustedTotal = SearchPagination.AdjustTotal(result.Total, result.Page, result.PageSize, result.Hits.Count, orderedRecords.Count);
        if (orderedRecords.Count == 0)
        {
            return new(new ContentPage([], result.Page, result.PageSize, adjustedTotal), Cacheable: true);
        }

        var loadedTerms = await LoadTermsAsync([.. orderedRecords.Select(static r => r.Id)], cancellationToken, database);
        var items = orderedRecords.Select(r => Map(r, loadedTerms.GetValueOrDefault(r.Id) ?? EmptyTerms)).ToArray();
        return new(new ContentPage(items, result.Page, result.PageSize, adjustedTotal), Cacheable: true);
    }

    private bool CanUseSearchProvider(ContentQuery query, VisitorScope? visitor, ISearchProvider provider)
    {
        if (visitor?.Password is not null)
        {
            return false;
        }

        if (visitor is not null && !provider.Capabilities.SupportsPrivateVisibility)
        {
            return false;
        }

        if (query.Slug is not null || query.Template is not null || query.Ids.Count > 0 ||
            query.ParentId is not null || query.ParentIds.Count > 0 || query.Sticky is not null ||
            query.PrivateAuthorId is not null || query.PublishedBefore is not null ||
            query.PublishedBeforeCursor is not null || query.PublishedAfterCursor is not null ||
            query.UpdatedBefore is not null || query.Year is not null || query.Week is not null ||
            query.FieldFilters.Count > 0 || query.DocumentFilters.Count > 0 ||
            query.OrderByField is not null || query.OrderByNumber is not null)
        {
            return false;
        }

        // 未分配术语过滤与含私有内容的发布日期区间（无 PublishedAt 时按 CreatedAt 计算）回退原 SQL 以严格维持 ContentQuery 契约。
        if (query.TermFilters.Any(static f => f.MatchUnassigned))
        {
            return false;
        }

        if ((query.PublicationFrom is not null || query.PublicationUntil is not null)
            && (visitor is not null || query.Statuses.Any(static s => !string.Equals(s, ContentStatus.Published, StringComparison.Ordinal))))
        {
            return false;
        }

        if (query.Order is not (ContentOrder.SearchRelevance or ContentOrder.PublishedDescending or
            ContentOrder.PublishedAscending or ContentOrder.UpdatedDescending or ContentOrder.UpdatedAscending))
        {
            return false;
        }

        if (visitor is null && (query.Statuses.Count == 0 || !query.Statuses.All(SearchDocumentBuilder.IsIndexableStatus)))
        {
            return false;
        }

        if (query.Types.Count > 0 && !query.Types.All(t => _types.Find(t)?.IsPublic == true))
        {
            return false;
        }

        if (!HasDocumentSearchSanitizer && _hooks is HookDispatcher dispatcher && dispatcher.HasHandlers(ContentQueryHooks.Expression))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesVisibilityAfterSearch(
        ContentRecord row,
        ContentQuery query,
        SearchRequest request,
        VisitorScope? visitor,
        bool excludeProtected)
    {
        if (query.Types.Count > 0 && !query.Types.Contains(row.Type, StringComparer.Ordinal))
        {
            return false;
        }

        if (request.Types.Count > 0 && !request.Types.Contains(row.Type, StringComparer.Ordinal))
        {
            return false;
        }

        if (excludeProtected && row.Password is not null)
        {
            return false;
        }

        if (visitor is not null)
        {
            if (row.Status == ContentStatus.Published)
            {
                return true;
            }

            if (row.Status != ContentStatus.Private)
            {
                return false;
            }

            return visitor.PrivateTypes.Contains(row.Type, StringComparer.Ordinal)
                || (row.AuthorId == visitor.UserId && visitor.PublicTypes.Contains(row.Type, StringComparer.Ordinal));
        }

        return query.Statuses.Count == 0 || query.Statuses.Contains(row.Status, StringComparer.Ordinal);
    }

    [LoggerMessage(EventId = 1530, Level = LogLevel.Warning, Message = "全文搜索引擎「{Provider}」查询异常，已自动回退到数据库检索路径。")]
    private static partial void SearchFallbackWarning(ILogger logger, string provider, Exception exception);

    [LoggerMessage(EventId = 1531, Level = LogLevel.Warning, Message = "站点已注册 SearchHooks.Document 脱敏处理器，已拦截对原始正文/摘要的 SQL 回退（提供者={Provider}，原因={Reason}）。")]
    private static partial void SearchFailClosedWarning(ILogger logger, string provider, string reason);

    [LoggerMessage(EventId = 1532, Level = LogLevel.Warning, Message = "全文搜索引擎「{Provider}」查询异常；因已注册 SearchHooks.Document 脱敏处理器，已按 fail-closed 拦截数据库回退。")]
    private static partial void SearchFailClosedExceptionWarning(ILogger logger, string provider, Exception exception);

    private static readonly HashSet<string> SearchStopWords = new(
        "about,an,are,as,at,be,by,com,for,from,how,in,is,it,of,on,or,that,the,this,to,was,what,when,where,who,will,with,www".Split(','),
        StringComparer.OrdinalIgnoreCase);

    private sealed record SearchTerm(string Pattern, bool Excluded);

    private sealed record SearchTerms(SearchTerm[] Terms, bool MultipleTokens, string? PhrasePattern);

    [GeneratedRegex("\".*?(\"|$)|[^\\t \",+]+", RegexOptions.CultureInvariant)]
    private static partial Regex SearchTokens();

    private static SearchTerms? ParseBodySearch(ContentQuery query)
    {
        if (!query.SearchBody || string.IsNullOrWhiteSpace(query.Search))
            return null;

        var sentence = query.Search.ReplaceLineEndings("").Trim();
        if (sentence.Length > 512)
            sentence = sentence[..512];
        var tokens = SearchTokens().Matches(sentence);
        var words = tokens.Select(static token => token.Value.StartsWith('"') && token.Value.EndsWith('"')
                ? token.Value.Trim('"', '\'')
                : token.Value.Trim('"', '\'', ' '))
            .Where(static word => word.Length > 0 && word != "0" && !(word.Length == 1 && (char.IsAsciiLetter(word[0]) || word[0] == '-')) && word.Any(static ch => ch != '-'))
            .Where(static word => !SearchStopWords.Contains(word))
            .Take(10)
            .ToArray();
        if (words.Length is 0 or > 9)
            words = [sentence];

        var terms = words.Select(static word => word.StartsWith('-')
            ? new SearchTerm(SearchPattern(word.TrimStart('-')), true)
            : new SearchTerm(SearchPattern(word), false))
            .Where(static term => term.Pattern.Length > 2)
            .ToArray();
        if (terms.Length == 0)
            terms = [new SearchTerm(SearchPattern(sentence), false)];
        return new SearchTerms(terms, tokens.Count > 1, terms.Any(static term => term.Excluded) ? null : SearchPattern(sentence));
    }

    private static string SearchPattern(string text) => "%" + DatabaseDialect.EscapeLike(text.ToLowerInvariant()) + "%";

    private static IQueryable<IContentRow> ApplyBodySearch(NetPressDbContext database, IQueryable<IContentRow> rows, SearchTerms search, VisitorScope? visitor)
    {
        if (visitor is null)
            rows = rows.Where(static row => EF.Property<string?>(row, nameof(ContentRecord.Password)) == null);
        foreach (var term in search.Terms)
        {
            var body = MatchingBodies(database, term.Pattern);
            var text = SearchCondition(ExcerptMatches(term.Pattern), row => body.Any(id => id == row.Id));
            var match = SearchCondition(TitleMatches(term.Pattern), GuardSearchText(text, visitor));
            rows = rows.Where(term.Excluded
                ? Expression.Lambda<Func<IContentRow, bool>>(Expression.Not(match.Body), match.Parameters)
                : match);
        }

        return rows;
    }

    private static Expression<Func<IContentRow, bool>> TitleMatches(string pattern) =>
        row => EF.Functions.Like(ContentSearchFunctions.Fold(row.Title)!, pattern, DatabaseDialect.LikeEscape);

    private static Expression<Func<IContentRow, bool>> ExcerptMatches(string pattern) =>
        row => row.Excerpt != null && EF.Functions.Like(ContentSearchFunctions.Fold(row.Excerpt)!, pattern, DatabaseDialect.LikeEscape);

    private static Expression<Func<IContentRow, bool>> GuardSearchText(Expression<Func<IContentRow, bool>> match, VisitorScope? visitor)
    {
        if (visitor is null)
            return match;

        var password = visitor.Password;
        Expression<Func<IContentRow, bool>> allowed = row => EF.Property<string?>(row, nameof(ContentRecord.Password)) == null ||
            password != null && EF.Property<string?>(row, nameof(ContentRecord.Password)) == password;
        return Expression.Lambda<Func<IContentRow, bool>>(
            Expression.AndAlso(new ParameterReplacer(allowed.Parameters[0], match.Parameters[0]).Visit(allowed.Body), match.Body),
            match.Parameters);
    }

    private static Expression<Func<IContentRow, bool>> SearchCondition(
        params Expression<Func<IContentRow, bool>>[] predicates)
    {
        var parameter = predicates[0].Parameters[0];
        var body = predicates.Skip(1).Aggregate(predicates[0].Body,
            (left, right) => Expression.OrElse(left, new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body)));
        return Expression.Lambda<Func<IContentRow, bool>>(body, parameter);
    }

    private static Expression<Func<IContentRow, int>> SearchRank(NetPressDbContext database, SearchTerms search, VisitorScope? visitor)
    {
        var row = Expression.Parameter(typeof(IContentRow), "row");
        var titles = search.Terms.Where(static term => !term.Excluded)
            .Select(term => Predicate(TitleMatches(term.Pattern))).ToArray();
        Expression rank = Expression.Constant(6);
        if (search.MultipleTokens && search.PhrasePattern is { } phrase)
        {
            var body = MatchingBodies(database, phrase);
            Rank(Predicate(GuardSearchText(value => body.Any(id => id == value.Id), visitor)), 5);
            Rank(Predicate(GuardSearchText(ExcerptMatches(phrase), visitor)), 4);
        }

        if (titles.Length is > 0 and < 7)
        {
            if (titles.Length > 1)
                Rank(titles.Aggregate(Expression.OrElse), 3);
            Rank(titles.Aggregate(Expression.AndAlso), 2);
        }

        if (search.MultipleTokens && search.PhrasePattern is { } titlePhrase)
            Rank(Predicate(TitleMatches(titlePhrase)), 1);

        return Expression.Lambda<Func<IContentRow, int>>(rank, row);

        Expression Predicate(Expression<Func<IContentRow, bool>> predicate) =>
            new ParameterReplacer(predicate.Parameters[0], row).Visit(predicate.Body);

        void Rank(Expression predicate, int value) =>
            rank = Expression.Condition(predicate, Expression.Constant(value), rank);
    }

    // 只读区块中的内容属性。数据库会解码 JSON 字符串，并在排序与分页前完成匹配。
    private static IQueryable<long> MatchingBodies(NetPressDbContext database, string pattern) =>
        database.Database.SqlQuery<long>(database.Dialect.MatchingContentBodies(pattern));
}
