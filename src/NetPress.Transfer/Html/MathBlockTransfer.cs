using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>数学区块按原生规则保存源码配置与块级 MathML，兼容旧版根 math 标签。</summary>
internal static class MathBlockTransfer
{
    internal static JsonObject Import(JsonObject? source, IElement? shell, IElement? math)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        var appearance = QuoteTransfer.Import(source, shell, pullquote: true);
        foreach (var field in appearance)
        {
            if (field.Key != "allowedBlocks" && !attrs.ContainsKey(field.Key))
                attrs[field.Key] = field.Value?.DeepClone();
        }
        var classes = (QuoteTransfer.Text(attrs, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(static value => value is not ("wp-block-math" or "np-block-math")).ToList();
        if (attrs["style"] is JsonObject && QuoteTransfer.Text(appearance, "style") is { } variant && !classes.Contains("is-style-" + variant, StringComparer.Ordinal))
            classes.Add("is-style-" + variant);
        attrs.Remove("className");
        if (classes.Count > 0)
            attrs["className"] = string.Join(' ', classes);
        var latex = QuoteTransfer.Text(source, "latex") ?? math?.GetAttribute("data-latex") ?? math?.QuerySelector("annotation[encoding='application/x-tex']")?.TextContent;
        if (latex is not null)
            attrs["latex"] = latex;
        var markup = BlockMath.Markup(latex, math?.InnerHtml ?? QuoteTransfer.Text(source, "mathML"));
        using var document = new HtmlParser().ParseDocument(markup ?? "");
        attrs["mathML"] = document.QuerySelector("math")?.InnerHtml ?? "";
        return attrs;
    }

    internal static (string? Attributes, string Html) Export(Block block)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("mathML");
        var latex = block.GetString("latex");
        var markup = BlockMath.Markup(latex, block.GetString("mathML")) ?? BlockMath.Markup(latex, "");
        if (markup is null)
            return (attrs.Count == 0 ? null : attrs.ToJsonString(), "");
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        using var document = new HtmlParser().ParseDocument(common.Html);
        var original = document.Body!.FirstElementChild!;
        original.ClassList.Remove("wp-block-quote");
        original.ClassList.Add("wp-block-math");
        var wrapper = document.CreateElement("div");
        foreach (var attribute in original.Attributes)
            wrapper.SetAttribute(attribute.Name, attribute.Value);
        wrapper.InnerHtml = markup;
        return (attrs.Count == 0 ? null : attrs.ToJsonString(), wrapper.OuterHtml);
    }
}
