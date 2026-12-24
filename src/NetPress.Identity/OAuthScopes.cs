using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>OAuth 协议范围与回调地址的共用校验规则。</summary>
internal static partial class OAuthScopes
{
    private static readonly HashSet<string> ForbiddenPrivateSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "javascript", "data", "file", "vbscript", "blob",
    };

    private static readonly HashSet<string> ReservedRedirectQueryParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        Parameters.AccessToken,
        Parameters.Code,
        Parameters.Error,
        Parameters.ErrorDescription,
        Parameters.ErrorUri,
        Parameters.ExpiresIn,
        Parameters.IdToken,
        Parameters.Iss,
        "response",
        Parameters.Scope,
        "session_state",
        Parameters.State,
        Parameters.TokenType,
    };

    /// <summary>判断是否属于内置协议范围（不注册进业务能力注册表，也不授予业务能力）。</summary>
    public static bool IsProtocolScope(string scope) =>
        string.Equals(scope, Scopes.OfflineAccess, StringComparison.Ordinal);

    /// <summary>剔除协议范围与空白项，只保留业务能力范围。</summary>
    public static string[] FilterCapabilityScopes(IEnumerable<string> scopes) =>
        [.. scopes.Where(static scope => !string.IsNullOrWhiteSpace(scope) && !IsProtocolScope(scope))];

    /// <summary>
    /// 按 RFC 8252 与 OAuth 2.1 草案校验回调地址，并分类其客户端信任等级：
    /// 允许 <c>https://</c>、回环 <c>http://127.0.0.1[:port]/...</c> / <c>http://[::1][:port]/...</c> 与单斜杠反向域名私有 Scheme（<c>com.example.app:/callback</c>）；
    /// 严禁通配符、片段、用户信息（含空用户信息分隔符）、保留 OAuth 响应参数、非回环 HTTP 与双斜杠自定义 Scheme。
    /// </summary>
    public static bool TryValidateRedirectUri(string? address, out Uri uri, out bool isNative, out bool isVerifiableHttps)
    {
        uri = null!;
        isNative = false;
        isVerifiableHttps = false;

        if (!HasValidBasicCharacters(address))
        {
            return false;
        }

        var colon = address!.IndexOf(':');
        if (colon <= 0 || colon == address.Length - 1)
        {
            return false;
        }

        var rawScheme = address[..colon];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var parsed)
            || parsed.Fragment.Length != 0
            || parsed.UserInfo.Length != 0
            || HasReservedOAuthQueryParameter(parsed.Query))
        {
            return false;
        }

        if (string.Equals(rawScheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || HasAuthorityUserInfo(address, "https://".Length)
                || string.IsNullOrEmpty(parsed.Host)
                || parsed.HostNameType == UriHostNameType.Unknown)
            {
                return false;
            }

            uri = parsed;
            isNative = false;
            isVerifiableHttps = !IsLoopbackOrNonVerifiableHttpsHost(parsed);
            return true;
        }

        if (string.Equals(rawScheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseCanonicalLoopback(address, out _, out _, out var loopbackUri))
            {
                return false;
            }

            uri = loopbackUri;
            isNative = true;
            isVerifiableHttps = false;
            return true;
        }

        // RFC 8252 §7.1：私有反向域名 Scheme 须为单斜杠路径形式（如 com.example.app:/callback），禁止双斜杠主机形式。
        if (ForbiddenPrivateSchemes.Contains(rawScheme)
            || !ReverseDomainSchemePattern().IsMatch(rawScheme)
            || rawScheme.Contains("..", StringComparison.Ordinal)
            || rawScheme.EndsWith('.'))
        {
            return false;
        }

        var remainder = address.AsSpan(colon + 1);
        if (remainder.Length == 0 || remainder[0] != '/' || (remainder.Length > 1 && remainder[1] == '/'))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.Authority) || !parsed.AbsolutePath.StartsWith('/'))
        {
            return false;
        }

        uri = parsed;
        isNative = true;
        isVerifiableHttps = false;
        return true;
    }

    /// <summary>
    /// 按 RFC 9700 §2.1 与 RFC 8252 §7.3 校验授权请求的 <c>redirect_uri</c> 是否匹配登记回调：
    /// 除原生应用的规范 IP 回环回调允许任意有效端口（1..65535 或省略默认端口）外，其余所有部分（含协议、主机字面量、路径与查询串原文）严格精确匹配。
    /// </summary>
    public static bool MatchesRedirectUri(string registeredUri, string requestedUri, bool allowDynamicLoopbackPort)
    {
        if (string.IsNullOrEmpty(registeredUri) || string.IsNullOrEmpty(requestedUri))
        {
            return false;
        }

        if (string.Equals(registeredUri, requestedUri, StringComparison.Ordinal))
        {
            return true;
        }

        if (!allowDynamicLoopbackPort)
        {
            return false;
        }

        return TryParseCanonicalLoopback(registeredUri, out var registeredHost, out var registeredSuffix, out _)
            && TryParseCanonicalLoopback(requestedUri, out var requestedHost, out var requestedSuffix, out _)
            && string.Equals(registeredHost, requestedHost, StringComparison.Ordinal)
            && string.Equals(registeredSuffix, requestedSuffix, StringComparison.Ordinal);
    }

    /// <summary>解析规范的 HTTP 回环地址（仅允许 <c>http://127.0.0.1[:port]...</c> 或 <c>http://[::1][:port]...</c>），保留路径与查询串原文。</summary>
    internal static bool TryParseCanonicalLoopback(string? address, out string hostLiteral, out string rawSuffix, out Uri uri)
    {
        hostLiteral = "";
        rawSuffix = "";
        uri = null!;

        if (!HasValidBasicCharacters(address)
            || !address!.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || HasAuthorityUserInfo(address, "http://".Length))
        {
            return false;
        }

        var authorityRest = address.AsSpan("http://".Length);
        if (authorityRest.StartsWith("127.0.0.1", StringComparison.Ordinal))
        {
            hostLiteral = "127.0.0.1";
        }
        else if (authorityRest.StartsWith("[::1]", StringComparison.Ordinal))
        {
            hostLiteral = "[::1]";
        }
        else
        {
            return false;
        }

        var rest = authorityRest[hostLiteral.Length..];
        if (rest.Length > 0 && rest[0] == ':')
        {
            var afterColon = rest[1..];
            var portEnd = afterColon.IndexOfAny('/', '?');
            var portSpan = portEnd < 0 ? afterColon : afterColon[..portEnd];
            if (portSpan.Length is 0 or > 5
                || portSpan[0] == '0'
                || !TryParseStrictPort(portSpan))
            {
                return false;
            }

            rest = portEnd < 0 ? [] : afterColon[portEnd..];
        }

        if (rest.Length > 0 && rest[0] is not ('/' or '?'))
        {
            return false;
        }

        // 拒绝含路径点段（/. 或 /..）的回调，防止归一化差异。
        var queryStart = rest.IndexOf('?');
        var rawPath = queryStart < 0 ? rest : rest[..queryStart];
        if (HasDotSegments(rawPath))
        {
            return false;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var parsed)
            || parsed.Fragment.Length != 0
            || parsed.UserInfo.Length != 0
            || parsed.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || !IPAddress.TryParse(parsed.DnsSafeHost, out var ip)
            || (!ip.Equals(IPAddress.Loopback) && !ip.Equals(IPAddress.IPv6Loopback))
            || HasReservedOAuthQueryParameter(parsed.Query))
        {
            return false;
        }

        rawSuffix = rest.ToString();
        uri = parsed;
        return true;
    }

    private static bool HasValidBasicCharacters(string? address) =>
        !string.IsNullOrWhiteSpace(address)
        && address == address.Trim()
        && !address.Any(static ch => char.IsWhiteSpace(ch) || char.IsControl(ch))
        && !address.Contains('*', StringComparison.Ordinal)
        && !address.Contains('#', StringComparison.Ordinal)
        && !address.Contains('\\', StringComparison.Ordinal);

    private static bool HasAuthorityUserInfo(string address, int authorityStart)
    {
        var rest = address.AsSpan(authorityStart);
        var authorityEnd = rest.IndexOfAny('/', '?', '#');
        var authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
        return authority.Contains('@');
    }

    private static bool TryParseStrictPort(ReadOnlySpan<char> portSpan)
    {
        foreach (var ch in portSpan)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(portSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is >= 1 and <= 65535;
    }

    private static bool HasDotSegments(ReadOnlySpan<char> rawPath)
    {
        if (rawPath.IsEmpty)
        {
            return false;
        }

        var remaining = rawPath;
        while (!remaining.IsEmpty)
        {
            if (remaining[0] == '/')
            {
                remaining = remaining[1..];
            }

            var slash = remaining.IndexOf('/');
            var segment = slash < 0 ? remaining : remaining[..slash];
            if (segment.Equals(".", StringComparison.Ordinal) || segment.Equals("..", StringComparison.Ordinal))
            {
                return true;
            }

            if (slash < 0)
            {
                break;
            }

            remaining = remaining[(slash + 1)..];
        }

        return false;
    }

    private static bool IsLoopbackOrNonVerifiableHttpsHost(Uri parsed)
    {
        if (parsed.IsLoopback)
        {
            return true;
        }

        var normalizedHost = parsed.IdnHost.TrimEnd('.');
        if (string.IsNullOrEmpty(normalizedHost))
        {
            return true;
        }

        // RFC 6761 §6.3：localhost 及其任意子域名（含全角归一化后的 IDN 与末尾点）均为本机回环语义。
        if (string.Equals(normalizedHost, "localhost", StringComparison.OrdinalIgnoreCase)
            || normalizedHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 裸 IP 地址（含回环、IPv4 映射回环与普通 IP）及无点号单标签主机名无法作为公开可验证域名归属，保守维持 Systematic。
        if (IPAddress.TryParse(normalizedHost, out _))
        {
            return true;
        }

        return !normalizedHost.Contains('.', StringComparison.Ordinal);
    }

    private static bool HasReservedOAuthQueryParameter(string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return false;
        }

        var span = query.AsSpan();
        if (span[0] == '?')
        {
            span = span[1..];
        }

        while (!span.IsEmpty)
        {
            var amp = span.IndexOf('&');
            var pair = amp < 0 ? span : span[..amp];
            if (!pair.IsEmpty)
            {
                var eq = pair.IndexOf('=');
                var rawKey = (eq < 0 ? pair : pair[..eq]).ToString();
                try
                {
                    var key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
                    if (ReservedRedirectQueryParameters.Contains(key))
                    {
                        return true;
                    }
                }
                catch (UriFormatException)
                {
                    return true;
                }
            }

            if (amp < 0)
            {
                break;
            }

            span = span[(amp + 1)..];
        }

        return false;
    }

    [GeneratedRegex("^[a-z][a-z0-9+.-]*\\.[a-z0-9+.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ReverseDomainSchemePattern();
}
