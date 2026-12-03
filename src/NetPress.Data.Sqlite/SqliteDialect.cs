using System.Text;
using Microsoft.Data.Sqlite;
using NetPress.Search;

namespace NetPress.Data.Sqlite;

/// <summary>SQLite 的正文搜索、原生 FTS5 倒排检索、递归查询和行锁方言。</summary>
internal sealed class SqliteDialect : DatabaseDialect
{
    public override FormattableString? LockContentForUpdate(long id, string type) => null;

    public override FormattableString? LockTermForUpdate(long id, string taxonomy) => null;

    public override FormattableString MatchingContentBodies(string pattern) => $"""
        SELECT c.id AS "Value" FROM contents AS c
        WHERE EXISTS (
            SELECT 1 FROM json_tree(c.body) AS field
            WHERE field.type = 'text' AND field.path LIKE '$.blocks%.attrs'
              AND field.key IN ('text', 'content', 'html', 'alt', 'caption', 'title', 'description', 'citation', 'source', 'label', 'summary')
              AND np_search_fold(field.atom) LIKE {pattern} ESCAPE '!'
        )
        """;

    public override Task<DatabaseFullTextPage> QueryFullTextAsync(NetPressDbContext database, DatabaseFullTextQuery query, CancellationToken cancellationToken)
    {
        var matchExpr = BuildMatchExpression(query.Terms);
        if (matchExpr is null)
        {
            return Task.FromResult(new DatabaseFullTextPage([], 0));
        }

        return DatabaseFullTextSql.ExecuteWithConnectionAsync(database, (command, ct) =>
        {
            if (command.Connection is SqliteConnection sqliteConnection)
            {
                SqliteContentFunctions.Instance.EnsureRegistered(sqliteConnection);
            }

            var paramIndex = 0;
            var where = new StringBuilder();
            where.Append("search_fts MATCH ").Append(DatabaseFullTextSql.AddParam(command, ref paramIndex, matchExpr));
            DatabaseFullTextSql.AppendCommonFilters(where, command, query, "0", "np_search_fold", ref paramIndex);

            var tierBoost = DatabaseFullTextSql.BuildFieldTierBoost(command, query, static col => $"' ' || {col} || ' '", ref paramIndex);
            var scoreExpr = $"({tierBoost} + (-bm25(search_fts, 10.0, 4.0, 3.0, 1.0)))";

            return DatabaseFullTextSql.ExecutePagedQueryAsync(
                command,
                "search_fts JOIN search_documents AS d ON d.content_id = search_fts.rowid",
                where.ToString(),
                scoreExpr,
                query,
                ct);
        }, cancellationToken);
    }

    public override Task<IReadOnlyList<SearchSuggestion>> SuggestFullTextAsync(NetPressDbContext database, DatabaseFullTextSuggestQuery query, CancellationToken cancellationToken)
    {
        var matchExpr = BuildSuggestMatchExpression(query);
        if (matchExpr is null)
        {
            return Task.FromResult<IReadOnlyList<SearchSuggestion>>([]);
        }

        var limit = Math.Clamp(query.Limit, 1, 50);
        return DatabaseFullTextSql.ExecuteWithConnectionAsync(database, (command, ct) =>
        {
            if (command.Connection is SqliteConnection sqliteConnection)
            {
                SqliteContentFunctions.Instance.EnsureRegistered(sqliteConnection);
            }

            var paramIndex = 0;
            var where = new StringBuilder();
            where.Append("search_fts MATCH ").Append(DatabaseFullTextSql.AddParam(command, ref paramIndex, matchExpr));
            where.Append(" AND d.status = 'published'");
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
                FROM search_fts
                JOIN search_documents AS d ON d.content_id = search_fts.rowid
                WHERE {where}
                ORDER BY -bm25(search_fts, 10.0, 4.0, 3.0, 1.0) DESC, COALESCE(d.published_at, d.updated_at) DESC, d.content_id DESC
                LIMIT {limitParam}
                """;
            return DatabaseFullTextSql.ReadSuggestionsAsync(command, limit, ct);
        }, cancellationToken);
    }

    private static string? BuildMatchExpression(IReadOnlyList<DatabaseFullTextTerm> terms)
    {
        var positive = new List<string>();
        var negative = new List<string>();

        foreach (var term in terms)
        {
            if (term.EncodedTokens.Count == 0)
            {
                continue;
            }

            var expr = term.IsPhrase || term.IsExcluded || term.EncodedTokens.Count == 1
                ? "\"" + string.Join(' ', term.EncodedTokens) + "\""
                : "(" + string.Join(" AND ", term.EncodedTokens.Select(static t => "\"" + t + "\"")) + ")";

            if (term.IsExcluded)
            {
                negative.Add(expr);
            }
            else
            {
                positive.Add(expr);
            }
        }

        if (positive.Count == 0)
        {
            return null;
        }

        var positivePart = positive.Count == 1 ? positive[0] : "(" + string.Join(" AND ", positive) + ")";
        if (negative.Count == 0)
        {
            return positivePart;
        }

        var negativePart = negative.Count == 1 ? negative[0] : "(" + string.Join(" OR ", negative) + ")";
        return $"{positivePart} NOT {negativePart}";
    }

    private static string? BuildSuggestMatchExpression(DatabaseFullTextSuggestQuery query)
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
            parts.Add(isLastPrefix ? $"\"{token}\"*" : $"\"{token}\"");
        }

        return parts.Count == 1
            ? $"title_tokens : {parts[0]}"
            : $"title_tokens : ({string.Join(" AND ", parts)})";
    }
}
