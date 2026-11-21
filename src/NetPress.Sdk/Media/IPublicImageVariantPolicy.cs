using Microsoft.AspNetCore.Http;

namespace NetPress.Media;

/// <summary>已公开图片的可协商表示。宿主管理来源字节、缓存、验证器和回退。</summary>
/// <param name="contentType">目标 MIME 类型。空值表示本次交付原图，仍声明由 Accept 决定表示。</param>
/// <param name="partition">影响编码结果的稳定设置版本，多个节点应使用相同值。</param>
/// <param name="lifetime">成功编码的字节在服务器缓存中的保存时间。</param>
public sealed class PublicImageVariant(string? contentType, string partition, TimeSpan lifetime)
{
    /// <summary>目标图片 MIME 类型。</summary>
    public string? ContentType { get; } = contentType;

    /// <summary>变换设置的稳定版本。</summary>
    public string Partition { get; } = partition;

    /// <summary>服务器缓存期限。</summary>
    public TimeSpan Lifetime { get; } = lifetime;

    /// <summary>编码质量，1 到 100。</summary>
    public int Quality { get; init; } = 80;

    /// <summary>使用具名输出缓存，空值使用默认输出缓存。</summary>
    public string? StoreKey { get; init; }
}

/// <summary>为宿主管理的公开原图选择本次交付格式。宿主使用首条返回选项的策略。</summary>
public interface IPublicImageVariantPolicy
{
    /// <summary>根据本次请求与原图 MIME 类型选择表示。返回空表示未参与此资源的交付。</summary>
    ValueTask<PublicImageVariant?> EvaluateAsync(HttpContext http, string sourceContentType, CancellationToken cancellationToken = default);
}
