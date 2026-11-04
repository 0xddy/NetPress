using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>图片双色与灯箱设置只写入 WordPress 注释，不把运行时控件与滤镜地址存进静态内容。</summary>
internal static partial class ImageTransfer
{
    internal static long MediaId(Block block) => block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
        attrs.TryGetProperty("media", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) ? id : 0;

    internal static void Import(JsonObject target, JsonObject? source, IElement? image = null, IElement? anchor = null)
    {
        // 这些属性由 WordPress 从实际链接读取；父图库和注释均不能覆盖单图链接。
        var linkTarget = anchor?.GetAttribute("target") == "_blank" ? "_blank" : null;
        if (linkTarget is not null)
            target["linkTarget"] = linkTarget;
        if (Relation(anchor?.GetAttribute("rel"), linkTarget) is { } relation)
            target["rel"] = relation;
        if (anchor?.GetAttribute("class") is { Length: > 0 } linkClass)
            target["linkClass"] = linkClass;
        if (Text(source?["linkDestination"]) is ("none" or "media" or "attachment" or "custom") and var destination)
            target["linkDestination"] = destination;
        if (Lightbox(source?["lightbox"]) is { } lightbox)
            target["lightbox"] = lightbox;
        foreach (var dimension in new[] { "width", "height" })
        {
            var css = Dimension(source?[dimension] ?? JsonValue.Create(Css(image, dimension)));
            if (css is not null)
                target[dimension] = css != "auto" && int.TryParse(css.AsSpan(0, css.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) ? JsonValue.Create(pixels) : JsonValue.Create(css);
        }
        var ratio = Ratio(Text(source?["aspectRatio"]));
        if (source?["aspectRatio"] is null && image?.GetAttribute("style") is { } styles)
        {
            // 仅接受正数比例，不把 CSS 中的 URL、表达式或其它声明带入属性。
            foreach (var declaration in styles.Split(';'))
            {
                var parts = declaration.Split(':', 2);
                if (parts.Length == 2 && parts[0].Trim().Equals("aspect-ratio", StringComparison.OrdinalIgnoreCase))
                    ratio = Ratio(parts[1].Trim());
            }
        }
        if (ratio is not null)
            target["aspectRatio"] = ratio;
        if ((Text(source?["scale"]) ?? (source?["scale"] is null ? Css(image, "object-fit") : null)) is ("cover" or "contain") and var scale)
            target["scale"] = scale;
        if (FocalPoint(source?["focalPoint"]) is { } point)
        {
            target["focalPoint"] = point;
        }
        else if (source?["focalPoint"] is null && Css(image, "object-position") is { } position && PositionPattern().Match(position) is { Success: true } match)
        {
            var candidate = new JsonObject { ["x"] = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100, ["y"] = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) / 100 };
            if (FocalPoint(candidate) is { } valid)
                target["focalPoint"] = valid;
        }
        ImportDuotone(target, source);
    }

    internal static void ImportDuotone(JsonObject target, JsonObject? source)
    {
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
        if (MediaId(block) is > 0 and var id)
            result["id"] = id;
        if (block.GetString("size") is { } size)
            result["sizeSlug"] = size;
        if (block.GetString("align") is { } align && align is "left" or "center" or "right" or "wide" or "full")
            result["align"] = align;
        if (Ratio(block.GetString("aspectRatio")) is { } ratio)
            result["aspectRatio"] = ratio;
        if (block.GetBoolean("isDecorative"))
            result["isDecorative"] = true;
        var native = block.Attrs is { } attrs ? JsonNode.Parse(attrs.GetRawText()) as JsonObject : null;
        foreach (var dimension in new[] { "width", "height" })
        {
            if (Dimension(native?[dimension]) is { } css)
                result[dimension] = css;
        }
        if (block.GetString("scale") is ("cover" or "contain") and var scale)
            result["scale"] = scale;
        if (FocalPoint(native?["focalPoint"]) is { } point)
            result["focalPoint"] = point;
        if (Lightbox(native?["lightbox"]) is { } lightbox)
            result["lightbox"] = lightbox;
        var duotone = ExportDuotone(native);
        if (duotone is not null)
        {
            result["style"] = new JsonObject { ["color"] = new JsonObject { ["duotone"] = duotone } };
        }
        return result;
    }

    internal static JsonNode? ExportDuotone(JsonObject? native) =>
        Slug(Text(native?["duotonePreset"])) is { } preset ? JsonValue.Create("var:preset|duotone|" + preset) : Pair(native?["duotone"]);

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
        if (string.IsNullOrEmpty(image.GetAttribute("src")))
            image.RemoveAttribute("src");
        image.RemoveAttribute("width");
        image.RemoveAttribute("height");
        var styles = new List<string>();
        if (Text(attributes["aspectRatio"]) is { } ratio)
            styles.Add("aspect-ratio:" + ratio);
        if (width is not null)
        {
            styles.Add("width:" + width);
            styles.Add("height:" + (height ?? "auto"));
        }
        else if (height is not null)
        {
            styles.Add("height:" + height);
        }
        if (Text(attributes["scale"]) is { } scale)
        {
            styles.Add("object-fit:" + scale);
            if (FocalPoint(attributes["focalPoint"]) is { } point)
                styles.Add("object-position:" + (point["x"]!.GetValue<double>() * 100).ToString("0.####", CultureInfo.InvariantCulture) + "% " + (point["y"]!.GetValue<double>() * 100).ToString("0.####", CultureInfo.InvariantCulture) + "%");
        }
        if (styles.Count > 0)
            image.SetAttribute("style", string.Join(';', styles));
        image.RemoveAttribute("loading");
        image.RemoveAttribute("decoding");
        if (MediaId(block) is > 0 and var id)
            image.SetAttribute("class", "wp-image-" + id.ToString(CultureInfo.InvariantCulture));
        if (block.GetString("title") is { } title)
            image.SetAttribute("title", title);
        if (figure.QuerySelector("figcaption") is { } caption)
            caption.SetAttribute("class", "wp-element-caption");
        if (image.ParentElement is { LocalName: "a" } anchor)
        {
            // 前台会补安全 rel；保存只采用作者属性，并按 image.save 的属性顺序重建。
            anchor.RemoveAttribute("target");
            anchor.RemoveAttribute("rel");
            anchor.RemoveAttribute("class");
            var target = block.GetString("linkTarget") == "_blank" ? "_blank" : null;
            if (target is not null)
                anchor.SetAttribute("target", target);
            if (Relation(block.GetString("rel"), target) is { } relation)
                anchor.SetAttribute("rel", relation);
            if (block.GetString("linkClass") is { Length: > 0 } linkClass)
                anchor.SetAttribute("class", linkClass);
        }
        return (attributes.Count == 0 ? null : attributes.ToJsonString(), figure.OuterHtml.Replace(image.OuterHtml, image.OuterHtml[..^1] + "/>", StringComparison.Ordinal));
    }

    internal static string? Ratio(string? value) => value is { Length: > 0 and <= 64 } && RatioPattern().IsMatch(value) &&
        value.Split('/').All(static part => double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0) ? value : null;

    private static string? Dimension(JsonNode? value)
    {
        if (value is JsonValue number && number.TryGetValue<double>(out var n) && double.IsFinite(n) && n >= 0)
            return n.ToString("0.################", CultureInfo.InvariantCulture) + "px";
        var css = Text(value);
        return css is { Length: <= 64 } && (css == "auto" || DimensionPattern().IsMatch(css) && double.TryParse(css.AsSpan(0, css.Length - 2), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var pixels) && double.IsFinite(pixels)) ? css : null;
    }

    private static JsonObject? FocalPoint(JsonNode? node)
    {
        if (node is not JsonObject point || point["x"] is not JsonValue vx || point["y"] is not JsonValue vy ||
            !vx.TryGetValue<double>(out var x) || !vy.TryGetValue<double>(out var y) || !double.IsFinite(x) || !double.IsFinite(y) || x is < 0 or > 1 || y is < 0 or > 1)
        {
            return null;
        }
        return new JsonObject { ["x"] = x, ["y"] = y };
    }

    private static string? Css(IElement? element, string name) => element?.GetAttribute("style")?.Split(';')
        .Select(static declaration => declaration.Split(':', 2)).LastOrDefault(parts => parts.Length == 2 && parts[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?[1].Trim();

    [GeneratedRegex(@"\A(?:\d+(?:\.\d+)?|\.\d+)px\z")]
    private static partial Regex DimensionPattern();
    [GeneratedRegex(@"\A(?:\d+(?:\.\d+)?|\.\d+)(?:/(?:\d+(?:\.\d+)?|\.\d+))?\z")]
    private static partial Regex RatioPattern();
    [GeneratedRegex(@"\A(\d+(?:\.\d+)?)%\s+(\d+(?:\.\d+)?)%\z")]
    private static partial Regex PositionPattern();

    internal static string? Relation(string? value, string? target)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (!string.Equals(target, "_blank", StringComparison.OrdinalIgnoreCase) || !tokens.Contains("opener", StringComparer.OrdinalIgnoreCase))
            return value;
        var safe = string.Join(' ', tokens.Where(static token => !token.Equals("opener", StringComparison.OrdinalIgnoreCase)));
        return safe.Length == 0 ? null : safe;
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
