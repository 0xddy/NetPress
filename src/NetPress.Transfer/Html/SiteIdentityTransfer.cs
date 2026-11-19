using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>站点标识是动态区块：公开保存结构只含外观和链接声明，不包含任何站点值。</summary>
internal static class SiteIdentityTransfer
{
    internal static JsonObject Import(string type, JsonObject? attrs, IElement? element)
    {
        if (type == "core/site-logo")
            return ImportLogo(attrs);
        var title = type == "core/site-title";
        var result = TextBlockTransfer.Import(attrs, element, "", heading: false, quote: true);
        if (result["align"] is { } textAlign)
            result["textAlign"] = textAlign.DeepClone();
        if (result["blockWidth"] is { } width)
            result["align"] = width.DeepClone();
        else
            result.Remove("align");
        foreach (var key in new[] { "text", "dropCap", "blockWidth", "minHeight", "blockGap", "customBlockGap" })
            result.Remove(key);
        var level = attrs?["level"] is JsonValue levelValue && levelValue.TryGetValue<int>(out var explicitLevel) ? explicitLevel :
            element?.LocalName is { Length: 2 } tag && tag[0] == 'h' && tag[1] is >= '1' and <= '6' ? tag[1] - '0' : title ? 1 : 0;
        if (level is >= 0 and <= 6 && level != (title ? 1 : 0))
            result["level"] = level;
        if (attrs?["levelOptions"] is JsonArray options)
            result["levelOptions"] = new JsonArray(options.OfType<JsonValue>().Where(static value => value.TryGetValue<int>(out var number) && number is >= 0 and <= 6).Select(static value => value.DeepClone()).ToArray());
        if (title)
        {
            if (attrs?["isLink"] is JsonValue linkValue && linkValue.TryGetValue<bool>(out var isLink) && !isLink)
                result["isLink"] = false;
            // target 是纯文本，由渲染器进行 HTML 属性编码；这里不解析成标记或 URL。
            if (QuoteTransfer.Text(attrs, "linkTarget") is { Length: > 0 } target && target != "_self")
                result["linkTarget"] = target;
        }
        if ((attrs?["elements"] ?? (attrs?["style"] as JsonObject)?["elements"]) is { } elements &&
            BlockElements.Normalize(JsonSerializer.SerializeToElement(elements)) is { } normalized)
        {
            result["elements"] = normalized;
        }
        if (attrs?["metadata"] is JsonObject metadata)
            result["metadata"] = metadata.DeepClone();
        if (QuoteTransfer.Text(result, "className") is { } classes)
        {
            var custom = string.Join(' ', classes.Split(' ').Where(static token => token is not ("wp-block-site-title" or "wp-block-site-tagline" or "np-site-title" or "np-site-tagline" or "has-link-color")));
            if (custom.Length == 0)
                result.Remove("className");
            else
                result["className"] = custom;
        }
        return result;
    }

    internal static string? Export(Block block)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText()) as JsonObject : null;
        if (block.Type == "core/site-logo")
            return ExportLogo(source);
        var normalized = Import(block.Type, source, null);
        var text = normalized.DeepClone().AsObject();
        if (text["align"] is { } width)
            text["blockWidth"] = width.DeepClone();
        text.Remove("align");
        if (text["textAlign"] is { } align)
            text["align"] = align.DeepClone();
        // 借用文本投影的校验和 WordPress 样式编码，丢弃所有静态保存 HTML。
        var projected = TextBlockTransfer.Export(HtmlBlockConverter.Make("core/paragraph", text));
        var wp = projected.Attributes is null ? new JsonObject() : JsonNode.Parse(projected.Attributes)!.AsObject();
        // WordPress 7.1 将旧 textAlign 迁移为 style.typography.textAlign；沿用文本投影的新格式。
        if (normalized["align"] is { } blockAlign)
            wp["align"] = blockAlign.DeepClone();
        foreach (var key in new[] { "level", "levelOptions", "isLink", "linkTarget", "metadata", "anchor" })
        {
            if (normalized[key] is { } value)
                wp[key] = value.DeepClone();
        }
        if (normalized["elements"] is { } elements)
        {
            if (wp["style"] is not JsonObject style)
                wp["style"] = style = new JsonObject();
            style["elements"] = elements.DeepClone();
        }
        return wp.Count == 0 ? null : wp.ToJsonString();
    }

    private static JsonObject ImportLogo(JsonObject? attrs)
    {
        var common = TextBlockTransfer.Import(attrs, null, "", heading: false);
        var result = new JsonObject();
        foreach (var (key, value) in common)
        {
            if (key is "anchor" or "className" || key.StartsWith("margin", StringComparison.Ordinal) || key.StartsWith("padding", StringComparison.Ordinal) ||
                key.StartsWith("customMargin", StringComparison.Ordinal) || key.StartsWith("customPadding", StringComparison.Ordinal))
            {
                result[key] = value?.DeepClone();
            }
        }
        if (QuoteTransfer.Text(attrs, "align") is ("left" or "center" or "right") and var align)
            result["align"] = align;
        if (QuoteTransfer.Text(common, "style") == "rounded")
            result["style"] = "rounded";
        if (attrs?["width"] is JsonValue width && width.TryGetValue<int>(out var pixels) && pixels > 0)
            result["width"] = pixels;
        if (attrs?["isLink"] is JsonValue link && link.TryGetValue<bool>(out var enabled) && !enabled)
            result["isLink"] = false;
        if (QuoteTransfer.Text(attrs, "linkTarget") == "_blank")
            result["linkTarget"] = "_blank";
        if (attrs?["shouldSyncIcon"] is JsonValue sync && sync.TryGetValue<bool>(out var flag))
            result["shouldSyncIcon"] = flag;
        if (attrs?["metadata"] is JsonObject metadata)
            result["metadata"] = metadata.DeepClone();
        ImageTransfer.ImportDuotone(result, attrs);
        return result;
    }

    private static string? ExportLogo(JsonObject? source)
    {
        var result = ImportLogo(source);
        var spacing = TextBlockTransfer.Export(HtmlBlockConverter.Make("core/paragraph", result)).Attributes;
        var style = new JsonObject();
        if (spacing is not null && JsonNode.Parse(spacing)?["style"]?["spacing"] is JsonObject margins)
            style["spacing"] = margins.DeepClone();
        if (ImageTransfer.ExportDuotone(source) is { } filter)
            style["color"] = new JsonObject { ["duotone"] = filter };
        var wp = new JsonObject();
        foreach (var key in new[] { "width", "align", "isLink", "linkTarget", "shouldSyncIcon", "anchor", "className", "metadata" })
        {
            if (result[key] is { } value)
                wp[key] = value.DeepClone();
        }
        if (style.Count > 0)
            wp["style"] = style;
        if (QuoteTransfer.Text(result, "style") == "rounded")
            wp["className"] = ("is-style-rounded " + QuoteTransfer.Text(result, "className")).TrimEnd();
        return wp.Count == 0 ? null : wp.ToJsonString();
    }
}
