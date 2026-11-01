using System.Text.RegularExpressions;

namespace NetPress.Localization.Extraction;

/// <summary>
/// 找出不在翻译调用、注释、日志里的中文：源码里写死的界面文案。
/// 架构测试拿它把关——界面文案都要经翻译调用，故意写死的行在注释里写 <c>i18n: ignore</c> 放行。
/// </summary>
public static partial class UntranslatedText
{
    private const string IgnoreMarker = "i18n: ignore";

    private const string LoggerMessageMarker = "[LoggerMessage(";

    /// <summary>扫出写死的中文。</summary>
    /// <param name="file">文件路径（相对根目录、正斜杠；只用来定扩展名）。</param>
    /// <param name="text">文件内容。</param>
    /// <returns>命中的行号（从 1 数）与那一行去掉首尾空白的文本，按行号序。</returns>
    public static IReadOnlyList<(int Line, string Text)> Find(string file, string text)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(text);
        if (!SourceScanner.Supports(file))
        {
            return [];
        }

        // 去掉注释（ScanDetailed 已经做了）、翻译调用里的字面量、nameof 与日志行，剩下的中文就是写死的
        var result = SourceScanner.ScanDetailed(file, text);
        var buffer = result.Stripped.ToCharArray();
        foreach (var span in result.LiteralSpans)
        {
            Blanking.Blank(buffer, span.Start, span.End);
        }

        var scrubbed = new string(buffer);
        foreach (Match match in NameOfPattern().Matches(scrubbed))
        {
            Blanking.Blank(buffer, match.Index, match.Index + match.Length);
        }

        var source = new LineMap(text);
        var scrubbedMap = new LineMap(scrubbed);
        var logLines = new HashSet<int>();
        foreach (Match match in LogPattern().Matches(scrubbed))
        {
            logLines.Add(scrubbedMap.LineOf(match.Index));
        }

        var cleaned = new LineMap(new string(buffer));
        var hits = new List<(int Line, string Text)>();
        for (var line = 1; line <= cleaned.Count; line++)
        {
            var original = source.Line(line);
            if (original.Contains(IgnoreMarker, StringComparison.OrdinalIgnoreCase)
                || original.Contains(LoggerMessageMarker, StringComparison.Ordinal)
                || logLines.Contains(line))
            {
                continue;
            }

            if (HasChinese(cleaned.Line(line)))
            {
                hits.Add((line, original.Trim()));
            }
        }

        return hits;
    }

    /// <summary>有中文字符：汉字（U+4E00–U+9FFF）、中文标点（U+3000–U+303F）、全角标点（U+FF00–U+FFEF）。</summary>
    private static bool HasChinese(string line)
    {
        foreach (var c in line)
        {
            if (c is (>= '一' and <= '鿿') or (>= '　' and <= '〿') or (>= '＀' and <= '￯'))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"nameof\s*\([^()]*\)")]
    private static partial Regex NameOfPattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])_?[lL]og(?:ger)?\s*\.\s*(?:Log[A-Za-z]*|Trace|Debug|Information|Warning|Error|Critical)\s*\(")]
    private static partial Regex LogPattern();
}
