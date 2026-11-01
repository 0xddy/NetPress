using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Localization.Extraction;

/// <summary>Liquid 模板的识别规则：<c>'原文' | t</c> 与 <c>"原文" | t</c>。</summary>
internal static partial class LiquidScanner
{
    /// <summary>扫一个 Liquid 文件。</summary>
    /// <param name="file">文件路径（填进结果）。</param>
    /// <param name="text">文件内容。</param>
    public static ScanResult Scan(string file, string text)
    {
        var stripped = StripComments(text);
        var map = new LineMap(text);
        var messages = new List<ExtractedMessage>();
        var spans = new List<SourceSpan>();
        foreach (Match match in FilterPattern().Matches(stripped))
        {
            var single = match.Groups["s"];
            var group = single.Success ? single : match.Groups["d"];
            var value = single.Success ? single.Value : Decode(group.Value);
            var span = new SourceSpan(group.Index - 1, group.Index + group.Length + 1);
            var line = map.LineOf(span.Start);
            messages.Add(new ExtractedMessage(null, value, null, file, line, TranslatorComments.Of(map, line)));
            spans.Add(span);
        }

        return new ScanResult(messages, stripped, spans);
    }

    /// <summary>把 <c>{% comment %}…{% endcomment %}</c> 与 <c>{# … #}</c> 换成等长空白。</summary>
    public static string StripComments(string text)
    {
        var buffer = text.ToCharArray();
        Blanking.BlankBetween(text, buffer, "{% comment %}", "{% endcomment %}");
        Blanking.BlankBetween(text, buffer, "{#", "#}");
        return new string(buffer);
    }

    /// <summary>双引号串里的 <c>\"</c> 与 <c>\\</c>（单引号串没有转义）。</summary>
    private static string Decode(string raw)
    {
        if (!raw.Contains('\\', StringComparison.Ordinal))
        {
            return raw;
        }

        var builder = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length && (raw[i + 1] == '"' || raw[i + 1] == '\\'))
            {
                builder.Append(raw[i + 1]);
                i++;
                continue;
            }

            builder.Append(raw[i]);
        }

        return builder.ToString();
    }

    [GeneratedRegex("""(?:'(?<s>[^'\r\n]*)'|"(?<d>(?:[^"\\\r\n]|\\.)*)")\s*\|\s*t(?![A-Za-z0-9_])""")]
    private static partial Regex FilterPattern();
}
