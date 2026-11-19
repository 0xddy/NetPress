using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>页面列表只保存动态声明，共用文本外观的 WordPress 属性投影。</summary>
internal static class PageListTransfer
{
    internal static JsonObject Import(JsonObject? attrs)
    {
        var result = TextBlockTransfer.Import(attrs, null, "", heading: false);
        foreach (var key in new[] { "text", "align", "dropCap", "blockWidth", "style" })
            result.Remove(key);
        if (attrs?.TryGetPropertyValue("parentPageID", out var raw) == true)
        {
            // 非整数与未知负数保持为空列表，绝不降为默认根列表。
            var parent = raw is JsonValue value && value.TryGetValue<long>(out var id) && id >= -1 ? id : -1;
            if (parent != 0)
                result["parentPageID"] = parent;
        }
        if ((attrs?["elements"] ?? (attrs?["style"] as JsonObject)?["elements"]) is { } elements &&
            BlockElements.Normalize(JsonSerializer.SerializeToElement(elements)) is { } normalized)
        {
            result["elements"] = normalized;
        }
        if (attrs?["metadata"] is JsonObject metadata)
            result["metadata"] = metadata.DeepClone();
        return result;
    }

    internal static string? Export(Block block)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText()) as JsonObject : null;
        var normalized = Import(source);
        var projected = TextBlockTransfer.Export(HtmlBlockConverter.Make("core/paragraph", normalized)).Attributes;
        var wp = projected is null ? new JsonObject() : JsonNode.Parse(projected)!.AsObject();
        foreach (var key in new[] { "parentPageID", "metadata" })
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
}
