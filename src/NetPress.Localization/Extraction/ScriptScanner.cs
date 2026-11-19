using System.Text.RegularExpressions;

namespace NetPress.Localization.Extraction;

/// <summary>TypeScript / TSX 的识别规则：<c>__()</c>、<c>_x()</c>、<c>_n()</c>、<c>_nx()</c>。</summary>
internal static partial class ScriptScanner
{
    /// <summary>扫一个 TS / TSX 文件。</summary>
    /// <param name="file">文件路径（填进结果）。</param>
    /// <param name="text">文件内容。</param>
    public static ScanResult Scan(string file, string text)
    {
        var stripped = StripComments(text);
        var map = new LineMap(text);
        var messages = new List<ExtractedMessage>();
        var spans = new List<SourceSpan>();
        foreach (Match match in CallPattern().Matches(stripped))
        {
            var name = match.Groups[1].Value;
            var count = name switch
            {
                "__" => 1,
                "_x" => 2,
                "_n" => 2,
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
                case "__":
                    id = values[0];
                    idIndex = 0;
                    break;
                case "_x":
                    context = values[0];
                    id = values[1];
                    idIndex = 1;
                    break;
                case "_n":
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

            var line = map.LineOf(argumentSpans[idIndex].Start);
            messages.Add(new ExtractedMessage(context, id, pluralId, file, line, TranslatorComments.Of(map, line)));
            spans.AddRange(argumentSpans);
        }

        return new ScanResult(messages, stripped, spans);
    }

    /// <summary>把注释和正则字面量换成等长空白；字符串与模板串里的注释符号保留。</summary>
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
            else if (c == '/' && TrySkipRegex(text, i, out var end))
            {
                Blanking.Blank(buffer, i, end);
                i = end;
            }
            else if (c is '\'' or '"')
            {
                i = SkipQuoted(text, i);
            }
            else if (c == '`')
            {
                i = SkipTemplate(text, i);
            }
            else
            {
                i++;
            }
        }

        return new string(buffer);
    }

    /// <summary>读连着的 <paramref name="count"/> 个字符串字面量参数（之间允许空白、换行与一个逗号）。</summary>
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

            if (!Literals.TryReadScript(text, i, out var value, out var span, out i))
            {
                return false;
            }

            values[n] = value;
            spans[n] = span;
        }

        var end = Literals.SkipWhiteSpace(text, i);
        return end < text.Length && text[end] is ')' or ',';
    }

    private static int SkipQuoted(string text, int index)
    {
        var quote = text[index];
        var i = index + 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == quote)
            {
                return i + 1;
            }

            if (c == '\n')
            {
                return i;
            }

            i++;
        }

        return text.Length;
    }

    /// <summary>表达式起始位置的斜杠是正则；运算数后的斜杠仍按除号处理。</summary>
    private static bool TrySkipRegex(string text, int index, out int end)
    {
        end = index;
        var previous = index - 1;
        while (previous >= 0 && char.IsWhiteSpace(text[previous]))
            previous--;
        if (previous >= 0 && !"=(:,[!&|?;{>".Contains(text[previous], StringComparison.Ordinal))
        {
            var stop = previous + 1;
            while (previous >= 0 && char.IsLetter(text[previous]))
                previous--;
            if (text[(previous + 1)..stop] is not ("return" or "throw" or "case" or "yield"))
                return false;
        }

        var inClass = false;
        for (var i = index + 1; i < text.Length && text[i] is not ('\n' or '\r'); i++)
        {
            if (text[i] == '\\')
            { i++; continue; }
            if (text[i] == '[')
            {
                inClass = true;
            }
            else if (text[i] == ']')
            {
                inClass = false;
            }
            else if (text[i] == '/' && !inClass)
            {
                end = i + 1;
                while (end < text.Length && char.IsAsciiLetter(text[end]))
                    end++;
                return true;
            }
        }

        return false;
    }

    private static int SkipTemplate(string text, int index)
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

            if (c == '`')
            {
                return i + 1;
            }

            if (c == '$' && i + 1 < text.Length && text[i + 1] == '{')
            {
                i = SkipHole(text, i + 2);
                continue;
            }

            i++;
        }

        return text.Length;
    }

    /// <summary>跳过模板串里的 <c>${…}</c>（里面可能还有字符串）。</summary>
    private static int SkipHole(string text, int index)
    {
        var depth = 1;
        var i = index;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '/' && TrySkipRegex(text, i, out var end))
            {
                i = end;
                continue;
            }
            if (c is '\'' or '"')
            {
                i = SkipQuoted(text, i);
                continue;
            }

            if (c == '`')
            {
                i = SkipTemplate(text, i);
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

    [GeneratedRegex(@"(?<![A-Za-z0-9_$])(__|_nx|_n|_x)\s*\(")]
    private static partial Regex CallPattern();
}
