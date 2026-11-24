using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>依赖当前请求与实体上下文的动态区块只迁移配置，不保存运行时 HTML。</summary>
internal static class ContextualBlockTransfer
{
    internal static JsonObject Import(JsonObject? source, bool navigation, bool regularAlign = false)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        if (source is not null)
        {
            foreach (var field in source)
            {
                if (field.Key is "className" or "borderColor" || (field.Key == "align" && QuoteTransfer.Text(source, "align") is "wide" or "full"))
                    continue;
                if (field.Key != "style" || field.Value is not JsonObject)
                    attrs[field.Key] = field.Value?.DeepClone();
            }
            if (StyleRemainder(source, attrs) is { Count: > 0 } remainder)
            {
                KeepVariantClass(attrs, attrs);
                attrs["style"] = remainder;
            }
        }
        if (navigation && QuoteTransfer.Text(source, "taxonomy") is { } taxonomy)
            attrs["taxonomy"] = TaxonomyNames.Import(taxonomy);
        if (regularAlign)
        {
            // 普通浮动对齐不能沿引用原型生成文字对齐或宽幅别名。
            foreach (var key in new[] { "align", "textAlign", "blockWidth" })
            {
                attrs.Remove(key);
                if (source?[key] is { } value)
                    attrs[key] = value.DeepClone();
            }
        }
        return attrs;
    }

    internal static string Export(Block block) => ExportObject(block).ToJsonString();

    internal static JsonObject ExportObject(Block block)
    {
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } source
            ? JsonNode.Parse(source.GetRawText())!.AsObject() : new JsonObject();
        // 影子声明由统一绑定出口写回 metadata，不把内部承载字段泄露到原生属性。
        attrs.Remove("wpBindingDeclarations");
        var normalized = QuoteTransfer.Import(attrs, null, pullquote: true);
        attrs.Remove("borderColor");
        if (block.Type is not ("core/avatar" or "core/search" or "core/archives" or "core/calendar" or "core/breadcrumbs" or "core/rss" or "core/post-content" or "core/post-featured-image" or "core/navigation") && QuoteTransfer.Text(attrs, "align") is "wide" or "full")
            attrs.Remove("align");
        attrs.Remove("className");
        if (normalized["className"] is { } classes)
            attrs["className"] = classes.DeepClone();
        // 先投影原生样式，再消费其影子字段；反过来会丢掉尚未转成平面属性的旧排版声明。
        var common = TextBlockTransfer.Export(HtmlBlockConverter.Make("core/quote", attrs), quoteContent: "");
        // 旧内容也先剥离已经映射到编辑属性的原生样式，避免清除后又从旧 style 回填。
        if (attrs["style"] is JsonObject)
        {
            var remainder = StyleRemainder(attrs, normalized);
            attrs.Remove("style");
            if (remainder is { Count: > 0 })
            {
                KeepVariantClass(attrs, normalized);
                attrs["style"] = remainder;
            }
        }
        if (common.Attributes is { } appearance)
        {
            foreach (var field in JsonNode.Parse(appearance)!.AsObject())
            {
                if (field.Key == "style" && field.Value is JsonObject projected && attrs["style"] is JsonObject original)
                    Merge(original, projected);
                else
                    attrs[field.Key] = field.Value?.DeepClone();
            }
        }
        TextBlockTransfer.PreserveStyle(block, attrs);
        if (block.Type == "core/post-navigation-link" && block.GetString("taxonomy") is { } taxonomy)
            attrs["taxonomy"] = TaxonomyNames.Export(taxonomy);
        return attrs;
    }

    private static JsonObject? StyleRemainder(JsonObject source, JsonObject normalized)
    {
        if (source["style"] is not JsonObject style)
            return null;
        var remainder = (JsonObject)style.DeepClone();
        var common = TextBlockTransfer.Export(HtmlBlockConverter.Make("core/quote", normalized), quoteContent: "");
        if (common.Attributes is { } appearance && JsonNode.Parse(appearance)?["style"] is JsonObject projected)
            Subtract(remainder, projected);
        // 这些预设会导出为顶层属性，而非 style 下原来的声明。
        RemoveMapped("color", "text", "textColor", "customTextColor");
        RemoveMapped("color", "background", "backgroundColor", "customBackgroundColor");
        RemoveMapped("color", "gradient", "gradient", "customGradient");
        RemoveMapped("typography", "fontSize", "fontSize", "customFontSize");
        RemoveMapped("typography", "fontFamily", "fontFamily");
        RemoveMapped("typography", "textAlign", "textAlign", "align");
        if (normalized["border"] is JsonObject border && border["color"] is not null && remainder["border"] is JsonObject nativeBorder)
        {
            nativeBorder.Remove("color");
            if (nativeBorder.Count == 0)
                remainder.Remove("border");
        }
        return remainder;

        void RemoveMapped(string group, string property, params string[] keys)
        {
            if (!keys.Any(key => normalized[key] is not null) || remainder[group] is not JsonObject entry)
                return;
            entry.Remove(property);
            if (entry.Count == 0)
                remainder.Remove(group);
        }
    }

    private static void Subtract(JsonObject target, JsonObject projected)
    {
        foreach (var field in projected)
        {
            if (field.Value is JsonObject nested && target[field.Key] is JsonObject existing)
            {
                Subtract(existing, nested);
                if (existing.Count == 0)
                    target.Remove(field.Key);
            }
            else
            {
                target.Remove(field.Key);
            }
        }
    }

    private static void Merge(JsonObject target, JsonObject projected)
    {
        foreach (var field in projected)
        {
            if (field.Value is JsonObject nested && target[field.Key] is JsonObject existing)
                Merge(existing, nested);
            else
                target[field.Key] = field.Value?.DeepClone();
        }
    }

    private static void KeepVariantClass(JsonObject target, JsonObject normalized)
    {
        if (QuoteTransfer.Text(normalized, "style") is not { Length: > 0 } variant)
            return;
        var classes = (QuoteTransfer.Text(target, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var token = "is-style-" + variant;
        if (!classes.Contains(token, StringComparer.Ordinal))
            classes.Add(token);
        target["className"] = string.Join(' ', classes);
    }
}
