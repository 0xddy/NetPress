using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>媒体与文字保留独立媒体属性及真实内部区块，不再把媒体外壳丢在分组回退中。</summary>
internal static class MediaTextTransfer
{
    private static readonly string[] SavedFields = ["mediaPosition", "mediaId", "mediaLink", "linkDestination", "mediaType", "mediaWidth", "mediaSizeSlug", "isStackedOnMobile", "verticalAlignment", "imageFill", "focalPoint", "useFeaturedImage", "allowedBlocks"];

    internal static JsonObject Import(JsonObject? source, IElement? shell, HtmlConvertOptions options)
    {
        var result = TextBlockTransfer.ImportGroup(source, shell, preserveTypography: true);
        foreach (var name in new[] { "position", "tagName", "layout", "minHeight", "minWidth", "blockGap", "customBlockGap" })
            result.Remove(name);
        if (result["className"] is JsonValue custom && custom.TryGetValue<string>(out var classes))
        {
            var remaining = string.Join(' ', classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static token =>
                token is not ("wp-block-media-text" or "np-media-text" or "np-block-media-text" or "has-media-on-the-right" or "is-stacked-on-mobile" or "is-image-fill" or "is-image-fill-element") &&
                !token.StartsWith("is-vertically-aligned-", StringComparison.Ordinal)));
            if (remaining.Length > 0)
                result["className"] = remaining;
            else
                result.Remove("className");
        }
        foreach (var key in SavedFields)
        {
            if (source?[key] is { } value)
                result[key] = value.DeepClone();
        }
        var figure = shell?.Children.FirstOrDefault(static child => child.ClassList.Contains("wp-block-media-text__media") || child.ClassList.Contains("np-media-text__media"));
        var media = figure?.QuerySelector("img,video");
        var featured = source?["useFeaturedImage"] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled;
        if (!featured)
        {
            var url = Text(source, "mediaUrl") ?? media?.GetAttribute("src");
            if (Url(url, options) is { } safe)
                result["mediaUrl"] = safe;
            var rawId = Integer(source?["mediaId"]) ?? ImageId(media);
            var mapped = rawId is > 0 ? options.MapMediaId is { } map ? map(rawId.Value) : rawId : null;
            result.Remove("mediaId");
            if (mapped is > 0)
                result["mediaId"] = mapped.Value;
            var alt = Text(source, "mediaAlt") ?? media?.GetAttribute("alt");
            if (alt is not null)
                result["mediaAlt"] = alt;
            if (Text(source, "mediaType") is not ("image" or "video") && media is not null)
                result["mediaType"] = media.LocalName == "video" ? "video" : "image";
            var anchor = media?.ParentElement is { LocalName: "a" } link ? link : null;
            if (Link(Text(source, "href") ?? anchor?.GetAttribute("href"), options) is { } href)
                result["href"] = href;
            foreach (var key in new[] { "linkTarget", "rel", "linkClass" })
            {
                var value = Text(source, key) ?? anchor?.GetAttribute(key == "linkTarget" ? "target" : key == "linkClass" ? "class" : key);
                if (!string.IsNullOrEmpty(value))
                    result[key] = value;
            }
        }
        if (source?["mediaPosition"] is null && shell?.ClassList.Contains("has-media-on-the-right") == true)
            result["mediaPosition"] = "right";
        if (source?["isStackedOnMobile"] is null && shell is not null)
            result["isStackedOnMobile"] = shell.ClassList.Contains("is-stacked-on-mobile");
        if (source?["imageFill"] is null && shell is not null)
            result["imageFill"] = shell.ClassList.Contains("is-image-fill-element") || shell.ClassList.Contains("is-image-fill");
        if (source?["verticalAlignment"] is null && shell?.ClassList.FirstOrDefault(static token => token.StartsWith("is-vertically-aligned-", StringComparison.Ordinal)) is { } alignment)
            result["verticalAlignment"] = alignment[22..];
        if (source?["mediaWidth"] is null && Css(shell, "grid-template-columns") is { } columns)
        {
            var parts = columns.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var part = parts.ElementAtOrDefault(Text(result, "mediaPosition") == "right" ? 1 : 0);
            if (part?.EndsWith('%') == true && double.TryParse(part[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) && double.IsFinite(width))
                result["mediaWidth"] = Math.Clamp(width, 0, 100);
        }
        if (source?["focalPoint"] is null && Css(media, "object-position") is { } position)
        {
            var parts = position.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && Percent(parts[0]) is { } x && Percent(parts[1]) is { } y)
                result["focalPoint"] = new JsonObject { ["x"] = x, ["y"] = y };
        }
        return result;
    }

    internal static (string? Attributes, string Html) Export(Block block, IElement? rendered, string children)
    {
        var native = block.Attrs is { ValueKind: JsonValueKind.Object } attrs ? JsonNode.Parse(attrs.GetRawText())!.AsObject() : new JsonObject();
        var saved = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = block.Attrs }, groupContent: "", preserveGroupTypography: true);
        var wp = saved.Attributes is null ? new JsonObject() : JsonNode.Parse(saved.Attributes)!.AsObject();
        foreach (var key in SavedFields)
        {
            if (native[key] is { } value)
                wp[key] = value.DeepClone();
        }
        using var document = new HtmlParser().ParseDocument(saved.Html);
        var shell = document.Body!.FirstElementChild!;
        var classes = (shell.ClassName ?? "wp-block-group").Replace("wp-block-group", "wp-block-media-text", StringComparison.Ordinal);
        var right = block.GetString("mediaPosition") == "right";
        if (right)
            classes += " has-media-on-the-right";
        if (block.GetBoolean("isStackedOnMobile", true))
            classes += " is-stacked-on-mobile";
        if (block.GetBoolean("imageFill"))
            classes += " is-image-fill-element";
        if (block.GetString("verticalAlignment") is ("top" or "center" or "bottom") and var alignment)
            classes += " is-vertically-aligned-" + alignment;
        shell.ClassName = classes;
        var width = native["mediaWidth"] is JsonValue number && number.TryGetValue<double>(out var valueWidth) && double.IsFinite(valueWidth) ? Math.Clamp(valueWidth, 0, 100) : 50;
        if (width != 50)
        {
            var percent = width.ToString("0.####", CultureInfo.InvariantCulture) + "%";
            var style = shell.GetAttribute("style");
            shell.SetAttribute("style", (string.IsNullOrEmpty(style) ? "" : style.TrimEnd(';') + ";") + "grid-template-columns:" + (right ? "auto " + percent : percent + " auto"));
        }
        var figure = document.CreateElement("figure");
        figure.ClassName = "wp-block-media-text__media";
        if (!block.GetBoolean("useFeaturedImage") && rendered?.QuerySelector(".np-media-text__media") is { } media)
        {
            figure.InnerHtml = media.InnerHtml;
            if (figure.QuerySelector("img") is { } image && Integer(native["mediaId"]) is > 0 and var id)
                image.ClassName = "wp-image-" + id.ToString(CultureInfo.InvariantCulture) + " size-" + (block.GetString("mediaSizeSlug") ?? "full");
        }
        var content = document.CreateElement("div");
        content.ClassName = "wp-block-media-text__content";
        content.InnerHtml = children;
        shell.InnerHtml = right ? content.OuterHtml + figure.OuterHtml : figure.OuterHtml + content.OuterHtml;
        return (wp.Count == 0 ? null : wp.ToJsonString(), shell.OuterHtml);
    }

    private static string? Text(JsonObject? source, string name) => QuoteTransfer.Text(source, name);
    private static long? Integer(JsonNode? value) => value is JsonValue number && number.TryGetValue<long>(out var id) ? id : null;
    private static long? ImageId(IElement? media) => media?.ClassList.Select(static token => token.StartsWith("wp-image-", StringComparison.Ordinal) && long.TryParse(token.AsSpan(9), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? (long?)id : null).FirstOrDefault(static id => id > 0);
    private static string? Css(IElement? element, string property) => element?.GetAttribute("style")?.Split(';').Select(static declaration => declaration.Split(':', 2)).Where(pair => pair.Length == 2 && pair[0].Trim().Equals(property, StringComparison.OrdinalIgnoreCase)).Select(static pair => pair[1].Trim()).LastOrDefault();
    private static double? Percent(string value) => value.EndsWith('%') && double.TryParse(value.AsSpan(0, value.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? Math.Clamp(number / 100, 0, 1) : null;
    private static string? Url(string? value, HtmlConvertOptions options)
    {
        var rewritten = value is null ? null : options.RewriteUrl?.Invoke(value) ?? value;
        return rewritten is not null && InlineImage.IsSafeSource(rewritten) ? rewritten : null;
    }
    private static string? Link(string? value, HtmlConvertOptions options)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || value.Contains('\\', StringComparison.Ordinal))
            return null;
        var rewritten = options.RewriteUrl?.Invoke(value) ?? value;
        if (rewritten.Any(char.IsControl) || rewritten.Contains('\\', StringComparison.Ordinal))
            return null;
        return Uri.TryCreate(new Uri("https://netpress.invalid/"), rewritten, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel" ? rewritten : null;
    }
}
