using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using NetPress.Blocks;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>术语查询保存动态模板与作者设置，不导出查询命中的实体 HTML。</summary>
internal static class TermsQueryTransfer
{
    internal static JsonObject Import(string type, JsonObject? source, HtmlConvertOptions options)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        if (type is not ("core/term-name" or "core/term-description"))
            attrs.Remove("textAlign");
        if (source?["metadata"] is { } metadata)
            attrs["metadata"] = metadata.DeepClone();
        if (type is "core/terms-query" or "core/term-template" && TextBlockTransfer.ImportGroup(source, null, preserveTypography: true)["layout"] is { } layout)
            attrs["layout"] = layout.DeepClone();
        foreach (var key in type switch
        {
            "core/terms-query" => new[] { "termQuery", "tagName" },
            "core/term-name" => ["level", "levelOptions", "isLink"],
            "core/term-count" => ["bracketType"],
            _ => [],
        })
        {
            if (source?[key] is { } value)
                attrs[key] = value.DeepClone();
        }
        if (type == "core/terms-query")
        {
            if (attrs["termQuery"] is not JsonObject query)
                attrs["termQuery"] = query = new JsonObject();
            query["taxonomy"] = TaxonomyNames.Import(QuoteTransfer.Text(query, "taxonomy") ?? "category");
            RemapFilters(attrs, options);
        }
        return attrs;
    }

    internal static void RemapFilters(JsonObject attrs, HtmlConvertOptions options)
    {
        if (attrs["termQuery"] is not JsonObject query || query["include"] is not JsonArray include || options.MapTermId is not { } map)
            return;
        var taxonomy = QuoteTransfer.Text(query, "taxonomy") ?? "category";
        for (var index = 0; index < include.Count; index++)
        {
            if (include[index] is JsonValue value && value.TryGetValue<long>(out var id) && id > 0)
                include[index] = map(taxonomy, id) ?? 0;
        }
    }

    internal static (string Attributes, string Html) Export(Block block, string children)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = block.Attrs }, groupContent: children, preserveGroupTypography: true);
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        foreach (var key in new[] { "termQuery", "tagName", "level", "levelOptions", "isLink", "bracketType", "metadata" })
        {
            if (source[key] is { } value)
                attrs[key] = value.DeepClone();
        }
        if (block.Type is "core/term-name" or "core/term-description" && block.GetString("textAlign") is { } align)
            attrs["textAlign"] = align;
        if (attrs["termQuery"] is JsonObject query)
            query["taxonomy"] = TaxonomyNames.Export(QuoteTransfer.Text(query, "taxonomy") ?? "category");
        if (block.Type != "core/terms-query")
            attrs.Remove("tagName");
        if (block.Type != "core/terms-query")
            return (attrs.ToJsonString(), block.Type == "core/term-template" ? children : "");
        using var document = new HtmlParser().ParseDocument(common.Html);
        var element = document.Body!.FirstElementChild!;
        element.ClassList.Remove("wp-block-group");
        element.ClassList.Add("wp-block-terms-query");
        return (attrs.ToJsonString(), element.OuterHtml);
    }
}
