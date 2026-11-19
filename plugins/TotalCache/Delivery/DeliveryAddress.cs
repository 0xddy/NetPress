using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using NetPress.Sites;

namespace NetPress.Plugins.TotalCache;

/// <summary>公开链接与清理参数共用一套静态路径定义。</summary>
internal sealed class DeliveryAddress(ISiteInfo site, IConfiguration? configuration = null)
{
    private readonly PathString _media = new((configuration?["Media:PublicPath"] ?? "/media").TrimEnd('/'));

    internal static bool TryOrigin(string? value, [NotNullWhen(true)] out Uri? origin, bool allowHttp = false) =>
        Uri.TryCreate(value, UriKind.Absolute, out origin)
        && (origin.Scheme == Uri.UriSchemeHttps || origin.Scheme == Uri.UriSchemeHttp && (allowHttp || origin.IsLoopback))
        && origin.Host.Length > 0 && origin.UserInfo.Length == 0 && origin.AbsolutePath == "/" && origin.Query.Length == 0 && origin.Fragment.Length == 0;

    internal AssetCategory Category(PathString path)
    {
        if (path.StartsWithSegments(_media, StringComparison.Ordinal, out var media) && media.HasValue)
            return AssetCategory.Media;
        if (path.StartsWithSegments("/_plugins", StringComparison.Ordinal, out var plugins) && plugins.HasValue ||
            path.StartsWithSegments("/_content", StringComparison.Ordinal, out var content) && content.HasValue)
        {
            return AssetCategory.Plugin;
        }
        if (path.StartsWithSegments("/_themes", StringComparison.Ordinal, out var theme) && theme.HasValue &&
            !theme.StartsWithSegments("/_preview", StringComparison.Ordinal) && !theme.StartsWithSegments("/_screenshots", StringComparison.Ordinal))
        {
            return AssetCategory.Theme;
        }
        return AssetCategory.Other;
    }

    internal string? Rewrite(string address, ResourceDeliverySettings config)
    {
        if (LocalAddress(address) is not { } local || !TryPath(local, out var path))
            return null;
        var kind = Category(path);
        var encoded = kind == AssetCategory.Media && config.EncodesImages
            && (path.Value!.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.Value.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                path.Value.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        var mirror = config.CdnEnabled && Mirror(kind, config) && TryOrigin(config.CdnOrigin, out _);
        if (!encoded && !mirror)
            return null;
        if (config.Generation != Guid.Empty)
            local = QueryHelpers.AddQueryString(local, "__np_delivery", config.Generation.ToString("N"));
        return mirror ? config.CdnOrigin + local : local;
    }

    internal string? PurgePath(string address)
    {
        if (LocalAddress(address) is not { } local || !TryPath(local, out var path) || Category(path) == AssetCategory.Other)
            return null;
        var escaped = path.ToUriComponent();
        return escaped.Length <= 2048 ? escaped : null;
    }

    internal bool IsSameOrigin(string address) => LocalAddress(address) is not null;

    internal string LocalMediaAddress(string path) => _media.ToUriComponent() + "/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private string? LocalAddress(string address)
    {
        if (address.Length == 0 || address.Contains('\\') || address.Any(char.IsControl))
            return null;
        if (address[0] == '/' && !address.StartsWith("//", StringComparison.Ordinal))
            return address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var absolute) || absolute.UserInfo.Length != 0 ||
            !Uri.TryCreate(site.Current.Url, UriKind.Absolute, out var canonical) ||
            !string.Equals(absolute.Scheme, canonical.Scheme, StringComparison.Ordinal) ||
            !string.Equals(absolute.IdnHost, canonical.IdnHost, StringComparison.OrdinalIgnoreCase) || absolute.Port != canonical.Port)
        {
            return null;
        }
        return absolute.PathAndQuery + absolute.Fragment;
    }

    private static bool TryPath(string address, out PathString path)
    {
        var end = address.AsSpan().IndexOfAny('?', '#');
        var value = end < 0 ? address : address[..end];
        path = PathString.FromUriComponent(value);
        return !path.Value!.Contains('\\') && !path.Value.Any(char.IsControl) &&
            !path.Value.Split('/').Any(static segment => segment is "." or "..");
    }

    private static bool Mirror(AssetCategory category, ResourceDeliverySettings config) => category switch
    {
        AssetCategory.Theme => config.CdnThemeAssets,
        AssetCategory.Plugin => config.CdnPluginAssets,
        AssetCategory.Media => config.CdnMedia,
        _ => false,
    };
}

internal enum AssetCategory { Other, Theme, Plugin, Media }
