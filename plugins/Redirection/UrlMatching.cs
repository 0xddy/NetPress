using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NetPress.Users;

namespace NetPress.Plugins.Redirection;

/// <summary>查询用原始字符串解析，保留大小写、重复项和编码；不依赖大小写不敏感的 ASP.NET 查询字典。</summary>
internal static partial class UrlMatching
{
    internal sealed record QueryPart(string Name, string Value, string Raw);

    public static string Path(string url)
    {
        var end = url.IndexOf('?');
        var path = end < 0 ? url : url[..end];
        // ASP.NET 保留编码斜杠；不能把它与路由分隔符混为同一 URL。
        return Uri.UnescapeDataString(path.Replace("%2f", "%252F", StringComparison.OrdinalIgnoreCase));
    }

    public static bool Match(RedirectRule rule, string path, string query, out Match? captures)
    {
        captures = null;
        var comparison = rule.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (rule.Regex)
        {
            var input = RegexInput(path, query);
            captures = Regex.Match(input, Uri.UnescapeDataString(rule.Url), RegexOptions.CultureInvariant | RegexOptions.Singleline | (rule.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromMilliseconds(50));
            return captures.Success;
        }
        var expected = Path(rule.Url);
        var actual = Path(path);
        if (rule.IgnoreSlash)
        {
            expected = expected.TrimEnd('/');
            actual = actual.TrimEnd('/');
        }
        if (!string.Equals(expected, actual, comparison))
            return false;
        var marker = rule.Url.IndexOf('?');
        if (rule.Query == "exactorder")
            return string.Equals(marker < 0 ? "" : rule.Url[marker..], query, comparison);
        var required = ParseQuery(marker < 0 ? "" : rule.Url[marker..]);
        var remaining = ParseQuery(query).ToList();
        foreach (var item in required)
        {
            var index = remaining.FindIndex(part => string.Equals(part.Name, item.Name, comparison) && string.Equals(part.Value, item.Value, comparison));
            if (index < 0)
                return false;
            remaining.RemoveAt(index);
        }
        return rule.Query != "exact" || remaining.Count == 0;
    }

    public static string Target(RedirectRule rule, string target, Match? captures, HttpContext http, TimeProvider clock)
    {
        if (captures is { Success: true })
        {
            var replacement = target;
            target = Regex.Replace(RegexInput(http.Request.Path.Value ?? "/", http.Request.QueryString.Value ?? ""),
                Uri.UnescapeDataString(rule.Url), match => Replacement(replacement, match),
                RegexOptions.CultureInvariant | RegexOptions.Singleline | (rule.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromMilliseconds(50));
        }
        var userId = (http.User.GetUserId() ?? 0).ToString(CultureInfo.InvariantCulture);
        var login = Uri.EscapeDataString(http.User.Identity?.IsAuthenticated == true ? http.User.Identity.Name ?? "" : "");
        target = target.Replace("%userid%", "[userid]", StringComparison.Ordinal).Replace("%userlogin%", "[userlogin]", StringComparison.Ordinal)
            .Replace("[userid]", userId, StringComparison.Ordinal).Replace("[userlogin]", login, StringComparison.Ordinal)
            .Replace("[unixtime]", clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        for (var pass = 0; pass < 8 && Transform().IsMatch(target); pass++)
        {
            target = Transform().Replace(target, static match => match.Groups[1].Value switch
            {
                "upper" => match.Groups[2].Value.ToUpperInvariant(),
                "lower" => match.Groups[2].Value.ToLowerInvariant(),
                "dashes" => match.Groups[2].Value.Replace('_', '-').Replace(' ', '-'),
                "underscores" => match.Groups[2].Value.Replace('-', '_').Replace(' ', '_'),
                "md5" => Md5(match.Groups[2].Value),
                _ => match.Value,
            });
        }
        if (rule.Query == "pass")
            target = PassQuery(target, http.Request.QueryString.Value ?? "", rule.IgnoreCase);
        return target;
    }

    // 保留 ASP.NET 的编码斜杠边界，查询与其它百分号编码按原版在正则前解码。
    private static string RegexInput(string path, string query) => Path(path) + Uri.UnescapeDataString(query);

    private static string Replacement(string value, Match match) => NumericReplacement().Replace(value, token =>
    {
        var number = int.Parse(token.Groups[1].Success ? token.Groups[1].Value : token.Groups[2].Value, CultureInfo.InvariantCulture);
        return number < match.Groups.Count ? match.Groups[number].Value : "";
    });

    [GeneratedRegex(@"\$(?:([0-9]{1,2})|\{([0-9]{1,2})\})", RegexOptions.CultureInvariant, 50)]
    private static partial Regex NumericReplacement();

    public static IReadOnlyList<QueryPart> ParseQuery(string query) => query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(static raw =>
    {
        var split = raw.IndexOf('=');
        return new QueryPart(WebUtility.UrlDecode(split < 0 ? raw : raw[..split]), WebUtility.UrlDecode(split < 0 ? "" : raw[(split + 1)..]), raw);
    }).ToArray();

    private static string PassQuery(string target, string query, bool ignoreCase)
    {
        var hash = target.IndexOf('#');
        var fragment = hash < 0 ? "" : target[hash..];
        var plain = hash < 0 ? target : target[..hash];
        var split = plain.IndexOf('?');
        var keys = ParseQuery(split < 0 ? "" : plain[split..]).Select(static x => x.Name).ToHashSet(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var extra = ParseQuery(query).Where(part => !keys.Contains(part.Name)).Select(static part => part.Raw).ToArray();
        if (extra.Length > 0)
            plain += (split < 0 ? "?" : plain.EndsWith('?') || plain.EndsWith('&') ? "" : "&") + string.Join('&', extra);
        return plain + fragment;
    }

    // 与原插件的 URL 转换兼容；这里不是密码哈希或任何安全校验。
#pragma warning disable CA5351
    private static string Md5(string value) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(value)));
#pragma warning restore CA5351

    [GeneratedRegex(@"\[(md5|upper|lower|dashes|underscores)\]([^\[\]]*)\[/\1\]", RegexOptions.CultureInvariant, 50)]
    private static partial Regex Transform();
}
