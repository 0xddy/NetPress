using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>保留预格式与诗歌的共同 pre 保存结构，外观继续使用既有安全投影。</summary>
internal static class PreformattedTransfer
{
    internal static JsonObject Import(JsonObject? source, IElement? pre, string content, Func<string, string>? rewriteUrl)
    {
        var attrs = QuoteTransfer.Import(source, pre, rewriteUrl, pullquote: true);
        attrs.Remove("allowedBlocks");
        attrs["content"] = content;
        if (source?["metadata"] is JsonObject metadata)
            attrs["metadata"] = metadata.DeepClone();
        var custom = (QuoteTransfer.Text(attrs, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(static token => token is not ("wp-block-preformatted" or "np-block-preformatted" or "wp-block-verse" or "np-block-verse"));
        var classes = string.Join(' ', custom);
        attrs.Remove("className");
        if (classes.Length > 0)
            attrs["className"] = classes;
        return attrs;
    }

    internal static (string? Attributes, string Html) Export(Block block, string content)
    {
        var common = TextBlockTransfer.Export(new Block { Type = "core/quote", Attrs = block.Attrs }, quoteContent: "");
        using var document = new HtmlParser().ParseDocument(common.Html);
        var shell = document.Body!.FirstElementChild!;
        shell.ClassList.Remove("wp-block-quote");
        shell.ClassList.Add(block.Type == "core/verse" ? "wp-block-verse" : "wp-block-preformatted");
        var html = new StringBuilder("<pre");
        foreach (var attribute in shell.Attributes)
            html.Append(' ').Append(attribute.Name).Append("=\"").Append(System.Net.WebUtility.HtmlEncode(attribute.Value)).Append('"');
        html.Append('>');
        if (content.StartsWith('\n'))
            html.Append('\n');
        html.Append(content).Append("</pre>");
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        if (block.Attrs is { ValueKind: JsonValueKind.Object } source && source.TryGetProperty("metadata", out var metadata))
            attrs["metadata"] = JsonNode.Parse(metadata.GetRawText());
        return (attrs.Count > 0 ? attrs.ToJsonString() : null, html.ToString());
    }
}
