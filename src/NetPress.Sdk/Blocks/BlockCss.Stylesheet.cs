namespace NetPress.Blocks;

public static partial class BlockCss
{
    /// <summary>检查自定义样式文字的标记、成对括号、注释和字符串，允许空值用于清除样式。</summary>
    /// <remarks>浏览器仍负责解析具体的选择器、属性及其值。</remarks>
    public static bool IsValidStylesheetText(string? css)
    {
        if (css is null || css.Contains('\0', StringComparison.Ordinal))
            return false;
        for (var index = css.IndexOf('<'); index >= 0; index = css.IndexOf('<', index + 1))
        {
            var start = index + 1;
            if (start < css.Length && css[start] == '/')
                start++;
            if (start < css.Length && char.IsAsciiLetter(css[start]))
                return false;
        }

        var brackets = new Stack<char>();
        var quote = '\0';
        for (var index = 0; index < css.Length; index++)
        {
            var character = css[index];
            if (character == '\\')
            {
                if (++index == css.Length)
                    return false;
                if (css[index] == '\r' && index + 1 < css.Length && css[index + 1] == '\n')
                    index++;
            }
            else if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
                else if (character is '\r' or '\n' or '\f')
                    return false;
            }
            else if (character is '"' or '\'')
            {
                quote = character;
            }
            else if (character == '/' && index + 1 < css.Length && css[index + 1] == '*')
            {
                var close = css.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0)
                    return false;
                index = close + 1;
            }
            else if (character is '{' or '(' or '[')
            {
                brackets.Push(character);
            }
            else if (character is '}' or ')' or ']')
            {
                var expected = character switch { '}' => '{', ')' => '(', _ => '[' };
                if (!brackets.TryPop(out var opening) || opening != expected)
                    return false;
            }
        }
        return brackets.Count == 0 && quote == '\0';
    }
}
