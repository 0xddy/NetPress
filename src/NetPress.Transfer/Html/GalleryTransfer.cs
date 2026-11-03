using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>图库只保存 WordPress 的嵌套图片结构，前台导航与灯箱由目标站点生成。</summary>
internal static class GalleryTransfer
{
    internal static (string? Attributes, string Html) Export(Block block, string children, IElement? rendered)
    {
        var attrs = new JsonObject();
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText()) as JsonObject : null;
        foreach (var key in new[] { "columns", "linkTo", "navigationButtonType", "imageCrop", "fixedHeight", "sizeSlug", "aspectRatio", "align" })
        {
            if (source?[key] is { } value)
                attrs[key] = value.DeepClone();
        }

        var columns = source?["columns"] is JsonValue number && number.TryGetValue<int>(out var count) && count is >= 1 and <= 8
            ? count.ToString(CultureInfo.InvariantCulture) : "default";
        var align = block.GetString("align") is "left" or "center" or "right" or "wide" or "full" ? " align" + block.GetString("align") : "";
        var cropped = source?["imageCrop"] is not JsonValue flag || !flag.TryGetValue<bool>(out var crop) || crop;
        var caption = rendered?.Children.FirstOrDefault(static child => child.LocalName == "figcaption")?.InnerHtml;
        return (attrs.Count == 0 ? null : attrs.ToJsonString(), children.Length == 0 ? "" :
            "<figure class=\"wp-block-gallery" + align + " has-nested-images columns-" + columns + (cropped ? " is-cropped" : "") + "\">" + children +
            (string.IsNullOrEmpty(caption) ? "" : "<figcaption class=\"blocks-gallery-caption wp-element-caption\">" + caption + "</figcaption>") + "</figure>");
    }
}
