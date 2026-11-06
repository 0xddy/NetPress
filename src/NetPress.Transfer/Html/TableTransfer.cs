using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>表格外壳承载作者排版/间距，内表承载颜色/边框，单元格沿用可信渲染器。</summary>
internal static class TableTransfer
{
    internal static JsonObject Import(JsonObject? source, IElement table)
    {
        var attrs = RootAuthoringTransfer.Import("core/table", source, table);
        attrs["footerRowCount"] = table.Children.FirstOrDefault(static child => child.LocalName == "tfoot")?.Children.Count(static child => child.LocalName == "tr") ?? 0;
        var fixedLayout = true;
        if (source?["hasFixedLayout"] is JsonValue fixedValue && fixedValue.TryGetValue<bool>(out var givenLayout))
            fixedLayout = givenLayout;
        attrs["hasFixedLayout"] = fixedLayout;
        if (table.ParentElement is { LocalName: "figure" } shell)
        {
            foreach (var field in RootAuthoringTransfer.Import("core/table", source, shell))
            {
                if (field.Key is "anchor" or "className" or "style" or "align" || field.Key.StartsWith("margin", StringComparison.Ordinal) || field.Key.StartsWith("padding", StringComparison.Ordinal) ||
                    field.Key.StartsWith("customMargin", StringComparison.Ordinal) || field.Key.StartsWith("customPadding", StringComparison.Ordinal) ||
                    field.Key.StartsWith("font", StringComparison.Ordinal) || field.Key is "customFontSize" or "lineHeight" or "letterSpacing" or "textDecoration" or "textTransform")
                {
                    attrs[field.Key] = field.Value?.DeepClone();
                }
            }
        }
        return attrs;
    }

    internal static (string? Attributes, string Html) Export(Block block, IElement? rendered)
    {
        var saved = RootAuthoringTransfer.Export(block, "");
        using var document = new HtmlParser().ParseDocument(saved.Html);
        var shell = document.Body!.FirstElementChild!;
        var source = block.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : null;
        var appearance = RootAuthoringTransfer.Import("core/table", source, null);
        var authorClasses = (QuoteTransfer.Text(appearance, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rootClasses = new List<string>();
        var tableClasses = new List<string>();
        foreach (var token in shell.ClassList)
        {
            var target = token == "wp-block-table" || token.StartsWith("align", StringComparison.Ordinal) || token.StartsWith("is-style-", StringComparison.Ordinal) ||
                token.StartsWith("has-padding-", StringComparison.Ordinal) || token.StartsWith("has-margin-", StringComparison.Ordinal) || token.EndsWith("-font-size", StringComparison.Ordinal) ||
                token.EndsWith("-font-family", StringComparison.Ordinal) || authorClasses.Contains(token, StringComparer.Ordinal)
                ? rootClasses : tableClasses;
            target.Add(token);
        }
        shell.SetAttribute("class", string.Join(' ', rootClasses));
        var outerStyles = new List<string>();
        var innerStyles = new List<string>();
        foreach (var declaration in (shell.GetAttribute("style") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var target = declaration.StartsWith("margin-", StringComparison.Ordinal) || declaration.StartsWith("padding-", StringComparison.Ordinal) ||
                declaration.StartsWith("font-", StringComparison.Ordinal) || declaration.StartsWith("line-height:", StringComparison.Ordinal) || declaration.StartsWith("letter-spacing:", StringComparison.Ordinal) ||
                declaration.StartsWith("text-decoration:", StringComparison.Ordinal) || declaration.StartsWith("text-transform:", StringComparison.Ordinal) ? outerStyles : innerStyles;
            target.Add(declaration);
        }
        shell.RemoveAttribute("style");
        if (outerStyles.Count > 0)
            shell.SetAttribute("style", string.Join(';', outerStyles));
        var table = document.CreateElement("table");
        if (block.GetBoolean("hasFixedLayout", false))
        {
            tableClasses.Add("has-fixed-layout");
            innerStyles.Add("table-layout:fixed");
        }
        if (tableClasses.Count > 0)
            table.SetAttribute("class", string.Join(' ', tableClasses));
        if (innerStyles.Count > 0)
            table.SetAttribute("style", string.Join(';', innerStyles));
        table.InnerHtml = rendered?.InnerHtml ?? "<tbody></tbody>";
        foreach (var cell in table.QuerySelectorAll("th,td"))
        {
            var direction = cell.ClassList.FirstOrDefault(static token => token is "has-text-align-left" or "has-text-align-center" or "has-text-align-right");
            if (direction is not null)
                cell.SetAttribute("data-align", direction[15..]);
        }
        var attributes = saved.Attributes is null ? new JsonObject() : JsonNode.Parse(saved.Attributes)!.AsObject();
        // 本站既有表格采用自动列宽；WP 默认定宽，公开保存必须显式表达当前实际行为。
        attributes["hasFixedLayout"] = block.GetBoolean("hasFixedLayout", false);
        var caption = rendered?.ParentElement?.Children.FirstOrDefault(static element => element.LocalName == "figcaption")?.InnerHtml;
        var html = shell.OuterHtml;
        return (attributes.ToJsonString(), html[..(html.IndexOf('>') + 1)] + table.OuterHtml +
            (string.IsNullOrEmpty(caption) ? "" : "<figcaption class=\"wp-element-caption\">" + caption + "</figcaption>") + "</figure>");
    }
}
