namespace NetPress.Plugins.TotalCache;

/// <summary>处理单个明确的 inline background-image，不拆解作者的背景简写、多层或优先级。</summary>
internal static class InlineBackground
{
    internal static (string Style, bool Deferred)? TryRewrite(string style, Func<string, string?> rewrite, bool defer)
    {
        var start = 0;
        var selected = (Start: 0, End: 0, Value: "");
        var parentheses = 0;
        var quote = '\0';
        for (var pos = 0; pos <= style.Length; pos++)
        {
            var ch = pos == style.Length ? ';' : style[pos];
            if (ch == '\\')
            {
                pos++;
                continue;
            }
            if (quote != '\0')
            {
                if (quote == ch)
                    quote = '\0';
                continue;
            }
            if (ch is '\'' or '"')
            {
                quote = ch;
            }
            else if (ch == '(')
            {
                parentheses++;
            }
            else if (ch == ')')
            {
                parentheses--;
            }
            else if (ch == ';' && parentheses == 0)
            {
                var declaration = style.AsSpan(start, pos - start);
                var colon = declaration.IndexOf(':');
                if (colon >= 0)
                {
                    var property = declaration[..colon].Trim();
                    if (property.Equals("background", StringComparison.OrdinalIgnoreCase))
                        return null;
                    if (property.Equals("background-image", StringComparison.OrdinalIgnoreCase))
                    {
                        if (selected.End > selected.Start || ReadUrl(declaration[(colon + 1)..].Trim()) is not { } url)
                            return null;
                        selected = (start, pos, url);
                    }
                }
                start = pos + 1;
            }
        }

        if (selected.End == selected.Start || parentheses != 0 || quote != '\0')
            return null;
        var updated = rewrite(selected.Value);
        if (!defer && updated is null)
            return null;

        var encoded = (updated ?? selected.Value).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        var declarationText = defer
            ? $"--np-deferred-background:url(\"{encoded}\");background-image:none"
            : $"background-image:url(\"{encoded}\")";
        return (string.Concat(style.AsSpan(0, selected.Start), declarationText, style.AsSpan(selected.End)), defer);
    }

    private static string? ReadUrl(ReadOnlySpan<char> value)
    {
        if (!value.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !value.EndsWith(")", StringComparison.Ordinal))
            return null;
        var url = value[4..^1].Trim();
        if (url.Length > 1 && url[0] is '\'' or '"' && url[0] == url[^1])
            url = url[1..^1];
        var text = url.ToString();
        return text.Length > 0 && !text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
            !text.Any(static ch => char.IsControl(ch) || ch is '\'' or '"' or '(' or ')' or '\\') ? text : null;
    }
}
