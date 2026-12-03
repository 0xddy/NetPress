using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Search;

namespace NetPress.Jobs;

/// <summary>每分钟：把状态为定时、发布时间已到的内容发布（走 <see cref="IContentStore"/>，触发发布钩子）。</summary>
public sealed class PublishScheduledJob : IJob
{
    private readonly IContentStore _contents;
    private readonly TimeProvider _time;
    private readonly ILogger<PublishScheduledJob> _logger;

    /// <summary>创建任务。</summary>
    /// <param name="contents">内容存储。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public PublishScheduledJob(IContentStore contents, TimeProvider timeProvider, ILogger<PublishScheduledJob> logger)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _contents = contents;
        _time = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var now = _time.GetUtcNow();
        var published = 0;
        ContentCursor? cursor = null;
        while (true)
        {
            var due = await _contents.QueryAsync(new ContentQuery { Statuses = [ContentStatus.Scheduled], PublishedBefore = now, PublishedAfterCursor = cursor, PageSize = 100, Order = ContentOrder.PublishedAscending, NoCache = true }, context.CancellationToken);
            if (due.Items.Count == 0)
            {
                break;
            }

            // 本轮按查询时的位置推进：被钩子否决的内容留到下次任务重试，不能挡住后面的内容。
            var last = due.Items[^1];
            cursor = new ContentCursor(last.PublishedAt ?? last.CreatedAt, last.Id);
            foreach (var content in due.Items)
            {
                var result = await _contents.SaveAsync(content.ToDraft() with { Status = ContentStatus.Published }, context.CancellationToken);
                if (result.Vetoed)
                {
                    JobLog.PublishVetoed(_logger, content.Id, string.Join("；", result.Messages));
                }
                else
                {
                    published++;
                }
            }

            if (due.Items.Count < 100)
            {
                break;
            }
        }

        if (published > 0)
        {
            JobLog.Published(_logger, published);
        }
    }
}

/// <summary>每天：彻底删除在回收站里放了超过保留期的内容。</summary>
public sealed class CleanupTrashJob : IJob
{
    private readonly IContentStore _contents;
    private readonly JobsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<CleanupTrashJob> _logger;

    /// <summary>创建任务。</summary>
    /// <param name="contents">内容存储。</param>
    /// <param name="options">选项（保留期）。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public CleanupTrashJob(IContentStore contents, JobsOptions options, TimeProvider timeProvider, ILogger<CleanupTrashJob> logger)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _contents = contents;
        _options = options;
        _time = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = _time.GetUtcNow() - _options.TrashRetention;
        var deleted = 0;
        while (true)
        {
            var stale = await _contents.QueryAsync(new ContentQuery { Statuses = [ContentStatus.Trashed], UpdatedBefore = cutoff, PageSize = 100, NoCache = true }, context.CancellationToken);
            if (stale.Items.Count == 0)
            {
                break;
            }

            var progressed = false;
            foreach (var content in stale.Items)
            {
                try
                {
                    var removed = _contents is IVersionedContentDeletion versioned
                        ? await versioned.DeleteVersionAsync(content.Id, content.Version, context.CancellationToken)
                        : await _contents.DeleteAsync(content.Id, context.CancellationToken);
                    if (removed)
                    {
                        deleted++;
                        progressed = true;
                    }
                }
                catch (ContentConflictException)
                {
                    // 查询后文章已被恢复或编辑，版本不再匹配；跳过以免误删。
                }
            }

            if (stale.Items.Count < 100 || !progressed)
            {
                break;
            }
        }

        if (deleted > 0)
        {
            JobLog.TrashCleaned(_logger, deleted);
        }
    }
}

/// <summary>按需：回填某个内容类型的字段索引。</summary>
public sealed class ReindexFieldsHandler : IJobHandler<ReindexFields>
{
    private readonly IContentIndexer _indexer;
    private readonly ILogger<ReindexFieldsHandler> _logger;

    /// <summary>创建处理器。</summary>
    /// <param name="indexer">索引回填。</param>
    /// <param name="logger">日志。</param>
    public ReindexFieldsHandler(IContentIndexer indexer, ILogger<ReindexFieldsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(indexer);
        ArgumentNullException.ThrowIfNull(logger);
        _indexer = indexer;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task HandleAsync(ReindexFields payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        var count = await _indexer.ReindexAsync(payload.Type, context.CancellationToken);
        JobLog.Reindexed(_logger, payload.Type, count);
    }
}

/// <summary>按需：回填某个分类法的术语字段索引。</summary>
public sealed class ReindexTermFieldsHandler : IJobHandler<ReindexTermFields>
{
    private readonly NetPress.Contents.Taxonomies.ITermIndexer _indexer;
    private readonly ILogger<ReindexTermFieldsHandler> _logger;

    /// <summary>创建处理器。</summary>
    /// <param name="indexer">术语索引回填。</param>
    /// <param name="logger">日志。</param>
    public ReindexTermFieldsHandler(NetPress.Contents.Taxonomies.ITermIndexer indexer, ILogger<ReindexTermFieldsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(indexer);
        ArgumentNullException.ThrowIfNull(logger);
        _indexer = indexer;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task HandleAsync(ReindexTermFields payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        var count = await _indexer.ReindexAsync(payload.Taxonomy, context.CancellationToken);
        JobLog.TermReindexed(_logger, payload.Taxonomy, count);
    }
}

/// <summary>每天：分批清理超过保留期的已完成（7 天）与死信（30 天）任务历史记录。</summary>
public sealed class PruneJobsJob : IJob
{
    private const int BatchSize = 500;
    private const int MaxBatches = 20;

    private readonly NetPressDbContext _db;
    private readonly TimeProvider _time;
    private readonly ILogger<PruneJobsJob> _logger;

    /// <summary>创建任务。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public PruneJobsJob(NetPressDbContext db, TimeProvider timeProvider, ILogger<PruneJobsJob> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _time = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var now = _time.GetUtcNow().UtcDateTime;
        var succeededCutoff = now - TimeSpan.FromDays(7);
        var deadCutoff = now - TimeSpan.FromDays(30);
        var deleted = 0;

        for (var i = 0; i < MaxBatches; i++)
        {
            var ids = await _db.Jobs.AsNoTracking()
                .Where(j =>
                    (j.Status == JobStatus.Succeeded && (j.CompletedAt ?? j.RunAt) < succeededCutoff) ||
                    (j.Status == JobStatus.Dead && (j.CompletedAt ?? j.RunAt) < deadCutoff))
                .OrderBy(static j => j.Id)
                .Take(BatchSize)
                .Select(static j => j.Id)
                .ToListAsync(context.CancellationToken);
            if (ids.Count == 0)
            {
                break;
            }

            deleted += await _db.Jobs
                .Where(j => ids.Contains(j.Id) && (
                    (j.Status == JobStatus.Succeeded && (j.CompletedAt ?? j.RunAt) < succeededCutoff) ||
                    (j.Status == JobStatus.Dead && (j.CompletedAt ?? j.RunAt) < deadCutoff)))
                .ExecuteDeleteAsync(context.CancellationToken);
            if (ids.Count < BatchSize)
            {
                break;
            }
        }

        if (deleted > 0)
        {
            JobLog.JobsPruned(_logger, deleted);
        }
    }
}

/// <summary>后台任务：增量索引单篇内容到当前生效的全文搜索引擎。</summary>
public sealed class SearchIndexJobHandler(ISearchIndexManager manager) : IJobHandler<SearchIndexJobPayload>
{
    /// <inheritdoc />
    public Task HandleAsync(SearchIndexJobPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        return manager.IndexContentAsync(payload.ContentId, context.CancellationToken);
    }
}

/// <summary>后台任务：从当前生效的全文搜索引擎移除单篇内容（按主库最新状态核对，避免历史遗留删除任务误删已重新发布的内容）。</summary>
public sealed class SearchDeleteJobHandler(ISearchIndexManager manager) : IJobHandler<SearchDeleteJobPayload>
{
    /// <inheritdoc />
    public Task HandleAsync(SearchDeleteJobPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        return manager.IndexContentAsync(payload.ContentId, context.CancellationToken);
    }
}

/// <summary>后台任务：全量重建站点或指定类型的全文索引。</summary>
public sealed class SearchRebuildJobHandler(ISearchIndexManager manager) : IJobHandler<SearchRebuildJobPayload>
{
    /// <inheritdoc />
    public Task HandleAsync(SearchRebuildJobPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        return manager.RebuildAsync(payload.Type, context.CancellationToken);
    }
}
