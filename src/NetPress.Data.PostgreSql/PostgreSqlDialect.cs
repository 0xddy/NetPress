namespace NetPress.Data.PostgreSql;

/// <summary>PostgreSQL 的正文搜索、递归查询和行锁方言。</summary>
internal sealed class PostgreSqlDialect : DatabaseDialect
{
    public override FormattableString? LockContentForUpdate(long id, string type) => $"SELECT id AS \"Value\" FROM contents WHERE id = {id} AND type = {type} FOR NO KEY UPDATE";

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
}
