using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

public static partial class BlockCss
{
    /// <summary>编译限于当前区块的嵌套选择器与媒体规则；纯声明仍由 <see cref="Declarations"/> 投影为行内样式。</summary>
    public static (string ClassName, string Stylesheet)? Scoped(string? css)
    {
        if (string.IsNullOrWhiteSpace(css) || css.Length > 8192 || !css.Contains('{', StringComparison.Ordinal))
            return null;
        var className = ScopeName(css);
        var reader = new ScopedReader(css);
        return reader.Read(["." + className], 0) && reader.HasDeclarations && reader.Output.Length <= 32768
            ? (className, reader.Output.ToString()) : null;
    }

    internal static string ScopeName(string source)
    {
        var hash = 14695981039346656037UL;
        foreach (var character in source)
            hash = unchecked((hash ^ character) * 1099511628211UL);
        return "np-custom-css-" + hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary>文章源码和 WXR 接受纯声明与能安全编译的局部规则。</summary>
    public static bool IsSupported(string? css) => Declarations(css) is not null || Scoped(css) is not null;

    /// <summary>识别 NetPress 和 WordPress 生成的局部样式类名，导入和追加 CSS 类时避免把它存为作者自定义类。</summary>
    public static bool IsScopeClass(string? value) => value is not null && ScopeClass().IsMatch(value);

    private sealed class ScopedReader(string source)
    {
        private int _position;
        private int _groups;
        internal StringBuilder Output { get; } = new();
        internal bool HasDeclarations { get; private set; }

        internal bool Read(string[] selectors, int depth)
        {
            var declarations = new List<string>();
            while (_position <= source.Length)
            {
                var end = source.IndexOfAny([';', '{', '}'], _position);
                var delimiter = end < 0 ? '\0' : source[end];
                var token = source[_position..(end < 0 ? source.Length : end)].Trim();
                _position = end < 0 ? source.Length + 1 : end + 1;
                if (delimiter != '{' && token.Length > 0)
                {
                    if (Declarations(token) is not { } declaration)
                        return false;
                    declarations.Add(declaration);
                }
                if (delimiter == ';')
                    continue;
                if (declarations.Count > 0)
                {
                    Output.AppendJoin(',', selectors).Append('{').AppendJoin(';', declarations).Append('}');
                    HasDeclarations = true;
                    declarations.Clear();
                }
                if (Output.Length > 32768)
                    return false;
                if (delimiter == '\0')
                    return depth == 0;
                if (delimiter == '}')
                    return depth > 0;
                if (depth >= 4 || ++_groups > 64)
                    return false;
                if (token.StartsWith('@'))
                {
                    if (!MediaRule().IsMatch(token))
                        return false;
                    Output.Append(token).Append('{');
                    if (!Read(selectors, depth + 1))
                        return false;
                    Output.Append('}');
                }
                else
                {
                    var nested = ResolveSelectors(selectors, token);
                    if (nested is null || !Read(nested, depth + 1))
                        return false;
                }
            }
            return false;
        }
    }

    private static string[]? ResolveSelectors(string[] parents, string input)
    {
        if (input.Length is 0 or > 256)
            return null;
        var branches = input.Split(',');
        if (parents.Length * branches.Length > 16)
            return null;
        var selectors = new List<string>();
        foreach (var branch in branches)
        {
            var parts = branch.Replace(">", " > ", StringComparison.Ordinal).Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 0 or > 12 || parts[^1] == ">")
                return null;
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] == ">")
                {
                    if (i > 0 && parts[i - 1] == ">")
                        return null;
                }
                else if (!SelectorPart().IsMatch(parts[i]) || i > 0 && parts[i].Contains('&', StringComparison.Ordinal))
                {
                    return null;
                }
            }
            var relative = string.Join(' ', parts);
            foreach (var parent in parents)
                selectors.Add(relative[0] == '&' ? parent + relative[1..] : parent + " " + relative);
        }
        return [.. selectors];
    }

    [GeneratedRegex(@"\A(?:&|\*|[a-zA-Z][a-zA-Z0-9-]*)?(?:[.#][a-zA-Z_][a-zA-Z0-9_-]*|:(?:hover|focus|focus-visible|focus-within|active|first-child|last-child|only-child|empty|checked|disabled)|::(?:before|after|marker))*\z")]
    private static partial Regex SelectorPart();

    [GeneratedRegex(@"\A(?:np-custom-css-[0-9a-f]{16}|wp-custom-css-[0-9]+)\z")]
    private static partial Regex ScopeClass();

    private const string MediaCondition = @"\(\s*(?:(?:min-|max-)(?:width|height)\s*:\s*(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem)|orientation\s*:\s*(?:portrait|landscape)|prefers-reduced-motion\s*:\s*(?:reduce|no-preference)|prefers-color-scheme\s*:\s*(?:light|dark))\s*\)";

    [GeneratedRegex(@"\A@media\s+(?:(?:screen|print|all)(?:\s+and\s+" + MediaCondition + @"){0,3}|" + MediaCondition + @"(?:\s+and\s+" + MediaCondition + @"){0,2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex MediaRule();
}
