using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 把一段样式表的选择器全部改写到某个作用域之下（编辑器画布用：前台的 <c>body{…}</c>、<c>h2{…}</c>、<c>.has-x{…}</c>
/// 变成 <c>.npe-canvas{…}</c>、<c>.npe-canvas h2{…}</c>、<c>.npe-canvas .has-x{…}</c>），画布里所见即所得、画布外不受影响。
/// <c>html</c> / <c>body</c> / <c>:root</c> 换成作用域本身；<c>@media</c> / <c>@supports</c> / <c>@container</c> / <c>@layer</c>
/// 递归进去改；<c>@font-face</c> / <c>@keyframes</c> 这类原样保留；注释去掉。不是完整的 CSS 解析器，只处理主题样式表这种规整的写法。
/// </summary>
public static partial class CssScope
{
    private static readonly HashSet<string> Nested = new(StringComparer.Ordinal) { "media", "supports", "container", "layer", "document" };

    /// <summary>改写。</summary>
    /// <param name="css">样式表。</param>
    /// <param name="scope">作用域选择器，如 <c>.npe-canvas</c>。</param>
    /// <returns>改写后的样式表。</returns>
    public static string Scope(string css, string scope)
        => Scope(css, scope, canvasViewport: false);

    internal static string ScopeCanvas(string css, string scope)
        => Scope(css, scope, canvasViewport: true);

    private static string Scope(string css, string scope, bool canvasViewport)
    {
        ArgumentNullException.ThrowIfNull(css);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        var stripped = Comments().Replace(css, static match => match.Value[0] == '/' ? "" : match.Value);
        var output = new StringBuilder(stripped.Length + 256);
        ScopeBlock(stripped, 0, stripped.Length, scope, output, canvasViewport);
        return output.ToString();
    }

    private static void ScopeBlock(string css, int start, int end, string scope, StringBuilder output, bool canvasViewport)
    {
        var i = start;
        while (i < end)
        {
            var j = i;
            var found = false;
            while (j < end)
            {
                var c = css[j];
                if (c is '"' or '\'')
                {
                    j = SkipString(css, j, end);
                    continue;
                }

                if (c == '(')
                {
                    j = SkipParens(css, j, end);
                    continue;
                }

                if (c is '{' or ';')
                {
                    found = true;
                    break;
                }

                j++;
            }

            if (!found)
            {
                var tail = css.AsSpan(i, end - i).Trim();
                if (tail.Length > 0)
                {
                    output.Append(tail).Append('\n');
                }

                break;
            }

            var prelude = css.AsSpan(i, j - i).Trim().ToString();
            if (css[j] == ';')
            {
                // 丢弃 @import（防止外部请求/样式注入），其它语句型 at 规则（如 @charset）按原样保留
                if (prelude.Length > 0 && !prelude.StartsWith("@import", StringComparison.OrdinalIgnoreCase))
                {
                    output.Append(prelude).Append(";\n");
                }

                i = j + 1;
                continue;
            }

            var close = FindClose(css, j, end);
            var bodyStart = j + 1;
            var bodyEnd = close;
            if (prelude.StartsWith('@'))
            {
                var name = AtName(prelude);
                if (Nested.Contains(name))
                {
                    if (canvasViewport && name == "media" && ViewportQuery().Match(prelude) is { Success: true } width)
                        prelude = "@container npe-canvas-width " + width.Groups["query"].Value;
                    output.Append(prelude).Append("{\n");
                    ScopeBlock(css, bodyStart, bodyEnd, scope, output, canvasViewport);
                    output.Append("}\n");
                }
                else
                {
                    output.Append(name == "scope" ? ScopePrelude(prelude, scope) : prelude)
                        .Append('{').Append(css.AsSpan(bodyStart, bodyEnd - bodyStart).Trim()).Append("}\n");
                }
            }
            else if (prelude.Length > 0)
            {
                var declarations = css.AsSpan(bodyStart, bodyEnd - bodyStart).Trim();
                output.Append(ScopeSelectors(prelude, scope)).Append('{');
                if (canvasViewport)
                    output.Append(CanvasViewportValues(declarations.ToString()));
                else
                    output.Append(declarations);
                output.Append("}\n");
            }

            i = close + 1;
        }
    }

    private static string CanvasViewportValues(string declarations) => ViewportLengths().Replace(declarations, static match =>
    {
        var number = match.Groups["number"];
        const string unit = "var(--npe-preview-viewport-unit,1vw)";
        // 跳过字符串、URL 及已有的画布单位回退。
        if (!number.Success)
            return match.Value;
        return number.Value == "1" ? unit : "calc(" + number.Value + " * " + unit + ")";
    });

    private static string ScopePrelude(string prelude, string scope)
    {
        var start = prelude.IndexOf('(');
        if (start < 0)
            return "@scope (" + scope + ")";
        var end = SkipParens(prelude, start, prelude.Length);
        if (end <= start + 1 || prelude[end - 1] != ')')
            return prelude;
        var selectors = prelude[(start + 1)..(end - 1)];
        return "@scope (" + ScopeSelectors(selectors, scope) + ")" + prelude[end..];
    }

    private static string AtName(string prelude)
    {
        var k = 1;
        while (k < prelude.Length && (char.IsLetter(prelude[k]) || prelude[k] == '-'))
        {
            k++;
        }

        return prelude[1..k].ToLowerInvariant();
    }

    private static int SkipString(string css, int i, int end)
    {
        var quote = css[i];
        i++;
        while (i < end && css[i] != quote)
        {
            if (css[i] == '\\')
            {
                i++;
            }

            i++;
        }

        return Math.Min(i + 1, end);
    }

    private static int SkipParens(string css, int i, int end)
    {
        var depth = 0;
        while (i < end)
        {
            var c = css[i];
            if (c is '"' or '\'')
            {
                i = SkipString(css, i, end);
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return i + 1;
                }
            }

            i++;
        }

        return end;
    }

    /// <summary>从 <c>{</c> 找到配对的 <c>}</c>；没有就当到末尾。</summary>
    private static int FindClose(string css, int open, int end)
    {
        var depth = 0;
        var i = open;
        while (i < end)
        {
            var c = css[i];
            if (c is '"' or '\'')
            {
                i = SkipString(css, i, end);
                continue;
            }

            if (c == '\\')
            {
                i += 2;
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
                    return i;
                }
            }

            i++;
        }

        return end;
    }

    /// <summary>选择器列表（逗号分开，括号里的逗号不算）逐个加作用域。</summary>
    public static string ScopeSelectors(string selectors, string scope)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        var parts = new List<string>();
        var depth = 0;
        var last = 0;
        for (var i = 0; i < selectors.Length; i++)
        {
            var c = selectors[i];
            if (c is '"' or '\'')
            {
                i = SkipString(selectors, i, selectors.Length) - 1;
                continue;
            }

            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(selectors[last..i]);
                last = i + 1;
            }
        }

        parts.Add(selectors[last..]);
        return string.Join(",", parts.Select(p => p.Trim()).Where(p => p.Length > 0).Select(p => Prefix(p, scope)));
    }

    /// <summary>单个选择器：根元素换成作用域，其他前面加作用域做后代。</summary>
    public static string Prefix(string selector, string scope)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var match = Root().Match(selector);
        if (!match.Success)
        {
            return scope + " " + selector;
        }

        var rest = selector[match.Length..];
        // html body p → 作用域 p
        rest = NestedRoot().Replace(rest, "");
        return scope + rest;
    }

    [GeneratedRegex(""" "(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|/\*.*?\*/ """, RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Comments();

    [GeneratedRegex(@"^(?::root|html|body)(?=$|[\s.:\[>+~#])")]
    private static partial Regex Root();

    [GeneratedRegex(@"^\s+(?:html|body)(?=$|[\s.:\[>+~#])")]
    private static partial Regex NestedRoot();

    [GeneratedRegex(@"^@media\s*(?<query>\((?:(?:min|max)-width\s*:|width\s*(?:[<>]=?|=))\s*[0-9]+(?:\.[0-9]+)?(?:px|em|rem)\s*\))$", RegexOptions.IgnoreCase)]
    private static partial Regex ViewportQuery();

    [GeneratedRegex(""" "(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<![\w-])url\((?:\\.|[^)\\])*\)|var\(\s*--npe-preview-viewport-unit\s*,\s*1vw\s*\)|(?<![\w.#%-])(?<number>[+-]?(?:[0-9]*\.[0-9]+|[0-9]+))vw(?![\w-]) """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ViewportLengths();
}
