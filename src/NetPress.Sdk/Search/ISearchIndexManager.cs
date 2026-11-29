using NetPress.Contents;

namespace NetPress.Search;

/// <summary>全文检索内置后台任务名常量。</summary>
public static class SearchJobs
{
    /// <summary>增量索引单篇内容。</summary>
    public const string Index = "search.index";

    /// <summary>从索引中移除单篇内容。</summary>
    public const string Delete = "search.delete";

    /// <summary>全量重建站点或指定类型的全文索引。</summary>
    public const string Rebuild = "search.rebuild";
}

/// <summary>增量索引任务负载。</summary>
public sealed class SearchIndexJobPayload
{
    /// <summary>内容 ID。</summary>
    public long ContentId { get; set; }

    /// <summary>可选预期并发版本号；仅用于日志与过期判断。</summary>
    public int? ExpectedVersion { get; set; }
}

/// <summary>增量删除索引任务负载。</summary>
public sealed class SearchDeleteJobPayload
{
    /// <summary>待移除的内容 ID。</summary>
    public long ContentId { get; set; }
}

/// <summary>全量重建索引任务负载。</summary>
public sealed class SearchRebuildJobPayload
{
    /// <summary>可选内容类型；为空时重建所有公开及可检索类型。</summary>
    public string? Type { get; set; }
}

/// <summary>全量索引重建结果。</summary>
/// <param name="Provider">执行重建的搜索提供者名称。</param>
/// <param name="Indexed">写入索引的文档数。</param>
/// <param name="Skipped">跳过（例如不可检索状态或被钩子排除）的文档数。</param>
/// <param name="Elapsed">总耗时。</param>
public sealed record SearchRebuildResult(string Provider, int Indexed, int Skipped, TimeSpan Elapsed);

/// <summary>全文索引状态快照。</summary>
/// <param name="Provider">当前生效的搜索提供者名称。</param>
/// <param name="Healthy">提供者健康状态。</param>
/// <param name="DocumentCount">当前索引文档数。</param>
/// <param name="Message">可选健康或状态说明。</param>
/// <param name="LastRebuiltAt">最近一次全量重建完成时间（UTC）。</param>
/// <param name="LastRebuildIndexed">最近一次全量重建写入的文档数。</param>
/// <param name="LastRebuildElapsedMs">最近一次全量重建耗时（毫秒）。</param>
public sealed record SearchIndexStatus(
    string Provider,
    bool Healthy,
    long? DocumentCount,
    string? Message,
    DateTimeOffset? LastRebuiltAt,
    int? LastRebuildIndexed,
    long? LastRebuildElapsedMs);

/// <summary>将内容组装为 <see cref="SearchDocument"/> 的构建器（含正文纯文本提取、术语与作者解析及 <see cref="SearchHooks.Document"/> 调用）。</summary>
public interface ISearchDocumentBuilder
{
    /// <summary>按内容 ID 加载并构建索引文档；内容不存在或不属于可索引状态时返回 <see langword="null"/>。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>索引文档或 <see langword="null"/>。</returns>
    Task<SearchDocument?> BuildByIdAsync(long contentId, CancellationToken cancellationToken = default);

    /// <summary>按内容 ID 批量加载并构建索引文档（一次预取内容、术语与作者，避免全量重建时的 N+1 查询）；不可索引或不存在的 ID 不包含在返回字典中。</summary>
    /// <param name="contentIds">内容 ID 集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>以内容 ID 为键的文档字典。</returns>
    Task<IReadOnlyDictionary<long, SearchDocument>> BuildBatchAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default);

    /// <summary>基于已有内容快照构建索引文档；不属于可索引状态时返回 <see langword="null"/>。</summary>
    /// <param name="content">内容快照。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>索引文档或 <see langword="null"/>。</returns>
    Task<SearchDocument?> BuildAsync(Content content, CancellationToken cancellationToken = default);
}

/// <summary>全文索引生命周期管理器：协调单条同步、后台入队、全量重建与状态诊断。</summary>
public interface ISearchIndexManager
{
    /// <summary>立即同步指定内容的索引（不可索引或被排除时自动从索引中删除）。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>若已写入索引返回 <see langword="true"/>，若已移除或跳过返回 <see langword="false"/>。</returns>
    Task<bool> IndexContentAsync(long contentId, CancellationToken cancellationToken = default);

    /// <summary>立即从当前搜索提供者中移除指定内容。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task DeleteContentAsync(long contentId, CancellationToken cancellationToken = default);

    /// <summary>按批次重建全文索引（<paramref name="type"/> 为空时先清空索引并全量重建）。</summary>
    /// <param name="type">可选内容类型过滤。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>重建统计结果。</returns>
    Task<SearchRebuildResult> RebuildAsync(string? type = null, CancellationToken cancellationToken = default);

    /// <summary>将单篇内容的增量索引任务入队（同内容自动去重合并）。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="expectedVersion">可选内容版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task EnqueueIndexAsync(long contentId, int? expectedVersion = null, CancellationToken cancellationToken = default);

    /// <summary>将单篇内容的索引移除任务入队。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task EnqueueDeleteAsync(long contentId, CancellationToken cancellationToken = default);

    /// <summary>将全量重建任务入队（同类型自动去重）。</summary>
    /// <param name="type">可选内容类型。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task EnqueueRebuildAsync(string? type = null, CancellationToken cancellationToken = default);

    /// <summary>同步或入队重索引关联了指定术语的内容（直接按关系表定位，不受前台查询钩子过滤影响）。</summary>
    /// <param name="termId">术语 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>受影响并触发同步或入队的内容篇数。</returns>
    Task<int> ReindexByTermAsync(long termId, CancellationToken cancellationToken = default);

    /// <summary>同步或入队重索引指定作者名下的内容（例如作者改名或删除用户转移作者后刷新索引）。</summary>
    /// <param name="authorId">作者用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>受影响并触发同步或入队的内容篇数。</returns>
    Task<int> ReindexByAuthorAsync(long authorId, CancellationToken cancellationToken = default);

    /// <summary>读取当前生效的搜索引擎健康状态与最近重建统计。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态快照。</returns>
    Task<SearchIndexStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}
