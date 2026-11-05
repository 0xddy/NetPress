using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>文章分类项只导出配置与前后缀，关联实体由文章本身的分类法关系保存。</summary>
internal static class PostTermsTransfer
{
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        if (QuoteTransfer.Text(source, "term") is { } term)
            attrs["term"] = TaxonomyNames.Import(term);
        attrs["separator"] = QuoteTransfer.Text(source, "separator") ?? ", ";
        attrs["prefix"] = QuoteTransfer.Text(source, "prefix") ?? "";
        attrs["suffix"] = QuoteTransfer.Text(source, "suffix") ?? "";
        if (source?["metadata"] is { } metadata)
            attrs["metadata"] = metadata.DeepClone();
        return attrs;
    }

    internal static string Export(Block block)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        if (block.GetString("term") is { } term)
            attrs["term"] = TaxonomyNames.Export(term);
        attrs["separator"] = block.GetString("separator") ?? ", ";
        attrs["prefix"] = block.GetString("prefix") ?? "";
        attrs["suffix"] = block.GetString("suffix") ?? "";
        if (block.GetString("textAlign") is ("left" or "center" or "right") and var align)
            attrs["textAlign"] = align;
        TextBlockTransfer.PreserveStyle(block, attrs);
        if (block.Attrs is { ValueKind: JsonValueKind.Object } source && source.TryGetProperty("metadata", out var metadata))
            attrs["metadata"] = JsonNode.Parse(metadata.GetRawText());
        return attrs.ToJsonString();
    }
}
