using Microsoft.AspNetCore.Http;

namespace NetPress.Caching;

/// <summary>已提交公开输出版本的数据库快照。</summary>
/// <param name="Revision">当前公开输出版本。</param>
/// <param name="ImmediateRevision">页面至少须达到的版本；普通文案编辑期间可小于 <paramref name="Revision"/>。</param>
public readonly record struct PublicOutputRevisionSnapshot(long Revision, long ImmediateRevision);

/// <summary>提供低开销的公开输出版本观察：先对比进程内写入序号，再按需回查数据库版本。</summary>
public interface IPublicOutputRevision
{
    /// <summary>当前进程经由宿主数据库上下文提交写入的单调递增序号。</summary>
    long LocalWriteSequence { get; }

    /// <summary>读取当前已提交的公开输出版本与立即失效边界。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本快照。</returns>
    ValueTask<PublicOutputRevisionSnapshot> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>在当前站点进程内触发匿名公开页面的请求回源，用于预热或后台静默刷新。</summary>
public interface IPublicPageWarmer
{
    /// <summary>以匿名 GET 请求访问站内路径并驱动缓存回填。</summary>
    /// <param name="path">以斜杠开头的站内相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTTP 状态码。</returns>
    Task<int> WarmAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>以强制回源语义（<c>Cache-Control: no-cache</c>）刷新指定站内路径。</summary>
    /// <param name="path">以斜杠开头的站内相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTTP 状态码。</returns>
    Task<int> RevalidateAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>入口缓存未命中时领跑回源渲染的防击穿租约。</summary>
public readonly struct FastPageRenderSlot : IAsyncDisposable
{
    /// <summary>等待领跑请求完成后，调用方应重试一次入口缓存读取。</summary>
    public bool RetryServe { get; init; }

    /// <summary>回源结束后需要释放的并发闸门租约。</summary>
    public IAsyncDisposable? Lease { get; init; }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Lease?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>供入口级极速页面缓存写入的预渲染文档条目。</summary>
public sealed class FastPageCacheEntry
{
    /// <summary>请求路径。</summary>
    public required string Path { get; init; }

    /// <summary>应用基础路径。</summary>
    public string PathBase { get; init; } = "";

    /// <summary>包含协议与主机的源站前缀（按请求生成站点地址时使用）。</summary>
    public string Origin { get; init; } = "";

    /// <summary>界面区域性名称。</summary>
    public string Culture { get; init; } = "";

    /// <summary>策略选定的请求分区标识。</summary>
    public string Partition { get; init; } = "";

    /// <summary>允许参与缓存命中的公开 Cookie 名称。</summary>
    public IReadOnlyList<string> PublicCookies { get; init; } = [];

    /// <summary>需随响应声明的 Vary 请求头。</summary>
    public IReadOnlyList<string> VaryByHeaders { get; init; } = [];

    /// <summary>完整 HTML 正文。</summary>
    public required string Html { get; init; }

    /// <summary>当启用严格 CSP 随机数时的本次渲染随机数；为空时按可零拷贝预压缩路径存储。</summary>
    public string? Nonce { get; init; }

    /// <summary>包含 <c>{nonce}</c> 占位符的内容安全策略模板。</summary>
    public string? ContentSecurityPolicyTemplate { get; init; }

    /// <summary>需作为 HTTP <c>Link</c> 响应头发送的预加载提示列表。</summary>
    public IReadOnlyList<string> EarlyHints { get; init; } = [];

    /// <summary>浏览器公开缓存最长有效期。</summary>
    public TimeSpan? BrowserMaxAge { get; init; }

    /// <summary>是否允许使用 Brotli 预压缩表示。</summary>
    public bool AllowBrotli { get; init; } = true;

    /// <summary>是否允许使用 Gzip 预压缩表示。</summary>
    public bool AllowGzip { get; init; } = true;

    /// <summary>是否生成并校验 ETag（支持 304）。</summary>
    public bool AllowETag { get; init; } = true;

    /// <summary>条目的新鲜存活时间。</summary>
    public TimeSpan Lifetime { get; init; }

    /// <summary>到期或普通编辑后的后台静默刷新（SWR）宽限时间。</summary>
    public TimeSpan StaleWhileRevalidate { get; init; }

    /// <summary>写入本条目时对应的公开输出版本。</summary>
    public long Revision { get; init; }

    /// <summary>是否使用了跨节点共享的外部存储。</summary>
    public bool SharedStorage { get; init; }

    /// <summary>用于按内容或分类精准失效的依赖标签。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>需要随缓存命中一并写出的源端额外响应头。</summary>
    public IReadOnlyDictionary<string, string>? ExtraHeaders { get; init; }
}

/// <summary>挂在 Shell 入口之前（DI 作用域创建前）的极速页面缓存契约。</summary>
public interface IFastPageCache
{
    /// <summary>尝试在进入完整 Shell 管线前直接响应请求。</summary>
    /// <param name="http">当前 HTTP 上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>若已由极速缓存直接写出响应则为 <see langword="true"/>。</returns>
    ValueTask<bool> TryServeAsync(HttpContext http, CancellationToken cancellationToken = default);

    /// <summary>当缓存未命中时获取 Single-Flight 回源槽位，防止并发击穿。</summary>
    /// <param name="http">当前 HTTP 上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>回源槽位。</returns>
    ValueTask<FastPageRenderSlot> AcquireRenderSlotAsync(HttpContext http, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(default(FastPageRenderSlot));

    /// <summary>将主题管线渲染成功的页面写入入口极速缓存。</summary>
    /// <param name="entry">缓存条目。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask StoreAsync(FastPageCacheEntry entry, CancellationToken cancellationToken = default);

    /// <summary>按依赖标签从入口极速缓存精确失效关联页面。</summary>
    /// <param name="tag">依赖标签。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask InvalidateByTagAsync(string tag, CancellationToken cancellationToken = default);

    /// <summary>清空全部入口极速缓存条目并打断陈旧预压缩槽位。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask ClearAsync(CancellationToken cancellationToken = default);
}
