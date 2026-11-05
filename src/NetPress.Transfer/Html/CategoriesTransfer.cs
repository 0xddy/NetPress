using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>术语列表保存作者设置，不把实时列表烘焙成静态列表区块。</summary>
internal static class CategoriesTransfer
{
    private static readonly string[] Flags = ["displayAsDropdown", "showHierarchy", "showPostCounts", "showOnlyTopLevel", "showEmpty", "showLabel"];

    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        attrs.Remove("textAlign");
        attrs["taxonomy"] = TaxonomyNames.Import(QuoteTransfer.Text(source, "taxonomy") ?? "category");
        attrs["label"] = QuoteTransfer.Text(source, "label") ?? "";
        foreach (var flag in Flags)
            attrs[flag] = source?[flag] is JsonValue value && value.TryGetValue<bool>(out var enabled) ? enabled : flag == "showLabel";
        if (source?["metadata"] is JsonObject metadata)
            attrs["metadata"] = metadata.DeepClone();
        return attrs;
    }

    internal static string Export(Block block)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        attrs["taxonomy"] = TaxonomyNames.Export(block.GetString("taxonomy") ?? "category");
        attrs["label"] = block.GetString("label") ?? "";
        foreach (var flag in Flags)
            attrs[flag] = block.GetBoolean(flag, flag == "showLabel");
        if (block.Attrs is { ValueKind: JsonValueKind.Object } source && source.TryGetProperty("metadata", out var metadata))
            attrs["metadata"] = JsonNode.Parse(metadata.GetRawText());
        return attrs.ToJsonString();
    }
}
