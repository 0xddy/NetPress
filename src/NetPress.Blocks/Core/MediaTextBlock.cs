using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Media;

namespace NetPress.Blocks;

/// <summary>媒体与文字使用独立媒体区和可嵌套正文；特色图在当前文章上下文中解析。</summary>
public sealed class MediaTextBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var featured = block.GetBoolean("useFeaturedImage");
        var video = !featured && block.GetString("mediaType") == "video";
        long? media = null;
        var source = featured ? null : block.GetString("mediaUrl");
        var alt = block.GetString("mediaAlt") ?? "";
        if (featured)
        {
            if (await PostData.CurrentAsync(context).ConfigureAwait(false) is { } post)
            {
                var resolved = await ResolveFeaturedImageAsync(context, post, block.GetString("mediaSizeSlug")).ConfigureAwait(false);
                if (resolved is not null)
                {
                    source = resolved.Url;
                    alt = resolved.Alt;
                    media = resolved.MediaId;
                }
            }
        }
        else
        {
            media = context.Attrs.TryGetProperty("mediaId", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value > 0 ? value : null;
            if (media is > 0)
            {
                context.AddCacheTag("media:" + media.Value.ToString(CultureInfo.InvariantCulture));
                if (context.Services.GetService<IMediaLibrary>() is { } library)
                {
                    var scope = context.Context.GetValueOrDefault(MediaReadScope.Key) as MediaReadScope;
                    var item = scope is not null
                        ? await scope.ReadAsync(context, media.Value).ConfigureAwait(false)
                        : await library.GetAsync(media.Value, context.CancellationToken).ConfigureAwait(false);
                    if (item is not null)
                    {
                        var size = block.GetString("mediaSizeSlug");
                        if (string.IsNullOrEmpty(source))
                            source = !video && !string.IsNullOrEmpty(size) && item.Variants.ContainsKey(size) ? library.UrlFor(item, size) : item.Url;
                    }
                }
            }
        }
        var right = block.GetString("mediaPosition") == "right";
        var classes = "np-media-text" + (right ? " has-media-on-the-right" : "") +
            (block.GetBoolean("isStackedOnMobile", true) ? " is-stacked-on-mobile" : "") +
            (block.GetBoolean("imageFill") ? " is-image-fill-element" : "");
        if (block.GetString("verticalAlignment") is ("top" or "center" or "bottom") and var alignment)
            classes += " is-vertically-aligned-" + alignment;
        var width = Number(context.Attrs, "mediaWidth", 50, 0, 100).ToString("0.####", CultureInfo.InvariantCulture) + "%";
        var columns = right ? "auto " + width : width + " auto";
        var styles = string.IsNullOrEmpty(context.WrapperAttributes.Style) ? "" : context.WrapperAttributes.Style.TrimEnd(';') + ";";
        var wrapper = context.WrapperAttributes with { Style = styles + "grid-template-columns:" + columns };
        var figure = new StringBuilder("<figure class=\"np-media-text__media\">");
        if (source is { Length: > 0 } safe && InlineImage.IsSafeSource(safe))
        {
            var link = video || featured ? null : BlockSchema.NavigationUrl(block.GetString("href"));
            if (link is not null)
            {
                figure.Append("<a href=\"").Append(Html.Escape(link)).Append('"');
                if (block.GetString("linkTarget") is { Length: > 0 } target)
                    figure.Append(" target=\"").Append(Html.Escape(target)).Append('"');
                var relations = (block.GetString("rel") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Where(static token => !token.Equals("opener", StringComparison.OrdinalIgnoreCase));
                if (block.GetString("linkTarget") == "_blank")
                    relations = relations.Append("noopener");
                var rel = string.Join(' ', relations.Distinct(StringComparer.OrdinalIgnoreCase));
                if (rel.Length > 0)
                    figure.Append(" rel=\"").Append(Html.Escape(rel)).Append('"');
                if (block.GetString("linkClass") is { Length: > 0 } linkClass)
                    figure.Append(" class=\"").Append(Html.Escape(linkClass)).Append('"');
                figure.Append('>');
            }
            if (video)
            {
                figure.Append("<video controls src=\"").Append(Html.Escape(safe)).Append("\"></video>");
            }
            else
            {
                figure.Append("<img src=\"").Append(Html.Escape(safe)).Append("\" alt=\"").Append(Html.Escape(alt)).Append('"');
                if (media is > 0)
                    figure.Append(" class=\"wp-image-").Append(media.Value.ToString(CultureInfo.InvariantCulture)).Append('"');
                if (block.GetBoolean("imageFill"))
                    figure.Append(" style=\"object-position:").Append(Point(context.Attrs)).Append('"');
                figure.Append('>');
            }
            if (link is not null)
                figure.Append("</a>");
        }
        figure.Append("</figure>");
        var content = "<div class=\"np-media-text__content\">" + context.ChildrenHtml.Value + "</div>";
        return new Html("<div" + wrapper.ToAttributes(classes) + ">" + (right ? content + figure : figure + content) + "</div>\n");
    }

    internal static async ValueTask<FeaturedImage?> ResolveFeaturedImageAsync(BlockRenderContext context, Content post, string? size)
    {
        var library = context.Services.GetService<IMediaLibrary>();
        MediaItem? preloaded = null;
        var hasPreloaded = false;
        if (post.FeaturedMediaId is { } mediaId && context.Context.GetValueOrDefault(MediaReadScope.Key) is MediaReadScope scope)
        {
            context.AddCacheTag("media:" + mediaId.ToString(CultureInfo.InvariantCulture));
            preloaded = await scope.ReadAsync(context, mediaId).ConfigureAwait(false);
            hasPreloaded = true;
        }

        if (context.Services.GetService<IFeaturedImageResolver>() is { } resolver)
        {
            return await resolver.ResolveAsync(post, new FeaturedImageResolveOptions
            {
                Size = size,
                PreloadedMedia = preloaded,
                HasPreloadedMedia = hasPreloaded,
                AddCacheTag = context.AddCacheTag,
            }, context.CancellationToken).ConfigureAwait(false);
        }

        if (post.FeaturedMediaId is { } id && !hasPreloaded)
        {
            context.AddCacheTag("media:" + id.ToString(CultureInfo.InvariantCulture));
            if (library is not null)
            {
                preloaded = await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
            }
        }

        return FeaturedImage.From(post, preloaded, library is null ? null : library.UrlFor, size);
    }

    private static string Point(JsonElement attrs)
    {
        if (!attrs.TryGetProperty("focalPoint", out var point) || point.ValueKind != JsonValueKind.Object)
            return "50% 50%";
        return Math.Round(Number(point, "x", .5, 0, 1) * 100, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + "% " +
            Math.Round(Number(point, "y", .5, 0, 1) * 100, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + "%";
    }

    private static double Number(JsonElement attrs, string name, double fallback, double min, double max) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) && double.IsFinite(number) ? Math.Clamp(number, min, max) : fallback;
}
