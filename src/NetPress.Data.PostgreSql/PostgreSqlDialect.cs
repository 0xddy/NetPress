using System.Text;
using NetPress.Search;

namespace NetPress.Data.PostgreSql;

/// <summary>PostgreSQL 的正文搜索、原生 <c>tsvector</c>/GIN 倒排检索、递归查询和行锁方言。</summary>
internal sealed class PostgreSqlDialect : DatabaseDialect
{
    public override FormattableString LockContentForUpdate(long id, string type) => $"SELECT id AS \"Value\" FROM contents WHERE id = {id} AND type = {type} FOR NO KEY UPDATE";

    public override FormattableString LockTermForUpdate(long id, string taxonomy) => $"SELECT version AS \"Value\" FROM terms WHERE id = {id} AND taxonomy = {taxonomy} FOR NO KEY UPDATE";

    public override FormattableString MatchingContentBodies(string pattern) => $"""
        SELECT c.id AS "Value" FROM contents AS c
        WHERE EXISTS (
            SELECT 1 FROM jsonb_path_query(c.body, 'strict $.blocks.** ? (@.type() == "object" && @.attrs.type() == "object").attrs', jsonb_build_object(), true) AS node(attrs)
            CROSS JOIN LATERAL jsonb_each_text(node.attrs) AS field(key, value)
            WHERE field.key IN ('text', 'content', 'html', 'alt', 'caption', 'title', 'description', 'citation', 'source', 'label', 'summary')
              AND jsonb_typeof(node.attrs -> field.key) = 'string'
              AND lower(field.value) LIKE {pattern} ESCAPE '!'
        )
        """;

    public override Task<DatabaseFullTextPage> QueryFullTextAsync(NetPressDbContext database, DatabaseFullTextQuery query, CancellationToken cancellationToken)
    {
        var (filterTsQuery, scoreTsQuery) = BuildTsQueries(query.Terms);
        if (filterTsQuery is null || scoreTsQuery is null)
        {
            return Task.FromResult(new DatabaseFullTextPage([], 0));
        }

        return DatabaseFullTextSql.ExecuteWithConnectionAsync(database, (command, ct) =>
        {
            var paramIndex = 0;
            var filterParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, filterTsQuery);
            var scoreParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, scoreTsQuery);
            var where = new StringBuilder();
            where.Append("d.search_vector @@ to_tsquery('simple', ").Append(filterParam).Append(')');
            DatabaseFullTextSql.AppendCommonFilters(where, command, query, "FALSE", "lower", ref paramIndex);

            var tierBoost = DatabaseFullTextSql.BuildFieldTierBoost(command, query, static col => $"' ' || {col} || ' '", ref paramIndex);
            var baseScore = $"ts_rank_cd('{{0.1, 0.25, 0.5, 1.0}}', d.search_vector, to_tsquery('simple', {scoreParam}))";
            var scoreExpr = $"({tierBoost} + {baseScore})";
            if (query.PhraseBoostTokens.Count >= 2)
            {
                var phraseTs = string.Join(" <-> ", query.PhraseBoostTokens.Select(static t => $"'{t}'"));
                var phraseParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, phraseTs);
                scoreExpr = $"({tierBoost} + {baseScore} + ts_rank_cd('{{0.1, 0.25, 0.5, 1.0}}', d.search_vector, to_tsquery('simple', {phraseParam})) * 0.5)";
            }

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
        var tsQuery = BuildSuggestTsQuery(query);
        if (tsQuery is null)
        {
            return Task.FromResult<IReadOnlyList<SearchSuggestion>>([]);
        }

        var limit = Math.Clamp(query.Limit, 1, 50);
        return DatabaseFullTextSql.ExecuteWithConnectionAsync(database, (command, ct) =>
        {
            var paramIndex = 0;
            var queryParam = DatabaseFullTextSql.AddParam(command, ref paramIndex, tsQuery);
            var where = new StringBuilder();
            where.Append("d.search_vector @@ to_tsquery('simple', ").Append(queryParam).Append(") AND d.status = 'published'");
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
            command.CommandText = $$"""
                SELECT d.content_id, d.type, d.title, d.slug
                FROM search_documents AS d
                WHERE {{where}}
                ORDER BY ts_rank_cd('{0.1, 0.25, 0.5, 1.0}', d.search_vector, to_tsquery('simple', {{queryParam}})) DESC,
                         COALESCE(d.published_at, d.updated_at) DESC, d.content_id DESC
                LIMIT {{limitParam}}
                """;
            return DatabaseFullTextSql.ReadSuggestionsAsync(command, limit, ct);
        }, cancellationToken);
    }

    private static (string? FilterQuery, string? ScoreQuery) BuildTsQueries(IReadOnlyList<DatabaseFullTextTerm> terms)
    {
        var positive = new List<string>();
        var negative = new List<string>();

        foreach (var term in terms)
        {
            if (term.EncodedTokens.Count == 0)
            {
                continue;
            }

            var separator = (term.IsPhrase || term.IsExcluded) ? " <-> " : " & ";
            var expr = term.EncodedTokens.Count == 1
                ? $"'{term.EncodedTokens[0]}'"
                : "(" + string.Join(separator, term.EncodedTokens.Select(static t => $"'{t}'")) + ")";

            if (term.IsExcluded)
            {
                negative.Add("!" + expr);
            }
            else
            {
                positive.Add(expr);
            }
        }

        if (positive.Count == 0)
        {
            return (null, null);
        }

        var scoreQuery = string.Join(" & ", positive);
        var filterQuery = negative.Count == 0
            ? scoreQuery
            : $"{scoreQuery} & {string.Join(" & ", negative)}";
        return (filterQuery, scoreQuery);
    }

    private static string? BuildSuggestTsQuery(DatabaseFullTextSuggestQuery query)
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
            parts.Add(isLastPrefix ? $"'{token}':A*" : $"'{token}':A");
        }

        return string.Join(" & ", parts);
    }
}
