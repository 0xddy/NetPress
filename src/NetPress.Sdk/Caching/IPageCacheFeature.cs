namespace NetPress.Caching;

/// <summary>公开页面共享 HTML 的请求特征。插件可在路由或拦截钩子中读取它；未开启整页缓存时不存在。</summary>
public interface IPageCacheFeature
{
    /// <summary>当前请求包含个性化内容。跳过已有输出，并禁止把本次渲染存为共享页面。</summary>
    void Exclude();

    /// <summary>登记渲染使用的依赖标签，随存储条目写入输出缓存。</summary>
    /// <param name="tag">内容、术语或插件自定义标签。</param>
    void AddTag(string tag);

    /// <summary>登记随页面响应发出的预加载 <c>Link</c> 头（用于 103 Early Hints / 提前预载）。</summary>
    /// <param name="linkHeader">完整的 Link 头值。</param>
    void AddEarlyHint(string linkHeader) { }
}

/// <summary>
/// 公开页面缓存的统一标签驱逐器：按当前激活策略使用的输出缓存存储（L2，若无法确定则遍历全部已配置存储）与当前节点入口极速缓存（L0）执行故障隔离驱逐，
/// 并以两段在途写栅栏拦截单节点旧渲染与旧 L2 命中回填（多节点部署下其他节点的 L0 依赖各自 TTL 或外部广播）。
/// </summary>
public interface IPublicPageCacheInvalidator
{
    /// <summary>按依赖标签精准驱逐公开页面缓存（含激活的默认内存、磁盘、Redis 等输出存储及入口极速缓存）。单个存储故障默认隔离，不阻断其余存储与 L0 失效。</summary>
    /// <param name="tag">依赖标签（如 <c>bbs:topic:1001</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask InvalidateByTagAsync(string tag, CancellationToken cancellationToken = default);
}
