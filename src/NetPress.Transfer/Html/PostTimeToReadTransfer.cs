using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>阅读时间只保存模式、范围、原始速率及外观，正文计数始终在目标站点重新计算。</summary>
internal static class PostTimeToReadTransfer
{
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        attrs["displayMode"] = QuoteTransfer.Text(source, "displayMode") ?? "time";
        attrs["displayAsRange"] = source?["displayAsRange"]?.GetValueKind() != JsonValueKind.False;
        attrs["averageReadingSpeed"] = source?["averageReadingSpeed"] is JsonValue speed && speed.GetValueKind() == JsonValueKind.Number ? speed.DeepClone() : JsonValue.Create(189);
        if (source?["metadata"] is { } metadata)
            attrs["metadata"] = metadata.DeepClone();
        return attrs;
    }

    internal static string Export(Block block)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        attrs["displayMode"] = block.GetString("displayMode") ?? "time";
        attrs["displayAsRange"] = block.GetBoolean("displayAsRange", true);
        attrs["averageReadingSpeed"] = block.Attrs is { ValueKind: JsonValueKind.Object } source && source.TryGetProperty("averageReadingSpeed", out var speed) && speed.ValueKind == JsonValueKind.Number ? JsonNode.Parse(speed.GetRawText()) : JsonValue.Create(189);
        if (block.GetString("textAlign") is ("left" or "center" or "right") and var align)
            attrs["textAlign"] = align;
        TextBlockTransfer.PreserveStyle(block, attrs);
        if (block.Attrs is { ValueKind: JsonValueKind.Object } all && all.TryGetProperty("metadata", out var metadata))
            attrs["metadata"] = JsonNode.Parse(metadata.GetRawText());
        return attrs.ToJsonString();
    }
}
