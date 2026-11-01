using System.Globalization;
using System.Text;

namespace NetPress.Localization.Extraction;

/// <summary>
/// 按扩展名选规则扫一个源文件的文本，找出翻译调用里的原文。
/// 只认普通字符串字面量：逐字（<c>@"…"</c>）、内插（<c>$"…"</c>）、原始（<c>"""…"""</c>）字面量提取不到，原文必须写成普通字面量。
/// </summary>
public static class SourceScanner
{
    private static readonly string[] KnownExtensions = [".cs", ".razor", ".liquid", ".ts", ".tsx"];

    /// <summary>认得这个文件的扩展名（<c>.cs</c>、<c>.razor</c>、<c>.liquid</c>、<c>.ts</c>、<c>.tsx</c>，不分大小写）。</summary>
    /// <param name="file">文件路径或文件名。</param>
    public static bool Supports(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var extension = Path.GetExtension(file);
        foreach (var known in KnownExtensions)
        {
            if (extension.Equals(known, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>扫出文件里的原文，按出现顺序。</summary>
    /// <param name="file">文件路径（相对根目录、正斜杠；只用来定扩展名与填 <see cref="ExtractedMessage.File"/>）。</param>
    /// <param name="text">文件内容。</param>
    public static IReadOnlyList<ExtractedMessage> Scan(string file, string text) => ScanDetailed(file, text).Messages;

    /// <summary>扫描结果连同去掉注释后的文本与翻译调用里的字面量位置（给「未翻译中文」扫描器用）。</summary>
    internal static ScanResult ScanDetailed(string file, string text)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(text);
        var extension = Path.GetExtension(file);
        if (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return CSharpScanner.Scan(file, text, razor: false);
        }

        if (extension.Equals(".razor", StringComparison.OrdinalIgnoreCase))
        {
            return CSharpScanner.Scan(file, text, razor: true);
        }

        if (extension.Equals(".liquid", StringComparison.OrdinalIgnoreCase))
        {
            return LiquidScanner.Scan(file, text);
        }

        if (extension.Equals(".ts", StringComparison.OrdinalIgnoreCase) || extension.Equals(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            return ScriptScanner.Scan(file, text);
        }

        return new ScanResult([], text, []);
    }
}

/// <summary>文本里的一段（<c>[Start, End)</c>，字符偏移）。</summary>
internal readonly record struct SourceSpan(int Start, int End);

/// <summary>一次扫描的结果。</summary>
/// <param name="Messages">提取到的原文，按出现顺序。</param>
/// <param name="Stripped">把注释换成等长空白后的文本（行号与原文一致）。</param>
/// <param name="LiteralSpans">翻译调用 / 标记里字面量的位置（含引号）。</param>
internal sealed record ScanResult(List<ExtractedMessage> Messages, string Stripped, List<SourceSpan> LiteralSpans);

/// <summary>行号与行文本：偏移换行号、按行号取原文那一行。</summary>
internal sealed class LineMap
{
    private readonly string _text;
    private readonly int[] _starts;

    public LineMap(string text)
    {
        _text = text;
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        _starts = [.. starts];
    }

    /// <summary>行数。</summary>
    public int Count => _starts.Length;

    /// <summary>偏移所在的行号（从 1 数）。</summary>
    public int LineOf(int offset)
    {
        var index = Array.BinarySearch(_starts, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    /// <summary>取一行的文本（不含换行）；行号越界返回空串。</summary>
    public string Line(int number)
    {
        if (number < 1 || number > _starts.Length)
        {
            return string.Empty;
        }

        var start = _starts[number - 1];
        var end = number < _starts.Length ? _starts[number] : _text.Length;
        while (end > start && (_text[end - 1] == '\n' || _text[end - 1] == '\r'))
        {
            end--;
        }

        return _text[start..end];
    }
}

/// <summary>给译者的说明：紧挨着的上一行里的 <c>translators:</c> 注释。</summary>
internal static class TranslatorComments
{
    private const string Marker = "translators:";

    private static readonly string[] Closers = ["{% endcomment %}", "-->", "*/", "*@", "#}", "%}"];

    /// <summary>取某一行的说明；上一行没有 <c>translators:</c> 返回 <see langword="null"/>。</summary>
    public static string? Of(LineMap map, int line)
    {
        if (line <= 1)
        {
            return null;
        }

        var previous = map.Line(line - 1);
        var index = previous.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var comment = previous[(index + Marker.Length)..].Trim();
        var again = true;
        while (again)
        {
            again = false;
            foreach (var closer in Closers)
            {
                if (comment.EndsWith(closer, StringComparison.Ordinal))
                {
                    comment = comment[..^closer.Length].TrimEnd();
                    again = true;
                    break;
                }
            }
        }

        return comment.Length == 0 ? null : comment;
    }
}

/// <summary>把文本里的一段换成等长空白（保留换行，行号不变）。</summary>
internal static class Blanking
{
    /// <summary>把 <c>[start, end)</c> 换成空白。</summary>
    public static void Blank(char[] buffer, int start, int end)
    {
        for (var i = Math.Max(start, 0); i < Math.Min(end, buffer.Length); i++)
        {
            if (buffer[i] != '\n')
            {
                buffer[i] = ' ';
            }
        }
    }

    /// <summary>把每一处 <paramref name="open"/> 到 <paramref name="close"/> 之间（含两端标记）换成空白；没有结束标记就到文末。</summary>
    public static void BlankBetween(string text, char[] buffer, string open, string close)
    {
        var i = 0;
        while (i < text.Length)
        {
            var start = text.IndexOf(open, i, StringComparison.Ordinal);
            if (start < 0)
            {
                return;
            }

            var found = text.IndexOf(close, start + open.Length, StringComparison.Ordinal);
            var end = found < 0 ? text.Length : found + close.Length;
            Blank(buffer, start, end);
            i = end;
        }
    }
}

/// <summary>读字符串字面量。</summary>
internal static class Literals
{
    /// <summary>跳过空白（含换行）。</summary>
    public static int SkipWhiteSpace(string text, int index)
    {
        var i = index;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary>跳过参数之间的逗号；下一个非空白字符不是逗号就返回 <see langword="false"/>。</summary>
    public static bool TrySkipComma(string text, int index, out int next)
    {
        next = SkipWhiteSpace(text, index);
        if (next < text.Length && text[next] == ',')
        {
            next++;
            return true;
        }

        return false;
    }

    /// <summary>读 C# 的普通字符串字面量（跳过前导空白）；逐字、内插、原始字面量不认。</summary>
    /// <param name="text">文本。</param>
    /// <param name="index">起点。</param>
    /// <param name="value">解码后的内容。</param>
    /// <param name="span">字面量的位置（含引号）。</param>
    /// <param name="next">字面量之后的位置。</param>
    public static bool TryReadCSharp(string text, int index, out string value, out SourceSpan span, out int next)
    {
        value = string.Empty;
        span = default;
        next = index;
        var start = SkipWhiteSpace(text, index);
        if (start >= text.Length || text[start] != '"')
        {
            return false;
        }

        if (start > 0 && (text[start - 1] == '@' || text[start - 1] == '$'))
        {
            return false;
        }

        if (start + 2 < text.Length && text[start + 1] == '"' && text[start + 2] == '"')
        {
            return false;
        }

        var builder = new StringBuilder();
        var i = start + 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"')
            {
                value = builder.ToString();
                span = new SourceSpan(start, i + 1);
                next = i + 1;
                return true;
            }

            if (c == '\\' && i + 1 < text.Length)
            {
                i = AppendEscape(text, i + 1, builder);
                continue;
            }

            if (c is '\n' or '\r')
            {
                return false;
            }

            builder.Append(c);
            i++;
        }

        return false;
    }

    /// <summary>读 TS 的字符串字面量（单引号、双引号，或不含 <c>${</c> 的反引号串）。</summary>
    /// <param name="text">文本。</param>
    /// <param name="index">起点。</param>
    /// <param name="value">解码后的内容。</param>
    /// <param name="span">字面量的位置（含引号）。</param>
    /// <param name="next">字面量之后的位置。</param>
    public static bool TryReadScript(string text, int index, out string value, out SourceSpan span, out int next)
    {
        value = string.Empty;
        span = default;
        next = index;
        var start = SkipWhiteSpace(text, index);
        if (start >= text.Length)
        {
            return false;
        }

        var quote = text[start];
        if (quote is not ('\'' or '"' or '`'))
        {
            return false;
        }

        var builder = new StringBuilder();
        var i = start + 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == quote)
            {
                value = builder.ToString();
                span = new SourceSpan(start, i + 1);
                next = i + 1;
                return true;
            }

            if (c == '\\' && i + 1 < text.Length)
            {
                i = AppendEscape(text, i + 1, builder);
                continue;
            }

            if (quote == '`' && c == '$' && i + 1 < text.Length && text[i + 1] == '{')
            {
                return false;
            }

            if (quote != '`' && c is '\n' or '\r')
            {
                return false;
            }

            builder.Append(c);
            i++;
        }

        return false;
    }

    /// <summary>解码一个转义；<paramref name="index"/> 指向反斜杠后面那个字符，返回转义之后的位置。</summary>
    private static int AppendEscape(string text, int index, StringBuilder builder)
    {
        var c = text[index];
        switch (c)
        {
            case 'n':
                builder.Append('\n');
                return index + 1;
            case 'r':
                builder.Append('\r');
                return index + 1;
            case 't':
                builder.Append('\t');
                return index + 1;
            case '0':
                builder.Append('\0');
                return index + 1;
            case 'a':
                builder.Append('\a');
                return index + 1;
            case 'b':
                builder.Append('\b');
                return index + 1;
            case 'f':
                builder.Append('\f');
                return index + 1;
            case 'v':
                builder.Append('\v');
                return index + 1;
            case 'u' when TryHex(text, index + 1, 4, out var wide):
                builder.Append((char)wide);
                return index + 5;
            case 'x':
            {
                var digits = 0;
                while (digits < 4 && TryHex(text, index + 1, digits + 1, out _))
                {
                    digits++;
                }

                if (digits > 0 && TryHex(text, index + 1, digits, out var code))
                {
                    builder.Append((char)code);
                    return index + 1 + digits;
                }

                builder.Append(c);
                return index + 1;
            }

            default:
                builder.Append(c);
                return index + 1;
        }
    }

    private static bool TryHex(string text, int index, int length, out int value)
    {
        value = 0;
        if (index + length > text.Length)
        {
            return false;
        }

        return int.TryParse(text.AsSpan(index, length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
