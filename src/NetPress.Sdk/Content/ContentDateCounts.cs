namespace NetPress.Contents;

/// <summary>按站点本地日期聚合的粒度。</summary>
public enum ContentDateUnit
{
    /// <summary>每年一个桶。</summary>
    Year,
    /// <summary>每月一个桶。</summary>
    Month,
    /// <summary>每天一个桶。</summary>
    Day,
}

/// <summary>非空的本地日期桶，不包含正文或实体快照。</summary>
/// <param name="Date">桶起始日期；年桶为一月一日，月桶为当月一日。</param>
/// <param name="Count">桶中匹配内容的数量。</param>
public sealed record ContentDateCount(DateOnly Date, int Count);

/// <summary>内容存储可选的日期聚合能力，保留身份权限、表达式钩子与缓存隔离。</summary>
public interface IContentDateStore : IContentStore
{
    /// <summary>在数据库按站点时区分组，返回按日期降序的所有非空桶；仅使用查询过滤条件，忽略排序、偏移和分页。</summary>
    /// <param name="query">过滤意图；日期使用发布时间，缺失时回退创建时间。</param>
    /// <param name="unit">年、月或日。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>仅含日期和数量的桶；NoCache 与完整内容查询一致。</returns>
    /// <exception cref="ArgumentOutOfRangeException">聚合粒度不是年、月或日。</exception>
    Task<IReadOnlyList<ContentDateCount>> QueryDateCountsAsync(ContentQuery query, ContentDateUnit unit, CancellationToken cancellationToken = default);
}
