using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>特色图保持动态引用与公共作者样式；仅转换媒体档位的原生命名。</summary>
internal static class FeaturedImageTransfer
{
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        if ((QuoteTransfer.Text(source, "sizeSlug") ?? QuoteTransfer.Text(source, "size")) is { } size)
            attrs["size"] = size;
        attrs.Remove("sizeSlug");
        return attrs;
    }

    internal static string Export(Block block)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        if (block.GetString("size") is { } size)
            attrs["sizeSlug"] = size;
        attrs.Remove("size");
        return attrs.ToJsonString();
    }
}
