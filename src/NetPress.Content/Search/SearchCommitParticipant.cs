using Microsoft.Extensions.Logging;
using NetPress.Search;

namespace NetPress.Contents.Search;

/// <summary>
/// 内容事务提交参与者：
/// 对支持同事务同步写入的提供者（如内置三库倒排引擎）在事务提交前即时更新索引，失败时自动退回异步任务不阻断保存；
/// 对外部网络引擎（如 Meilisearch）绝不在数据库事务中发起网络请求，而是在同一事务内写入去重后台任务。
/// </summary>
public sealed partial class SearchCommitParticipant(
    ISearchProvider provider,
    IHostSearchProvider hostProvider,
    ISearchDocumentBuilder builder,
    ISearchIndexManager manager,
    ILogger<SearchCommitParticipant> logger) : IContentCommitParticipant
{
    /// <inheritdoc />
    public async ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var content = change.Content;

        // 仅当当前生效提供者就是本地可事务引擎时才执行同事务写，并固定调用 hostProvider 杜绝配置并发切换把 HTTP 带进数据库事务。
        var transactionalTarget = ResolveTransactionalTarget();
        if (transactionalTarget is null)
        {
            if (SearchDocumentBuilder.IsIndexableStatus(content.Status)
                || (change.Before is not null && SearchDocumentBuilder.IsIndexableStatus(change.Before.Status)))
            {
                await manager.EnqueueIndexAsync(content.Id, content.Version, cancellationToken);
            }

            return;
        }

        if (!SearchDocumentBuilder.IsIndexableStatus(content.Status)
            && (change.Before is null || !SearchDocumentBuilder.IsIndexableStatus(change.Before.Status)))
        {
            return;
        }

        try
        {
            var document = await builder.BuildAsync(content, cancellationToken);
            if (document is null || document.Excluded)
            {
                await transactionalTarget.DeleteAsync([content.Id], cancellationToken);
            }
            else
            {
                await transactionalTarget.IndexAsync([document], cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.TransactionalIndexFallback(logger, transactionalTarget.Name, content.Id, ex);
            await manager.EnqueueIndexAsync(content.Id, content.Version, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken)
    {
        var transactionalTarget = ResolveTransactionalTarget();
        if (transactionalTarget is null)
        {
            await manager.EnqueueDeleteAsync(content.Id, cancellationToken);
            return;
        }

        try
        {
            await transactionalTarget.DeleteAsync([content.Id], cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.TransactionalDeleteFallback(logger, transactionalTarget.Name, content.Id, ex);
            await manager.EnqueueDeleteAsync(content.Id, cancellationToken);
        }
    }

    private ISearchProvider? ResolveTransactionalTarget()
    {
        if (!provider.Capabilities.SupportsTransactionalIndexing)
        {
            return null;
        }

        // 若外部适配器处于未启用透传模式（名称与宿主内置一致），直接锁定 hostProvider，避免跨 await 重读运行态。
        if (string.Equals(provider.Name, hostProvider.Name, StringComparison.Ordinal))
        {
            return hostProvider;
        }

        return provider;
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1525, Level = LogLevel.Warning, Message = "同事务全文索引写入失败（提供者={Provider}，内容={ContentId}），已转入后台任务重试。")]
        public static partial void TransactionalIndexFallback(ILogger logger, string provider, long contentId, Exception exception);

        [LoggerMessage(EventId = 1526, Level = LogLevel.Warning, Message = "同事务全文索引删除失败（提供者={Provider}，内容={ContentId}），已转入后台任务重试。")]
        public static partial void TransactionalDeleteFallback(ILogger logger, string provider, long contentId, Exception exception);
    }
}
