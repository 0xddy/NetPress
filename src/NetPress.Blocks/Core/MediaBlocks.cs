using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Localization;
using NetPress.Media;

namespace NetPress.Blocks;

/// <summary>图集的属性。</summary>
/// <param name="Items">媒体 ID，按展示顺序。</param>
/// <param name="Columns">列数 1–8（只输出成 <c>data-columns</c>，具体栅格由主题样式决定）。</param>
/// <param name="Caption">说明（行内富文本，原样输出）。</param>
public sealed record GalleryAttrs(IReadOnlyList<long>? Items, int? Columns, string? Caption)
{
    /// <summary>图库导航按钮显示图标、文字或两者。</summary>
    public string? NavigationButtonType { get; init; }
}

/// <summary>
/// <c>core/gallery</c> 的渲染器：<c>&lt;figure class="np-gallery" data-columns="3"&gt;</c> 里每张图一个
/// <c>&lt;figure class="np-gallery__item"&gt;</c>。媒体 ID 逐个查媒体库取地址与替代文本，查不到的跳过；
/// 每个 ID 加一条 <c>media:{id}</c> 缓存失效标签，媒体改名或删除时这块输出自然失效。一张都没有时不输出。
/// </summary>
public sealed class GalleryBlock : BlockRenderer<GalleryAttrs>
{
    internal const string MediaContextKey = "netpress/core-gallery-media";

    internal sealed record MediaLookup(HashSet<long> Requested, IReadOnlyDictionary<long, MediaItem> Found);

    internal static bool IsAttachedMedia(Block block) => block.Type == "core/gallery" && block.Attrs is { ValueKind: JsonValueKind.Object } attrs
        && attrs.TryGetProperty("dynamicContent", out var dynamic) && dynamic.ValueKind == JsonValueKind.Object
        && dynamic.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String && source.GetString() == "core/attached-media";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<GalleryAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsAttachedMedia(context.Block))
        {
            if (await PostData.CurrentAsync(context.Inner).ConfigureAwait(false) is not { } owner || context.Services.GetService<IMediaLibrary>() is not { } mediaLibrary)
                return Html.Empty;
            context.Inner.AddCacheTag(MediaHooks.AttachmentCollectionTag(owner.Id));
            var source = context.Block.Attrs!.Value.GetProperty("dynamicContent");
            var hasArgs = source.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Object;
            var title = hasArgs && args.TryGetProperty("orderBy", out var orderBy) && orderBy.ValueKind == JsonValueKind.String && orderBy.GetString() == "title";
            var ascending = hasArgs && args.TryGetProperty("order", out var order) && order.ValueKind == JsonValueKind.String && order.GetString() == "asc";
            var mediaPage = await mediaLibrary.QueryAsync(new MediaQuery { AttachedTo = owner.Id, MimePrefix = "image/", PageSize = 100, OrderByTitle = title, Ascending = ascending }, context.CancellationToken).ConfigureAwait(false);
            var images = new List<Block>();
            foreach (var image in mediaPage.Items)
            {
                context.Inner.AddCacheTag("media:" + image.Id.ToString(CultureInfo.InvariantCulture));
                var attrs = new System.Text.Json.Nodes.JsonObject
                {
                    ["media"] = image.Id,
                    ["url"] = image.Url,
                    ["alt"] = image.Alt,
                    ["caption"] = image.Caption,
                    ["size"] = context.Block.GetString("sizeSlug") ?? "large",
                    ["linkTo"] = context.Block.GetString("linkTo") ?? "none",
                    ["target"] = context.Block.GetString("linkTarget"),
                    ["aspectRatio"] = context.Block.GetString("aspectRatio") ?? "auto",
                    ["scale"] = context.Block.GetString("aspectRatio") is not (null or "auto") ? "cover" : null,
                };
                using var json = JsonDocument.Parse(attrs.ToJsonString());
                images.Add(new Block { Type = "core/image", Attrs = json.RootElement.Clone() });
            }
            if (images.Count == 0 && !context.Inner.Options.Preview)
                return Html.Empty;
            var dynamicHtml = await context.Inner.RenderContentAsync(new BlockTree { Blocks = images }, new Dictionary<string, object?>
            {
                [MediaContextKey] = new MediaLookup([.. mediaPage.Items.Select(static image => image.Id)], mediaPage.Items.ToDictionary(static image => image.Id)),
            }).ConfigureAwait(false);
            var dynamicFigure = Figure(context, images.Count, PostData.PreviewIdentity(context.Inner, owner)).Append(dynamicHtml.Value);
            if (context.TypedAttrs?.Caption is { Length: > 0 } description)
                dynamicFigure.Append("<figcaption>").Append(description).Append("</figcaption>");
            return new Html(dynamicFigure.Append("</figure>\n").ToString());
        }
        if (context.Block.Children.Count > 0)
        {
            // 新文档以独立图片区块为准，按批读取附件后仍逐个执行正常区块渲染和绑定。
            var ids = new HashSet<long>();
            foreach (var child in context.Block.Children)
            {
                if (child.Type == "core/image" && child.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
                    attrs.TryGetProperty("media", out var mediaId) && mediaId.ValueKind == JsonValueKind.Number &&
                    mediaId.TryGetInt64(out var id) && id > 0)
                {
                    ids.Add(id);
                }
            }
            var extras = new Dictionary<string, object?>();
            var mediaLibrary = context.Services.GetService<IMediaLibrary>();
            IReadOnlyDictionary<long, MediaItem> matches = mediaLibrary is not null && ids.Count > 0
                ? await mediaLibrary.ForIdsAsync([.. ids], context.CancellationToken).ConfigureAwait(false)
                : new Dictionary<long, MediaItem>();
            extras[MediaContextKey] = new MediaLookup(ids, matches);
            var children = await context.RenderChildrenAsync(extras).ConfigureAwait(false);
            if (children.IsEmpty)
                return Html.Empty;
            var native = Figure(context, context.Block.Children.Count).Append(children.Value);
            if (context.TypedAttrs?.Caption is { Length: > 0 } description)
                native.Append("<figcaption>").Append(description).Append("</figcaption>");
            return new Html(native.Append("</figure>\n").ToString());
        }
        if (context.TypedAttrs?.Items is not { Count: > 0 } items || context.Services.GetService<IMediaLibrary>() is not { } library)
        {
            return Html.Empty;
        }

        var found = new List<MediaItem>(items.Count);
        var media = await library.ForIdsAsync(items, context.CancellationToken).ConfigureAwait(false);
        foreach (var id in items)
        {
            context.Inner.AddCacheTag($"media:{id.ToString(CultureInfo.InvariantCulture)}");
            if (media.TryGetValue(id, out var item))
            {
                found.Add(item);
            }
        }

        if (found.Count == 0)
        {
            return Html.Empty;
        }
        if (context.Block.GetBoolean("randomOrder") && !context.Options.Preview)
            Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(found));

        var columns = Math.Clamp(context.TypedAttrs.Columns ?? 3, 1, 8);
        var html = new StringBuilder(128 + (found.Count * 96));
        html.Append("<figure").Append(context.Wrapper("np-gallery")).Append(" data-columns=\"").Append(columns.ToString(CultureInfo.InvariantCulture)).Append("\">");
        foreach (var item in found)
        {
            html.Append("<figure class=\"np-gallery__item\"><img src=\"").Append(Html.Escape(item.Url))
                .Append("\" alt=\"").Append(Html.Escape(item.Alt))
                .Append("\" loading=\"lazy\" decoding=\"async\"></figure>");
        }

        if (context.TypedAttrs.Caption is { Length: > 0 } caption)
        {
            html.Append("<figcaption>").Append(caption).Append("</figcaption>");
        }

        return new Html(html.Append("</figure>\n").ToString());
    }

    private static StringBuilder Figure(BlockRenderContext<GalleryAttrs> context, int count, string identity = "")
    {
        var mode = context.TypedAttrs?.NavigationButtonType;
        var text = PostData.Translator(context.Services);
        var columns = Math.Clamp(context.TypedAttrs?.Columns ?? Math.Min(3, count), 1, 8).ToString(CultureInfo.InvariantCulture);
        var wrapper = context.WrapperAttributes;
        var style = "--np-gallery-columns:" + columns + ";" + wrapper.Style;
        var classes = context.Block.GetBoolean("imageCrop", true) ? "np-gallery is-cropped" : "np-gallery";
        return new StringBuilder("<figure").Append((wrapper with { Style = style }).ToAttributes(classes)).Append(identity).Append(" data-columns=\"")
            .Append(columns)
            .Append("\" data-np-gallery-nav=\"").Append(mode is "text" or "both" ? mode : "icon")
            .Append("\" data-previous-label=\"").Append(Html.Escape(text[I18n.Mark("Gallery.PreviousImage")].Value))
            .Append("\" data-next-label=\"").Append(Html.Escape(text[I18n.Mark("Gallery.NextImage")].Value))
            .Append("\" data-enlarge-label=\"").Append(Html.Escape(text[I18n.Mark("Gallery.EnlargeImageAt")].Value))
            .Append("\" data-enlarged-label=\"").Append(Html.Escape(text[I18n.Mark("Gallery.EnlargedImageAt")].Value))
            .Append("\" data-enlarged-alt-label=\"").Append(Html.Escape(text[I18n.Mark("Gallery.EnlargedImageAtWithAlt")].Value)).Append("\">");
    }
}

/// <summary>视频的属性。</summary>
/// <param name="Media">媒体 ID；有就用媒体库里的地址。</param>
/// <param name="Src">外部地址；<paramref name="Media"/> 取不到时用它。</param>
/// <param name="Poster">封面图地址。</param>
/// <param name="Autoplay">自动播放。</param>
/// <param name="Loop">循环。</param>
/// <param name="Muted">静音。</param>
/// <param name="Controls">显示播放控件。</param>
public sealed record VideoAttrs(long? Media, string? Src, string? Poster, bool? Autoplay, bool? Loop, bool? Muted, bool? Controls)
{
    /// <summary>视频说明，保存时按行内富文本清洗。</summary>
    public string? Caption { get; init; }

    /// <summary>WebVTT 文字音轨；保留未知存储值，只渲染支持的类型与地址。</summary>
    public JsonElement? Tracks { get; init; }

    /// <summary>移动端内联播放；旧记录未声明时保留原来的开启行为。</summary>
    public bool? PlaysInline { get; init; }

    /// <summary>显式预加载策略，仅接受 none、metadata、auto。</summary>
    public string? Preload { get; init; }

    /// <summary>没有视频地址时保留用于排版的空框。</summary>
    public bool? KeepEmptyFrame { get; init; }
}

/// <summary>
/// <c>core/video</c> 的渲染器：<c>&lt;figure class="np-video"&gt;&lt;video …&gt;&lt;/video&gt;&lt;/figure&gt;</c>。
/// 布尔属性只在为真时出现；旧记录默认开启 <c>playsinline</c>，预加载仅在显式设置时输出。
/// 没有地址时，只有显式保留空框的区块才输出 <c>figure</c>。
/// </summary>
public sealed class VideoBlock : BlockRenderer<VideoAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<VideoAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.TypedAttrs;
        var source = "";
        var poster = attrs?.Poster;
        if (attrs?.Media is { } id && id > 0 && context.Services.GetService<IMediaLibrary>() is { } library)
        {
            context.Inner.AddCacheTag($"media:{id.ToString(CultureInfo.InvariantCulture)}");
            var item = await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
            if (item?.AnimatedVideoUrl is { } animation)
            {
                source = animation;
                poster ??= item.AnimatedVideoPosterUrl;
            }
            else if (item is not null && item.MimeType != "image/gif")
            {
                source = item.Url;
            }
        }

        if (source.Length == 0)
        {
            source = attrs?.Src ?? "";
        }

        if (source.Length == 0)
        {
            return attrs?.KeepEmptyFrame == true ? new Html($"<figure{context.Wrapper("np-video")}></figure>\n") : Html.Empty;
        }

        var html = new StringBuilder(192);
        html.Append("<figure").Append(context.Wrapper("np-video")).Append("><video src=\"").Append(Html.Escape(source)).Append('"');
        if (poster is { Length: > 0 })
        {
            html.Append(" poster=\"").Append(Html.Escape(poster)).Append('"');
        }

        var width = context.Inner.Block.GetInt32("width");
        var height = context.Inner.Block.GetInt32("height");
        if (width > 0)
        {
            html.Append(" width=\"").Append(width.ToString(CultureInfo.InvariantCulture)).Append('"');
        }
        if (height > 0)
        {
            html.Append(" height=\"").Append(height.ToString(CultureInfo.InvariantCulture)).Append('"');
        }
        if (width > 0 && height > 0)
        {
            html.Append(" style=\"aspect-ratio:").Append(width.ToString(CultureInfo.InvariantCulture)).Append(" / ").Append(height.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (attrs?.Controls != false)
        {
            html.Append(" controls");
        }

        if (attrs?.Autoplay == true)
        {
            html.Append(" autoplay");
        }

        if (attrs?.Loop == true)
        {
            html.Append(" loop");
        }

        if (attrs?.Muted == true)
        {
            html.Append(" muted");
        }

        if (attrs?.PlaysInline != false)
        {
            html.Append(" playsinline");
        }

        if (attrs?.Preload is "none" or "metadata" or "auto")
        {
            html.Append(" preload=\"").Append(attrs.Preload).Append('"');
        }

        html.Append('>');
        AppendTracks(html, attrs?.Tracks);
        html.Append("</video>");
        if (!string.IsNullOrEmpty(attrs?.Caption))
        {
            html.Append("<figcaption>").Append(attrs.Caption).Append("</figcaption>");
        }

        return new Html(html.Append("</figure>\n").ToString());
    }

    private static void AppendTracks(StringBuilder html, JsonElement? tracks)
    {
        if (tracks is not { ValueKind: JsonValueKind.Array } items)
        {
            return;
        }

        var hasDefault = false;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || TrackString(item, "src") is not { } source ||
                BlockSchema.NavigationUrl(source) is not { } url || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var kind = TrackString(item, "kind") ?? "subtitles";
            if (kind is not ("subtitles" or "captions" or "descriptions" or "chapters" or "metadata"))
            {
                continue;
            }

            html.Append("<track src=\"").Append(Html.Escape(url)).Append("\" kind=\"").Append(kind).Append('"');
            if (TrackString(item, "label") is { Length: > 0 } label)
            {
                html.Append(" label=\"").Append(Html.Escape(label)).Append('"');
            }

            if (TrackString(item, "srcLang") is { Length: > 0 } language)
            {
                html.Append(" srclang=\"").Append(Html.Escape(language)).Append('"');
            }

            if (!hasDefault && item.TryGetProperty("default", out var selected) && selected.ValueKind == JsonValueKind.True)
            {
                html.Append(" default");
                hasDefault = true;
            }

            html.Append('>');
        }
    }

    private static string? TrackString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

}

/// <summary>嵌入的属性。</summary>
/// <param name="Url">用户贴的地址。</param>
/// <param name="Provider">编辑器插入时记下的提供者名；渲染时只作参考，真正的提供者由 <see cref="IEmbedResolver"/> 重新判定。</param>
public sealed record EmbedAttrs(string? Url, string? Provider)
{
    /// <summary>说明文字，与原生 figcaption 通过富文本字段往返。</summary>
    public string? Caption { get; set; }

    /// <summary>提供者和主题均支持时采用响应式视频尺寸。</summary>
    public bool? AllowResponsive { get; set; }

    /// <summary>仅对解析时的地址有效的播放器类型和尺寸。</summary>
    public JsonElement? Playback { get; set; }
}

/// <summary>
/// <c>core/embed</c> 的渲染器：地址交给 <see cref="IEmbedResolver"/> 校验并生成媒体标记
/// （<c>&lt;figure class="np-embed np-embed--{提供者}"&gt;</c>），不信任存储里的任何 HTML。
/// 无法解析的地址渲染成一个新窗口打开的链接，什么都没给时不输出。
/// </summary>
public sealed class EmbedBlock : BlockRenderer<EmbedAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<EmbedAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Inner.AddCacheTag("contents");
        if (string.IsNullOrWhiteSpace(context.TypedAttrs?.Url))
        {
            return Html.Empty;
        }

        if (BlockSchema.NavigationUrl(context.TypedAttrs.Url) is not { } url)
        {
            return new Html($"<p{context.Wrapper()}>{Html.Escape(context.TypedAttrs.Url)}</p>\n");
        }

        var caption = context.TypedAttrs.Caption is { Length: > 0 } text
            ? "<figcaption class=\"wp-element-caption\">" + AudioBlock.Caption(context.Inner, text) + "</figcaption>" : "";
        if (context.Services.GetService<IEmbedResolver>() is { } resolver
            && await resolver.ResolveAsync(url, context.CancellationToken).ConfigureAwait(false) is { } embed)
        {
            var wrapper = context.WrapperAttributes;
            var sizing = "";
            if (embed.Provider == "wordpress")
            {
                context.Services.GetService<EmbedAssets>()?.Enqueue();
                if (context.TypedAttrs.AllowResponsive != false)
                {
                    sizing = " np-embed--responsive";
                }
            }
            else if (embed.Provider == DiscoveredEmbedResolver.Provider)
            {
                if (embed.Playback is not { } playback)
                {
                    sizing = " np-embed--photo";
                }
                else
                {
                    context.Services.GetService<EmbedAssets>()?.Enqueue();
                    if (context.TypedAttrs.AllowResponsive != false && playback.Aspect is { } ratio)
                        wrapper = wrapper with { Style = wrapper.Style + ";--np-embed-ratio:" + ratio.Replace('-', '/') };
                    else
                        sizing = " np-embed--fixed";
                }
            }
            else if (embed.Provider == "mixcloud" && EmbedResolver.IsMixcloudShow(embed.Url))
            {
                sizing = context.TypedAttrs.AllowResponsive != false ? " np-embed--mixcloud-responsive" : " np-embed--rich";
            }
            else if (embed.Provider is "mixcloud" or "reverbnation" || PublicationEmbedSource.IsProvider(embed.Provider))
            {
                sizing = " np-embed--fixed";
            }
            else if (SocialEmbedResolver.IsProvider(embed.Provider))
            {
                context.Services.GetService<EmbedAssets>()?.EnqueueSocial();
                sizing = " np-embed--fixed np-embed--social";
            }
            else if (embed.Provider is "flickr" or "cloudup")
            {
                sizing = embed.Provider == "flickr" && VisualEmbedResolver.IsFlickrAlbum(embed.Url)
                    ? " np-embed--fixed np-embed--flickr-album" : " np-embed--photo";
            }
            else
            {
                var speakerDeck = embed.Provider == "speaker-deck";
                var playback = speakerDeck || embed.Provider is "youtube" or "tiktok" or "vimeo" or "spotify" or "soundcloud" or "ted" or "videopress" or "wordpress-tv" or "pocket-casts"
                    ? EmbedPlayback.Read(context.TypedAttrs.Playback, context.TypedAttrs.Url) : null;
                if (playback is null && embed.Provider == "tiktok")
                    playback = EmbedResolver.TikTokPlayback(embed.Url);
                if (playback is null && embed.Provider == "youtube" && EmbedResolver.IsYouTubeVariant(embed.Url) &&
                    context.Services.GetService<IEmbedPlaybackReader>() is { } reader)
                {
                    // 从原版 WXR 迁入的块只有 URL 和尺寸偏好。固定模式仍需播放器的原始宽高。
                    try
                    {
                        playback = await reader.ReadAsync(embed, context.CancellationToken).ConfigureAwait(false);
                    }
                    catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    {
                        // 播放器暂不可用时仍保留来源及导入的比例类。
                    }
                }
                if (playback is null && embed.Provider == "wordpress-tv" && context.Services.GetService<WordPressTvEmbedResolver>() is { } wordPressTv)
                    playback = await wordPressTv.PlaybackAsync(embed.Url, context.CancellationToken).ConfigureAwait(false);
                if (playback is null && speakerDeck && context.Services.GetService<VisualEmbedResolver>() is { } visual)
                    playback = await visual.PlaybackAsync(embed.Url, context.CancellationToken).ConfigureAwait(false);
                var soundCloud = embed.Provider == "soundcloud";
                var sizingPlayback = (soundCloud || speakerDeck) && playback is not null ? playback with { Kind = "video" } : playback;
                var aspect = sizingPlayback?.Aspect;
                var rich = !soundCloud && !speakerDeck && (playback?.Kind ?? (embed.Provider is "spotify" or "pocket-casts" ? "rich" : "video")) == "rich";
                var spotifyResponsive = rich && embed.Provider == "spotify" && context.TypedAttrs.AllowResponsive != false;
                if (rich)
                {
                    sizing = spotifyResponsive ? " np-embed--spotify-responsive" : " np-embed--rich";
                }
                else if (context.TypedAttrs.AllowResponsive == false || (aspect is null &&
                    (playback is { Width: > 0 } || (soundCloud && !wrapper.Classes.Contains("wp-has-aspect-ratio")))))
                {
                    sizing = " np-embed--fixed";
                }
                if (playback is { Width: > 0 } size)
                {
                    var capVideoWidth = speakerDeck || embed.Provider is "ted" or "videopress" or "wordpress-tv";
                    var width = capVideoWidth || soundCloud ? Math.Min(500, size.Width) : size.Width;
                    var height = capVideoWidth ? (int)Math.Round((double)width * size.Height / size.Width) : size.Height;
                    var css = FormattableString.Invariant($";--np-embed-width:{width}px;--np-embed-height:{height}px");
                    if (aspect is { } ratio)
                        css += ";--np-embed-ratio:" + ratio.Replace('-', '/');
                    wrapper = wrapper with { Style = wrapper.Style + css };
                    sizing += " np-embed--has-size";
                }
            }
            return new Html($"<figure{wrapper.ToAttributes($"np-embed np-embed--{embed.Provider}{sizing}")}>{embed.Html.Value}{caption}</figure>\n");
        }

        var escaped = Html.Escape(url);
        var link = $"<a href=\"{escaped}\" rel=\"noopener noreferrer\" target=\"_blank\">{escaped}</a>";
        return new Html(caption.Length == 0 ? $"<p{context.Wrapper()}>{link}</p>\n" :
            $"<figure{context.Wrapper("np-embed")}><p>{link}</p>{caption}</figure>\n");
    }
}
