using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>图标按原生动态区块只迁移名称与配置，宽度投影到 style.dimensions.width。</summary>
internal static class IconBlockTransfer
{
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        if (source?["style"] is JsonObject style && style["dimensions"] is JsonObject dimensions &&
            BlockCss.Length(QuoteTransfer.Text(dimensions, "width")) is { } width)
        {
            attrs["width"] = width;
            RemoveWidth(attrs);
        }
        return attrs;
    }

    internal static string Export(Block block)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("width");
        RemoveWidth(attrs);
        if (BlockCss.Length(block.GetString("width")) is { } width)
        {
            if (attrs["style"] is not JsonObject style)
                attrs["style"] = style = new JsonObject();
            if (style["dimensions"] is not JsonObject dimensions)
                style["dimensions"] = dimensions = new JsonObject();
            dimensions["width"] = width;
        }
        return attrs.ToJsonString();
    }

    private static void RemoveWidth(JsonObject attrs)
    {
        if (attrs["style"] is not JsonObject style || style["dimensions"] is not JsonObject dimensions ||
            BlockCss.Length(QuoteTransfer.Text(dimensions, "width")) is null)
        {
            return;
        }
        dimensions.Remove("width");
        if (dimensions.Count == 0)
            style.Remove("dimensions");
        if (style.Count == 0)
            attrs.Remove("style");
    }
}
