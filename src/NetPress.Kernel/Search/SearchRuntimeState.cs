namespace NetPress.Kernel.Search;

using NetPress.Search;

/// <summary>本地全文索引就绪生命周期状态。</summary>
public enum LocalSearchIndexState
{
    /// <summary>Shell 启动后尚未探测数据库索引表状态。</summary>
    Unknown = 0,

    /// <summary>正在执行首次全量重建（在线索引尚未完整就绪）。</summary>
    Rebuilding = 1,

    /// <summary>本地全文索引已就绪（含合法空索引）。</summary>
    Ready = 2,

    /// <summary>索引已被显式清空，需完成一次全量重建后才恢复就绪。</summary>
    Cleared = 3,
}

/// <summary>Shell 级全文索引运行态快照（记录最近一次全量重建与本地索引初始化状态，避免写设置表扰动公开页面缓存代数）。</summary>
public sealed class SearchIndexRuntimeState
{
    private readonly Lock _gate = new();
    private DateTimeOffset? _lastRebuiltAt;
    private int? _lastRebuildIndexed;
    private long? _lastRebuildElapsedMs;
    private LocalSearchIndexState _localState = LocalSearchIndexState.Unknown;

    /// <summary>当前本地全文索引生命周期状态。</summary>
    public LocalSearchIndexState LocalState
    {
        get
        {
            lock (_gate)
            {
                return _localState;
            }
        }
    }

    /// <summary>内置数据库全文索引是否已初始化完成。</summary>
    public bool IsLocalIndexInitialized => LocalState == LocalSearchIndexState.Ready;

    /// <summary>增量写入或探测确认时仅从 <see cref="LocalSearchIndexState.Unknown"/> 推进到 <see cref="LocalSearchIndexState.Ready"/>，不覆盖已清空或首次重建中状态。</summary>
    public void MarkLocalIndexInitializedFromIncremental()
    {
        lock (_gate)
        {
            if (_localState == LocalSearchIndexState.Unknown)
            {
                _localState = LocalSearchIndexState.Ready;
            }
        }
    }

    /// <summary>显式清空索引后标记为已清空，需全量重建提交后才恢复就绪。</summary>
    public void MarkLocalIndexCleared()
    {
        lock (_gate)
        {
            _localState = LocalSearchIndexState.Cleared;
        }
    }

    /// <summary>开始全量重建；若在线索引尚非就绪则进入 <see cref="LocalSearchIndexState.Rebuilding"/>，已就绪则保持零停机可用。</summary>
    public void BeginLocalRebuild()
    {
        lock (_gate)
        {
            if (_localState != LocalSearchIndexState.Ready)
            {
                _localState = LocalSearchIndexState.Rebuilding;
            }
        }
    }

    /// <summary>全量重建暂存提交完成后标记为就绪。</summary>
    public void MarkLocalRebuildCommitted()
    {
        lock (_gate)
        {
            _localState = LocalSearchIndexState.Ready;
        }
    }

    /// <summary>记录最近一次重建摘要；仅全量重建完成时推进本地索引就绪态。</summary>
    /// <param name="completedAt">完成时间（UTC）。</param>
    /// <param name="indexed">已索引文档数。</param>
    /// <param name="elapsed">耗时。</param>
    /// <param name="isLocalDatabase">是否为内置数据库提供者。</param>
    /// <param name="isFullRebuild">是否为全量重建。</param>
    public void RecordRebuild(DateTimeOffset completedAt, int indexed, TimeSpan elapsed, bool isLocalDatabase, bool isFullRebuild = true)
    {
        lock (_gate)
        {
            _lastRebuiltAt = completedAt;
            _lastRebuildIndexed = indexed;
            _lastRebuildElapsedMs = (long)Math.Round(elapsed.TotalMilliseconds);
            if (isLocalDatabase && isFullRebuild)
            {
                _localState = LocalSearchIndexState.Ready;
            }
        }
    }

    /// <summary>读取最近一次全量重建状态快照。</summary>
    /// <returns>时间、文档数与耗时（毫秒）。</returns>
    public (DateTimeOffset? At, int? Indexed, long? ElapsedMs) Snapshot()
    {
        lock (_gate)
        {
            return (_lastRebuiltAt, _lastRebuildIndexed, _lastRebuildElapsedMs);
        }
    }
}

/// <summary>单次查询在回退路径中临时跳过搜索提供者的作用域开关。</summary>
public sealed class SearchFallbackState
{
    /// <summary>是否临时跳过 <see cref="ISearchProvider"/>。</summary>
    public bool SkipProvider { get; set; }
}

/// <summary>搜索引擎提供者判定辅助。</summary>
public static class SearchProviderGuards
{
    /// <summary>判断提供者是否为宿主内置数据库倒排引擎（含透明回退到本地引擎的包装器）。</summary>
    /// <param name="provider">搜索引擎提供者。</param>
    /// <returns>属于本地数据库引擎时为 <see langword="true"/>。</returns>
    public static bool IsLocalDatabaseProvider(ISearchProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider is IHostSearchProvider || string.Equals(provider.Name, "database", StringComparison.Ordinal);
    }
}

/// <summary>搜索命中二次过滤后的分页总数修正工具。</summary>
public static class SearchPagination
{
    /// <summary>
    /// 根据引擎总数、当前页窗口与本页保留条数计算对外分页总数：
    /// 若后续页仍有未检验候选则保持总数上界避免误判 <c>HasNext</c>/<c>TotalPages</c>；若当前页已是末页或唯一页则按实际保留条数收敛。
    /// </summary>
    /// <param name="engineTotal">上游返回总条数。</param>
    /// <param name="page">当前页码（从 1 起）。</param>
    /// <param name="pageSize">每页条数。</param>
    /// <param name="candidateCount">当前页筛选前候选条数。</param>
    /// <param name="keptCount">当前页筛选后保留条数。</param>
    /// <returns>修正后的对外分页总数。</returns>
    public static int AdjustTotal(int engineTotal, int page, int pageSize, int candidateCount, int keptCount)
    {
        var safePage = Math.Max(page, 1);
        var safeSize = Math.Max(pageSize, 1);
        var safeTotal = Math.Max(engineTotal, 0);
        var safeCandidates = Math.Max(candidateCount, 0);
        var safeKept = Math.Max(keptCount, 0);
        var seenThroughPage = ((long)(safePage - 1) * safeSize) + safeCandidates;
        var remainingAfterPage = safeCandidates < safeSize ? 0L : Math.Max(0L, safeTotal - seenThroughPage);
        if (remainingAfterPage > 0)
        {
            return (int)Math.Min(int.MaxValue, Math.Max((long)safeTotal, safeKept));
        }

        if (safePage == 1)
        {
            return safeKept;
        }

        return (int)Math.Min(int.MaxValue, Math.Max(((long)(safePage - 1) * safeSize) + safeKept, safeKept));
    }
}
