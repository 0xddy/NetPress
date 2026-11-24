using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace NetPress.Plugins.TotalCache;

/// <summary>按请求头或明确声明的公开 Cookie 划分匿名缓存。</summary>
internal sealed record RequestCacheGroup
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string[] Patterns { get; set; } = [];
    public bool Enabled { get; set; }
    public bool Cache { get; set; } = true;
}

/// <summary>为每种请求来源保留第一个匹配项。</summary>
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

    private static KeyValuePair<string, string>[] MatchCookies(IRequestCookieCollection cookies, string[] patterns)
    {
        var expressions = patterns.Select(CookieExpression).OfType<string>().ToArray();
        return cookies.Where(cookie => expressions.Any(pattern =>
                Regex.IsMatch(cookie.Key + "=" + cookie.Value, pattern, MatchOptions, MatchTimeout)))
            .ToArray();
    }

    private static string HashCookieValues(KeyValuePair<string, string>[] pairs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ReadOnlySpan<byte> sep = [0];
        foreach (var pair in pairs)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(pair.Key));
            hash.AppendData(sep);
            hash.AppendData(Encoding.UTF8.GetBytes(pair.Value));
            hash.AppendData(sep);
        }
        Span<byte> digest = stackalloc byte[32];
        hash.TryGetHashAndReset(digest, out _);
        return Convert.ToHexStringLower(digest[..8]);
    }

    private static string? CookieExpression(string pattern)
    {
        var equal = pattern.IndexOf('=');
        var name = equal < 0 ? pattern : pattern[..equal];
        if (name.Length == 0 || !name.All(static c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^`_|~".Contains(c)))
            return null;

        var value = equal < 0 ? ".*" : pattern[(equal + 1)..];
        return @"\A" + Regex.Escape(name) + "=(?:" + value + @")\z";
    }

    private static bool IsPublicCookie(string name) =>
        !name.StartsWith("np_", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("np.", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith(".AspNetCore", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("netpress", StringComparison.OrdinalIgnoreCase);

    private static bool IsRegexError(Exception error) =>
        error is ArgumentException or NotSupportedException or RegexMatchTimeoutException;
}
