using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>依赖当前请求与实体上下文的动态区块只迁移配置，不保存运行时 HTML。</summary>
internal static class ContextualBlockTransfer
{
    internal static JsonObject Import(JsonObject? source, bool navigation)
    {
        var attrs = QuoteTransfer.Import(source, null, pullquote: true);
        attrs.Remove("allowedBlocks");
        if (source is not null)
        {
            foreach (var field in source)
                attrs[field.Key] = field.Value?.DeepClone();
        }
        if (navigation && QuoteTransfer.Text(source, "taxonomy") is { } taxonomy)
            attrs["taxonomy"] = TaxonomyNames.Import(taxonomy);
        return attrs;
    }

    internal static string Export(Block block)
    {
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } source
            ? JsonNode.Parse(source.GetRawText())!.AsObject() : new JsonObject();
        // 影子声明由统一绑定出口写回 metadata，不把内部承载字段泄露到原生属性。
        attrs.Remove("wpBindingDeclarations");
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        if (common.Attributes is { } appearance)
        {
            foreach (var field in JsonNode.Parse(appearance)!.AsObject())
                attrs[field.Key] = field.Value?.DeepClone();
        }
        TextBlockTransfer.PreserveStyle(block, attrs);
        if (block.Type == "core/post-navigation-link" && block.GetString("taxonomy") is { } taxonomy)
            attrs["taxonomy"] = TaxonomyNames.Export(taxonomy);
        return attrs.ToJsonString();
    }
}
