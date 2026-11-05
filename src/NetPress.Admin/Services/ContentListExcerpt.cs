using System.Globalization;
using System.Text.Json;
using AngleSharp.Html.Parser;
using NetPress.Blocks;
using NetPress.Contents;

namespace NetPress.Admin.Services;

/// <summary>经典文章列表的纯文本摘要。只读静态正文块，跳过隐藏区块与动态插件内容。</summary>
internal static class ContentListExcerpt
{
    internal static string Text(Content content, bool compact)
    {
        var manual = !string.IsNullOrWhiteSpace(content.Excerpt);
        if (manual && !compact)
            return content.Excerpt!.Trim();
        var html = manual ? content.Excerpt! : string.Join(' ', Fragments(content.Body.Blocks));
        using var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script,style,template"))
            element.Remove();
        foreach (var element in document.QuerySelectorAll("p,div,li,td,th,br"))
            element.After(document.CreateTextNode(" "));
        var text = string.Join(' ', (document.Body?.TextContent ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var limit = compact ? 15 : 55;
        var suffix = compact ? "…" : " […]";
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "zh" or "ja")
        {
            var runes = text.EnumerateRunes().Take(limit + 1).ToArray();
            return runes.Length <= limit ? text : string.Concat(runes.Take(limit)) + suffix;
        }
        var words = text.Split(' ', limit + 1);
        return words.Length <= limit ? text : string.Join(' ', words[..limit]) + suffix;
    }

    private static IEnumerable<string?> Fragments(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block.Visibility is { ValueKind: JsonValueKind.False })
                continue;
            switch (block.Type)
            {
                case "core/html" or "core/freeform":
                    yield return block.GetString("html");
                    break;
                case "core/pullquote":
                    yield return block.GetString("value") ?? block.GetString("text");
                    break;
                case "core/preformatted" or "core/verse":
                    yield return block.GetString("content") ?? block.GetString("text");
                    break;
                case "core/paragraph" or "core/heading" or "core/list-item" or "core/quote":
                    yield return block.GetString("text");
                    break;
                case "core/list":
                    if (block.Attrs is { ValueKind: JsonValueKind.Object } list && list.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in items.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.String))
                            yield return item.GetString();
                    }
                    break;
                case "core/table":
                    if (block.Attrs is { ValueKind: JsonValueKind.Object } table && table.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var row in rows.EnumerateArray())
                        {
                            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("cells", out var cells) && cells.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var cell in cells.EnumerateArray().Where(static cell => cell.ValueKind == JsonValueKind.String))
                                    yield return cell.GetString();
                            }
                        }
                    }
                    yield return block.GetString("caption");
                    break;
                case "core/group" or "core/columns" or "core/column" or "core/media-text":
                    break;
                default:
                    continue;
            }
            foreach (var child in Fragments(block.Children))
                yield return child;
            if (block.Type is "core/quote" or "core/pullquote")
                yield return block.GetString("citation");
        }
    }
}
