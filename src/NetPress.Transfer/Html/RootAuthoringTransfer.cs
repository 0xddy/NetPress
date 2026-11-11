using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>文本、媒体及结构外壳的作者样式，按实际支持范围投影。</summary>
internal static class RootAuthoringTransfer
{
    internal static JsonObject Import(string type, JsonObject? source, IElement? shell)
    {
        var result = TextBlockTransfer.Import(source, shell, "", heading: false);
        var blockWidth = result["blockWidth"]?.DeepClone();
        var text = type is "core/list-item" or "core/buttons" or "core/table";
        var gallery = type == "core/gallery";
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "anchor", "className", "style", "customCss" };
        foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
        {
            if (type != "core/buttons" || side is "Top" or "Bottom")
            {
                allowed.Add("margin" + side);
                allowed.Add("customMargin" + side);
            }
            if (type != "core/embed")
            {
                allowed.Add("padding" + side);
                allowed.Add("customPadding" + side);
            }
        }
        if (type != "core/embed")
            allowed.Add("padding");
        if (text || gallery)
        {
            foreach (var field in new[] { "backgroundColor", "customBackgroundColor", "gradient", "customGradient", "border", "borderTop", "borderRight", "borderBottom", "borderLeft" })
                allowed.Add(field);
            if (type != "core/table")
                allowed.Add("borderRadius");
            if (text)
            {
                foreach (var field in new[] { "fontSize", "customFontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "textTransform", "textDecoration", "letterSpacing" })
                    allowed.Add(field);
            }
            if (type is "core/list-item" or "core/table")
            {
                allowed.Add("textColor");
                allowed.Add("customTextColor");
            }
        }
        foreach (var field in result.Select(static item => item.Key).Where(key => !allowed.Contains(key)).ToArray())
            result.Remove(field);
        // 原生常规表格样式名为 regular；本站空值即默认，避免产生非原生 is-style-default。
        if (type == "core/table" && QuoteTransfer.Text(result, "style") is "regular" or "default")
            result.Remove("style");
        if (source?["metadata"] is JsonObject metadata)
            result["metadata"] = metadata.DeepClone();
        if (type == "core/list-item" && (source?["elements"] ?? (source?["style"] as JsonObject)?["elements"]) is { } elements &&
            BlockElements.Normalize(JsonSerializer.SerializeToElement(elements)) is { } normalized)
        {
            result["elements"] = normalized;
        }
        if (type != "core/list-item" && blockWidth is not null)
            result["align"] = blockWidth;
        if (type is "core/video" or "core/embed" or "core/gallery" or "core/table")
        {
            var align = QuoteTransfer.Text(source, "align") ?? shell?.ClassList.FirstOrDefault(static token => token is "alignleft" or "alignright" or "aligncenter")?[5..];
            if (align is "left" or "right" or "center")
                result["align"] = align;
        }
        if (type == "core/buttons")
        {
            if (source?["layout"] is JsonObject layout)
                result["layout"] = layout.DeepClone();
            if (HtmlBlockConverter.ButtonGap(source?["buttonGap"] ?? ((source?["style"] as JsonObject)?["spacing"] as JsonObject)?["blockGap"]) is { } gap)
                result["buttonGap"] = gap;
        }
        if (gallery)
        {
            var container = TextBlockTransfer.ImportGroup(source, shell);
            foreach (var field in new[] { "blockGap", "customBlockGap" })
            {
                if (container[field] is { } gap)
                    result[field] = gap.DeepClone();
            }
        }
        if (QuoteTransfer.Text(result, "className") is { } classes)
        {
            var custom = string.Join(' ', classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static token =>
                token is not ("wp-block-list-item" or "np-list-item" or "np-block-list-item" or "wp-block-buttons" or "np-buttons" or "np-block-buttons" or "npe-buttons" or "wp-block-video" or "np-video" or "np-block-video" or "wp-block-embed" or "np-embed" or "np-block-embed" or "has-link-color" or "alignleft" or "alignright" or "aligncenter") &&
                !token.StartsWith("np-embed--", StringComparison.Ordinal) && !token.StartsWith("wp-block-embed-", StringComparison.Ordinal) &&
                !token.StartsWith("is-layout-", StringComparison.Ordinal) && !token.StartsWith("wp-container-", StringComparison.Ordinal) && !token.StartsWith("np-layout-", StringComparison.Ordinal)));
            if (type is "core/gallery" or "core/table")
                custom = string.Join(' ', custom.Split(' ').Where(static token => token is not ("wp-block-gallery" or "np-gallery" or "npe-gallery" or "np-block-gallery" or "has-nested-images" or "is-cropped" or "wp-block-table" or "np-table" or "npe-table" or "np-block-table") && !token.StartsWith("columns-", StringComparison.Ordinal)));
            if (custom.Length == 0)
                result.Remove("className");
            else
                result["className"] = custom;
        }
        return result;
    }

    /// <summary>将站内提供者名称映射到 WordPress 原生保存使用的名称。</summary>
    internal static string NativeEmbedProviderSlug(string provider) => provider switch
    {
        "wordpress-tv" => "wordpress-tv-embed",
        "reverbnation" => "reverbnation-embed",
        "bluesky" => "bluesky-social",
        "twitter" => "x",
        "amazon-kindle" => "amazon",
        _ => provider,
    };

    internal static (string? Attributes, string Html) Export(Block block, string content, string? caption = null)
    {
        var source = block.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : null;
        var appearance = Import(block.Type, source, null);
        var url = block.Type == "core/embed" ? block.GetString("url") : null;
        var providerName = block.Type == "core/embed" ? block.GetString("provider") ?? HtmlBlockConverter.InferEmbedProvider(url) : null;
        var playback = block.Attrs is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty("playback", out var dimensions)
            ? EmbedPlayback.Read(dimensions, url) : null;
        var nativeEmbedType = providerName switch
        {
            "youtube" or "tiktok" or "vimeo" or "dailymotion" or "ted" or "videopress" or "wordpress-tv" or "wordpress-tv-embed" => "video",
            "wordpress" => "wp-embed",
            "spotify" or "canva" => playback?.Kind ?? "rich",
            "issuu" or "scribd" or "pinterest" or "amazon-kindle" => "rich",
            "soundcloud" or "pocket-casts" or "mixcloud" or "reverbnation" or "reverbnation-embed" or "reddit" or "bluesky" or "tumblr" or "twitter" => "rich",
            "speaker-deck" or "flickr" or "cloudup" => HtmlBlockConverter.NativeVisualEmbedType(url, providerName),
            _ => null,
        };
        var allowResponsive = block.GetBoolean("allowResponsive", fallback: true);
        if (PublicationEmbedSource.IsProvider(providerName))
        {
            SetEmbedAspectClasses(appearance, allowResponsive: false, playback: null, defaultRatio: null);
        }
        else if (nativeEmbedType is "video" or "wp-embed")
        {
            var defaultRatio = providerName == "tiktok" ? "wp-embed-aspect-9-16" : "wp-embed-aspect-16-9";
            SetEmbedAspectClasses(appearance, allowResponsive, playback, defaultRatio);
        }
        else if (providerName == "spotify" && nativeEmbedType == "rich")
        {
            SetEmbedAspectClasses(appearance, allowResponsive, playback: null, defaultRatio: "wp-embed-aspect-21-9");
        }
        else if (providerName is "soundcloud" or "speaker-deck")
        {
            // 演示的原生类型为 rich，尺寸沿用视频的比例分类。
            SetEmbedAspectClasses(appearance, allowResponsive, playback is null ? null : playback with { Kind = "video" }, defaultRatio: null);
        }
        else if (providerName == "mixcloud")
        {
            SetEmbedAspectClasses(appearance, allowResponsive && HtmlBlockConverter.IsMixcloudShow(url), playback: null,
                defaultRatio: "wp-embed-aspect-21-9", preserveDeclaredRatio: false);
        }
        else if (providerName is "pocket-casts" or "reverbnation" or "reverbnation-embed" or "flickr" or "cloudup" or "reddit" or "bluesky" or "tumblr" or "twitter")
        {
            SetEmbedAspectClasses(appearance, allowResponsive: false, playback: null, defaultRatio: null);
        }
        // 只复用共享样式的校验和标准编码；不让 group 的布局/位置改变这四类外壳。
        var group = new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(appearance) };
        var saved = TextBlockTransfer.Export(group, groupContent: "");
        var attrs = saved.Attributes is null ? new JsonObject() : JsonNode.Parse(saved.Attributes)!.AsObject();
        var regularAlign = block.Type is "core/video" or "core/embed" or "core/gallery" or "core/table" && QuoteTransfer.Text(appearance, "align") is ("left" or "right" or "center") and var align ? align : null;
        if (regularAlign is not null)
            attrs["align"] = regularAlign;
        if (block.Type == "core/buttons")
        {
            if (appearance["layout"] is { } layout)
                attrs["layout"] = layout.DeepClone();
            if (appearance["buttonGap"] is { } gap)
            {
                var style = (attrs["style"] as JsonObject)?.DeepClone().AsObject() ?? new JsonObject();
                var spacing = (style["spacing"] as JsonObject)?.DeepClone().AsObject() ?? new JsonObject();
                spacing["blockGap"] = gap.DeepClone();
                style["spacing"] = spacing;
                attrs["style"] = style;
            }
        }
        else if (block.Type == "core/video")
        {
            if (block.GetInt32("media") is > 0 and var media)
                attrs["id"] = media;
            if (block.GetInt32("width") is > 0 and var width)
                attrs["width"] = width;
            if (block.GetInt32("height") is > 0 and var height)
                attrs["height"] = height;
        }
        else if (block.Type == "core/embed")
        {
            if (url is not null)
                url = HtmlBlockConverter.NormalizeEmbedUrl(url, providerName);
            attrs["url"] = url;
            if (providerName is { Length: > 0 })
                attrs["providerNameSlug"] = NativeEmbedProviderSlug(providerName);
            if (!allowResponsive)
                attrs["allowResponsive"] = false;
            if (nativeEmbedType is not null)
            {
                attrs["type"] = nativeEmbedType;
                if (providerName != "bluesky" &&
                    (!PublicationEmbedSource.IsProvider(providerName) || PublicationEmbedSource.CanResize(providerName)))
                {
                    attrs["responsive"] = true;
                }
            }
            if (string.IsNullOrEmpty(url))
                return (attrs.ToJsonString(), "");
            // 公开嵌入仅保存可编辑地址；不把远端提供者的运行时 HTML 固化。
            content = "<div class=\"wp-block-embed__wrapper\">\n" + WebUtility.HtmlEncode(url) + "\n</div>";
            if (!string.IsNullOrEmpty(caption))
                content += "<figcaption class=\"wp-element-caption\">" + caption + "</figcaption>";
        }
        using var document = new HtmlParser().ParseDocument(saved.Html);
        var original = document.Body!.FirstElementChild!;
        var tag = block.Type == "core/list-item" ? "li" : block.Type == "core/buttons" ? "div" : "figure";
        var shell = document.CreateElement(tag);
        foreach (var attribute in original.Attributes)
            shell.SetAttribute(attribute.Name, attribute.Value);
        var classes = shell.ClassList.Where(static token => token != "wp-block-group").ToList();
        if (block.Type == "core/embed" && QuoteTransfer.Text(attrs, "providerNameSlug") is { } providerSlug)
        {
            if (nativeEmbedType is not null)
                classes.Add("is-type-" + nativeEmbedType);
            classes.Add("is-provider-" + providerSlug);
            classes.Add("wp-block-embed-" + providerSlug);
            classes = classes.Distinct(StringComparer.Ordinal).ToList();
        }
        if (regularAlign is not null)
            classes.Add("align" + regularAlign);
        if (block.Type != "core/list-item")
            classes.Insert(0, "wp-block-" + block.Type[5..]);
        if (classes.Count > 0)
            shell.SetAttribute("class", string.Join(' ', classes));
        else
            shell.RemoveAttribute("class");
        // 子块的注释和空元素原文已经序列化，不再经 DOM 重写。
        var html = shell.OuterHtml;
        return (attrs.Count > 0 ? attrs.ToJsonString() : null, html[..(html.IndexOf('>') + 1)] + content + "</" + tag + ">");
    }

    private static void SetEmbedAspectClasses(JsonObject appearance, bool allowResponsive, EmbedPlayback? playback, string? defaultRatio, bool preserveDeclaredRatio = true)
    {
        var classes = (QuoteTransfer.Text(appearance, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var ratio = classes.FirstOrDefault(static token => token is "wp-embed-aspect-21-9" or "wp-embed-aspect-18-9" or "wp-embed-aspect-16-9" or
            "wp-embed-aspect-4-3" or "wp-embed-aspect-1-1" or "wp-embed-aspect-9-16" or "wp-embed-aspect-1-2");
        classes.RemoveAll(static token => token == "wp-has-aspect-ratio" || token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal));
        var responsiveClass = playback is { Width: > 0 } ? playback.Aspect is { } aspect ? "wp-embed-aspect-" + aspect : null
            : (preserveDeclaredRatio ? ratio : null) ?? defaultRatio;
        if (allowResponsive && responsiveClass is not null)
        {
            classes.Add(responsiveClass);
            classes.Add("wp-has-aspect-ratio");
        }
        if (classes.Count > 0)
            appearance["className"] = string.Join(' ', classes);
        else
            appearance.Remove("className");
    }
}
