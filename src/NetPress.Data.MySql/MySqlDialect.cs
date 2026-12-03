using System.Text;
using NetPress.Search;

namespace NetPress.Data.MySql;

/// <summary>MySQL 的正文搜索、原生 InnoDB <c>FULLTEXT</c> 倒排检索、递归查询和行锁方言。</summary>
internal sealed class MySqlDialect : DatabaseDialect
{
    private readonly MySqlDateQueries _dates = new();

    public override FormattableString LockContentForUpdate(long id, string type) => $"SELECT id AS \"Value\" FROM contents WHERE id = {id} AND type = {type} FOR UPDATE";

    public override FormattableString LockTermForUpdate(long id, string taxonomy) => $"SELECT version AS \"Value\" FROM terms WHERE id = {id} AND taxonomy = {taxonomy} FOR UPDATE";

    public override Task<IQueryable<int>> LocalDatesAsync(NetPressDbContext database, IQueryable<NetPress.Contents.IContentRow> rows, string timeZone, CancellationToken cancellationToken) =>
        _dates.LocalDatesAsync(database, rows, timeZone, cancellationToken);

    public override string PrepareRecursiveQuery(string sql, int? limitParameterIndex = null) =>
        sql.Replace("AS MATERIALIZED (", "AS (", StringComparison.Ordinal)
            .Replace("CAST(0 AS BIGINT)", "CAST(0 AS SIGNED)", StringComparison.Ordinal)
            .Replace("RECURSION_LIMIT", limitParameterIndex is { } index ? "LIMIT {" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}" : "", StringComparison.Ordinal);

    // 直接连接再去重：MySQL 8.4 的相关 EXISTS + JSON_TABLE 在空正文混排时会错误复用结果。
    public override FormattableString MatchingContentBodies(string pattern) => $"""
        SELECT DISTINCT c.id AS Value FROM contents AS c
        JOIN JSON_TABLE(c.body, '$.blocks**.attrs' COLUMNS(attrs JSON PATH '$' NULL ON EMPTY NULL ON ERROR)) AS node
        JOIN JSON_TABLE(COALESCE(JSON_KEYS(node.attrs), JSON_ARRAY()), '$[*]' COLUMNS(field_key LONGTEXT PATH '$')) AS field
        WHERE field.field_key IN ('text', 'content', 'html', 'alt', 'caption', 'title', 'description', 'citation', 'source', 'label', 'summary')
          AND JSON_TYPE(JSON_EXTRACT(node.attrs, CONCAT('$.', JSON_QUOTE(field.field_key)))) = 'STRING'
          AND LOWER(JSON_UNQUOTE(JSON_EXTRACT(node.attrs, CONCAT('$.', JSON_QUOTE(field.field_key))))) LIKE {pattern} ESCAPE '!'
        """;

    public override Task<DatabaseFullTextPage> QueryFullTextAsync(NetPressDbContext database, DatabaseFullTextQuery query, CancellationToken cancellationToken)
    {
        var (filterBoolean, scoreBoolean) = BuildBooleanQueries(query.Terms);
        if (filterBoolean is null || scoreBoolean is null)
        {
            return Task.FromResult(new DatabaseFullTextPage([], 0));
        }

        return DatabaseFullTextSql.ExecuteWithConnectionAsync(database, (command, ct) =>
        {
            var paramIndex = 0;
            var filterParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, filterBoolean);
            var scoreParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, scoreBoolean);
            var where = new StringBuilder();
            where.Append("MATCH(d.title_tokens, d.terms_tokens, d.excerpt_tokens, d.body_tokens) AGAINST (")
                .Append(filterParam).Append(" IN BOOLEAN MODE)");
            DatabaseFullTextSql.AppendCommonFilters(where, command, query, "0", "LOWER", ref paramIndex);
            var tierBoost = DatabaseFullTextSql.BuildFieldTierBoost(command, query, static col => $"CONCAT(' ', {col}, ' ')", ref paramIndex);
            var scoreExpr = $"({tierBoost} + MATCH(d.title_tokens, d.terms_tokens, d.excerpt_tokens, d.body_tokens) AGAINST ({scoreParam} IN BOOLEAN MODE))";

            return DatabaseFullTextSql.ExecutePagedQueryAsync(
                command,
                "search_documents AS d",
                where.ToString(),
                scoreExpr,
                query,
                ct);
        }, cancellationToken);
    }

    public override Task<IReadOnlyList<SearchSuggestion>> SuggestFullTextAsync(NetPressDbContext database, DatabaseFullTextSuggestQuery query, CancellationToken cancellationToken)
    {
        var booleanQuery = BuildSuggestBooleanQuery(query);
        if (booleanQuery is null)
        {
            return Task.FromResult<IReadOnlyList<SearchSuggestion>>([]);
        }

        var limit = Math.Clamp(query.Limit, 1, 50);
        return DatabaseFullTextSql.ExecuteWithConnectionAsync(database, (command, ct) =>
        {
            var paramIndex = 0;
            var queryParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, booleanQuery);
            var where = new StringBuilder();
            where.Append("MATCH(d.title_tokens) AGAINST (").Append(queryParam).Append(" IN BOOLEAN MODE) AND d.status = 'published'");
            if (query.Types.Count == 1)
            {
                where.Append(" AND d.type = ").Append(DatabaseFullTextSql.AddParam(command, ref paramIndex, query.Types[0]));
            }
            else if (query.Types.Count > 1)
            {
                where.Append(" AND d.type IN (");
                DatabaseFullTextSql.AppendParamList(where, command, query.Types, ref paramIndex);
                where.Append(')');
            }

            var limitParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, limit);
            command.CommandText = $"""
                SELECT d.content_id, d.type, d.title, d.slug
                FROM search_documents AS d
                WHERE {where}
                ORDER BY MATCH(d.title_tokens) AGAINST ({queryParam} IN BOOLEAN MODE) DESC,
                         COALESCE(d.published_at, d.updated_at) DESC, d.content_id DESC
                LIMIT {limitParam}
                """;
            return DatabaseFullTextSql.ReadSuggestionsAsync(command, limit, ct);
        }, cancellationToken);
    }

    private static (string? FilterQuery, string? ScoreQuery) BuildBooleanQueries(IReadOnlyList<DatabaseFullTextTerm> terms)
    {
        var filterParts = new List<string>();
        var scoreParts = new List<string>();
        var hasPositive = false;

        foreach (var term in terms)
        {
            if (term.EncodedTokens.Count == 0)
            {
                continue;
            }

            if (term.IsExcluded)
            {
                filterParts.Add(term.EncodedTokens.Count == 1
                    ? "-" + term.EncodedTokens[0]
                    : "-\"" + string.Join(' ', term.EncodedTokens) + "\"");
                continue;
            }

            hasPositive = true;
            if (term.IsPhrase && term.EncodedTokens.Count > 1)
            {
                var phrase = "\"" + string.Join(' ', term.EncodedTokens) + "\"";
                filterParts.Add("+" + phrase);
                scoreParts.Add(phrase);
            }
            else
            {
                foreach (var token in term.EncodedTokens)
                {
                    filterParts.Add("+" + token);
                    scoreParts.Add(token);
                }
            }
        }

        if (!hasPositive)
        {
            return (null, null);
        }

        return (string.Join(' ', filterParts), string.Join(' ', scoreParts));
    }

    private static string? BuildSuggestBooleanQuery(DatabaseFullTextSuggestQuery query)
    {
        if (query.EncodedTokens.Count == 0)
        {
            return null;
        }

        var parts = new List<string>(query.EncodedTokens.Count);
        for (var i = 0; i < query.EncodedTokens.Count; i++)
        {
            var token = query.EncodedTokens[i];
            var isLastPrefix = i == query.EncodedTokens.Count - 1 && query.LastTokenSupportsPrefix;
            parts.Add(isLastPrefix ? $"+{token}*" : $"+{token}");
        }

        return string.Join(' ', parts);
    }
}
