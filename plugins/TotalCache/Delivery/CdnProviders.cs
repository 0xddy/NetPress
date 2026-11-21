using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using NetPress.Sites;

namespace NetPress.Plugins.TotalCache;

internal sealed record CdnProvider(string Id, string Name, bool Static, bool FullSite, bool Push);

internal static class CdnProviders
{
    internal const string Mirror = "mirror";
    internal const string None = "";

    internal static IReadOnlyList<CdnProvider> All { get; } =
    [
        new(Mirror, "Generic Mirror", true, false, false),
        new("cf2", "Amazon CloudFront", true, false, false),
        new("bunnycdn", "Bunny CDN", true, true, false),
        new("rackspace_cdn", "Rackspace CDN", true, false, false),
        new("cf", "Amazon CloudFront over S3", true, false, true),
        new("s3", "Amazon S3", true, false, true),
        new("s3_compatible", "Amazon S3 Compatible", true, false, true),
        new("azure", "Microsoft Azure Storage", true, false, true),
        new("azuremi", "Microsoft Azure Storage (Managed Identity)", true, false, true),
        new("rscf", "Rackspace Cloud Files", true, false, true),
        new("google_drive", "Google Drive", true, false, true),
        new("ftp", "Self-hosted / FTP Upload", true, false, true),
        new("cloudflare", "Cloudflare", true, true, false),
        new("cloudfront", "Amazon CloudFront", false, true, false),
        new("transparentcdn", "TransparentCDN", false, true, false),
    ];

    internal static CdnProvider? Find(string id) => All.FirstOrDefault(provider => provider.Id == id);
}

/// <summary>部署配置绑定本站主机、公开地址和远端账户，站点设置选择已部署的连接。</summary>
internal sealed class CdnDeployment(ISiteInfo site, IConfiguration? configuration = null)
{
    internal CdnConnection? Resolve(string provider, string publicBase, bool fullSite = false)
    {
        if (!TryPublicBase(site.Current.Url, false, out var canonical) || !TryPublicBase(publicBase, !fullSite, out var delivery))
            return null;
        var mode = fullSite ? "FullSite" : "Static";
        var options = configuration?.GetSection($"TotalCache:Cdn:Sites:{canonical.IdnHost}:{mode}:{provider}");
        if (options is null || !TryPublicBase(options["PublicBase"], !fullSite, out var bound) || bound != delivery)
            return null;

        return new CdnConnection(provider, delivery, options);
    }

    internal Uri? SiteAddress => TryPublicBase(site.Current.Url, false, out var canonical) ? canonical : null;

    internal static bool TryPublicBase(string? value, bool allowPath, [NotNullWhen(true)] out Uri? address) =>
        Uri.TryCreate(value, UriKind.Absolute, out address) &&
        (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback) &&
        address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0 &&
        (allowPath || address.AbsolutePath == "/") && value is not null && !value.Contains('\\') && !value.Any(char.IsControl);
}

internal sealed record CdnConnection(string Provider, Uri PublicBase, IConfigurationSection Options)
{
    internal string Require(string name) => Options[name] is { Length: > 0 } value
        ? value : throw new CdnProviderException("CDN 连接缺少部署参数。");

    internal Uri Endpoint(string name, string defaultAddress) =>
        CdnDeployment.TryPublicBase(Options[name] ?? defaultAddress, true, out var address)
        ? address : throw new CdnProviderException("CDN API 地址无效。");
}

internal enum CdnReceipt { Completed, Accepted }

internal sealed record CdnEdgeTarget(bool FullSite, IReadOnlyList<string> Paths, bool All, string RequestId);

internal interface ICdnEdgeProvider
{
    bool Handles(string provider);
    Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken);
    Task<CdnReceipt> PurgeAsync(CdnConnection connection, CdnEdgeTarget target, CancellationToken cancellationToken);
}

internal sealed record CdnObject(string Key, Stream Content, string ContentType, long Length, string? CacheControl);

internal interface ICdnObjectProvider
{
    bool Handles(string provider);
    Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken);
    Task UploadAsync(CdnConnection connection, CdnObject file, CancellationToken cancellationToken);
    Task DeleteAsync(CdnConnection connection, string key, CancellationToken cancellationToken);
}

/// <summary>仅包含可以放入作业记录或操作日志的本地说明。</summary>
internal sealed class CdnProviderException(string message) : IOException(message);
