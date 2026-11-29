using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Search;

namespace NetPress.Contents.Search;

/// <summary>Shell 级全文索引运行态快照（记录最近一次全量重建与本地索引初始化状态，避免写设置表扰动公开页面缓存代数）。</summary>
internal sealed class SearchIndexRuntimeState
{
    private readonly Lock _gate = new();
    private DateTimeOffset? _lastRebuiltAt;
    private int? _lastRebuildIndexed;
    private long? _lastRebuildElapsedMs;
    private bool _localIndexInitialized;

    public bool IsLocalIndexInitialized
    {
        get
        {
            lock (_gate)
            {
                return _localIndexInitialized;
            }
        }
    }

    public void MarkLocalIndexInitialized()
    {
        lock (_gate)
        {
            _localIndexInitialized = true;
        }
    }

    public void RecordRebuild(DateTimeOffset completedAt, int indexed, TimeSpan elapsed, bool isLocalDatabase)
    {
        lock (_gate)
        {
            _lastRebuiltAt = completedAt;
            _lastRebuildIndexed = indexed;
            _lastRebuildElapsedMs = (long)Math.Round(elapsed.TotalMilliseconds);
            if (isLocalDatabase)
            {
                _localIndexInitialized = true;
            }
        }
    }

    public (DateTimeOffset? At, int? Indexed, long? ElapsedMs) Snapshot()
    {
        lock (_gate)
        {
            return (_lastRebuiltAt, _lastRebuildIndexed, _lastRebuildElapsedMs);
        }
    }
}

/// <summary><see cref="ISearchIndexManager"/> 的核心实现：负责单篇增量同步、批量重建、任务入队与健康快照。</summary>
public sealed partial class SearchIndexManager(
    NetPressDbContext db,
    IContentTypeRegistry types,
    ISearchDocumentBuilder builder,
    ISearchProvider provider,
    IObjectCache cache,
    TimeProvider timeProvider,
    ILogger<SearchIndexManager> logger,
    IJobQueue? jobs = null) : ISearchIndexManager
{
    private const int BatchSize = 200;

    internal SearchIndexRuntimeState? RuntimeState { get; set; }

    /// <inheritdoc />
    public async Task<bool> IndexContentAsync(long contentId, CancellationToken cancellationToken = default)
    {
        if (contentId <= 0)
        {
            return false;
        }

        var document = await builder.BuildByIdAsync(contentId, cancellationToken);
        if (document is null || document.Excluded)
        {
            await provider.DeleteAsync([contentId], cancellationToken);
            cache.RemoveByTag(CacheTags.Contents);
            return false;
        }

        await provider.IndexAsync([document], cancellationToken);
        cache.RemoveByTag(CacheTags.Contents);
        return true;
    }

    /// <inheritdoc />
    public async Task DeleteContentAsync(long contentId, CancellationToken cancellationToken = default)
    {
        if (contentId <= 0)
        {
            return;
        }

        await provider.DeleteAsync([contentId], cancellationToken);
        cache.RemoveByTag(CacheTags.Contents);
    }

    /// <inheritdoc />
    public async Task<SearchRebuildResult> RebuildAsync(string? type = null, CancellationToken cancellationToken = default)
    {
        var started = timeProvider.GetTimestamp();
        var isFullRebuild = string.IsNullOrWhiteSpace(type);
        string[] targetTypes;
        if (!isFullRebuild)
        {
            var definition = types.Find(type!) ?? throw new ContentException($"内容类型 {type} 没有注册");
            targetTypes = definition.IsPublic ? [definition.Name] : [];
        }
        else
        {
            targetTypes = types.All.Where(static t => t.IsPublic).Select(static t => t.Name).ToArray();
        }

        var indexed = 0;
        var skipped = 0;

        ISearchStagingSession? stagingSession = null;
        if (isFullRebuild)
        {
            if (provider is ISearchStagingProvider stagingProvider)
            {
                stagingSession = await stagingProvider.BeginRebuildAsync(cancellationToken);
            }
            else
            {
                await provider.ClearAsync(cancellationToken);
            }
        }

        try
        {
            if (targetTypes.Length > 0)
            {
                var lastId = 0L;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var batchItems = await db.Contents.AsNoTracking()
                        .Where(c => c.Id > lastId && targetTypes.Contains(c.Type))
                        .OrderBy(static c => c.Id)
                        .Take(BatchSize)
                        .Select(static c => new { c.Id, c.Status })
                        .ToListAsync(cancellationToken);
                    if (batchItems.Count == 0)
                    {
                        break;
                    }

                    var indexableIds = new List<long>(batchItems.Count);
                    var toDelete = new List<long>();
                    foreach (var item in batchItems)
                    {
                        if (SearchDocumentBuilder.IsIndexableStatus(item.Status))
                        {
                            indexableIds.Add(item.Id);
                        }
                        else
                        {
                            skipped++;
                            if (!isFullRebuild)
                            {
                                toDelete.Add(item.Id);
                            }
                        }
                    }

                    var toIndex = new List<SearchDocument>(indexableIds.Count);
                    if (indexableIds.Count > 0)
                    {
                        var built = await builder.BuildBatchAsync(indexableIds, cancellationToken);
                        foreach (var id in indexableIds)
                        {
                            if (built.TryGetValue(id, out var doc) && !doc.Excluded)
                            {
                                toIndex.Add(doc);
                            }
                            else
                            {
                                skipped++;
                                if (!isFullRebuild)
                                {
                                    toDelete.Add(id);
                                }
                            }
                        }
                    }

                    if (toIndex.Count > 0)
                    {
                        if (stagingSession is not null)
                        {
                            await stagingSession.IndexAsync(toIndex, cancellationToken);
                        }
                        else
                        {
                            await provider.IndexAsync(toIndex, cancellationToken);
                        }

                        indexed += toIndex.Count;
                    }

                    if (toDelete.Count > 0)
                    {
                        await provider.DeleteAsync(toDelete, cancellationToken);
                    }

                    lastId = batchItems[^1].Id;
                }
            }

            if (stagingSession is not null)
            {
                await stagingSession.CommitAsync(cancellationToken);
            }
        }
        finally
        {
            if (stagingSession is not null)
            {
                await stagingSession.DisposeAsync();
            }
        }

        var elapsed = timeProvider.GetElapsedTime(started);
        var elapsedMs = (long)Math.Round(elapsed.TotalMilliseconds);
        var isLocal = provider is IHostSearchProvider || string.Equals(provider.Name, DatabaseSearchProvider.ProviderName, StringComparison.Ordinal);
        RuntimeState?.RecordRebuild(timeProvider.GetUtcNow(), indexed, elapsed, isLocal);
        cache.RemoveByTag(CacheTags.Contents);
        Log.Rebuilt(logger, provider.Name, indexed, skipped, elapsedMs);
        return new SearchRebuildResult(provider.Name, indexed, skipped, elapsed);
    }

    /// <inheritdoc />
    public async Task EnqueueIndexAsync(long contentId, int? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        if (jobs is null || contentId <= 0)
        {
            return;
        }

        // 统一幂等同步键：若主键任务正在 Running，追加单槽位 :next 后继任务确保执行期内的最新保存绝不丢失。
        var primaryKey = $"search:doc:{contentId}";
        var isRunning = await db.Jobs.AsNoTracking()
            .AnyAsync(j => j.UniqueKey == primaryKey && j.Status == JobStatus.Running, cancellationToken);
        var key = isRunning ? $"{primaryKey}:next" : primaryKey;

        await jobs.EnqueueAsync(
            SearchJobs.Index,
            new SearchIndexJobPayload { ContentId = contentId, ExpectedVersion = expectedVersion },
            new JobEnqueueOptions { UniqueKey = key },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task EnqueueDeleteAsync(long contentId, CancellationToken cancellationToken = default) =>
        // 删除与索引收敛为同一个按主库最新状态同步的幂等任务，彻底避免“发布→撤回→再发布”被独立删除键乱序误删。
        EnqueueIndexAsync(contentId, expectedVersion: null, cancellationToken);

    /// <inheritdoc />
    public Task EnqueueRebuildAsync(string? type = null, CancellationToken cancellationToken = default)
    {
        if (jobs is null)
        {
            return Task.CompletedTask;
        }

        var key = string.IsNullOrWhiteSpace(type) ? "search:rebuild:all" : $"search:rebuild:{type.Trim()}";
        return jobs.EnqueueAsync(
            SearchJobs.Rebuild,
            new SearchRebuildJobPayload { Type = string.IsNullOrWhiteSpace(type) ? null : type.Trim() },
            new JobEnqueueOptions { UniqueKey = key },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> ReindexByTermAsync(long termId, CancellationToken cancellationToken = default)
    {
        if (termId <= 0)
        {
            return Task.FromResult(0);
        }

        return ReindexByIdQueryAsync(
            db.ContentTerms.AsNoTracking()
                .Where(ct => ct.TermId == termId)
                .Join(
                    db.Contents.AsNoTracking().Where(static c => c.Status == ContentStatus.Published || c.Status == ContentStatus.Private),
                    static ct => ct.ContentId,
                    static c => c.Id,
                    static (_, c) => c.Id),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> ReindexByAuthorAsync(long authorId, CancellationToken cancellationToken = default)
    {
        if (authorId <= 0)
        {
            return Task.FromResult(0);
        }

        return ReindexByIdQueryAsync(
            db.Contents.AsNoTracking()
                .Where(c => c.AuthorId == authorId && (c.Status == ContentStatus.Published || c.Status == ContentStatus.Private))
                .Select(static c => c.Id),
            cancellationToken);
    }

    private async Task<int> ReindexByIdQueryAsync(IQueryable<long> idQuery, CancellationToken cancellationToken)
    {
        var totalAffected = 0;
        var lastId = 0L;
        var transactional = provider.Capabilities.SupportsTransactionalIndexing;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchIds = await idQuery
                .Where(id => id > lastId)
                .Distinct()
                .OrderBy(static id => id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batchIds.Count == 0)
            {
                break;
            }

            if (transactional)
            {
                var built = await builder.BuildBatchAsync(batchIds, cancellationToken);
                var toIndex = new List<SearchDocument>(batchIds.Count);
                var toDelete = new List<long>();
                foreach (var id in batchIds)
                {
                    if (built.TryGetValue(id, out var doc) && !doc.Excluded)
                    {
                        toIndex.Add(doc);
                    }
                    else
                    {
                        toDelete.Add(id);
                    }
                }

                if (toIndex.Count > 0)
                {
                    await provider.IndexAsync(toIndex, cancellationToken);
                }

                if (toDelete.Count > 0)
                {
                    await provider.DeleteAsync(toDelete, cancellationToken);
                }
            }
            else
            {
                foreach (var id in batchIds)
                {
                    await EnqueueIndexAsync(id, expectedVersion: null, cancellationToken);
                }
            }

            totalAffected += batchIds.Count;
            lastId = batchIds[^1];
        }

        if (totalAffected > 0 && transactional)
        {
            cache.RemoveByTag(CacheTags.Contents);
        }

        return totalAffected;
    }

    /// <inheritdoc />
    public async Task<SearchIndexStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        SearchProviderHealth health;
        try
        {
            health = await provider.CheckHealthAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.HealthCheckFailed(logger, provider.Name, ex);
            health = new SearchProviderHealth(provider.Name, Healthy: false, DocumentCount: null, Message: ex.Message);
        }

        var snapshot = RuntimeState?.Snapshot() ?? default;
        return new SearchIndexStatus(
            health.Provider,
            health.Healthy,
            health.DocumentCount,
            health.Message,
            snapshot.At,
            snapshot.Indexed,
            snapshot.ElapsedMs);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1520, Level = LogLevel.Information, Message = "全文索引重建完成（提供者={Provider}，已索引={Indexed}，跳过={Skipped}，耗时={ElapsedMs}ms）。")]
        public static partial void Rebuilt(ILogger logger, string provider, int indexed, int skipped, long elapsedMs);

        [LoggerMessage(EventId = 1521, Level = LogLevel.Warning, Message = "搜索引擎健康检查失败（提供者={Provider}）。")]
        public static partial void HealthCheckFailed(ILogger logger, string provider, Exception exception);
    }
}
