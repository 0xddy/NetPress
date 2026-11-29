using NetPress.Search;

namespace NetPress.Plugins.Meilisearch;

/// <summary>
/// Meilisearch 全文搜索引擎提供者（替换 <see cref="ISearchProvider"/> 并实现 <see cref="ISearchStagingProvider"/> 零停机重建）。
/// 已启用且已配置连接时经由 Meilisearch REST API 执行异步任务索引、原生 <c>swap-indexes</c> 原子切换与检索；
/// 未启用或未配置时透明委托给宿主内置 <see cref="IHostSearchProvider"/>，不影响开箱即用体验。
/// </summary>
internal sealed class MeilisearchSearchProvider(
    MeilisearchRuntimeState runtimeState,
    MeilisearchSettings settings,
    MeilisearchApiClient client,
    IHostSearchProvider hostFallback) : ISearchProvider, ISearchStagingProvider
{
    /// <summary>提供者标准名。</summary>
    public const string ProviderName = "meilisearch";

    private static readonly SearchCapabilities ActiveCapabilities = new()
    {
        SupportsTransactionalIndexing = false,
        SupportsSnippets = true,
        SupportsSuggestions = true,
        SupportsTypoTolerance = true,
        SupportsPrivateVisibility = true,
        UsesHostTokenizer = false,
    };

    /// <inheritdoc />
    public string Name => runtimeState.Current.IsActive ? ProviderName : hostFallback.Name;

    /// <inheritdoc />
    public SearchCapabilities Capabilities => runtimeState.Current.IsActive ? ActiveCapabilities : hostFallback.Capabilities;

    /// <inheritdoc />
    public async Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            await hostFallback.IndexAsync(documents, cancellationToken);
            return;
        }

        if (documents.Count == 0)
        {
            return;
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        await EnsureSyncedAsync(config, apiKey, cancellationToken);

        var toDelete = new List<long>();
        var toUpsert = new List<SearchDocument>(documents.Count);
        foreach (var doc in documents)
        {
            if (doc.Excluded || doc.Status is not ("published" or "private"))
            {
                toDelete.Add(doc.ContentId);
            }
            else
            {
                toUpsert.Add(doc);
            }
        }

        if (toDelete.Count > 0)
        {
            await client.DeleteDocumentsAsync(config, apiKey, toDelete, cancellationToken);
        }

        if (toUpsert.Count > 0)
        {
            await client.IndexDocumentsAsync(config, apiKey, toUpsert, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            await hostFallback.DeleteAsync(contentIds, cancellationToken);
            return;
        }

        if (contentIds.Count == 0)
        {
            return;
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        await client.DeleteDocumentsAsync(config, apiKey, contentIds, cancellationToken);
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            await hostFallback.ClearAsync(cancellationToken);
            return;
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        await EnsureSyncedAsync(config, apiKey, cancellationToken);
        await client.ClearDocumentsAsync(config, apiKey, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ISearchStagingSession> BeginRebuildAsync(CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            if (hostFallback is ISearchStagingProvider hostStaging)
            {
                return await hostStaging.BeginRebuildAsync(cancellationToken);
            }

            await hostFallback.ClearAsync(cancellationToken);
            return new DirectFallbackStagingSession(hostFallback);
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        var suffix = "__np_stage_" + Guid.NewGuid().ToString("N")[..12];
        var maxPrefixLength = Math.Max(1, 128 - suffix.Length);
        var prefix = config.IndexUid.Length <= maxPrefixLength ? config.IndexUid : config.IndexUid[..maxPrefixLength];
        var stagingUid = prefix + suffix;

        await client.EnsureIndexExistsAsync(config, apiKey, stagingUid, cancellationToken);
        await client.EnsureIndexSettingsAsync(config, apiKey, stagingUid, cancellationToken);
        return new MeilisearchStagingSession(client, runtimeState, config, apiKey, stagingUid);
    }

    /// <inheritdoc />
    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            return await hostFallback.SearchAsync(request, cancellationToken);
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        return await client.SearchAsync(config, apiKey, request, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(SearchSuggestRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            return await hostFallback.SuggestAsync(request, cancellationToken);
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        return await client.SuggestAsync(config, apiKey, request, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SearchProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.IsActive)
        {
            return await hostFallback.CheckHealthAsync(cancellationToken);
        }

        var apiKey = settings.UnprotectApiKey(config.ProtectedApiKey);
        var check = await client.CheckHealthAsync(config, apiKey, cancellationToken);
        return new SearchProviderHealth(ProviderName, check.Healthy, check.DocumentCount, check.Message);
    }

    private async Task EnsureSyncedAsync(MeilisearchConfiguration config, string? apiKey, CancellationToken cancellationToken)
    {
        if (!runtimeState.NeedsIndexSettingsSync(config.Revision))
        {
            return;
        }

        await client.EnsureIndexSettingsAsync(config, apiKey, cancellationToken);
        runtimeState.MarkIndexSettingsSynced(config.Revision);
    }

    /// <summary>Meilisearch 零停机暂存重建会话：写入临时索引，提交时通过 <c>/swap-indexes</c> 原子发布并清理旧索引。</summary>
    private sealed class MeilisearchStagingSession(
        MeilisearchApiClient client,
        MeilisearchRuntimeState runtimeState,
        MeilisearchConfiguration config,
        string? apiKey,
        string stagingUid) : ISearchStagingSession
    {
        public async Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(documents);
            var activeDocs = documents
                .Where(static d => !d.Excluded && d.Status is ("published" or "private"))
                .ToArray();
            if (activeDocs.Length > 0)
            {
                await client.IndexDocumentsAsync(config, apiKey, stagingUid, activeDocs, cancellationToken);
            }
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await client.EnsureIndexExistsAsync(config, apiKey, config.IndexUid, cancellationToken);
            await client.SwapIndexesAsync(config, apiKey, stagingUid, config.IndexUid, cancellationToken);
            runtimeState.MarkIndexSettingsSynced(config.Revision);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                // 无论成功切换（此时 stagingUid 指向旧在线索引）还是中途失败（指向未发布临时索引），都尽力清理。
                await client.DeleteIndexAsync(config, apiKey, stagingUid, CancellationToken.None);
            }
            catch (Exception)
            {
                // 清理临时索引失败不影响主流程结果。
            }
        }
    }

    private sealed class DirectFallbackStagingSession(IHostSearchProvider fallback) : ISearchStagingSession
    {
        public Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default) =>
            fallback.IndexAsync(documents, cancellationToken);

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
