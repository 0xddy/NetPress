using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Diagnostics;
using NetPress.Search;

namespace NetPress.Data;

/// <summary>经过跨三库安全词元编码的单个检索词项。</summary>
/// <param name="EncodedTokens">有序编码词元列表（每项仅含字母数字且长度 ≥ 3）。</param>
/// <param name="IsPhrase">是否要求短语相邻匹配。</param>
/// <param name="IsExcluded">是否为排除词。</param>
public sealed record DatabaseFullTextTerm(IReadOnlyList<string> EncodedTokens, bool IsPhrase, bool IsExcluded);

/// <summary>提交给数据库原生倒排方言的结构化全文检索查询。</summary>
public sealed record DatabaseFullTextQuery
{
    /// <summary>已编码词项集合（至少包含一个正向词项）。</summary>
    public required IReadOnlyList<DatabaseFullTextTerm> Terms { get; init; }

    /// <summary>可选完整正向词元序列（至少 2 个词元时用于给完全同序短语命中提供相关性加权）。</summary>
    public IReadOnlyList<string> PhraseBoostTokens { get; init; } = [];

    /// <summary>含字面符号（如 <c>C++</c>、<c>100%</c>、<c>100_</c>）的正向词项对应的转义 LIKE 模式，用于在倒排召回后做精确符号二次核验。</summary>
    public IReadOnlyList<string> SymbolLikePatterns { get; init; } = [];

    /// <summary>限定内容类型；空集合不限。</summary>
    public IReadOnlyList<string> Types { get; init; } = [];

    /// <summary>限定状态集合。</summary>
    public IReadOnlyList<string> Statuses { get; init; } = [];

    /// <summary>已登录访客可见范围。</summary>
    public SearchVisibility? Visibility { get; init; }

    /// <summary>排除的内容 ID。</summary>
    public IReadOnlyList<long> ExcludeIds { get; init; } = [];

    /// <summary>限定作者 ID。</summary>
    public IReadOnlyList<long> AuthorIds { get; init; } = [];

    /// <summary>排除作者 ID。</summary>
    public IReadOnlyList<long> ExcludeAuthorIds { get; init; } = [];

    /// <summary>必须命中的术语分组（外层 AND，内层 OR）。</summary>
    public IReadOnlyList<IReadOnlyList<long>> RequiredTermGroups { get; init; } = [];

    /// <summary>必须排除的术语 ID。</summary>
    public IReadOnlyList<long> ExcludedTermIds { get; init; } = [];

    /// <summary>排除受密码保护内容。</summary>
    public bool ExcludeProtected { get; init; }

    /// <summary>置顶优先。</summary>
    public bool StickyFirst { get; init; }

    /// <summary>发布时间下界（含，UTC）。</summary>
    public DateTime? PublishedFromUtc { get; init; }

    /// <summary>发布时间上界（不含，UTC）。</summary>
    public DateTime? PublishedUntilUtc { get; init; }

    /// <summary>区域性过滤。</summary>
    public string? Locale { get; init; }

    /// <summary>排序方式。</summary>
    public SearchSortOrder Order { get; init; } = SearchSortOrder.Relevance;

    /// <summary>页码（从 1 开始）。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = 10;

    /// <summary>额外跳过条数。</summary>
    public int Offset { get; init; }

    /// <summary>是否读取 <c>plain_text</c> 列用于片段提取。</summary>
    public bool IncludePlainText { get; init; }
}

/// <summary>数据库原生全文索引返回的单条命中。</summary>
/// <param name="ContentId">内容 ID。</param>
/// <param name="Score">相关性得分。</param>
/// <param name="PlainText">可选纯文本预览。</param>
/// <param name="IsProtected">是否受密码保护。</param>
public sealed record DatabaseFullTextHit(long ContentId, double Score, string? PlainText, bool IsProtected);

/// <summary>数据库原生全文检索分页结果。</summary>
/// <param name="Hits">当前页有序命中。</param>
/// <param name="Total">扣减偏移后的总命中数。</param>
public sealed record DatabaseFullTextPage(IReadOnlyList<DatabaseFullTextHit> Hits, int Total);

/// <summary>数据库原生标题联想建议查询。</summary>
/// <param name="EncodedTokens">已编码查询词元列表。</param>
/// <param name="LastTokenSupportsPrefix">最后一个词元是否支持前缀通配（长度 ≥ 2 的非 CJK 词）。</param>
/// <param name="Types">限定公开类型。</param>
/// <param name="Limit">最多返回条数。</param>
public sealed record DatabaseFullTextSuggestQuery(
    IReadOnlyList<string> EncodedTokens,
    bool LastTokenSupportsPrefix,
    IReadOnlyList<string> Types,
    int Limit);

/// <summary>三库共用的参数化全文过滤 SQL 组装与执行辅助。</summary>
public static class DatabaseFullTextSql
{
    /// <summary>追加全库通用的参数化过滤子句（类型、状态/访客可见性、作者、术语、时间、排除项）。</summary>
    /// <param name="where">WHERE 条件缓冲（假定已有至少一条前置全文匹配条件）。</param>
    /// <param name="command">目标命令（所有值以绑定参数写入）。</param>
    /// <param name="query">全文查询条件。</param>
    /// <param name="falseLiteral">当前方言的布尔假字面量（PostgreSQL 为 <c>FALSE</c>，SQLite/MySQL 为 <c>0</c>）。</param>
    /// <param name="foldFunction">当前方言的小写折叠函数名（SQLite 为 <c>np_search_fold</c>，PostgreSQL 为 <c>lower</c>，MySQL 为 <c>LOWER</c>）。</param>
    /// <param name="paramIndex">自增参数序号。</param>
    public static void AppendCommonFilters(
        StringBuilder where,
        DbCommand command,
        DatabaseFullTextQuery query,
        string falseLiteral,
        string foldFunction,
        ref int paramIndex)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(query);

        if (query.Types.Count == 1)
        {
            where.Append(" AND d.type = ").Append(AddParam(command, ref paramIndex, query.Types[0]));
        }
        else if (query.Types.Count > 1)
        {
            where.Append(" AND d.type IN (");
            AppendParamList(where, command, query.Types, ref paramIndex);
            where.Append(')');
        }

        if (query.Visibility is { } visibility)
        {
            where.Append(" AND (d.status = 'published' OR (d.status = 'private' AND (");
            var hasBranch = false;
            if (visibility.PrivateTypes.Count > 0)
            {
                where.Append("d.type IN (");
                AppendParamList(where, command, visibility.PrivateTypes, ref paramIndex);
                where.Append(')');
                hasBranch = true;
            }

            if (visibility.PublicTypes.Count > 0)
            {
                if (hasBranch)
                {
                    where.Append(" OR ");
                }

                where.Append("(d.author_id = ").Append(AddParam(command, ref paramIndex, visibility.UserId))
                    .Append(" AND d.type IN (");
                AppendParamList(where, command, visibility.PublicTypes, ref paramIndex);
                where.Append("))");
                hasBranch = true;
            }

            if (!hasBranch)
            {
                where.Append("1 = 0");
            }

            where.Append(")))");
        }
        else if (query.Statuses.Count == 1)
        {
            where.Append(" AND d.status = ").Append(AddParam(command, ref paramIndex, query.Statuses[0]));
        }
        else if (query.Statuses.Count > 1)
        {
            where.Append(" AND d.status IN (");
            AppendParamList(where, command, query.Statuses, ref paramIndex);
            where.Append(')');
        }
        else
        {
            // 未指定可见范围且状态集为空时默认 fail-closed，仅匹配公开已发布内容。
            where.Append(" AND d.status = 'published'");
        }

        if (query.ExcludeProtected)
        {
            where.Append(" AND d.is_protected = ").Append(falseLiteral);
        }

        if (query.ExcludeIds.Count > 0)
        {
            where.Append(" AND d.content_id NOT IN (");
            AppendParamList(where, command, query.ExcludeIds, ref paramIndex);
            where.Append(')');
        }

        if (query.AuthorIds.Count == 1)
        {
            where.Append(" AND d.author_id = ").Append(AddParam(command, ref paramIndex, query.AuthorIds[0]));
        }
        else if (query.AuthorIds.Count > 1)
        {
            where.Append(" AND d.author_id IN (");
            AppendParamList(where, command, query.AuthorIds, ref paramIndex);
            where.Append(')');
        }

        if (query.ExcludeAuthorIds.Count > 0)
        {
            where.Append(" AND (d.author_id IS NULL OR d.author_id NOT IN (");
            AppendParamList(where, command, query.ExcludeAuthorIds, ref paramIndex);
            where.Append("))");
        }

        if (!string.IsNullOrWhiteSpace(query.Locale))
        {
            where.Append(" AND d.locale = ").Append(AddParam(command, ref paramIndex, query.Locale));
        }

        if (query.PublishedFromUtc is { } fromUtc)
        {
            where.Append(" AND COALESCE(d.published_at, d.updated_at) >= ").Append(AddParam(command, ref paramIndex, fromUtc));
        }

        if (query.PublishedUntilUtc is { } untilUtc)
        {
            where.Append(" AND COALESCE(d.published_at, d.updated_at) < ").Append(AddParam(command, ref paramIndex, untilUtc));
        }

        foreach (var group in query.RequiredTermGroups)
        {
            if (group.Count == 0)
            {
                where.Append(" AND 1 = 0");
                continue;
            }

            where.Append(" AND EXISTS (SELECT 1 FROM content_terms AS ct WHERE ct.content_id = d.content_id AND ct.term_id IN (");
            AppendParamList(where, command, group, ref paramIndex);
            where.Append("))");
        }

        if (query.ExcludedTermIds.Count > 0)
        {
            where.Append(" AND NOT EXISTS (SELECT 1 FROM content_terms AS ct WHERE ct.content_id = d.content_id AND ct.term_id IN (");
            AppendParamList(where, command, query.ExcludedTermIds, ref paramIndex);
            where.Append("))");
        }

        foreach (var pattern in query.SymbolLikePatterns)
        {
            var symParam = AddParam(command, ref paramIndex, pattern);
            where.Append(" AND (")
                .Append(foldFunction).Append("(d.title) LIKE ").Append(symParam).Append(" ESCAPE '!' OR (d.is_protected = ").Append(falseLiteral)
                .Append(" AND ").Append(foldFunction).Append("(d.plain_text) LIKE ").Append(symParam).Append(" ESCAPE '!'))");
        }
    }

    /// <summary>
    /// 构建跨三库一致的字段层级与短语命中加权表达式（仅在倒排索引已召回的候选集上计算），
    /// 保证“标题精确短语 &gt; 标题全词命中 &gt; 标题部分命中 &gt; 分类标签命中 &gt; 摘要短语/全词 &gt; 正文短语 &gt; 正文”，
    /// 避免小语料下 IDF 波动导致的跨字段排序倒挂。
    /// </summary>
    /// <param name="command">数据库命令。</param>
    /// <param name="query">全文查询描述。</param>
    /// <param name="padColumn">把编码词元列两端补空格的方言表达式。</param>
    /// <param name="paramIndex">参数序号计数器。</param>
    /// <returns>可嵌入 <c>SELECT</c>/<c>ORDER BY</c> 的数值表达式。</returns>
    public static string BuildFieldTierBoost(
        DbCommand command,
        DatabaseFullTextQuery query,
        Func<string, string> padColumn,
        ref int paramIndex)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(padColumn);

        var distinctTokens = new List<string>(12);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in query.Terms)
        {
            if (term.IsExcluded)
            {
                continue;
            }

            foreach (var token in term.EncodedTokens)
            {
                if (token.Length > 0 && seen.Add(token))
                {
                    distinctTokens.Add(token);
                    if (distinctTokens.Count >= 12)
                    {
                        break;
                    }
                }
            }

            if (distinctTokens.Count >= 12)
            {
                break;
            }
        }

        if (distinctTokens.Count == 0)
        {
            return "0.0";
        }

        var tokenParams = new string[distinctTokens.Count];
        for (var i = 0; i < distinctTokens.Count; i++)
        {
            var pattern = "% " + DatabaseDialect.EscapeLike(distinctTokens[i]) + " %";
            tokenParams[i] = AddParam(command, ref paramIndex, pattern);
        }

        string? phraseParam = null;
        if (query.PhraseBoostTokens.Count >= 2)
        {
            var phrasePattern = "% " + DatabaseDialect.EscapeLike(string.Join(' ', query.PhraseBoostTokens)) + " %";
            phraseParam = AddParam(command, ref paramIndex, phrasePattern);
        }

        var titlePad = padColumn("d.title_tokens");
        var termsPad = padColumn("d.terms_tokens");
        var excerptPad = padColumn("d.excerpt_tokens");
        var bodyPad = padColumn("d.body_tokens");

        var titleAll = JoinLikes(titlePad, tokenParams, " AND ");
        var termsAll = JoinLikes(termsPad, tokenParams, " AND ");
        var excerptAll = JoinLikes(excerptPad, tokenParams, " AND ");

        var expr = new StringBuilder("(CASE ");
        if (phraseParam is not null)
        {
            expr.Append("WHEN ").Append(titlePad).Append(" LIKE ").Append(phraseParam).Append(" ESCAPE '!' THEN 1000.0 ");
        }

        expr.Append("WHEN ").Append(titleAll).Append(" THEN 600.0 ");
        if (tokenParams.Length > 1)
        {
            var titleAny = JoinLikes(titlePad, tokenParams, " OR ");
            expr.Append("WHEN ").Append(titleAny).Append(" THEN 350.0 ");
        }

        expr.Append("WHEN ").Append(termsAll).Append(" THEN 200.0 ");
        if (phraseParam is not null)
        {
            expr.Append("WHEN ").Append(excerptPad).Append(" LIKE ").Append(phraseParam).Append(" ESCAPE '!' THEN 120.0 ");
        }

        expr.Append("WHEN ").Append(excerptAll).Append(" THEN 80.0 ");
        if (phraseParam is not null)
        {
            expr.Append("WHEN ").Append(bodyPad).Append(" LIKE ").Append(phraseParam).Append(" ESCAPE '!' THEN 20.0 ");
        }

        expr.Append("ELSE 0.0 END)");
        return expr.ToString();
    }

    private static string JoinLikes(string paddedColumn, string[] tokenParams, string logicalOperator)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < tokenParams.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(logicalOperator);
            }

            sb.Append(paddedColumn).Append(" LIKE ").Append(tokenParams[i]).Append(" ESCAPE '!'");
        }

        return sb.ToString();
    }

    /// <summary>构建全库一致的 ORDER BY 子句。</summary>
    public static string BuildOrderBy(SearchSortOrder order, bool stickyFirst, string scoreExpression)
    {
        var prefix = stickyFirst ? "d.sticky DESC, " : "";
        return order switch
        {
            SearchSortOrder.PublishedDescending => $"{prefix}COALESCE(d.published_at, d.updated_at) DESC, d.content_id DESC",
            SearchSortOrder.PublishedAscending => $"{prefix}COALESCE(d.published_at, d.updated_at) ASC, d.content_id ASC",
            SearchSortOrder.UpdatedDescending => $"{prefix}d.updated_at DESC, d.content_id DESC",
            SearchSortOrder.UpdatedAscending => $"{prefix}d.updated_at ASC, d.content_id ASC",
            _ => $"{prefix}{scoreExpression} DESC, COALESCE(d.published_at, d.updated_at) DESC, d.content_id DESC",
        };
    }

    /// <summary>向命令添加绑定参数并返回参数占位名。</summary>
    public static string AddParam<T>(DbCommand command, ref int index, T value)
    {
        var name = "@p" + index.ToString(CultureInfo.InvariantCulture);
        index++;
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value is null ? DBNull.Value : value;
        command.Parameters.Add(parameter);
        return name;
    }

    /// <summary>将只读列表追加为逗号分隔的绑定参数。</summary>
    public static void AppendParamList<T>(StringBuilder sql, DbCommand command, IReadOnlyList<T> values, ref int index)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                sql.Append(", ");
            }

            sql.Append(AddParam(command, ref index, values[i]));
        }
    }

    /// <summary>在既有事务或独立连接上下文中执行只读查询并自动维持连接状态。</summary>
    public static async Task<T> ExecuteWithConnectionAsync<T>(
        NetPressDbContext database,
        Func<DbCommand, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(action);

        var connection = database.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await database.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            if (database.Database.CurrentTransaction is { } tx)
            {
                command.Transaction = tx.GetDbTransaction();
            }

            return await action(command, cancellationToken);
        }
        finally
        {
            if (shouldClose)
            {
                await database.Database.CloseConnectionAsync();
            }
        }
    }

    /// <summary>执行统一的两段式分页全文查询（先计数、再取当前页命中）。</summary>
    public static async Task<DatabaseFullTextPage> ExecutePagedQueryAsync(
        DbCommand command,
        string fromClause,
        string whereClause,
        string scoreExpression,
        DatabaseFullTextQuery query,
        CancellationToken cancellationToken)
    {
        var page = Math.Max(query.Page, 1);
        var size = Math.Max(query.PageSize, 1);
        var offset = Math.Max(query.Offset, 0);

        command.CommandText = $"SELECT COUNT(*) FROM {fromClause} WHERE {whereClause}";
        var rawTotal = Convert.ToInt32(await command.ExecuteObservedScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        var total = Math.Max(rawTotal - offset, 0);
        var skip = (long)(page - 1) * size + offset;
        if (skip >= rawTotal)
        {
            return new DatabaseFullTextPage([], total);
        }

        var orderBy = BuildOrderBy(query.Order, query.StickyFirst, scoreExpression);
        var plainColumn = query.IncludePlainText ? ", d.plain_text" : "";
        var limitParam = command.CreateParameter();
        limitParam.ParameterName = "@np_limit";
        limitParam.Value = size;
        command.Parameters.Add(limitParam);

        var offsetParam = command.CreateParameter();
        offsetParam.ParameterName = "@np_offset";
        offsetParam.Value = (int)Math.Min(skip, int.MaxValue);
        command.Parameters.Add(offsetParam);

        command.CommandText = $"""
            SELECT d.content_id, {scoreExpression} AS score, d.is_protected{plainColumn}
            FROM {fromClause}
            WHERE {whereClause}
            ORDER BY {orderBy}
            LIMIT @np_limit OFFSET @np_offset
            """;

        var hits = new List<DatabaseFullTextHit>(size);
        await using var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            var score = reader.IsDBNull(1) ? 0d : Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture);
            var isProtected = !reader.IsDBNull(2) && Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
            var plain = query.IncludePlainText && !reader.IsDBNull(3) ? reader.GetString(3) : null;
            hits.Add(new DatabaseFullTextHit(id, score, isProtected ? null : plain, isProtected));
        }

        return new DatabaseFullTextPage(hits, total);
    }

    /// <summary>从结果读取联想建议。</summary>
    public static async Task<IReadOnlyList<SearchSuggestion>> ReadSuggestionsAsync(DbCommand command, int limit, CancellationToken cancellationToken)
    {
        var items = new List<SearchSuggestion>(limit);
        await using var reader = await command.ExecuteObservedReaderAsync(cancellationToken: cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new SearchSuggestion(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3)));
        }

        return items;
    }
}
