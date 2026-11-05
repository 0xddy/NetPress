using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>独立阅读更多只保存作者文字与设置，文章地址始终由运行时上下文解析。</summary>
internal static class ReadMoreTransfer
{
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        foreach (var key in new[] { "allowedBlocks", "align", "textAlign", "marginLeft", "marginRight", "customMarginLeft", "customMarginRight" })
            attrs.Remove(key);
        attrs["content"] = QuoteTransfer.Text(source, "content") ?? "";
        attrs["linkTarget"] = QuoteTransfer.Text(source, "linkTarget") ?? "_self";
        if (source?["metadata"] is JsonObject metadata)
            attrs["metadata"] = metadata.DeepClone();
        return attrs;
    }

    internal static string Export(Block block)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        attrs["content"] = block.GetString("content") ?? "";
        attrs["linkTarget"] = block.GetString("linkTarget") ?? "_self";
        if (block.Attrs is { ValueKind: JsonValueKind.Object } source && source.TryGetProperty("metadata", out var metadata))
            attrs["metadata"] = JsonNode.Parse(metadata.GetRawText());
        return attrs.ToJsonString();
    }
}
