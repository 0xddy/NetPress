using System.Text.RegularExpressions;

namespace NetPress.Localization.Extraction;

/// <summary>
/// C# 与 Razor 的识别规则：翻译器索引器（<c>T["原文"]</c>）、<c>Translate</c> 系方法、<c>I18n.Mark</c> 标记。
/// Razor 的 <c>@code</c> 块与标记里都适用。
/// </summary>
internal static partial class CSharpScanner
{
    /// <summary>扫一个 C# / Razor 文件。</summary>
    /// <param name="file">文件路径（填进结果）。</param>
    /// <param name="text">文件内容。</param>
    /// <param name="razor">是 Razor：只去掉 <c>@* *@</c> 与 <c>&lt;!-- --&gt;</c> 注释，不对整份文件做 C# 记号化。</param>
    public static ScanResult Scan(string file, string text, bool razor)
    {
        var stripped = razor ? StripRazorComments(text) : StripComments(text);
        var map = new LineMap(text);
        var found = new List<(int Position, ExtractedMessage Message)>();
        var spans = new List<SourceSpan>();

        void Add(int position, string? context, string id, string? pluralId, SourceSpan idSpan)
        {
            var line = map.LineOf(idSpan.Start);
            found.Add((position, new ExtractedMessage(context, id, pluralId, file, line, TranslatorComments.Of(map, line))));
        }

        foreach (Match match in IndexerPattern().Matches(stripped))
        {
            if (Literals.TryReadCSharp(stripped, match.Index + match.Length, out var id, out var span, out var next)
                && Literals.SkipWhiteSpace(stripped, next) is var end && end < stripped.Length && stripped[end] is ']' or ',')
            {
                spans.Add(span);
                Add(match.Index, null, id, null, span);
            }
        }

        foreach (Match match in MethodPattern().Matches(stripped))
        {
            var name = match.Groups[1].Value;
            var count = name switch
            {
                "Translate" => 1,
                "TranslateContext" => 2,
                "TranslatePlural" => 2,
                _ => 3,
            };
            if (!TryReadArguments(stripped, match.Index + match.Length, count, out var values, out var argumentSpans))
            {
                continue;
            }

            string? context = null;
            string? pluralId = null;
            string id;
            int idIndex;
            switch (name)
            {
                case "Translate":
                    id = values[0];
                    idIndex = 0;
                    break;
                case "TranslateContext":
                    context = values[0];
                    id = values[1];
                    idIndex = 1;
                    break;
                case "TranslatePlural":
                    id = values[0];
                    pluralId = values[1];
                    idIndex = 0;
                    break;
                default:
                    context = values[0];
                    id = values[1];
                    pluralId = values[2];
                    idIndex = 1;
                    break;
            }

            spans.AddRange(argumentSpans);
            Add(match.Index, context, id, pluralId, argumentSpans[idIndex]);
        }

        foreach (Match match in MarkPattern().Matches(stripped))
        {
            if (Literals.TryReadCSharp(stripped, match.Index + match.Length, out var id, out var span, out var next)
                && Literals.SkipWhiteSpace(stripped, next) is var end && end < stripped.Length && stripped[end] == ')')
            {
                spans.Add(span);
                Add(match.Index, null, id, null, span);
            }
        }

        foreach (Match match in ProblemPattern().Matches(stripped))
        {
            // ApiSupport 内部包装器使用无前缀调用，其他文件仅认既定的 Problems 入口。
            if (!match.Groups[1].Success && !file.Replace('\\', '/').EndsWith("/NetPress.Api/ApiSupport.cs", StringComparison.Ordinal))
            {
                continue;
            }

            var method = match.Groups[2].Value;
            foreach (var (start, end, ordinal) in CallArguments(stripped, match.Index + match.Length))
            {
                var argument = ArgumentNamePattern().Match(stripped, start);
                var name = argument.Groups[1].Success ? argument.Groups[1].Value : null;
                var wanted = method switch
                {
                    "Problem" => name is "title" or "key" || (name is null && ordinal is 1 or 2),
                    "Detail" => name == "title" || (name is null && ordinal == 1),
                    "WithDetail" => name == "key" || (name is null && ordinal == 1),
                    _ => name == "key" || (name is null && ordinal == 0),
                };
                var position = start + argument.Length;
                if (wanted && Literals.TryReadCSharp(stripped, position, out var id, out var span, out var next)
                    && string.IsNullOrWhiteSpace(stripped[next..end]))
                {
                    spans.Add(span);
                    Add(match.Index, null, id, null, span);
                }
            }
        }

        return new ScanResult([.. found.OrderBy(static f => f.Position).Select(static f => f.Message)], stripped, spans);
    }

    /// <summary>按顶层逗号切分实参，跳过字符串和嵌套表达式，避免误取 detail、code 或格式参数。</summary>
    private static IEnumerable<(int Start, int End, int Ordinal)> CallArguments(string text, int start)
    {
        var depth = 0;
        var ordinal = 0;
        for (var index = start; index < text.Length; index++)
        {
            if (text[index] is '"' or '@' or '$')
            {
                var next = SkipStringLiteral(text, index);
                if (next > index)
                {
                    index = next - 1;
                    continue;
                }
            }

            if (text[index] == '\'')
            {
                index = SkipCharLiteral(text, index) - 1;
                continue;
            }

            if (text[index] == ')' && depth == 0)
            {
                yield return (start, index, ordinal);
                yield break;
            }

            if (text[index] == ',' && depth == 0)
            {
                yield return (start, index, ordinal++);
                start = index + 1;
            }
            else if (text[index] is '(' or '[' or '{')
            {
                depth++;
            }
            else if (text[index] is ')' or ']' or '}')
            {
                depth--;
            }
        }
    }

    /// <summary>把 C# 的 <c>//</c> 与 <c>/* */</c> 注释换成等长空白（字符串与字符字面量里的不算注释）。</summary>
    public static string StripComments(string text)
    {
        var buffer = text.ToCharArray();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var newLine = text.IndexOf('\n', i);
                var stop = newLine < 0 ? text.Length : newLine;
                Blanking.Blank(buffer, i, stop);
                i = stop;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = close < 0 ? text.Length : close + 2;
                Blanking.Blank(buffer, i, stop);
                i = stop;
            }
            else if (c == '\'')
            {
                i = SkipCharLiteral(text, i);
            }
            else if (c is '"' or '@' or '$')
            {
                var next = SkipStringLiteral(text, i);
                i = next > i ? next : i + 1;
            }
            else
            {
                i++;
            }
        }

        return new string(buffer);
    }

    /// <summary>
    /// 把 Razor 的 <c>@* *@</c>、<c>&lt;!-- --&gt;</c> 注释与 <c>@code</c> 块里的 <c>//</c> 行注释换成等长空白：
    /// 整行是注释，或跟在 <c>;</c> <c>{</c> <c>}</c> <c>)</c> 后面的行尾注释才算（<c>https://</c> 这种不算）。
    /// </summary>
    public static string StripRazorComments(string text)
    {
        var buffer = text.ToCharArray();
        Blanking.BlankBetween(text, buffer, "@*", "*@");
        Blanking.BlankBetween(text, buffer, "<!--", "-->");
        var lineStart = 0;
        for (var i = 0; i <= buffer.Length; i++)
        {
            if (i == buffer.Length || buffer[i] == '\n')
            {
                BlankLineComment(buffer, lineStart, i);
                lineStart = i + 1;
            }
        }

        return new string(buffer);
    }

    /// <summary>一行里的 <c>//</c> 行注释：前面只有空白，或前一个非空白字符是 <c>;</c> <c>{</c> <c>}</c> <c>)</c>。</summary>
    private static void BlankLineComment(char[] buffer, int start, int end)
    {
        for (var i = start; i + 1 < end; i++)
        {
            if (buffer[i] != '/' || buffer[i + 1] != '/')
            {
                continue;
            }

            var before = i - 1;
            while (before >= start && (buffer[before] == ' ' || buffer[before] == '\t'))
            {
                before--;
            }

            if (before < start || buffer[before] is ';' or '{' or '}' or ')')
            {
                Blanking.Blank(buffer, i, end);
                return;
            }
        }
    }

    /// <summary>读连着的 <paramref name="count"/> 个普通字符串字面量参数（之间允许空白、换行与一个逗号）。</summary>
    private static bool TryReadArguments(string text, int index, int count, out string[] values, out SourceSpan[] spans)
    {
        values = new string[count];
        spans = new SourceSpan[count];
        var i = index;
        for (var n = 0; n < count; n++)
        {
            if (n > 0 && !Literals.TrySkipComma(text, i, out i))
            {
                return false;
            }

            if (!Literals.TryReadCSharp(text, i, out var value, out var span, out i))
            {
                return false;
            }

            values[n] = value;
            spans[n] = span;
        }

        var end = Literals.SkipWhiteSpace(text, i);
        return end < text.Length && text[end] is ')' or ',';
    }

    /// <summary>跳过字符字面量；跨行就当没有字面量。</summary>
    private static int SkipCharLiteral(string text, int index)
    {
        var i = index + 1;
        while (i < text.Length && text[i] != '\'' && text[i] != '\n')
        {
            i += text[i] == '\\' ? 2 : 1;
        }

        return i < text.Length && text[i] == '\'' ? i + 1 : index + 1;
    }

    /// <summary>跳过一处字符串字面量（普通 / 逐字 / 内插 / 原始）；<paramref name="index"/> 不是字面量开头就原样返回。</summary>
    private static int SkipStringLiteral(string text, int index)
    {
        var i = index;
        var verbatim = false;
        var interpolated = false;
        while (i < text.Length && (text[i] == '@' || text[i] == '$'))
        {
            if (text[i] == '@')
            {
                verbatim = true;
            }
            else
            {
                interpolated = true;
            }

            i++;
        }

        if (i >= text.Length || text[i] != '"')
        {
            return index;
        }

        var quotes = 0;
        while (i + quotes < text.Length && text[i + quotes] == '"')
        {
            quotes++;
        }

        if (quotes >= 3)
        {
            return SkipRaw(text, i + quotes, quotes);
        }

        if (verbatim)
        {
            return SkipVerbatim(text, i + 1);
        }

        return SkipQuoted(text, i, interpolated);
    }

    private static int SkipRaw(string text, int index, int fence)
    {
        var i = index;
        while (i < text.Length)
        {
            if (text[i] != '"')
            {
                i++;
                continue;
            }

            var run = 0;
            while (i + run < text.Length && text[i + run] == '"')
            {
                run++;
            }

            if (run >= fence)
            {
                return i + run;
            }

            i += run;
        }

        return text.Length;
    }

    private static int SkipVerbatim(string text, int index)
    {
        var i = index;
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return text.Length;
    }

    private static int SkipQuoted(string text, int index, bool interpolated)
    {
        var i = index + 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                return i + 1;
            }

            if (c == '\n')
            {
                return i;
            }

            if (interpolated && c == '{')
            {
                if (i + 1 < text.Length && text[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                i = SkipHole(text, i + 1);
                continue;
            }

            i++;
        }

        return text.Length;
    }

    /// <summary>跳过内插字符串里的 <c>{…}</c>（里面可能还有字符串与字符字面量）。</summary>
    private static int SkipHole(string text, int index)
    {
        var depth = 1;
        var i = index;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '"' or '@' or '$')
            {
                var next = SkipStringLiteral(text, i);
                i = next > i ? next : i + 1;
                continue;
            }

            if (c == '\'')
            {
                i = SkipCharLiteral(text, i);
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i + 1;
                }
            }

            i++;
        }

        return text.Length;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:T|[A-Za-z0-9_]*ranslator)\s*\[")]
    private static partial Regex IndexerPattern();

    [GeneratedRegex(@"\.\s*(TranslatePluralContext|TranslatePlural|TranslateContext|Translate)\s*\(")]
    private static partial Regex MethodPattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])Mark\s*\(")]
    private static partial Regex MarkPattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:(Problems)\s*\.\s*)?(BadRequest|NotFound|Conflict|InvalidPackageUrl|Rejected|WithDetail|Problem|Detail)\s*\(")]
    private static partial Regex ProblemPattern();

    [GeneratedRegex(@"\G\s*(?:([A-Za-z_][A-Za-z0-9_]*)\s*:\s*)?")]
    private static partial Regex ArgumentNamePattern();
}
