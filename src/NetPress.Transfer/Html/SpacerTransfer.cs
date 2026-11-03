using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>间隔的原生保存结构：空外壳承载尺寸，Flex 子项布局由统一投影处理。</summary>
internal static partial class SpacerTransfer
{
    internal static JsonObject Import(JsonObject? attributes, IElement? element)
    {
        // 原生 style 与 metadata 原样留在注释数据中；实际 CSS 始终经过现有样式校验。
        var result = attributes?.DeepClone().AsObject() ?? new JsonObject();
        var common = TextBlockTransfer.Import(attributes, element, "", heading: false, quote: true);
        common.Remove("text");
        foreach (var pair in common)
            result[pair.Key] = pair.Value?.DeepClone();
        if (result["className"] is JsonValue classes && classes.TryGetValue<string>(out var custom))
        {
            var tokens = string.Join(' ', custom.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static token => token is not ("wp-block-spacer" or "np-spacer" or "np-block-spacer") && !token.StartsWith("wp-container-", StringComparison.Ordinal)));
            if (tokens.Length == 0)
                result.Remove("className");
            else
                result["className"] = tokens;
        }
        result["height"] = Dimension(attributes?["height"], Css(element, "height")) ?? "100px";
        if (Dimension(attributes?["width"], Css(element, "width")) is { } width)
            result["width"] = width;
        else
            result.Remove("width");
        return result;
    }

    internal static (string? Attributes, string Html) Export(Block block)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : null;
        var normalized = Import(source, null);
        var common = TextBlockTransfer.Export(new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(normalized) });
        var wp = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        // 支持能力之外的原生注释设置仍可被 WordPress 识别，不直接拼入 HTML。
        foreach (var key in new[] { "style", "metadata" })
        {
            if (source?[key] is JsonObject original)
            {
                var merged = original.DeepClone().AsObject();
                if (wp[key] is JsonObject projected)
                    Merge(merged, projected);
                wp[key] = merged;
            }
        }
        var height = normalized["height"]!.GetValue<string>();
        if (height != "100px")
            wp["height"] = height;
        if (normalized["width"] is { } width)
            wp["width"] = width.DeepClone();
        using var document = new HtmlParser().ParseDocument(common.Html);
        var shell = document.Body?.FirstElementChild;
        var declarations = new List<string>();
        var stretch = source?["flexItem"] is JsonObject item ? Text(item["selfStretch"]) : null;
        if (stretch is not ("fit" or "fill"))
            declarations.Add("height:" + CssSize(height));
        if (normalized["width"] is { } savedWidth)
            declarations.Add("width:" + CssSize(savedWidth.GetValue<string>()));
        if (shell?.GetAttribute("style") is { Length: > 0 } css)
            declarations.Add(css);
        var html = "<div";
        if (declarations.Count > 0)
            html += " style=\"" + WebUtility.HtmlEncode(string.Join(';', declarations)) + "\"";
        html += " aria-hidden=\"true\" class=\"wp-block-spacer";
        if (shell?.ClassName is { Length: > 0 } classes)
            html += " " + WebUtility.HtmlEncode(classes);
        html += "\"";
        if (shell?.Id is { Length: > 0 } anchor)
            html += " id=\"" + WebUtility.HtmlEncode(anchor) + "\"";
        return (wp.Count == 0 ? null : wp.ToJsonString(), html + "></div>");
    }

    internal static string? Size(string? value)
    {
        if (value is null || value.Length > 128)
            return null;
        const string css = "var(--wp--preset--spacing--";
        if (value.StartsWith(css, StringComparison.Ordinal) && value.EndsWith(')'))
            value = "var:preset|spacing|" + value[css.Length..^1];
        return SafeSize().IsMatch(value) ? value : null;
    }

    private static string? Dimension(JsonNode? node, string? fallback)
    {
        if (node is JsonValue value && value.TryGetValue<decimal>(out var number) && number >= 0)
            return Size(number.ToString(CultureInfo.InvariantCulture) + "px");
        return Size(Text(node)) ?? Size(fallback);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static string CssSize(string value) => value.StartsWith("var:preset|spacing|", StringComparison.Ordinal) ? "var(--wp--preset--spacing--" + value[19..] + ")" : value;
    private static string? Css(IElement? element, string key) => element?.GetAttribute("style")?.Split(';').Select(static declaration => declaration.Split(':', 2)).Where(pair => pair.Length == 2 && pair[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)).Select(static pair => pair[1].Trim()).LastOrDefault();

    private static void Merge(JsonObject target, JsonObject source)
    {
        foreach (var pair in source)
        {
            if (pair.Value is JsonObject nested && target[pair.Key] is JsonObject current)
                Merge(current, nested);
            else
                target[pair.Key] = pair.Value?.DeepClone();
        }
    }

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%)|var:preset\|spacing\|[a-z0-9][a-z0-9-]*)\z")]
    private static partial Regex SafeSize();
}
