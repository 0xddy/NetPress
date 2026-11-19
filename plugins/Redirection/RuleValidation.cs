using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Plugins.Redirection;

/// <summary>所有写入入口共用校验，运行时对展开后的目标再检查一次。</summary>
internal static partial class RuleValidation
{
    private static readonly HashSet<int> RedirectCodes = [301, 302, 303, 304, 307, 308];
    private static readonly HashSet<int> ErrorCodes = [400, 401, 403, 404, 410, 418, 451, 500, 501, 502, 503, 504];
    private static readonly HashSet<string> Matches = new(["url", "login", "role", "referrer", "agent", "cookie", "ip", "server", "header", "custom", "page", "language"], StringComparer.Ordinal);
    private static readonly HashSet<string> HopHeaders = new(["connection", "transfer-encoding", "content-length", "trailer", "upgrade", "keep-alive", "proxy-authenticate", "proxy-authorization", "set-cookie"], StringComparer.OrdinalIgnoreCase);

    public static void Rule(RedirectRule rule, string? currentHost = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        rule.Url = (rule.Url ?? "").Trim();
        rule.Title ??= "";
        rule.Target = (rule.Target ?? "").Trim();
        rule.UnmatchedTarget = (rule.UnmatchedTarget ?? "").Trim();
        rule.Condition ??= new();
        rule.Condition.Name ??= "";
        rule.Condition.Value ??= "";
        if (!rule.Regex && Uri.TryCreate(rule.Url, UriKind.Absolute, out var source) && source.Scheme is "http" or "https")
        {
            if (!source.Host.Equals(currentHost, StringComparison.OrdinalIgnoreCase))
            {
                if (rule.Match is not ("url" or "server"))
                    Invalid("url", "An absolute source on another domain cannot be combined with a different match condition. Use a relative source or a server condition.");
                rule.Match = "server";
                rule.Condition = new RuleCondition { Value = source.Host };
            }
            rule.Url = source.PathAndQuery;
        }
        if (rule.Url.Length is 0 or > 4096 || HasControls(rule.Url) || (!rule.Regex && (!rule.Url.StartsWith('/') || rule.Url.StartsWith("//", StringComparison.Ordinal) || rule.Url.Contains('#', StringComparison.Ordinal) || rule.Url.Contains('\\', StringComparison.Ordinal))))
            Invalid("url", "Enter a site-relative source URL beginning with /.");
        if (rule.Title.Length > 500)
            Invalid("title", "The title must be 500 characters or fewer.");
        if (rule.Target.Length > 4096 || rule.UnmatchedTarget.Length > 4096)
            Invalid("target", "Target URLs must be 4096 characters or fewer.");
        if (rule.Regex)
            ValidateRegex(rule.Url, "url");
        if (rule.Query is not ("exact" or "exactorder" or "ignore" or "pass"))
            Invalid("query", "Choose a valid query matching mode.");
        if (!Matches.Contains(rule.Match))
            Invalid("match", "Choose a valid match condition.");
        if (rule.Action is not ("url" or "random" or "pass" or "error" or "nothing"))
            Invalid("action", "Choose a valid action.");
        if ((rule.Action is "url" or "random" && !RedirectCodes.Contains(rule.Code)) || (rule.Action == "error" && !ErrorCodes.Contains(rule.Code)))
            Invalid("code", "Choose a status code supported by this action.");
        if (rule.Action is "pass" or "nothing")
            rule.Code = 0;
        if (rule.Action is "url" or "pass")
        {
            if (rule.Target.Length == 0 && (rule.Match is "url" or "page" || rule.UnmatchedTarget.Length == 0))
                Invalid("target", "Enter at least one target URL.");
            foreach (var (field, target) in new[] { ("target", rule.Target), ("unmatchedTarget", rule.UnmatchedTarget) })
            {
                if (target.Length > 0 && !ContentTarget(target) && !SafeTarget(target))
                    Invalid(field, "Targets must be site-relative URLs, HTTP(S) URLs without credentials or control characters, or published content IDs.");
            }
        }
        if (rule.Position < 0)
            Invalid("position", "Position must be zero or greater.");
        if (rule.Condition.Value.Length > 4096 || rule.Condition.Name.Length > 200)
            Invalid("condition", "The condition is too long.");
        if (rule.Condition.Regex && rule.Match is "referrer" or "agent" or "cookie" or "header")
            ValidateRegex(rule.Condition.Value, "condition.value");
        if (rule.Match is "cookie" or "header" or "custom" && !HeaderName().IsMatch(rule.Condition.Name))
            Invalid("condition.name", "Enter a valid condition name.");
        if (rule.Match == "ip" && (SplitValues(rule.Condition.Value).Length == 0 || SplitValues(rule.Condition.Value).Any(static x => !IpRanges.Valid(x))))
            Invalid("condition.value", "Enter valid IP addresses or CIDR ranges.");
    }

    public static void Group(RedirectGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.Name = (group.Name ?? "").Trim();
        if (group.Name.Length is 0 or > 200)
            Invalid("name", "Enter a group name of 1 to 200 characters.");
        if (group.Module is < 1 or > 3)
            Invalid("module", "Choose a valid group module.");
        if (group.Position < 0)
            Invalid("position", "Position must be zero or greater.");
    }

    public static void Settings(RedirectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.RedirectLogDays is < -1 or > 3650 || settings.NotFoundLogDays is < -1 or > 3650)
            Invalid("redirectLogDays", "Log retention must be -1, 0, or 1 to 3650 days.");
        if (settings.IpLogging is not ("none" or "full" or "anonymize"))
            Invalid("ipLogging", "Choose a valid IP logging mode.");
        if (settings.IpSource != "REMOTE_ADDR" && (string.IsNullOrWhiteSpace(settings.IpSource) || !HeaderName().IsMatch(settings.IpSource)))
            Invalid("ipSource", "Enter a valid IP source header.");
        settings.IpSources ??= [];
        if (settings.IpSources.Count > 20 || settings.IpSources.Any(static value => value != "REMOTE_ADDR" && !HeaderName().IsMatch(value ?? "")))
            Invalid("ipSources", "Choose up to 20 valid IP source headers.");
        if (settings.IpSources.Count > 0)
            settings.IpSource = settings.IpSources[0];
        settings.TrustedProxies ??= [];
        settings.MonitorTypes ??= [];
        if (settings.TrustedProxies.Count > 100 || settings.TrustedProxies.Any(static x => !IpRanges.Valid(x)))
            Invalid("trustedProxies", "Enter valid trusted proxy IP addresses or CIDR ranges.");
        if ((settings.IpSource != "REMOTE_ADDR" || settings.IpSources.Any(static value => value != "REMOTE_ADDR")) && settings.TrustedProxies.Count == 0)
            Invalid("trustedProxies", "Configure trusted proxies before using an IP source header.");
        if (settings.MonitorTypes.Count > 100 || settings.MonitorTypes.Any(static x => string.IsNullOrWhiteSpace(x) || x.Length > 80))
            Invalid("monitorTypes", "Choose valid content types to monitor.");
        settings.AssociatedPath = (settings.AssociatedPath ?? "").Trim().Trim('/');
        if (settings.AssociatedPath.Length > 500 || (settings.AssociatedPath.Length > 0 && (!SafeTarget("/" + settings.AssociatedPath) || settings.AssociatedPath.IndexOfAny(['?', '#']) >= 0)))
            Invalid("associatedPath", "Enter an associated path without a query or fragment.");
        if (settings.DefaultQuery is not ("exact" or "exactorder" or "ignore" or "pass"))
            Invalid("defaultQuery", "Choose a valid query matching mode.");
        settings.AutoTarget = (settings.AutoTarget ?? "").Trim();
        if (settings.AutoTarget.Length > 0 && (!SafeTarget(settings.AutoTarget) || !settings.AutoTarget.StartsWith('/') || settings.AutoTarget.Contains('#', StringComparison.Ordinal)))
            Invalid("autoTarget", "Enter a site-relative automatic source URL, or leave it empty.");
        if (settings.HttpCacheSeconds is < -1 or > 31536000)
            Invalid("httpCacheSeconds", "Cache duration must be between zero and one year, or -1 to disable caching.");
        settings.Site ??= new();
        var site = settings.Site;
        site.Relocate = (site.Relocate ?? "").Trim().TrimEnd('/');
        site.Aliases ??= [];
        site.Headers ??= [];
        site.OldPermalinks ??= [];
        if (site.Relocate.Length > 0 && (!Uri.TryCreate(site.Relocate, UriKind.Absolute, out var destination) || destination.Scheme is not ("http" or "https") || !SafeTarget(site.Relocate) || destination.Query.Length > 0 || destination.Fragment.Length > 0))
            Invalid("site.relocate", "Enter an HTTP(S) relocation URL without a query or fragment.");
        if (site.PreferredDomain is not ("none" or "remove" or "add"))
            Invalid("site.preferredDomain", "Choose a valid www preference.");
        if (site.Aliases.Count > 100 || site.Aliases.Any(static value => Uri.CheckHostName(value) == UriHostNameType.Unknown))
            Invalid("site.aliases", "Enter host names without paths, schemes, or ports.");
        if (site.Headers.Count > 100)
            Invalid("site.headers", "Use no more than 100 response headers.");
        foreach (var header in site.Headers)
        {
            if (header is null || !HeaderName().IsMatch(header.Name ?? "") || HopHeaders.Contains(header.Name ?? "") || header.Value is null || header.Value.Length > 4096 || HasControls(header.Value))
                Invalid("site.headers", "Enter a safe response header name and value.");
            if (header.Location is not ("all" or "site" or "redirect"))
                Invalid("site.headers", "Choose where the response header applies.");
        }
        if (site.OldPermalinks.Count > 100 || site.OldPermalinks.Any(static value => value is null || !value.StartsWith('/') || value.Length > 500 || HasControls(value) || !PermalinkToken().IsMatch(value)))
            Invalid("site.oldPermalinks", "Old permalink patterns must contain a supported content token.");
    }

    public static bool ContentTarget(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0;

    public static bool SafeTarget(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || HasControls(value) || value.Contains('\\', StringComparison.Ordinal) || HasControls(Uri.UnescapeDataString(value)))
            return false;
        if (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal))
            return true;
        var sample = CaptureToken().Replace(value, "example");
        return Uri.TryCreate(sample, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0;
    }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string SourceKey(string value) => Hash(UrlMatching.Path(value).TrimEnd('/').ToUpperInvariant());
    public static string[] SplitValues(string value) => value.Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public static bool HasControls(string value) => value.Any(char.IsControl);
    [DoesNotReturn]
    public static void Invalid(string field, string message) => throw new RedirectionException("redirection.validation", message, field: field);
    public static RedirectionException Missing() => new("redirection.not_found", "The requested item no longer exists.", 404);
    public static RedirectionException Conflict() => new("redirection.conflict", "This item changed in another session. Reload it before saving again.", 409);

    private static void ValidateRegex(string pattern, string field)
    {
        try
        {
            var expression = new Regex(Uri.UnescapeDataString(pattern), RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(50));
            var names = expression.GetGroupNames();
            if (field == "url" && names.Any(static name => !int.TryParse(name, out _)) && names.Any(static name => name != "0" && int.TryParse(name, out _)))
                Invalid(field, "Mixed named and numbered capture groups have different numbering in PCRE and .NET. Use only numbered groups before importing this expression.");
        }
        catch (ArgumentException) { Invalid(field, "This regular expression is not supported by the .NET regular expression engine."); }
    }

    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderName();
    [GeneratedRegex(@"\$(?:\d+|\{[^}]+\})", RegexOptions.CultureInvariant)]
    private static partial Regex CaptureToken();
    [GeneratedRegex("%(postname|post_id|year|monthnum|day|category|author)%|\\{(slug|id|year|month|day)\\}", RegexOptions.CultureInvariant)]
    private static partial Regex PermalinkToken();
}

/// <summary>IPv4/IPv6 CIDR 匹配；接受范围内任意地址的前缀表示。</summary>
internal static class IpRanges
{
    public static bool Valid(string value) => TryParse(value, out _, out _);

    public static bool Contains(string range, IPAddress address)
    {
        if (!TryParse(range, out var network, out var prefix))
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var left = network!.GetAddressBytes();
        var right = address.GetAddressBytes();
        if (left.Length != right.Length)
            return false;
        for (var index = 0; index < left.Length && prefix > 0; index++, prefix -= 8)
        {
            var mask = 255 << (8 - Math.Min(prefix, 8));
            if ((left[index] & mask) != (right[index] & mask))
                return false;
        }
        return true;
    }

    private static bool TryParse(string value, out IPAddress? address, out int prefix)
    {
        address = null;
        prefix = 0;
        var parts = (value ?? "").Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out address))
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var bits = address.GetAddressBytes().Length * 8;
        prefix = bits;
        return parts.Length == 1 || (int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) && prefix >= 0 && prefix <= bits);
    }
}
