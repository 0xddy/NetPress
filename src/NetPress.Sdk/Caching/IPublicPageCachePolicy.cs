using Microsoft.AspNetCore.Http;

namespace NetPress.Caching;

/// <summary>匿名页面的缓存有效期与输出分区。同一站点的多个节点应对相同输入给出相同分区。</summary>
/// <param name="Lifetime">允许共享正文的最长时间。非正值禁止本次共享。</param>
/// <param name="Partition">同一路径存在不同公开输出时使用的稳定标识。</param>
public sealed record PublicPageCacheRule(TimeSpan Lifetime, string Partition = "")
{
    /// <summary>选择 Shell 中具名的 <c>IOutputCacheStore</c>。空值沿用默认存储。不同有效规则指定不同键时绕过缓存。</summary>
    public string? StoreKey { get; init; }
}

/// <summary>为主题渲染选择可共享的匿名页面。宿主按服务注册顺序求值，合并分区并取最短有效期。</summary>
public interface IPublicPageCachePolicy
{
    /// <summary>提供本次请求的缓存规则。返回空表示该策略不选择此请求。身份、响应可见性及内容版本仍由宿主核查。</summary>
    /// <param name="http">当前匿名请求。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>适用于本请求的规则。</returns>
    ValueTask<PublicPageCacheRule?> EvaluateAsync(HttpContext http, CancellationToken cancellationToken = default);
}
