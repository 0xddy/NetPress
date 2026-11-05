using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>WordPress wordcount 的保存 HTML 算法；保留原生 JS 与 PHP 在数字和特殊空白上的已核实差异。</summary>
internal static partial class NativeWordCount
{
    internal static int Count(string html, string type, bool preview)
    {
        if (html.Length == 0 || !preview && html.Trim(' ', '\t', '\n', '\r', '\0', '\v').Length == 0)
            return 0;
        var text = Comments().Replace(Tags().Replace(html, "\n"), "");
        text = NonBreakingSpace().Replace(text, " ");
        var entities = preview ? JsEntities() : PhpEntities();
        if (type is "characters_excluding_spaces" or "characters_including_spaces")
        {
            text = entities.Replace(Astrals().Replace(text, "a"), "a");
            return type == "characters_including_spaces" ? IncludingSpaces().Count(text)
                : preview ? JsCharacters().Count(text) : PhpCharacters().Count(text);
        }
        text = Connectors().Replace(entities.Replace(text, ""), " ");
        // PHP 当前使用 U+0021–0040，JS 的标点范围保留 0–9；不能用同一条正则悄悄抹平。
        text = preview ? JsRemovables().Replace(text, "") : PhpRemovables().Replace(text, "");
        return preview ? JsWords().Count(text + "\n") : PhpWords().Count(text + "\n");
    }

    [GeneratedRegex(@"</?[a-zA-Z][^>]*?>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();
    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant)]
    private static partial Regex Comments();
    [GeneratedRegex("&[nN][bB][sS][pP];|&#160;", RegexOptions.CultureInvariant)]
    private static partial Regex NonBreakingSpace();
    // PHP 的实体正则没有 /u，空白范围是 ASCII；JS 则使用完整 ECMAScript 空白表。
    [GeneratedRegex("&[^\\u0009-\\u000D\\u0020]+?;", RegexOptions.CultureInvariant)]
    private static partial Regex PhpEntities();
    [GeneratedRegex("&[^\\u0009-\\u000D\\u0020\\u00A0\\u1680\\u2000-\\u200A\\u2028\\u2029\\u202F\\u205F\\u3000\\uFEFF]+?;", RegexOptions.CultureInvariant)]
    private static partial Regex JsEntities();
    [GeneratedRegex("--|\u2014", RegexOptions.CultureInvariant)]
    private static partial Regex Connectors();
    [GeneratedRegex("[\uD800-\uDBFF][\uDC00-\uDFFF]", RegexOptions.CultureInvariant)]
    private static partial Regex Astrals();
    [GeneratedRegex("[\u0021-\u002F\u003A-\u0040\u005B-\u0060\u007B-\u007E\u0080-\u00BF\u00D7\u00F7\u2000-\u2BFF\u2E00-\u2E7F]", RegexOptions.CultureInvariant)]
    private static partial Regex JsRemovables();
    [GeneratedRegex("[\u0021-\u0040\u005B-\u0060\u007B-\u007E\u0080-\u00BF\u00D7\u00F7\u2000-\u2BFF\u2E00-\u2E7F]", RegexOptions.CultureInvariant)]
    private static partial Regex PhpRemovables();
    [GeneratedRegex(@"\S\s+", RegexOptions.CultureInvariant)]
    private static partial Regex PhpWords();
    [GeneratedRegex(@"\S", RegexOptions.CultureInvariant)]
    private static partial Regex PhpCharacters();
    [GeneratedRegex("[^\u0009-\u000D\u0020\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF][\u0009-\u000D\u0020\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF]+", RegexOptions.CultureInvariant)]
    private static partial Regex JsWords();
    [GeneratedRegex("[^\u0009-\u000D\u0020\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF]", RegexOptions.CultureInvariant)]
    private static partial Regex JsCharacters();
    [GeneratedRegex("[^\f\n\r\t\v\u00AD\u2028\u2029]", RegexOptions.CultureInvariant)]
    private static partial Regex IncludingSpaces();
}
