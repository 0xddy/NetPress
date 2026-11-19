using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>区块额外 CSS。渲染纯声明及限于该区块的局部规则，不允许资源请求。</summary>
public static partial class BlockCss
{
    /// <summary>将有效声明整理为行内样式；空值或含不支持的声明返回空引用。</summary>
    public static string? Declarations(string? css)
    {
        if (string.IsNullOrWhiteSpace(css) || css.Length > 8192)
            return null;
        var declarations = new List<string>();
        foreach (var part in css.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            if (colon < 1)
                return null;
            var property = part[..colon].Trim().ToLowerInvariant();
            var value = part[(colon + 1)..].Trim();
            if (!Property().IsMatch(property) || !Value().IsMatch(value) || value.Contains("/*", StringComparison.Ordinal))
                return null;
            foreach (Match call in Function().Matches(value))
            {
                if (!Functions.Contains(call.Groups[1].Value))
                    return null;
            }
            var depth = 0;
            foreach (var c in value)
            {
                if (c == '(')
                    depth++;
                if (c == ')' && --depth < 0)
                    return null;
            }
            if (depth != 0)
                return null;
            declarations.Add(property + ":" + value);
        }
        return declarations.Count == 0 ? null : string.Join(';', declarations);
    }

    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "rgb", "rgba", "hsl", "hsla", "oklch", "oklab", "color", "color-mix", "linear-gradient", "radial-gradient",
        "repeating-linear-gradient", "repeating-radial-gradient", "calc", "min", "max", "clamp", "var",
    };

    [GeneratedRegex(@"\A(?:color|opacity|box-shadow|box-sizing|outline(?:-[a-z-]+)?|border(?:-[a-z-]+)?|background(?:-color|-image|-position|-size|-repeat)?|(?:min-|max-)?(?:width|height)|margin(?:-[a-z-]+)?|padding(?:-[a-z-]+)?|font(?:-[a-z-]+)?|text(?:-[a-z-]+)?|letter-spacing|word-spacing|line-height)\z")]
    private static partial Regex Property();

    [GeneratedRegex(@"\A[a-zA-Z0-9#%.,()+*/! _\t\r\n-]+\z")]
    private static partial Regex Value();

    [GeneratedRegex(@"([a-zA-Z_-][a-zA-Z0-9_-]*)\(")]
    private static partial Regex Function();
}
