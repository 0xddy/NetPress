using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>经典区块的属性。</summary>
/// <param name="Html">经典编辑器写的 HTML（保存时按块级白名单清洗）。</param>
public sealed record FreeformAttrs(string? Html);

/// <summary>
/// <c>core/freeform</c>（经典）的渲染器：经典编辑器（照 WordPress 的可视化 / 代码两种视图）存下的一整段 HTML。
/// 输出前做一次「自动分段」（WordPress wpautop 的主要规则）：块级元素之外、空行隔开的文字成段落，段内单个换行成 <c>&lt;br&gt;</c>；
/// 块级元素（连同里面的内容）与 HTML 注释原样输出——所以在代码视图里直接敲的文字也会成段，可视化视图产出的 <c>&lt;p&gt;</c> 不受影响。
/// </summary>
public sealed partial class FreeformBlock : BlockRenderer<FreeformAttrs>
{
    private static readonly HashSet<string> BlockTags = new(
        ["p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "figure", "figcaption", "table", "thead", "tbody", "tfoot", "tr", "td", "th",
         "caption", "div", "hr", "dl", "dt", "dd", "details", "summary", "section", "article", "aside", "header", "footer", "nav", "address", "iframe", "video", "audio",
         "form", "fieldset", "legend", "style", "script", "noscript"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> VoidTags = new(["hr", "br", "img", "input", "source", "track", "wbr", "col", "embed"], StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<FreeformAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var html = Autop(context.TypedAttrs?.Html);
        return ValueTask.FromResult(context.WrapperAttributes.IsEmpty
            ? new Html(html)
            : new Html($"<div{context.Wrapper()}>\n{html}</div>\n"));
    }

    /// <summary>自动分段（见类型说明）。</summary>
    /// <param name="html">经典 HTML。</param>
    /// <returns>分好段的 HTML，每块一行结尾。</returns>
    public static string Autop(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return "";
        }

        var text = html.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var output = new StringBuilder(text.Length + 64);
        var inline = new StringBuilder();
        var position = 0;
        while (position < text.Length)
        {
            var match = Token().Match(text, position);
            if (!match.Success)
            {
                inline.Append(text, position, text.Length - position);
                break;
            }

            inline.Append(text, position, match.Index - position);
            if (match.Groups["comment"].Success)
            {
                if (match.Value.AsSpan(4, match.Length - 7).Trim().Equals("more", StringComparison.OrdinalIgnoreCase))
                {
                    inline.Append(match.Value);
                    position = match.Index + match.Length;
                    continue;
                }

                Flush(inline, output);
                output.Append(match.Value).Append('\n');
                position = match.Index + match.Length;
                continue;
            }

            var name = match.Groups["name"].Value;
            if (match.Groups["close"].Success || !BlockTags.Contains(name))
            {
                // 行内标签（或多出来的块级结束标签）留在当前这一段里
                inline.Append(match.Value);
                position = match.Index + match.Length;
                continue;
            }

            // 顶层的块级元素：连同内容原样输出到配对的结束标签
            Flush(inline, output);
            var end = VoidTags.Contains(name) || match.Value.EndsWith("/>", StringComparison.Ordinal) ? match.Index + match.Length : CloseOf(text, name, match.Index + match.Length);
            output.Append(text, match.Index, end - match.Index).Append('\n');
            position = end;
        }

        Flush(inline, output);
        return output.ToString();
    }

    /// <summary>从 <paramref name="from"/> 起找与 <paramref name="name"/> 配对的结束标签之后的位置（同名嵌套计数）；找不到就到结尾。</summary>
    private static int CloseOf(string text, string name, int from)
    {
        var depth = 1;
        var position = from;
        while (true)
        {
            var match = Token().Match(text, position);
            if (!match.Success)
            {
                return text.Length;
            }

            position = match.Index + match.Length;
            if (match.Groups["comment"].Success || !string.Equals(match.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            depth += match.Groups["close"].Success ? -1 : match.Value.EndsWith("/>", StringComparison.Ordinal) ? 0 : 1;
            if (depth == 0)
            {
                return position;
            }
        }
    }

    /// <summary>把积攒的行内内容按空行分成段落写出去。</summary>
    private static void Flush(StringBuilder inline, StringBuilder output)
    {
        if (inline.Length == 0)
        {
            return;
        }

        foreach (var chunk in Paragraphs().Split(inline.ToString()))
        {
            var trimmed = chunk.Trim();
            if (trimmed.Length > 0)
            {
                output.Append("<p>").Append(trimmed.Replace("\n", "<br>\n", StringComparison.Ordinal)).Append("</p>\n");
            }
        }

        inline.Clear();
    }

    [GeneratedRegex("(?<comment><!--[\\s\\S]*?-->)|<(?<close>/)?(?<name>[a-zA-Z][a-zA-Z0-9]*)\\b[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    [GeneratedRegex("\\n\\s*\\n", RegexOptions.CultureInvariant)]
    private static partial Regex Paragraphs();
}
