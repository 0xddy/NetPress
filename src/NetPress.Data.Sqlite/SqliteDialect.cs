namespace NetPress.Data.Sqlite;

/// <summary>SQLite 的正文搜索、递归查询和行锁方言。</summary>
internal sealed class SqliteDialect : DatabaseDialect
{
    public override FormattableString? LockContentForUpdate(long id, string type) => null;

    public override FormattableString MatchingContentBodies(string pattern) => $"""
        SELECT c.id AS "Value" FROM contents AS c
        WHERE EXISTS (
            SELECT 1 FROM json_tree(c.body) AS field
            WHERE field.type = 'text' AND field.path LIKE '$.blocks%.attrs'
              AND field.key IN ('text', 'content', 'html', 'alt', 'caption', 'title', 'description', 'citation', 'source', 'label', 'summary')
              AND np_search_fold(field.atom) LIKE {pattern} ESCAPE '!'
        )
        """;
}
