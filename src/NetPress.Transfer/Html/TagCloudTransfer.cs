using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>标签云只保存作者配置，分类法使用原生别名往返，不烘焙实时术语链接。</summary>
internal static class TagCloudTransfer
{
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        attrs.Remove("textAlign");
        attrs.Remove("blockWidth");
        if (QuoteTransfer.Text(source, "align") is ("left" or "center" or "right" or "wide" or "full") and var align)
            attrs["align"] = align;
        attrs["taxonomy"] = TaxonomyNames.Import(QuoteTransfer.Text(source, "taxonomy") ?? "post_tag");
        attrs["numberOfTags"] = source?["numberOfTags"] is JsonValue number && number.TryGetValue<int>(out var count) ? Math.Clamp(count, 1, 100) : 45;
        attrs["showTagCounts"] = source?["showTagCounts"] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled;
        attrs["smallestFontSize"] = QuoteTransfer.Text(source, "smallestFontSize") ?? "8pt";
        attrs["largestFontSize"] = QuoteTransfer.Text(source, "largestFontSize") ?? "22pt";
        if (source?["metadata"] is { } metadata)
            attrs["metadata"] = metadata.DeepClone();
        return attrs;
    }

    internal static string Export(Block block)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        attrs["taxonomy"] = TaxonomyNames.Export(block.GetString("taxonomy") ?? "tag");
        attrs["numberOfTags"] = block.GetInt32("numberOfTags", 45);
        attrs["showTagCounts"] = block.GetBoolean("showTagCounts");
        attrs["smallestFontSize"] = block.GetString("smallestFontSize") ?? "8pt";
        attrs["largestFontSize"] = block.GetString("largestFontSize") ?? "22pt";
        // 这里复用引用的外观投影，但保留本区块的样式名，不能受引用的 default/plain 白名单限制。
        if (block.GetString("style") is { Length: > 0 } style && style.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            var classes = (QuoteTransfer.Text(attrs, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var token = "is-style-" + style;
            if (!classes.Contains(token, StringComparer.Ordinal))
                classes.Add(token);
            attrs["className"] = string.Join(' ', classes);
        }
        if (block.GetString("align") is ("left" or "center" or "right" or "wide" or "full") and var align)
            attrs["align"] = align;
        if (block.Attrs is { ValueKind: JsonValueKind.Object } source && source.TryGetProperty("metadata", out var metadata))
            attrs["metadata"] = JsonNode.Parse(metadata.GetRawText());
        return attrs.ToJsonString();
    }
}
