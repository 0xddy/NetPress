using NetPress.Blocks;
using NetPress.Media;

namespace NetPress.Contents;

/// <summary>外部特色图字段长度限制。</summary>
public static class FeaturedImageLimits
{
    /// <summary>外部特色图地址的最大字符数。</summary>
    public const int MaxUrlLength = 4096;

    /// <summary>外部特色图替代文本的最大字符数（与媒体库替代文本一致）。</summary>
    public const int MaxAltLength = 500;
}

/// <summary>解析后的内容特色图，供区块、主题模板、SEO 与嵌入卡片等展示出口统一使用。</summary>
public sealed record FeaturedImage
{
    /// <summary>要展示的图片地址（经安全校验；本地媒体为所选尺寸或原图地址，外部或插件改写结果为其目标地址）。</summary>
    public required string Url { get; init; }

    /// <summary>替代文本。</summary>
    public string Alt { get; init; } = "";

    /// <summary>图片宽度（像素）；未知时为 <see langword="null"/>。</summary>
    public int? Width { get; init; }

    /// <summary>图片高度（像素）；未知时为 <see langword="null"/>。</summary>
    public int? Height { get; init; }

    /// <summary>来源媒体附件 ID；外部链接或插件动态生成时为 <see langword="null"/>。</summary>
    public long? MediaId { get; init; }

    /// <summary>底层本地媒体附件；来源为本地媒体时保留，便于读取派生尺寸与响应式来源。</summary>
    public MediaItem? Media { get; init; }

    /// <summary>所选尺寸档名（如 <c>thumbnail</c>、<c>medium</c>、<c>large</c>、<c>full</c>）；未指定或回退原图时为 <see langword="null"/>。</summary>
    public string? Size { get; init; }

    /// <summary>可选的多尺寸地址映射（供主题 <c>image_url</c> 过滤器按档取图；插件改写图片地址时可同时提供各档）。</summary>
    public IReadOnlyDictionary<string, string>? Sizes { get; init; }

    /// <summary>显示地址是否已被插件改写（与底层本地媒体的默认地址不同）；为 <see langword="true"/> 时消费方不应使用原图派生尺寸生成 <c>srcset</c>。</summary>
    public bool IsUrlRewritten { get; init; }

    /// <summary>本次解析结果是否指向未托管的外部链接（非本地媒体附件）。</summary>
    public bool IsExternal => MediaId is null;

    /// <summary>由内容快照与已加载的本地媒体附件投影默认特色图（不触发钩子，适合无服务环境的纯投影）。</summary>
    /// <param name="content">内容快照。</param>
    /// <param name="media">对应 <see cref="Content.FeaturedMediaId"/> 的媒体附件；无媒体或未命中时为 <see langword="null"/>。</param>
    /// <param name="urlFor">按媒体与尺寸生成地址的委托；为空时使用 <see cref="MediaItem.Url"/>。</param>
    /// <param name="size">期望的尺寸档名；为空或 <c>full</c> 时取原图。</param>
    /// <param name="requireImageMedia">为 <see langword="true"/> 时忽略非图片类型的本地附件。</param>
    /// <returns>解析后的默认特色图；无有效特色图时为 <see langword="null"/>。</returns>
    public static FeaturedImage? From(
        Content content,
        MediaItem? media,
        Func<MediaItem, string, string>? urlFor = null,
        string? size = null,
        bool requireImageMedia = false)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (content.FeaturedMediaId is { } mediaId)
        {
            if (media is null || media.Id != mediaId || (requireImageMedia && !media.IsImage))
            {
                return null;
            }

            var requested = string.IsNullOrWhiteSpace(size) ? null : size;
            var variant = requested is not null && !string.Equals(requested, "full", StringComparison.Ordinal)
                && media.Variants.TryGetValue(requested, out var found)
                ? found
                : null;
            var url = variant is not null && urlFor is not null ? urlFor(media, requested!) : media.Url;
            if (!InlineImage.IsSafeSource(url))
            {
                return null;
            }

            Dictionary<string, string>? sizes = null;
            if (urlFor is not null && media.Variants.Count > 0)
            {
                sizes = new Dictionary<string, string>(media.Variants.Count, StringComparer.Ordinal);
                foreach (var key in media.Variants.Keys)
                {
                    sizes[key] = urlFor(media, key);
                }
            }

            return new FeaturedImage
            {
                Url = url,
                Alt = media.Alt ?? "",
                Width = variant?.Width ?? media.Width,
                Height = variant?.Height ?? media.Height,
                MediaId = media.Id,
                Media = media,
                Size = variant is not null ? requested : null,
                Sizes = sizes,
            };
        }

        if (InlineImage.IsSafeSource(content.FeaturedImageUrl))
        {
            return new FeaturedImage
            {
                Url = content.FeaturedImageUrl,
                Alt = content.FeaturedImageAlt ?? "",
            };
        }

        return null;
    }
}

/// <summary>触发 <see cref="ContentHooks.FeaturedImage"/> 公共钩子时的上下文。</summary>
public sealed class FeaturedImageContext
{
    private readonly Action<string>? _addCacheTag;

    /// <summary>创建特色图解析上下文。</summary>
    /// <param name="content">内容快照（未保存草稿预览时 <see cref="Content.Id"/> 可为 0）。</param>
    /// <param name="size">期望的尺寸档名（如 <c>thumbnail</c>、<c>medium</c>、<c>large</c>、<c>full</c>）；未指定时为 <see langword="null"/>。</param>
    /// <param name="addCacheTag">登记额外缓存标签的回调。</param>
    public FeaturedImageContext(Content content, string? size = null, Action<string>? addCacheTag = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        Content = content;
        Size = string.IsNullOrWhiteSpace(size) ? null : size;
        _addCacheTag = addCacheTag;
    }

    /// <summary>所属内容快照。</summary>
    public Content Content { get; }

    /// <summary>期望的尺寸档名；未指定时为 <see langword="null"/>。</summary>
    public string? Size { get; }

    /// <summary>登记本次特色图解析额外依赖的缓存标签（例如插件设置或兜底媒体）。</summary>
    /// <param name="tag">缓存标签。</param>
    public void AddCacheTag(string tag)
    {
        if (!string.IsNullOrWhiteSpace(tag))
        {
            _addCacheTag?.Invoke(tag);
        }
    }
}

/// <summary>解析内容特色图时的可选项。</summary>
public sealed record FeaturedImageResolveOptions
{
    /// <summary>期望的尺寸档名；为空时取原图。</summary>
    public string? Size { get; init; }

    /// <summary>调用方已预加载的本地媒体附件（如循环内的批量作用域）；若已提供且匹配当前内容，解析器不会重复查询媒体库。</summary>
    public MediaItem? PreloadedMedia { get; init; }

    /// <summary>指示调用方已完成媒体查找（即使 <see cref="PreloadedMedia"/> 为 <see langword="null"/> 也不再回查媒体库）。</summary>
    public bool HasPreloadedMedia { get; init; }

    /// <summary>为 <see langword="true"/> 时忽略非图片类型的本地附件。</summary>
    public bool RequireImageMedia { get; init; }

    /// <summary>缓存标签收集回调；解析器会自动为引用的本地媒体登记 <c>media:{id}</c>，并透传给 <see cref="ContentHooks.FeaturedImage"/>。</summary>
    public Action<string>? AddCacheTag { get; init; }
}

/// <summary>内容特色图统一解析器：结合本地媒体库、外部特色图地址与 <see cref="ContentHooks.FeaturedImage"/> 公共钩子，供展示与公开出口使用。</summary>
public interface IFeaturedImageResolver
{
    /// <summary>解析单条内容的展示特色图。</summary>
    /// <param name="content">内容快照。</param>
    /// <param name="options">解析选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>解析后的特色图；无有效特色图时为 <see langword="null"/>。</returns>
    ValueTask<FeaturedImage?> ResolveAsync(Content content, FeaturedImageResolveOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>批量解析一批内容的展示特色图，返回结果与输入按索引一一对应；内部一次性批量加载本地媒体，避免 N+1 查询。</summary>
    /// <param name="contents">内容列表。</param>
    /// <param name="options">解析选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>与 <paramref name="contents"/> 等长的解析结果列表。</returns>
    ValueTask<IReadOnlyList<FeaturedImage?>> ResolveManyAsync(IReadOnlyList<Content> contents, FeaturedImageResolveOptions? options = null, CancellationToken cancellationToken = default);
}
