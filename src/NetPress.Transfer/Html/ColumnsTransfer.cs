using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>分栏容器与单栏共享标准作者外观，独立保留垂直对齐和单栏宽度。</summary>
internal static partial class ColumnsTransfer
{
    internal static JsonObject Import(JsonObject? source, IElement? shell)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        foreach (var field in TextBlockTransfer.ImportGroup(source, shell))
        {
            if (field.Key != "style" || attrs["style"] is null)
                attrs[field.Key] = field.Value?.DeepClone();
        }
        if (source?["text"] is null)
            attrs.Remove("text");
        var align = QuoteTransfer.Text(source, "verticalAlign") ?? QuoteTransfer.Text(source, "verticalAlignment");
        if (align is "top" or "center" or "bottom" or "stretch")
            attrs["verticalAlign"] = align;
        attrs.Remove("verticalAlignment");
        if (QuoteTransfer.Text(attrs, "className") is { } classes)
        {
            var authorClasses = string.Join(' ', classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static token =>
                token is not ("wp-block-columns" or "wp-block-column" or "np-columns" or "np-column" or "npe-columns" or "npe-column" or "np-block-columns" or "np-block-column"
                    or "is-vertically-aligned-top" or "is-vertically-aligned-center" or "is-vertically-aligned-bottom" or "is-vertically-aligned-stretch"
                    or "are-vertically-aligned-top" or "are-vertically-aligned-center" or "are-vertically-aligned-bottom" or "is-not-stacked-on-mobile")));
            if (authorClasses.Length == 0)
                attrs.Remove("className");
            else
                attrs["className"] = authorClasses;
        }
        return attrs;
    }

    internal static (string? Attributes, string Html) Export(Block block, string children)
    {
        var native = block.Attrs is { } source ? JsonNode.Parse(source.GetRawText())!.AsObject() : new JsonObject();
        var appearance = (JsonObject)native.DeepClone();
        appearance.Remove("tagName");
        var group = new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(appearance) };
        var saved = TextBlockTransfer.Export(group, groupContent: "", preserveGroupTypography: true);
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("verticalAlign");
        var align = block.GetString("verticalAlign");
        if (align is "top" or "center" or "bottom" or "stretch")
            attrs["verticalAlignment"] = align;
        if (saved.Attributes is { } projected && JsonNode.Parse(projected)?["align"] is { } widthAlign)
            attrs["align"] = widthAlign.DeepClone();
        using var document = new HtmlParser().ParseDocument(saved.Html);
        var shell = document.Body!.FirstElementChild!;
        var isColumn = block.Type == "core/column";
        var classes = shell.ClassList.Select(token => token == "wp-block-group" ? isColumn ? "wp-block-column" : "wp-block-columns" : token).ToList();
        if (align is "top" or "center" or "bottom" or "stretch")
            classes.Add((isColumn ? "is-vertically-aligned-" : "are-vertically-aligned-") + align);
        if (!isColumn && !block.GetBoolean("isStackedOnMobile", true))
            classes.Add("is-not-stacked-on-mobile");
        shell.SetAttribute("class", string.Join(' ', classes));
        if (isColumn && block.GetString("width") is { Length: > 0 and <= 64 } width && Width().IsMatch(width))
        {
            var style = shell.GetAttribute("style");
            shell.SetAttribute("style", (style is null ? "" : style + ";") + "flex-basis:" + width);
        }
        // 保留子块自己的注释、空白和原生空元素写法，不再次解析并重写已序列化的子树。
        var html = shell.OuterHtml;
        return (attrs.Count > 0 ? attrs.ToJsonString() : null, html[..^6] + children + "</div>");
    }

    [GeneratedRegex(@"\A\d+(\.\d+)?(%|px|rem|em|vw|vh)\z")]
    private static partial Regex Width();
}
