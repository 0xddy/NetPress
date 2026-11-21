using Microsoft.AspNetCore.Http;

namespace NetPress.Caching;

/// <summary>由生产端确认用途的公开响应类型。</summary>
public enum PublicResponseKind
{
    /// <summary>样式、脚本及其他静态资源。</summary>
    Asset,
    /// <summary>公开文档。</summary>
    Document,
    /// <summary>公开媒体文件。</summary>
    Media,
}

/// <summary>公开响应的浏览器缓存和内容编码选项。未指定有效期时沿用生产端设置。</summary>
public sealed class PublicResponseRule
{
    /// <summary>浏览器可直接复用响应的最长时间。</summary>
    public TimeSpan? MaxAge { get; init; }
    /// <summary>同时发送缓存截止日期。</summary>
    public bool Expires { get; init; }
    /// <summary>允许资源生产端发送实体标签并处理对应条件请求。</summary>
    public bool ETag { get; init; } = true;
    /// <summary>允许资源生产端发送修改时间并处理对应条件请求。</summary>
    public bool LastModified { get; init; } = true;
    /// <summary>允许 gzip 传输编码。</summary>
    public bool Gzip { get; init; }
    /// <summary>允许 Brotli 传输编码。</summary>
    public bool Brotli { get; init; }
}

/// <summary>按请求和资源用途选择公开响应的浏览器缓存及传输选项。</summary>
public interface IPublicResponsePolicy
{
    /// <summary>返回当前响应的策略；返回空表示该策略没有参与。</summary>
    ValueTask<PublicResponseRule?> EvaluateAsync(HttpContext http, PublicResponseKind kind, CancellationToken cancellationToken = default);
}
