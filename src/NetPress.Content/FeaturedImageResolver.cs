using System.Globalization;
using NetPress.Blocks;
using NetPress.Hooks;
using NetPress.Media;

namespace NetPress.Contents;

/// <summary>默认内容特色图解析器：按本地媒体附件、外部特色图地址顺序投影，并经 <see cref="ContentHooks.FeaturedImage"/> 公共钩子输出。</summary>
public sealed class FeaturedImageResolver : IFeaturedImageResolver
{
    private readonly IHooks _hooks;
    private readonly IMediaLibrary? _media;

    /// <summary>创建特色图解析器。</summary>
    /// <param name="hooks">钩子调度器。</param>
    /// <param name="media">媒体库；裸壳环境没有注册媒体子系统时可为 <see langword="null"/>。</param>
    public FeaturedImageResolver(IHooks hooks, IMediaLibrary? media = null)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        _hooks = hooks;
        _media = media;
    }

    /// <inheritdoc />
    public async ValueTask<FeaturedImage?> ResolveAsync(Content content, FeaturedImageResolveOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        MediaItem? media = null;
        if (content.FeaturedMediaId is { } mediaId)
        {
            options?.AddCacheTag?.Invoke("media:" + mediaId.ToString(CultureInfo.InvariantCulture));
            if (options?.HasPreloadedMedia == true || (options?.PreloadedMedia is { } preloaded && preloaded.Id == mediaId))
            {
                media = options.PreloadedMedia is { } matched && matched.Id == mediaId ? matched : null;
            }
            else if (_media is not null)
            {
                media = await _media.GetAsync(mediaId, cancellationToken).ConfigureAwait(false);
            }
        }

        return await FinalizeAsync(content, media, options, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<FeaturedImage?>> ResolveManyAsync(IReadOnlyList<Content> contents, FeaturedImageResolveOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contents);
        if (contents.Count == 0)
        {
            return [];
        }

        IReadOnlyDictionary<long, MediaItem>? mediaById = null;
        if (_media is not null)
        {
            var ids = new List<long>();
            var seen = new HashSet<long>();
            foreach (var content in contents)
            {
                if (content.FeaturedMediaId is { } mediaId && seen.Add(mediaId))
                {
                    ids.Add(mediaId);
                    options?.AddCacheTag?.Invoke("media:" + mediaId.ToString(CultureInfo.InvariantCulture));
                }
            }

            if (ids.Count > 0)
            {
                mediaById = await _media.ForIdsAsync(ids, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (options?.AddCacheTag is { } addTag)
        {
            var seen = new HashSet<long>();
            foreach (var content in contents)
            {
                if (content.FeaturedMediaId is { } mediaId && seen.Add(mediaId))
                {
                    addTag("media:" + mediaId.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        var results = new FeaturedImage?[contents.Count];
        for (var i = 0; i < contents.Count; i++)
        {
            var content = contents[i];
            var media = content.FeaturedMediaId is { } mediaId && mediaById is not null
                ? mediaById.GetValueOrDefault(mediaId)
                : null;
            results[i] = await FinalizeAsync(content, media, options, cancellationToken).ConfigureAwait(false);
        }

        return results;
    }

    private async ValueTask<FeaturedImage?> FinalizeAsync(
        Content content,
        MediaItem? media,
        FeaturedImageResolveOptions? options,
        CancellationToken cancellationToken)
    {
        Func<MediaItem, string, string>? urlFor = _media is null ? null : _media.UrlFor;
        var baseline = FeaturedImage.From(
            content,
            media,
            urlFor,
            options?.Size,
            options?.RequireImageMedia == true);

        var slot = ContentHooks.FeaturedImage.For(content.Type);
        if (!_hooks.HasHandlers(slot))
        {
            return baseline;
        }

        var context = new FeaturedImageContext(content, options?.Size, options?.AddCacheTag);
        var filtered = await _hooks.ApplyAsync(slot, baseline, context, cancellationToken).ConfigureAwait(false);
        if (filtered is null || !InlineImage.IsSafeSource(filtered.Url))
        {
            return null;
        }

        var rewritten = filtered.IsUrlRewritten;
        var sizes = filtered.Sizes;
        if (baseline is not null && !string.Equals(filtered.Url, baseline.Url, StringComparison.Ordinal))
        {
            rewritten = true;
            if (ReferenceEquals(sizes, baseline.Sizes))
            {
                sizes = null;
            }
        }

        if (sizes is not null)
        {
            Dictionary<string, string>? safeSizes = null;
            foreach (var (key, value) in sizes)
            {
                if (!InlineImage.IsSafeSource(value))
                {
                    continue;
                }

                safeSizes ??= new Dictionary<string, string>(StringComparer.Ordinal);
                safeSizes[key] = value;
            }

            sizes = safeSizes is { Count: > 0 } ? safeSizes : null;
        }

        return rewritten != filtered.IsUrlRewritten || !ReferenceEquals(sizes, filtered.Sizes)
            ? filtered with { IsUrlRewritten = rewritten, Sizes = sizes }
            : filtered;
    }
}
