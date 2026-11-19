using Microsoft.AspNetCore.Http;

namespace NetPress.Assets;

/// <summary>已登记公开文件的派生表示。相同分区与来源字节应在各宿主生成相同结果。</summary>
/// <param name="partition">由变换器配置和实现版本决定的分区。</param>
/// <param name="lifetime">派生表示在服务器缓存中的保存时间。</param>
public sealed class PublicAssetTransform(string partition, TimeSpan lifetime)
{
    /// <summary>由变换器配置和实现版本决定的分区。</summary>
    public string Partition { get; } = partition;

    /// <summary>派生表示在服务器缓存中的保存时间。</summary>
    public TimeSpan Lifetime { get; } = lifetime;

    /// <summary>派生输出使用的具名缓存。空值使用默认输出缓存。</summary>
    public string? StoreKey { get; init; }
}

/// <summary>选择由宿主管理的公开 CSS 或 JavaScript 的替代表示。</summary>
public interface IPublicAssetTransformPolicy
{
    /// <summary>为已登记的本地资源选择变换。返回空表示沿用原链接及字节。</summary>
    ValueTask<PublicAssetTransform?> EvaluateAsync(HttpContext http, AssetDefinition asset, CancellationToken cancellationToken = default);

    /// <summary>变换完整文件。保持文件原目录的相对引用、执行语义和编码，不能处理时返回空。</summary>
    byte[]? Transform(AssetDefinition asset, ReadOnlyMemory<byte> content);
}

/// <summary>在主题完成一次公开文档渲染后处理完整的 HTML。身份专用和预览页面使用正常渲染。</summary>
public interface IPublicDocumentTransform
{
    /// <summary>处理 HTML 并保留页面行为。返回空表示使用原 HTML。</summary>
    ValueTask<string?> TransformAsync(HttpContext http, string html, CancellationToken cancellationToken = default);
}
