using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Blocks;
using NetPress.Sites;

namespace NetPress.Plugins.SeoTools;

/// <summary>模板、链接与文本的共同规则。</summary>
internal static partial class SeoText
{
    public static readonly IReadOnlyDictionary<string, string> VerificationTags = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["google"] = "google-site-verification",
        ["bing"] = "msvalidate.01",
        ["yandex"] = "yandex-verification",
        ["baidu"] = "baidu-site-verification",
        ["pinterest"] = "p:domain_verify",
        ["ahrefs"] = "ahrefs-site-verification",
    };

    public static string? Plain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = Space().Replace(WebUtility.HtmlDecode(Tags().Replace(value, " ")), " ").Trim();
        return text.Length > 0 ? text : null;
    }

    public static string? Url(SiteInfo site, string? value, bool canonical = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        if (text.Any(static character => char.IsControl(character) || character == '\\') || text.StartsWith("//", StringComparison.Ordinal))
            return null;
        if (text.StartsWith('/'))
            text = site.Absolute(text);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            return null;
        return canonical && uri.Fragment.Length > 0 ? uri.GetLeftPart(UriPartial.Query) : uri.AbsoluteUri;
    }

    public static IEnumerable<string> BodyImages(IEnumerable<Block> blocks, SiteInfo site)
    {
        foreach (var block in blocks)
        {
            if (block.Visibility is { ValueKind: JsonValueKind.False } || block.NeedsReview)
                continue;
            if (block.Type == "core/image" && Url(site, block.GetString("url")) is { } image)
                yield return image;
            foreach (var child in BodyImages(block.Children, site))
                yield return child;
        }
    }

    public static string? Expand(string? format, IReadOnlyDictionary<string, string?> values, string separator)
    {
        if (string.IsNullOrWhiteSpace(format))
            return null;
        var expanded = Plain(Variables().Replace(format, match => values.GetValueOrDefault(match.Groups[1].Value) ?? ""));
        if (string.IsNullOrEmpty(separator) || expanded is null)
            return expanded;
        if (expanded.StartsWith(separator + " ", StringComparison.Ordinal))
            expanded = expanded[(separator.Length + 1)..];
        if (expanded.EndsWith(" " + separator, StringComparison.Ordinal))
            expanded = expanded[..^(separator.Length + 1)];
        return expanded == separator || expanded.Length == 0 ? null : expanded;
    }

    public static string? Keywords(string? value, int maxLength = 300)
    {
        if (maxLength <= 0 || Plain(value) is not { } plain)
            return null;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builder = new StringBuilder();
        foreach (var raw in plain.Split([',', '，', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim();
            if (token.Length == 0 || !seen.Add(token))
                continue;

            if (builder.Length == 0)
            {
                if (token.Length <= maxLength)
                {
                    builder.Append(token);
                    continue;
                }

                var cut = maxLength;
                if (cut > 0 && char.IsHighSurrogate(token[cut - 1]))
                    cut--;
                var head = token[..cut].TrimEnd();
                if (head.Length > 0)
                    builder.Append(head);
                break;
            }

            if (builder.Length + 2 + token.Length > maxLength)
                break;

            builder.Append(", ").Append(token);
        }

        return builder.Length > 0 ? builder.ToString() : null;
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex("%%([a-z_][a-z0-9_]*)%%", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Variables();
}
