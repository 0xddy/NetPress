using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Search;

namespace NetPress.Data;

/// <summary>提供者的查询方言：业务层使用统一语义，具体 SQL 随上下文选项绑定。</summary>
public abstract class DatabaseDialect
{
    /// <summary>三种数据库都可直接使用的 LIKE 转义字符。</summary>
    public const string LikeEscape = "!";

    /// <summary>把输入作为 LIKE 的字面量部分，保留百分号、下划线和转义字符。</summary>
    public static string EscapeLike(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Replace("!", "!!", StringComparison.Ordinal).Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal);
    }

    /// <summary>把若干 LIKE 条件展开为参数化 OR，避免提供者对内联值表语法的差异。</summary>
    public static IQueryable<T> WhereAnyLike<T>(IQueryable<T> source, Expression<Func<T, string>> selector, IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(patterns);
        Expression condition = Expression.Constant(false);
        foreach (var pattern in patterns)
        {
            Expression<Func<string, bool>> match = value => EF.Functions.Like(value, pattern, LikeEscape);
            var body = ReplacingExpressionVisitor.Replace(match.Parameters[0], selector.Body, match.Body);
            condition = Expression.OrElse(condition, body);
        }
        return source.Where(Expression.Lambda<Func<T, bool>>(condition, selector.Parameters));
    }

    /// <summary>由数据库提供者绑定方言；包装提供者转发 Configure 时也会保留配置。</summary>
    public static void Configure(DbContextOptionsBuilder options, DatabaseDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dialect);
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new DialectOptions(dialect));
    }

    internal static DatabaseDialect FromOptions(DbContextOptions options) =>
        options.FindExtension<DialectOptions>()?.Dialect ?? throw new InvalidOperationException("请通过 NetPress 数据库提供者配置上下文及查询方言。");

    /// <summary>搜索区块正文中的可搜索字符串属性；返回带参数的查询。</summary>
    public abstract FormattableString MatchingContentBodies(string pattern);

    /// <summary>在原生倒排索引上执行分页全文检索。</summary>
    /// <param name="database">当前数据库上下文。</param>
    /// <param name="query">结构化全文查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分页命中结果。</returns>
    public abstract Task<DatabaseFullTextPage> QueryFullTextAsync(NetPressDbContext database, DatabaseFullTextQuery query, CancellationToken cancellationToken);

    /// <summary>在原生倒排索引上执行标题联想建议。</summary>
    /// <param name="database">当前数据库上下文。</param>
    /// <param name="query">建议查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>建议列表。</returns>
    public abstract Task<IReadOnlyList<SearchSuggestion>> SuggestFullTextAsync(NetPressDbContext database, DatabaseFullTextSuggestQuery query, CancellationToken cancellationToken);

    /// <summary>生成内容行锁查询；返回 null 表示事务本身已取得所需写锁。</summary>
    public abstract FormattableString? LockContentForUpdate(long id, string type);

    /// <summary>生成术语行锁查询并返回最新版本号；返回 null 表示事务本身已取得所需写锁。</summary>
    public abstract FormattableString? LockTermForUpdate(long id, string taxonomy);

    /// <summary>统一递归 SQL 的物化提示、整数类型和递归预算占位符。</summary>
    public virtual string PrepareRecursiveQuery(string sql, int? limitParameterIndex = null) =>
        sql.Replace("RECURSION_LIMIT", "", StringComparison.Ordinal);

    /// <summary>在数据库中投影站点本地日期，调用方继续完成分桶与聚合。</summary>
    public virtual Task<IQueryable<int>> LocalDatesAsync(NetPressDbContext database, IQueryable<IContentRow> rows, string timeZone, CancellationToken cancellationToken) =>
        Task.FromResult(rows.Select(row => ContentDateFunctions.LocalDate(row.PublishedAt ?? row.CreatedAt, timeZone)));

    /// <summary>以正整数日期键分桶；先去余数，保证 MySQL 的小数除法与另外两库的整数除法一致。</summary>
    public static IQueryable<int> DateBuckets(IQueryable<int> dates, int divisor)
    {
        ArgumentNullException.ThrowIfNull(dates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(divisor);
        return dates.Select(date => (date - date % divisor) / divisor);
    }

    private sealed class DialectOptions(DatabaseDialect dialect) : IDbContextOptionsExtension
    {
        internal DatabaseDialect Dialect { get; } = dialect;
        public DbContextOptionsExtensionInfo Info => new ExtensionInfo(this);
        public void ApplyServices(IServiceCollection services) { }
        public void Validate(IDbContextOptions options) { }

        // 方言从当前上下文的选项读取，不往 EF 服务容器注册状态，也不影响其缓存键。
        private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
        {
            public override bool IsDatabaseProvider => false;
            public override string LogFragment => "";
            public override int GetServiceProviderHashCode() => 0;
            public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;
            public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) => debugInfo["NetPress:Dialect"] = "1";
        }
    }
}
