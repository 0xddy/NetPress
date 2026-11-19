using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>最新文章保留原生动态设置，并把原站分类与作者筛选映射到本站。</summary>
internal static class LatestPostsTransfer
{
    private static readonly string[] Flags = ["displayPostContent", "displayAuthor", "displayPostDate", "displayFeaturedImage", "addLinkToFeaturedImage"];
    private static readonly (string Name, string Default)[] Strings = [("displayPostContentRadio", "excerpt"), ("order", "desc"), ("orderBy", "date"), ("featuredImageSizeSlug", "thumbnail")];
    private static readonly string[] Dimensions = ["featuredImageSizeWidth", "featuredImageSizeHeight"];
    private static readonly string[] Preserved = ["categories", "selectedAuthor", "featuredImageAlign", "metadata", "featuredImageSizeWidth", "featuredImageSizeHeight"];

    internal static JsonObject Import(JsonObject? source, HtmlConvertOptions options)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        attrs.Remove("textAlign");
        foreach (var flag in Flags)
            attrs[flag] = source?[flag] is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled;
        foreach (var (name, defaultValue) in Strings)
            attrs[name] = QuoteTransfer.Text(source, name) ?? defaultValue;
        attrs["postsToShow"] = Number(source, "postsToShow") ?? 5;
        attrs["excerptLength"] = Number(source, "excerptLength") ?? 55;
        foreach (var dimension in Dimensions)
        {
            if (Number(source, dimension) is { } value)
                attrs[dimension] = value;
        }
        if (QuoteTransfer.Text(source, "featuredImageAlign") is ("left" or "center" or "right") and var align)
            attrs["featuredImageAlign"] = align;
        if (source?["categories"] is JsonArray categories)
            attrs["categories"] = categories.DeepClone();
        if (source?["selectedAuthor"] is { } author)
            attrs["selectedAuthor"] = author.DeepClone();
        RemapFilters(attrs, options);
        var normalized = TextBlockTransfer.ImportGroup(source, null, preserveTypography: true);
        if (normalized["layout"] is { } layout)
            attrs["layout"] = layout.DeepClone();
        else if (QuoteTransfer.Text(source, "postLayout") is { } legacy)
            attrs["layout"] = new JsonObject { ["type"] = legacy == "grid" ? "grid" : "default", ["columnCount"] = legacy == "grid" ? Number(source, "columns") ?? 3 : null };
        if (attrs["layout"] is JsonObject grid && QuoteTransfer.Text(grid, "type") == "grid" && grid["columnCount"] is null && grid["minimumColumnWidth"] is null)
            grid["columnCount"] = 3;
        if (source?["metadata"] is JsonObject metadata)
            attrs["metadata"] = metadata.DeepClone();
        return attrs;
    }

    internal static void RemapFilters(JsonObject attrs, HtmlConvertOptions options)
    {
        if (attrs["categories"] is JsonArray categories && options.MapTermId is { } mapTerm)
        {
            foreach (var category in categories.OfType<JsonObject>())
            {
                if (category["id"] is not JsonValue number || !number.TryGetValue<long>(out var id))
                    continue;
                // 缺失筛选必须空命中，不能扩大为全站或选中本站同号记录。
                category["id"] = mapTerm("category", id) ?? 0;
            }
        }
        if (attrs["selectedAuthor"] is JsonValue author && author.TryGetValue<long>(out var sourceId) && sourceId > 0 && options.MapAuthorId is { } mapAuthor)
            attrs["selectedAuthor"] = mapAuthor(sourceId) ?? -1;
    }

    internal static string Export(Block block)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        foreach (var flag in Flags)
            attrs[flag] = block.GetBoolean(flag);
        foreach (var (name, defaultValue) in Strings)
            attrs[name] = block.GetString(name) ?? defaultValue;
        attrs["postsToShow"] = block.GetInt32("postsToShow", 5);
        attrs["excerptLength"] = block.GetInt32("excerptLength", 55);
        foreach (var name in Preserved)
        {
            if (source[name] is { } value)
                attrs[name] = value.DeepClone();
        }
        if (TextBlockTransfer.ImportGroup(source, null, preserveTypography: true)["layout"] is { } layout)
            attrs["layout"] = layout.DeepClone();
        return attrs.ToJsonString();
    }

    private static double? Number(JsonObject? source, string name) => source?[name] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : null;
}
