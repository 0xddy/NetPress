namespace NetPress.Data.MySql;

/// <summary>MySQL 的正文搜索、递归查询和行锁方言。</summary>
internal sealed class MySqlDialect : DatabaseDialect
{
    private readonly MySqlDateQueries _dates = new();

    public override FormattableString? LockContentForUpdate(long id, string type) => $"SELECT id AS \"Value\" FROM contents WHERE id = {id} AND type = {type} FOR UPDATE";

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
}
