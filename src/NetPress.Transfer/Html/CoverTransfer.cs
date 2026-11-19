using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>封面只投影标准保存属性；媒体层与内层容器不作为子区块导入。</summary>
internal static partial class CoverTransfer
{
    private static readonly string[] Positions = ["top left", "top center", "top right", "center left", "center center", "center right", "bottom left", "bottom center", "bottom right"];

    internal static JsonObject Import(JsonObject? source, IElement? shell, HtmlConvertOptions options)
    {
        var native = source?.DeepClone() as JsonObject ?? new JsonObject();
        // 封面使用独立的数值高度与单位，本站通用支持使用 CSS 长度。
        if (Number(native["minHeight"]) is > 0 and var height)
            native["minHeight"] = height.ToString(CultureInfo.InvariantCulture) + (Text(native["minHeightUnit"]) ?? "px");
        var result = TextBlockTransfer.ImportGroup(native, null);
        if (Text(native["align"]) is ("left" or "center" or "right" or "wide" or "full") and var align)
            result["align"] = align;
        foreach (var key in new[] { "position", "minWidth", "backgroundColor", "customBackgroundColor", "gradient", "customGradient" })
            result.Remove(key);
        var mediaElement = shell?.Children.FirstOrDefault(static element => element.ClassList.Contains("wp-block-cover__image-background") || element.ClassList.Contains("wp-block-cover__video-background"));
        var embed = Text(source?["backgroundType"]) == "embed-video" || mediaElement?.ClassList.Contains("wp-block-cover__embed-background") == true;
        var url = Text(source?["url"]) ?? Text(source?["src"]) ?? (embed ? mediaElement?.QuerySelector(".wp-block-embed__wrapper")?.TextContent.Trim() : mediaElement?.GetAttribute("src"));
        if ((embed ? EmbedUrl(url) : MediaUrl(url)) is { } safe)
        {
            var rewritten = options.RewriteUrl?.Invoke(safe) ?? safe;
            if ((embed ? EmbedUrl(rewritten) : MediaUrl(rewritten)) is { } valid)
                result["src"] = valid;
        }
        var id = Number(source?["id"] ?? source?["media"]);
        if (!embed && id is > 0 && id <= long.MaxValue && options.MapMediaId?.Invoke((long)id.Value) is > 0 and var mapped)
            result["media"] = mapped;
        var alt = Text(source?["alt"]) ?? mediaElement?.GetAttribute("alt") ?? mediaElement?.GetAttribute("aria-label");
        if (!string.IsNullOrEmpty(alt))
            result["alt"] = alt;
        if (Text(source?["sizeSlug"] ?? source?["size"]) is { Length: > 0 } size)
            result["size"] = size;
        if (embed)
        {
            result["backgroundType"] = "embed-video";
        }
        else if (Text(source?["backgroundType"]) == "video" || mediaElement?.LocalName == "video")
        {
            result["backgroundType"] = "video";
            // WordPress 从 video 的 HTML 属性读取海报；本站原生属性仅用于无外壳的导出投影。
            var poster = shell is null ? Text(source?["poster"]) : mediaElement?.LocalName == "video" ? mediaElement.GetAttribute("poster") : null;
            if (InlineImage.IsSafeSource(poster))
            {
                var rewritten = options.RewriteUrl?.Invoke(poster) ?? poster;
                if (InlineImage.IsSafeSource(rewritten))
                    result["poster"] = rewritten;
            }
        }
        foreach (var key in new[] { "hasParallax", "isRepeated", "useFeaturedImage" })
        {
            if (Flag(source?[key]) == true)
                result[key] = true;
        }
        if (Flag(source?["isDark"]) == false)
            result["isDark"] = false;
        if (Flag(source?["isUserOverlayColor"]) is { } manualOverlay)
            result["isUserOverlayColor"] = manualOverlay;
        if (Number(source?["dimRatio"]) is >= 0 and <= 100 and var ratio)
            result["dimRatio"] = (int)ratio;
        if (Text(source?["contentPosition"]) is { } position && Positions.Contains(position, StringComparer.Ordinal) && position != "center center")
            result["contentPosition"] = position;
        if (Text(source?["overlayColor"]) is { } slug && SlugPattern().IsMatch(slug))
            result["overlayColor"] = slug;
        if (Text(source?["customOverlayColor"]) is { } color && BlockDuotone.TryColor(color, out _))
            result["customOverlayColor"] = color;
        if (Text(source?["overlayGradient"] ?? source?["gradient"]) is { } gradient && SlugPattern().IsMatch(gradient))
            result["overlayGradient"] = gradient;
        if (Text(source?["customOverlayGradient"] ?? source?["customGradient"]) is { } customGradient && BlockGradient.IsValid(customGradient))
            result["customOverlayGradient"] = customGradient;
        if (source?["focalPoint"] is JsonObject point && Number(point["x"]) is >= 0 and <= 1 and var x && Number(point["y"]) is >= 0 and <= 1 and var y)
            result["focalPoint"] = new JsonObject { ["x"] = x, ["y"] = y };
        ImageTransfer.Import(result, source);
        foreach (var dimension in new[] { "width", "height" })
            result.Remove(dimension);
        // 本站原生双色属性也可用于标准导出，校验交给图片共享投影。
        if (source?["duotone"] is JsonArray pair && pair.Count == 2 && BlockDuotone.TryColor(Text(pair[0]), out _) && BlockDuotone.TryColor(Text(pair[1]), out _))
            result["duotone"] = pair.DeepClone();
        if (Text(source?["duotonePreset"]) is { } preset && SlugPattern().IsMatch(preset))
            result["duotonePreset"] = preset;
        return result;
    }

    internal static (string? Attributes, string Html) Export(Block block, IElement? rendered, string children, string? mediaSource = null)
    {
        var raw = block.Attrs is { ValueKind: JsonValueKind.Object } attrs ? JsonNode.Parse(attrs.GetRawText()) as JsonObject : null;
        // 旧本站正文的根节点渐变不是 WordPress 封面的遮罩属性。
        raw?.Remove("gradient");
        raw?.Remove("customGradient");
        var native = Import(raw, null, HtmlConvertOptions.Default);
        // 通用样式沿用分组的白名单投影，再替换为封面自己的外壳。
        var group = HtmlBlockConverter.Make("core/group", native);
        var saved = TextBlockTransfer.Export(group, groupContent: "", includeAspectRatio: true);
        var wp = saved.Attributes is null ? new JsonObject() : JsonNode.Parse(saved.Attributes)!.AsObject();
        using var document = new HtmlParser().ParseDocument(saved.Html);
        var shell = document.Body!.FirstElementChild!;
        shell.SetAttribute("class", (shell.GetAttribute("class") ?? "wp-block-group").Replace("wp-block-group", "wp-block-cover", StringComparison.Ordinal));
        var classes = new List<string> { shell.GetAttribute("class")! };
        if (Text(native["align"]) is ("left" or "center" or "right") and var inlineAlign)
        {
            wp["align"] = inlineAlign;
            classes.Add("align" + inlineAlign);
        }
        var featured = block.GetBoolean("useFeaturedImage");
        var video = block.GetString("backgroundType") == "video";
        var embed = block.GetString("backgroundType") == "embed-video";
        var parallax = block.GetBoolean("hasParallax");
        var repeated = block.GetBoolean("isRepeated");
        if (!block.GetBoolean("isDark", true))
            classes.Add("is-light");
        if (parallax)
            classes.Add("has-parallax");
        if (repeated)
            classes.Add("is-repeated");
        var position = Text(native["contentPosition"]);
        if (position is not null)
        { classes.Add("has-custom-content-position"); classes.Add("is-position-" + position.Replace(' ', '-')); }
        shell.SetAttribute("class", string.Join(' ', classes));
        // 外部视频保存页面地址，不使用运行时播放器地址或媒体库附件。
        var source = embed ? EmbedUrl(block.GetString("src")) : MediaUrl(block.GetString("src")) ?? MediaUrl(mediaSource) ?? MediaUrl(rendered?.QuerySelector(".np-cover__media")?.GetAttribute("src"));
        if (source is not null && (!featured || embed))
            wp["url"] = source;
        if (!embed && block.GetInt32("media") is > 0 and var id)
            wp["id"] = id;
        if (block.GetString("alt") is { Length: > 0 } alt)
            wp["alt"] = alt;
        foreach (var key in new[] { "useFeaturedImage", "hasParallax", "isRepeated", "isDark", "backgroundType", "size", "contentPosition", "focalPoint", "overlayColor", "customOverlayColor", "isUserOverlayColor" })
        {
            if (native[key] is { } value)
                wp[key == "size" ? "sizeSlug" : key] = value.DeepClone();
        }
        var gradient = Text(native["overlayGradient"]);
        var customGradient = Text(native["customOverlayGradient"]);
        if (gradient is not null)
            wp["gradient"] = gradient;
        if (customGradient is not null)
            wp["customGradient"] = customGradient;
        var ratio = Math.Clamp(block.GetInt32("dimRatio", 100), 0, 100);
        if (ratio != 100)
            wp["dimRatio"] = ratio;
        if (Text(native["minHeight"]) is { } height && HeightPattern().Match(height) is { Success: true } match)
        {
            wp["minHeight"] = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (match.Groups[2].Value != "px")
                wp["minHeightUnit"] = match.Groups[2].Value;
            if (wp["style"] is JsonObject styles && styles["dimensions"] is JsonObject dimensions)
            {
                dimensions.Remove("minHeight");
                if (dimensions.Count == 0)
                    styles.Remove("dimensions");
                if (styles.Count == 0)
                    wp.Remove("style");
            }
        }
        var imageAttrs = ImageTransfer.Attributes(block);
        if (imageAttrs["style"]?["color"]?["duotone"] is { } duo)
        {
            if (wp["style"] is not JsonObject style)
                wp["style"] = style = new JsonObject();
            if (style["color"] is not JsonObject colors)
                style["color"] = colors = new JsonObject();
            colors["duotone"] = duo.DeepClone();
        }
        var html = new StringBuilder();
        var focal = native["focalPoint"] as JsonObject;
        var focalCss = Percent(Number(focal?["x"]) ?? .5) + " " + Percent(Number(focal?["y"]) ?? .5);
        if (source is not null && embed)
        {
            html.Append("<figure class=\"wp-block-cover__video-background wp-block-cover__embed-background wp-block-embed\"><div class=\"wp-block-embed__wrapper\">").Append(E(source)).Append("</div></figure>");
        }
        else if (source is not null && (!featured || video))
        {
            var imageClass = "wp-block-cover__image-background" + (block.GetInt32("media") is > 0 and var media ? " wp-image-" + media.ToString(CultureInfo.InvariantCulture) : "") + (Text(native["size"]) is { } size ? " size-" + size : "") + (parallax ? " has-parallax" : "") + (repeated ? " is-repeated" : "");
            if (video)
            {
                html.Append("<video class=\"wp-block-cover__video-background intrinsic-ignore\" autoplay muted loop playsinline src=\"").Append(E(source)).Append('"');
                if (Text(native["poster"]) is { } poster)
                    html.Append(" poster=\"").Append(E(poster)).Append('"');
            }
            else if (!parallax && !repeated)
            {
                html.Append("<img class=\"").Append(E(imageClass)).Append("\" alt=\"").Append(E(block.GetString("alt") ?? "")).Append("\" src=\"").Append(E(source)).Append('"');
            }
            else
            {
                html.Append("<div");
                if (block.GetString("alt") is { Length: > 0 } label)
                    html.Append(" role=\"img\" aria-label=\"").Append(E(label)).Append('"');
                html.Append(" class=\"").Append(E(imageClass)).Append("\" style=\"background-position:").Append(focalCss).Append(";background-image:").Append(E("url(" + source + ")")).Append("\"></div>");
            }
            if (video || !parallax && !repeated)
            {
                if (focal is not null)
                    html.Append(" style=\"object-position:").Append(focalCss).Append('"');
                html.Append(" data-object-fit=\"cover\"");
                if (focal is not null)
                    html.Append(" data-object-position=\"").Append(focalCss).Append('"');
                html.Append(video ? "></video>" : "/>");
            }
        }
        html.Append("<span aria-hidden=\"true\" class=\"wp-block-cover__background");
        if (Text(native["overlayColor"]) is { } overlay)
            html.Append(" has-").Append(E(overlay)).Append("-background-color");
        if (ratio != 50)
            html.Append(" has-background-dim-").Append((10 * (int)Math.Floor(ratio / 10d + .5)).ToString(CultureInfo.InvariantCulture));
        html.Append(" has-background-dim");
        if (gradient is not null || customGradient is not null)
        {
            if (wp["url"] is not null && ratio != 0)
                html.Append(" wp-block-cover__gradient-background");
            html.Append(" has-background-gradient");
        }
        if (gradient is not null)
            html.Append(" has-").Append(E(gradient)).Append("-gradient-background");
        html.Append('"');
        var overlayStyle = new List<string>(2);
        if (native["overlayColor"] is null && Text(native["customOverlayColor"]) is { } custom)
            overlayStyle.Add("background-color:" + custom);
        if (customGradient is not null)
            overlayStyle.Add("background:" + customGradient);
        if (overlayStyle.Count > 0)
            html.Append(" style=\"").Append(E(string.Join(';', overlayStyle))).Append('"');
        html.Append("></span><div class=\"wp-block-cover__inner-container\">").Append(children).Append("</div>");
        // 不经 DOM 往返媒体层，保留 WordPress 的自闭合 img 写法。
        var outer = shell.OuterHtml;
        return (wp.Count == 0 ? null : wp.ToJsonString(), outer.Insert(outer.IndexOf('>') + 1, html.ToString()));
    }

    private static string Percent(double value) => Math.Floor(value * 100 + .5).ToString(CultureInfo.InvariantCulture) + "%";
    private static string E(string value) => WebUtility.HtmlEncode(value);
    private static string? EmbedUrl(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl) && !value.Contains('\\', StringComparison.Ordinal) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo) ? value : null;
    private static string? MediaUrl(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) &&
        Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out var uri) && (!uri.IsAbsoluteUri || uri.Scheme is "http" or "https") ? value : null;
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static bool? Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
    private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : null;
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,127}\z")]
    private static partial Regex SlugPattern();
    [GeneratedRegex(@"\A([0-9]+(?:\.[0-9]+)?)(px|vh|vw|em|rem|%)\z")]
    private static partial Regex HeightPattern();
}
