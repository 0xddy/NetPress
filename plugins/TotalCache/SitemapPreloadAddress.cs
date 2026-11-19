using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Sites;

namespace NetPress.Plugins.TotalCache;

/// <summary>从部署配置取得连接地址，并把站点地图链接限制在本站路径内。</summary>
internal sealed class SitemapPreloadAddress(Uri origin, Uri canonical)
{
    private static readonly string[] ReservedPaths =
        ["/admin/*", "/api/*", "/account/*", "/setup/*", "/_np/*", "/_plugins/*", "/_content/*", "/health", "/robots.txt"];

    public static SitemapPreloadAddress? Resolve(IServiceProvider services)
    {
        var configuration = services.GetService<IConfiguration>();
        if (configuration is null || !TryOrigin(configuration["TotalCache:Preload:Origin"], out var origin)
            || !TryOrigin(services.GetService<ISiteInfo>()?.Current.Url, out var canonical)
            || (configuration.GetValue<bool>("NetPress:Site:UrlFromRequest") && !SameOrigin(origin, canonical)))
        {
            return null;
        }

        return new SitemapPreloadAddress(origin, canonical);
    }

    /// <summary>链接仅用于提取本站路径。后续请求始终连接部署配置中的来源。</summary>
    public string? SitemapLocation(string location)
    {
        if (location.AsSpan().IndexOfAny('?', '#', '\\') >= 0 || location.Any(InvalidUrlCharacter)
            || !Uri.TryCreate(location, UriKind.Absolute, out var url) || !SameOrigin(url, canonical) || url.UserInfo.Length != 0)
        {
            return null;
        }

        var authorityEnd = location.AsSpan().IndexOf("://", StringComparison.Ordinal);
        if (authorityEnd < 0)
            return null;
        var tail = location.AsSpan(authorityEnd + 3);
        var pathStart = tail.IndexOf('/');
        if ((pathStart < 0 ? tail : tail[..pathStart]).Contains('@'))
            return null;
        if (pathStart < 0)
            return ValidatePath("/");

        // Uri 会折叠点段。先检查原始路径，避免把输入解释成另一条路由。
        return ValidatePath(tail[pathStart..].ToString());
    }

    /// <summary>返回可发送的编码路径。判断保留目录和排除项时使用解码路径。</summary>
    public static string? ValidatePath(string? path, string[]? exclusions = null)
    {
        if (path is not { Length: > 0 and <= 1024 } || path[0] != '/' || path.AsSpan().IndexOfAny('?', '#', '\\') >= 0
            || path.Contains("%2f", StringComparison.OrdinalIgnoreCase) || path.Any(InvalidUrlCharacter))
        {
            return null;
        }

        var decoded = Uri.UnescapeDataString(path);
        if (!CachePathRules.IsSitePath(decoded) || decoded.Contains('*', StringComparison.Ordinal)
            || CachePathRules.IsExcluded(decoded, ReservedPaths)
            || (exclusions is not null && CachePathRules.IsExcluded(decoded, exclusions)))
        {
            return null;
        }

        return path;
    }

    public Uri RequestUri(string path) => new(origin, path);

    private static bool TryOrigin(string? value, out Uri origin)
    {
        if (value is not null && !value.Any(InvalidUrlCharacter)
            && value.AsSpan().IndexOfAny('?', '#', '\\') < 0 && Uri.TryCreate(value, UriKind.Absolute, out var url)
            && url.Scheme is "http" or "https" && url.Host.Length != 0 && url.UserInfo.Length == 0 && url.AbsolutePath == "/")
        {
            var separator = value.AsSpan().IndexOf("://", StringComparison.Ordinal);
            if (separator >= 0)
            {
                var authority = value.AsSpan(separator + 3);
                var slash = authority.IndexOf('/');
                if (!authority.Contains('@') && (slash < 0 || slash == authority.Length - 1))
                {
                    origin = url;
                    return true;
                }
            }
        }

        origin = null!;
        return false;
    }

    private static bool SameOrigin(Uri left, Uri right) => left.Scheme == right.Scheme && left.Port == right.Port
        && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase);

    private static bool InvalidUrlCharacter(char character) => char.IsControl(character) || char.IsWhiteSpace(character);
}
