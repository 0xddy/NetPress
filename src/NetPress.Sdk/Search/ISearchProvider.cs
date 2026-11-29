namespace NetPress.Search;

/// <summary>搜索引擎提供者的能力声明。</summary>
public sealed record SearchCapabilities
{
    /// <summary>是否支持与内容保存同事务同步写入索引（内置数据库引擎为 <see langword="true"/>，外部网络引擎必须为 <see langword="false"/>）。</summary>
    public bool SupportsTransactionalIndexing { get; init; }

    /// <summary>是否支持生成命中摘要片段。</summary>
    public bool SupportsSnippets { get; init; }

    /// <summary>是否支持联想建议查询。</summary>
    public bool SupportsSuggestions { get; init; }

    /// <summary>是否支持拼写容错（如 Meilisearch / Typesense）。</summary>
    public bool SupportsTypoTolerance { get; init; }

    /// <summary>是否支持在单次查询内过滤 <see cref="SearchVisibility"/> 私有可见范围（默认 <see langword="false"/>，须由支持私文过滤的提供者显式声明）。</summary>
    public bool SupportsPrivateVisibility { get; init; }

    /// <summary>是否依赖宿主 <see cref="ISearchTokenizer"/> 进行分词编码（内置数据库引擎为 <see langword="true"/>，自带原生分词的外部引擎为 <see langword="false"/>）。</summary>
    public bool UsesHostTokenizer { get; init; }

    /// <summary>是否支持 <see cref="SearchRequest.FieldFilters"/> 结构化属性筛选。</summary>
    public bool SupportsFieldFilters { get; init; }

    /// <summary>是否支持 <see cref="SearchRequest.Facets"/> 分面聚合统计。</summary>
    public bool SupportsFacets { get; init; }

    /// <summary>是否支持语义或向量混合检索能力。</summary>
    public bool SupportsSemanticSearch { get; init; }
}

/// <summary>搜索引擎健康快照，供站点健康检查、后台面板与 CLI 诊断使用。</summary>
/// <param name="Provider">提供者唯一标识名。</param>
/// <param name="Healthy">当前是否健康可用。</param>
/// <param name="DocumentCount">已索引文档数（不可用或未知时为 <see langword="null"/>）。</param>
/// <param name="Message">可选补充说明或错误原因。</param>
public sealed record SearchProviderHealth(string Provider, bool Healthy, long? DocumentCount = null, string? Message = null);

/// <summary>
/// 可替换的全文搜索引擎提供者契约。
/// 第三方或官方外部引擎插件可在清单声明 <c>"replaces": ["NetPress.Search.ISearchProvider"]</c> 以接管全站全文检索，
/// 并可选注入 <see cref="IHostSearchProvider"/> 作为未配置或故障时的内置兜底实现。
/// </summary>
public interface ISearchProvider
{
    /// <summary>提供者唯一名称（如 <c>database</c>、<c>meilisearch</c>）。</summary>
    string Name { get; }

    /// <summary>声明该提供者支持的能力。</summary>
    SearchCapabilities Capabilities { get; }

    /// <summary>批量写入或更新索引文档。</summary>
    /// <param name="documents">待索引文档集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default);

    /// <summary>按内容 ID 批量移除索引文档。</summary>
    /// <param name="contentIds">待移除的内容 ID 集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task DeleteAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default);

    /// <summary>清空当前站点的全文索引（全量重建前调用）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>执行结构化全文检索并返回按相关性排序的命中结果。</summary>
    /// <param name="request">检索请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>检索结果页。</returns>
    Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default);

    /// <summary>执行标题与内容前缀联想建议。</summary>
    /// <param name="request">建议请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>建议列表。</returns>
    Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(SearchSuggestRequest request, CancellationToken cancellationToken = default);

    /// <summary>检测当前搜索引擎的连通性、可用性与文档计数。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>健康快照。</returns>
    Task<SearchProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 宿主默认内置的全文搜索引擎提供者（基于三库原生倒排索引）。
/// 当插件替换 <see cref="ISearchProvider"/> 时，仍可注入此接口在未配置或外部引擎故障时安全回退。
/// </summary>
public interface IHostSearchProvider : ISearchProvider
{
}

/// <summary>
/// 可选的零停机暂存重建契约：支持在不清空在线索引的前提下分批写入并原子发布/清理孤儿文档
/// （如内置数据库水位清理、Meilisearch <c>swap-indexes</c>、Elasticsearch/OpenSearch 别名切换）。
/// </summary>
public interface ISearchStagingProvider
{
    /// <summary>开启一次零停机全量重建会话；未提交前释放会话应保持在线索引不受破坏并清理临时资源。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>暂存重建会话。</returns>
    Task<ISearchStagingSession> BeginRebuildAsync(CancellationToken cancellationToken = default);
}

/// <summary>一次零停机全量重建的暂存会话。</summary>
public interface ISearchStagingSession : IAsyncDisposable
{
    /// <summary>向本次重建会话批量写入文档。</summary>
    /// <param name="documents">文档批次。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task IndexAsync(IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken = default);

    /// <summary>原子发布本次重建结果（例如切换索引别名或清理本次重建前遗留的孤儿文档）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task CommitAsync(CancellationToken cancellationToken = default);
}
