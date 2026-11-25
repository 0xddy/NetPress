using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace NetPress.Plugins.TurboCache;

/// <summary>站内路径白名单与排除规则（末尾 <c>/*</c> 同时匹配目录自身和后代）。</summary>
internal static class TurboPathRules
{
    public static bool IsSitePath(string? path) => path is { Length: > 0 and <= 1024 } && path[0] == '/'
        && !path.Contains("//", StringComparison.Ordinal) && path.AsSpan().IndexOfAny('?', '#', '\\') < 0
        && !path.Contains('%', StringComparison.Ordinal) && !path.Any(char.IsControl)
        && !path.Split('/').Any(static part => part is "." or "..");

    public static bool IsExclusion(string? rule)
    {
        if (rule is null || rule.Length > 200)
            return false;
        var path = rule.EndsWith("/*", StringComparison.Ordinal) ? rule[..^1] : rule;
        return IsSitePath(path) && !path.Contains('*', StringComparison.Ordinal);
    }

    public static string CanonicalizePath(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments);
    }

    public static bool IsExcluded(string path, string[] rules)
    {
        if (rules.Length == 0)
            return false;

        var normalized = CanonicalizePath(path);
        foreach (var rule in rules)
        {
            if (rule.EndsWith("/*", StringComparison.Ordinal))
            {
                var stem = CanonicalizePath(rule[..^2]);
                if (normalized.Equals(stem, StringComparison.OrdinalIgnoreCase)
                    || normalized.StartsWith(stem == "/" ? "/" : stem + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (normalized.Equals(CanonicalizePath(rule), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>按 User-Agent、Referer 与声明的公开 Cookie 划分匿名缓存分区。</summary>
internal sealed record RequestCacheGroup
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string[] Patterns { get; set; } = [];
    public bool Enabled { get; set; }
    public bool Cache { get; set; } = true;
}

internal static class RequestCacheGroups
{
    private const string UserAgent = "user-agent";
    private const string Referer = "referer";
    private const string Cookie = "cookie";
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(25);
    private static readonly string[] Sources = [UserAgent, Referer, Cookie];

    public static bool Valid(RequestCacheGroup[] groups)
    {
        if (groups is null || groups.Length > 32)
            return false;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var group in groups)
            {
                if (group is null || group.Name is not { Length: > 0 and <= 64 } || !char.IsAsciiLetterOrDigit(group.Name[0])
                    || !group.Name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
                    || !names.Add(group.Name) || !Sources.Contains(group.Source, StringComparer.Ordinal)
                    || group.Patterns is not { Length: > 0 and <= 32 })
                {
                    return false;
                }

                foreach (var pattern in group.Patterns)
                {
                    if (pattern is not { Length: > 0 and <= 256 } || pattern.Any(char.IsControl))
                        return false;

                    var expression = group.Source == Cookie ? CookieExpression(pattern) : pattern;
                    if (expression is null)
                        return false;

                    _ = new Regex(expression, MatchOptions, MatchTimeout);
                }
            }
        }
        catch (Exception error) when (IsRegexError(error))
        {
            return false;
        }

        return true;
    }

    public static (string Partition, string[] Cookies, bool Bypass) Select(HttpContext http, RequestCacheGroup[] groups)
    {
        if (groups.Length == 0)
            return ("", [], false);

        var partitions = new List<string>(Sources.Length);
        string[] cookies = [];
        var bypass = false;
        try
        {
            foreach (var source in Sources)
            {
                var header = source == UserAgent ? http.Request.Headers[HeaderNames.UserAgent].ToString()
                    : source == Referer ? http.Request.Headers[HeaderNames.Referer].ToString() : "";
                if (source != Cookie && header.Length == 0)
                    continue;

                foreach (var group in groups)
                {
                    if (!group.Enabled || group.Source != source)
                        continue;

                    if (source == Cookie)
                    {
                        var matching = MatchCookies(http.Request.Cookies, group.Patterns);
                        if (matching.Length == 0)
                            continue;
                        var publicPairs = matching.Where(static pair => IsPublicCookie(pair.Key)).ToArray();
                        if (publicPairs.Length == 0)
                        {
                            bypass = true;
                            break;
                        }
                        Array.Sort(publicPairs, static (a, b) => string.CompareOrdinal(a.Key, b.Key));
                        cookies = publicPairs.Select(static pair => pair.Key).ToArray();
                        partitions.Add($"cookie={group.Name}:{HashCookieValues(publicPairs)}");
                        bypass |= !group.Cache;
                        break;
                    }
                    else if (!group.Patterns.Any(pattern => Regex.IsMatch(header, pattern, MatchOptions, MatchTimeout)))
                    {
                        continue;
                    }

                    partitions.Add(source + "=" + group.Name);
                    bypass |= !group.Cache;
                    break;
                }
            }
        }
        catch (Exception error) when (IsRegexError(error))
        {
            return ("", [], true);
        }

        return (string.Join('/', partitions), cookies, bypass);
    }

    public static bool AllowsCookies(HttpRequest request, IReadOnlyList<string> names) =>
        !request.Headers.ContainsKey(HeaderNames.Cookie) || names.Count > 0 && request.Cookies.Count > 0
        && request.Cookies.Keys.All(name => names.Contains(name, StringComparer.Ordinal) && IsPublicCookie(name));

    private static KeyValuePair<string, string>[] MatchCookies(IRequestCookieCollection cookies, string[] patterns)
    {
        if (cookies.Count == 0)
            return [];

        var matches = new List<KeyValuePair<string, string>>();
        foreach (var pair in cookies)
        {
            foreach (var pattern in patterns)
            {
                var separator = pattern.IndexOf('=', StringComparison.Ordinal);
                if (separator < 0)
                {
                    if (string.Equals(pair.Key, pattern, StringComparison.Ordinal))
                    {
                        matches.Add(pair);
                        break;
                    }
                    continue;
                }

                if (string.Equals(pair.Key, pattern[..separator], StringComparison.Ordinal)
                    && Regex.IsMatch(pair.Value ?? "", CookieExpression(pattern)!, MatchOptions, MatchTimeout))
                {
                    matches.Add(pair);
                    break;
                }
            }
        }
        return matches.ToArray();
    }

    private static string? CookieExpression(string pattern)
    {
        var separator = pattern.IndexOf('=', StringComparison.Ordinal);
        if (separator < 0)
            return pattern.Length > 0 && !pattern.Any(char.IsWhiteSpace) ? "^" + Regex.Escape(pattern) + "$" : null;

        var name = pattern[..separator];
        var valuePattern = pattern[(separator + 1)..];
        return name.Length > 0 && !name.Any(char.IsWhiteSpace) && valuePattern.Length > 0
            ? $"^(?:{valuePattern})$" : null;
    }

    private static bool IsPublicCookie(string name) =>
        !name.StartsWith("np_", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("np.", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith(".AspNetCore", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("netpress", StringComparison.OrdinalIgnoreCase);

    private static string HashCookieValues(KeyValuePair<string, string>[] pairs)
    {
        var raw = string.Join('&', pairs.Select(static pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static bool IsRegexError(Exception error) => error is RegexParseException or RegexMatchTimeoutException;
}

/// <summary>处理单个明确的 inline background-image。</summary>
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
