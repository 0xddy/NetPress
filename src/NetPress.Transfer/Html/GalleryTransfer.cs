using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>图库只保存 WordPress 的嵌套图片结构，前台导航与灯箱由目标站点生成。</summary>
internal static class GalleryTransfer
{
    internal static (string? Attributes, string Html) Export(Block block, string children, string? caption)
    {
        var saved = RootAuthoringTransfer.Export(block, "");
        var attrs = saved.Attributes is null ? new JsonObject() : JsonNode.Parse(saved.Attributes)!.AsObject();
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText()) as JsonObject : null;
        foreach (var key in new[] { "columns", "linkTo", "linkTarget", "navigationButtonType", "imageCrop", "randomOrder", "fixedHeight", "sizeSlug", "aspectRatio", "align", "dynamicContent" })
        {
            if (source?[key] is { } value)
                attrs[key] = value.DeepClone();
        }

        var columns = source?["columns"] is JsonValue number && number.TryGetValue<int>(out var count) && count is >= 1 and <= 8
            ? count.ToString(CultureInfo.InvariantCulture) : "default";
        var cropped = source?["imageCrop"] is not JsonValue flag || !flag.TryGetValue<bool>(out var crop) || crop;
        if (source?["dynamicContent"] is JsonObject dynamic && QuoteTransfer.Text(dynamic, "source") == "core/attached-media")
            return (attrs.ToJsonString(), string.IsNullOrEmpty(caption) ? "" : "<figcaption class=\"blocks-gallery-caption wp-element-caption\">" + caption + "</figcaption>");
        using var document = new HtmlParser().ParseDocument(saved.Html);
        var shell = document.Body!.FirstElementChild!;
        shell.ClassList.Add("has-nested-images", "columns-" + columns);
        if (cropped)
            shell.ClassList.Add("is-cropped");
        var html = shell.OuterHtml;
        return (attrs.Count == 0 ? null : attrs.ToJsonString(),
            html[..(html.IndexOf('>') + 1)] + children +
            (string.IsNullOrEmpty(caption) ? "" : "<figcaption class=\"blocks-gallery-caption wp-element-caption\">" + caption + "</figcaption>") + "</figure>");
    }
}
