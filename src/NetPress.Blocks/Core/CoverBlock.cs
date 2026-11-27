using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>封面使用独立背景层与遮罩；文字及嵌套区块照常经过子区块管线。</summary>
public sealed class CoverBlock : BlockRenderer
{
    internal static readonly string[] Positions = ["top left", "top center", "top right", "center left", "center center", "center right", "bottom left", "bottom center", "bottom right"];
    internal static readonly string[] Tags = ["div", "header", "main", "section", "article", "aside", "footer"];

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var featured = block.GetBoolean("useFeaturedImage");
        var source = featured ? null : block.GetString("src");
        var alt = block.GetString("alt") ?? "";
        var embedVideo = !featured && block.GetString("backgroundType") == "embed-video";
        var video = !featured && block.GetString("backgroundType") == "video";
        if (featured)
        {
            if (await PostData.CurrentAsync(context).ConfigureAwait(false) is { } post &&
                await MediaTextBlock.ResolveFeaturedImageAsync(context, post, block.GetString("size")).ConfigureAwait(false) is { } resolved)
            {
                source = resolved.Url;
                alt = resolved.Alt;
            }
        }
        else if (!embedVideo)
        {
            var media = block.Attrs is { ValueKind: JsonValueKind.Object } mAttrs && mAttrs.TryGetProperty("media", out var mediaProp) && mediaProp.ValueKind == JsonValueKind.Number && mediaProp.TryGetInt64(out var parsedMedia)
                ? parsedMedia
                : (long?)null;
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
                        var size = block.GetString("size");
                        if (string.IsNullOrEmpty(source))
                            source = !string.IsNullOrEmpty(size) && item.Variants.ContainsKey(size) ? library.UrlFor(item, size) : item.Url;
                    }
                }
            }
        }
        var position = block.GetString("contentPosition");
        if (!Positions.Contains(position, StringComparer.Ordinal))
            position = "center center";
        var tag = block.GetString("tagName");
        if (!Tags.Contains(tag, StringComparer.Ordinal))
            tag = "div";
        var html = new StringBuilder();
        var classes = "np-cover has-position-" + position!.Replace(' ', '-') + (block.GetBoolean("isDark", true) ? " is-dark" : " is-light");
        var palette = context.Services.GetService<IThemePalette>();
        var selectedSize = block.GetString("fontSize");
        var hasSelectedSize = palette?.FontSizes.Any(preset => preset.Slug == selectedSize) == true
            || context.WrapperAttributes.Style?.Split(';').Any(static declaration => declaration.StartsWith("font-size:", StringComparison.Ordinal)) == true;
        if (palette?.FontSizes.Any(preset => preset.Slug == "large") != true && !hasSelectedSize)
            classes += " has-default-cover-font";
        html.Append('<').Append(tag).Append(context.Wrapper(classes)).Append('>');
        var filter = video || embedVideo ? null : ImageDuotone.AppendDefinition(html, block, context.Services);
        if (source is { } safe && InlineImage.IsSafeSource(safe))
        {
            var point = FocalPoint(block.Attrs);
            var parallax = block.GetBoolean("hasParallax");
            var repeated = block.GetBoolean("isRepeated");
            var filterCss = filter is null ? "" : "filter:url(#" + filter + ");";
            if (embedVideo)
            {
                var resolver = context.Services.GetService<IEmbedResolver>();
                var embed = resolver switch
                {
                    LocalEmbedResolver local => local.ResolveBackground(safe),
                    null => null,
                    _ => await resolver.ResolveAsync(safe, context.CancellationToken).ConfigureAwait(false),
                };
                if (Uri.TryCreate(embed?.BackgroundPlayerUrl, UriKind.Absolute, out var player) &&
                    player.Scheme == Uri.UriSchemeHttps && player.UserInfo.Length == 0)
                {
                    html.Append("<iframe class=\"np-cover__media np-cover__embed\" aria-hidden=\"true\" tabindex=\"-1\" title=\"")
                        .Append(Html.Escape(embed?.Title ?? "")).Append("\" allow=\"autoplay; fullscreen\" loading=\"lazy\" src=\"")
                        .Append(Html.Escape(player.AbsoluteUri)).Append("\"></iframe>");
                }
            }
            else if (video)
            {
                html.Append("<video class=\"np-cover__media\" autoplay muted loop playsinline aria-hidden=\"true\" src=\"")
                    .Append(Html.Escape(safe)).Append('"');
                if (block.GetString("poster") is { } poster && InlineImage.IsSafeSource(poster))
                    html.Append(" poster=\"").Append(Html.Escape(poster)).Append('"');
                html.Append(" style=\"object-position:").Append(point).Append("\"></video>");
            }
            else if (parallax || repeated)
            {
                if (BlockBackground.CssValue("backgroundImage", JsonNodes.ToElement(new JsonObject { ["url"] = safe })) is { } url)
                {
                    var css = filterCss + "background-image:" + url + ";background-position:" + point
                        + ";background-size:" + (repeated ? "auto" : "cover") + ";background-repeat:" + (repeated ? "repeat" : "no-repeat");
                    html.Append("<div class=\"np-cover__media");
                    if (parallax)
                        html.Append(" np-cover__media--fixed");
                    html.Append('"');
                    if (string.IsNullOrWhiteSpace(alt))
                        html.Append(" aria-hidden=\"true\"");
                    else
                        html.Append(" role=\"img\" aria-label=\"").Append(Html.Escape(alt)).Append('"');
                    html.Append(" style=\"").Append(Html.Escape(css)).Append("\"></div>");
                }
            }
            else
            {
                html.Append("<img class=\"np-cover__media\" alt=\"").Append(Html.Escape(alt)).Append("\" src=\"").Append(Html.Escape(safe))
                    .Append("\" style=\"").Append(filterCss).Append("object-position:").Append(point).Append("\">");
            }
        }

        var overlay = block.GetString("customOverlayColor");
        if (block.GetString("overlayColor") is { Length: > 0 } slug)
            overlay = palette?.Colors.FirstOrDefault(color => color.Slug == slug)?.Value;
        var ratio = Math.Clamp(block.GetInt32("dimRatio", 100), 0, 100);
        var opacity = Math.Floor(ratio / 10d + .5) / 10d;
        html.Append("<span aria-hidden=\"true\" class=\"np-cover__overlay\" style=\"opacity:").Append(opacity.ToString(CultureInfo.InvariantCulture));
        var gradient = block.GetString("customOverlayGradient");
        var preset = block.GetString("overlayGradient");
        if (!BlockGradient.IsValid(gradient) && !string.IsNullOrWhiteSpace(preset))
            gradient = palette?.Gradients.FirstOrDefault(item => item.Slug == preset)?.Value;
        var hasGradient = gradient is not null && BlockGradient.IsValid(gradient);
        // WordPress 保存的渐变会覆盖自动取色，旧封面手选的叠色继续保留。
        var gradientReplacesColor = !block.GetBoolean("isUserOverlayColor", true) && (hasGradient || !string.IsNullOrWhiteSpace(preset));
        var hasOverlayColor = BlockDuotone.TryColor(overlay, out var color) && !gradientReplacesColor;
        if (hasOverlayColor)
            html.Append(";background-color:").Append(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}");
        if (!hasOverlayColor && (hasGradient || !string.IsNullOrWhiteSpace(preset)))
            html.Append(";background-color:transparent");
        if (hasGradient)
            html.Append(";background-image:").Append(Html.Escape(gradient));
        var layout = BlockLayout.Build(context.Definition, context.Attrs);
        var innerClasses = layout is null ? "np-cover__inner" : "np-cover__inner is-layout-" + layout.Mode + " " + layout.ClassName;
        html.Append("\"></span><div class=\"").Append(innerClasses).Append("\">").Append(context.ChildrenHtml.Value).Append("</div></").Append(tag).Append(">\n");
        return new Html(html.ToString());
    }

    private static string FocalPoint(JsonElement? attrs)
    {
        if (attrs is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("focalPoint", out var point) || point.ValueKind != JsonValueKind.Object)
            return "50% 50%";
        return Percent("x") + " " + Percent("y");

        string Percent(string name) => point.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out var n) && double.IsFinite(n)
                ? Math.Floor(Math.Clamp(n, 0, 1) * 100 + .5).ToString(CultureInfo.InvariantCulture) + "%"
                : "50%";
    }
}
