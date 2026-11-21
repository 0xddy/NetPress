using NetPress.Sites;

namespace NetPress.Plugins.SeoTools;

/// <summary>将作者的各平台资料标准化为公开链接及 X 用户名。</summary>
internal static class SeoSocial
{
    private static readonly Dictionary<string, string[]> Hosts = new(StringComparer.Ordinal)
    {
        ["facebook"] = ["facebook.com", "fb.com"],
        ["instagram"] = ["instagram.com"],
        ["linkedin"] = ["linkedin.com"],
        ["myspace"] = ["myspace.com"],
        ["pinterest"] = ["pinterest.com", "pin.it"],
        ["soundcloud"] = ["soundcloud.com"],
        ["tumblr"] = ["tumblr.com"],
        ["wikipedia"] = ["wikipedia.org"],
        ["youtube"] = ["youtube.com", "youtu.be"],
    };

    public static Dictionary<string, string> Normalize(Dictionary<string, string>? values, SiteInfo site)
    {
        if (values is null || values.Count > Hosts.Count + 1)
            throw new InvalidDataException("Enter valid author social profiles.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (provider, raw) in values)
        {
            if (raw is not { Length: <= 2048 } || (provider != "x" && !Hosts.ContainsKey(provider)))
                throw new InvalidDataException("Enter valid author social profiles.");
            var value = raw.Trim();
            if (value.Length == 0)
                continue;
            if (provider == "x")
            {
                result[provider] = XHandle(value) ?? throw new InvalidDataException("Enter a valid X username or profile URL.");
                continue;
            }
            if (value.StartsWith('/') || SeoText.Url(site, value) is not { } normalized
                || !OnHost(new Uri(normalized), Hosts[provider]))
            {
                throw new InvalidDataException("Enter valid author social profiles.");
            }
            result[provider] = normalized;
        }
        return result;
    }

    public static string? XHandle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var name = value.Trim();
        if (Uri.TryCreate(name, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https")
            && uri.UserInfo.Length == 0 && OnHost(uri, ["x.com", "twitter.com"]))
        {
            name = uri.AbsolutePath.Trim('/');
        }
        name = name.StartsWith('@') ? name[1..] : name;
        return name.Length is > 0 and <= 15 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_') ? "@" + name : null;
    }

    private static bool OnHost(Uri uri, string[] hosts) => hosts.Any(domain =>
        uri.IdnHost.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || uri.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
}
