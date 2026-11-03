using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>图片双色与灯箱设置只写入 WordPress 注释，不把运行时控件与滤镜地址存进静态内容。</summary>
internal static partial class ImageTransfer
{
    internal static void Import(JsonObject target, JsonObject? source)
    {
        if (Text(source?["linkDestination"]) is ("none" or "media" or "attachment" or "custom") and var destination)
            target["linkDestination"] = destination;
        if (Lightbox(source?["lightbox"]) is { } lightbox)
            target["lightbox"] = lightbox;
        foreach (var dimension in new[] { "width", "height" })
        {
            if (Text(source?[dimension]) is { } css && css.EndsWith("px", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(css.AsSpan(0, css.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) && pixels > 0)
            {
                target[dimension] = pixels;
            }
        }
        var color = (source?["style"] as JsonObject)?["color"] as JsonObject;
        var value = color?["duotone"];
        if (Text(value) is { } reference && reference.StartsWith("var:preset|duotone|", StringComparison.Ordinal) &&
            Slug(reference[19..]) is { } slug)
        {
            target["duotonePreset"] = slug;
        }
        else if (Pair(value) is { } pair)
        {
            target["duotone"] = pair;
        }
    }

    internal static JsonObject Attributes(Block block)
    {
        var result = new JsonObject();
        if (block.GetString("linkDestination") is ("none" or "media" or "attachment" or "custom") and var destination)
            result["linkDestination"] = destination;
        if (block.GetInt32("media") is > 0 and var id)
            result["id"] = id;
        if (block.GetString("size") is { } size)
            result["sizeSlug"] = size;
        if (block.GetString("align") is { } align && align is "left" or "center" or "right" or "wide" or "full")
            result["align"] = align;
        if (block.GetBoolean("isDecorative"))
            result["isDecorative"] = true;
        foreach (var dimension in new[] { "width", "height" })
        {
            if (block.GetInt32(dimension) is > 0 and var pixels)
                result[dimension] = pixels.ToString(CultureInfo.InvariantCulture) + "px";
        }
        var native = block.Attrs is { } attrs ? JsonNode.Parse(attrs.GetRawText()) as JsonObject : null;
        if (Lightbox(native?["lightbox"]) is { } lightbox)
            result["lightbox"] = lightbox;
        JsonNode? duotone = Slug(Text(native?["duotonePreset"])) is { } preset ?
            JsonValue.Create("var:preset|duotone|" + preset) : Pair(native?["duotone"]);
        if (duotone is not null)
        {
            result["style"] = new JsonObject { ["color"] = new JsonObject { ["duotone"] = duotone } };
        }
        return result;
    }

    internal static (string? Attributes, string Html)? Export(Block block, IElement? figure)
    {
        if (figure?.LocalName != "figure" || figure.QuerySelector("img") is not { } image)
            return null;
        var attributes = Attributes(block);
        var width = Text(attributes["width"]);
        var height = Text(attributes["height"]);
        figure.SetAttribute("class", "wp-block-image" +
            (Text(attributes["align"]) is { } align ? " align" + align : "") +
            (Text(attributes["sizeSlug"]) is { } size ? " size-" + size : "") +
            (width is not null || height is not null ? " is-resized" : ""));
        figure.RemoveAttribute("style");
        foreach (var element in figure.QuerySelectorAll("*").Prepend(figure))
        {
            foreach (var attribute in element.Attributes.Where(static a => a.Name.StartsWith("data-", StringComparison.Ordinal)).ToArray())
                element.RemoveAttribute(attribute.Name);
        }
        // SVG 和放大按钮仅属于本站视图；外部保存 HTML 始终保持 WordPress 的 image.save 结构。
        foreach (var trigger in figure.QuerySelectorAll("button.np-image__enlarge"))
            trigger.Remove();
        foreach (var svg in figure.QuerySelectorAll("svg"))
            svg.Remove();
        image.RemoveAttribute("style");
        image.RemoveAttribute("width");
        image.RemoveAttribute("height");
        if (width is not null)
            image.SetAttribute("style", "width:" + width + ";height:" + (height ?? "auto"));
        else if (height is not null)
            image.SetAttribute("style", "height:" + height);
        image.RemoveAttribute("loading");
        image.RemoveAttribute("decoding");
        if (block.GetInt32("media") is > 0 and var id)
            image.SetAttribute("class", "wp-image-" + id);
        if (figure.QuerySelector("figcaption") is { } caption)
            caption.SetAttribute("class", "wp-element-caption");
        return (attributes.Count == 0 ? null : attributes.ToJsonString(), figure.OuterHtml.Replace(image.OuterHtml, image.OuterHtml[..^1] + "/>", StringComparison.Ordinal));
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static JsonObject? Lightbox(JsonNode? node) => node is JsonObject settings &&
        settings["enabled"] is JsonValue value && value.TryGetValue<bool>(out var enabled) ?
        new JsonObject { ["enabled"] = enabled } : null;
    private static string? Slug(string? value) => value is { Length: > 0 and <= 128 } && SlugPattern().IsMatch(value) ? value : null;
    private static JsonArray? Pair(JsonNode? value)
    {
        if (value is not JsonArray { Count: 2 } pair || !BlockDuotone.TryColor(Text(pair[0]), out _) || !BlockDuotone.TryColor(Text(pair[1]), out _))
            return null;
        return (JsonArray)pair.DeepClone();
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex SlugPattern();
}
