using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetPress.Jobs;
using NetPress.Media;

namespace NetPress.Plugins.TotalCache;

internal enum CdnPurgeOutcome { Completed, Accepted, Disabled, InvalidPath, Unavailable }

/// <summary>管理面仅发送到部署指定的地址。浏览器分发域名只用于选择边缘主机缓存键。</summary>
internal sealed class CdnPurgeTransport(IConfiguration? configuration = null) : IDisposable
{
    private static readonly HttpMethod Ban = new("BAN");
    private readonly string? _token = configuration?["TotalCache:Cdn:PurgeToken"];
    private readonly Uri? _endpoint = DeliveryAddress.TryOrigin(configuration?["TotalCache:Cdn:PurgeEndpoint"], out var endpoint, allowHttp: true) ? endpoint : null;
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ActivityHeadersPropagator = null,
        UseCookies = false,
        UseProxy = false,
        MaxConnectionsPerServer = 8,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(5),
    };

    internal bool IsConfigured => _endpoint is not null && _token is { Length: > 0 } && !_token.Any(static ch => char.IsWhiteSpace(ch) || char.IsControl(ch));

    internal async Task SendAsync(Uri cdn, string? path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(Ban, _endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        request.Headers.Host = cdn.Authority;
        request.Headers.Add("X-NetPress-Purge-Scope", "static");
        if (path is not null)
            request.Headers.Add("X-NetPress-Purge-Path", path);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose() => _http.Dispose();
}

internal sealed class CdnAdapterRegistry(IEnumerable<ICdnEdgeProvider> edge, IEnumerable<ICdnObjectProvider> objects)
{
    internal ICdnEdgeProvider? Edge(string id) => edge.FirstOrDefault(provider => provider.Handles(id));
    internal ICdnObjectProvider? Objects(string id) => objects.FirstOrDefault(provider => provider.Handles(id));
}

internal sealed class CdnPurgeService(DeliveryAddress address, CdnDeployment deployment, CdnAdapterRegistry adapters,
    CdnPurgeTransport transport, ILogger<CdnPurgeService> logger)
{
    internal bool CanPurge(ResourceDeliverySettings config, bool fullSite) => fullSite
        ? FullSiteConnection(config) is { } full && adapters.Edge(full.Provider) is not null
        : config.CdnProvider == CdnProviders.Mirror ? transport.IsConfigured : StaticConnection(config) is { } stat && adapters.Edge(stat.Provider) is not null;

    internal bool CanProbe(ResourceDeliverySettings config) => StaticConnection(config) is { } connection &&
        (adapters.Edge(connection.Provider) is not null || adapters.Objects(connection.Provider) is not null);

    internal CdnConnection? FullSiteConnection(ResourceDeliverySettings config) => config.CdnFullSiteProvider.Length > 0 && deployment.SiteAddress is { } origin
        ? deployment.Resolve(config.CdnFullSiteProvider, origin.AbsoluteUri, fullSite: true) : null;

    private CdnConnection? StaticConnection(ResourceDeliverySettings config) =>
        deployment.Resolve(config.CdnProvider, config.CdnOrigin);

    internal async Task<CdnPurgeOutcome> ProbeAsync(ResourceDeliverySettings config, bool fullSite, CancellationToken token)
    {
        var connection = fullSite ? FullSiteConnection(config) : StaticConnection(config);
        if (connection is null)
            return CdnPurgeOutcome.Disabled;
        var edge = adapters.Edge(connection.Provider);
        var objects = fullSite ? null : adapters.Objects(connection.Provider);
        if (edge is null && objects is null)
            return CdnPurgeOutcome.Disabled;

        try
        {
            if (edge is not null)
                await edge.ProbeAsync(connection, token);
            if (objects is not null)
                await objects.ProbeAsync(connection, token);
            return CdnPurgeOutcome.Completed;
        }
        catch (Exception error) when (CdnFailures.IsRemote(error))
        {
            token.ThrowIfCancellationRequested();
            CdnFailures.Log(logger, "probe", error);
            return CdnPurgeOutcome.Unavailable;
        }
    }

    internal async Task<CdnPurgeOutcome> PurgeAsync(ResourceDeliverySettings config, string? path, bool fullSite, CancellationToken token)
    {
        if ((!fullSite && !config.CdnEnabled) || !CanPurge(config, fullSite))
            return CdnPurgeOutcome.Disabled;
        var normalized = path is null ? null : fullSite ? SitemapPreloadAddress.ValidatePath(path) : address.PurgePath(path);
        if (path is not null && normalized is null)
            return CdnPurgeOutcome.InvalidPath;

        try
        {
            var receipt = await PurgePathsAsync(config, normalized is null ? [] : [normalized], fullSite, Guid.NewGuid().ToString("N"), token);
            return receipt == CdnReceipt.Completed ? CdnPurgeOutcome.Completed : CdnPurgeOutcome.Accepted;
        }
        catch (Exception error) when (CdnFailures.IsRemote(error))
        {
            token.ThrowIfCancellationRequested();
            CdnFailures.Log(logger, "purge", error);
            return CdnPurgeOutcome.Unavailable;
        }
    }

    internal async Task<CdnReceipt> PurgePathsAsync(ResourceDeliverySettings config, IReadOnlyList<string> paths, bool fullSite, string requestId, CancellationToken token)
    {
        if (!fullSite && config.CdnProvider == CdnProviders.Mirror && transport.IsConfigured && DeliveryAddress.TryOrigin(config.CdnOrigin, out var mirror))
        {
            if (paths.Count == 0)
                await transport.SendAsync(mirror, null, token);
            else
                await Task.WhenAll(paths.Select(path => transport.SendAsync(mirror, path, token)));
            return CdnReceipt.Completed;
        }

        var connection = fullSite ? FullSiteConnection(config) : StaticConnection(config);
        if (connection is null || adapters.Edge(connection.Provider) is not { } adapter)
            throw new CdnProviderException("CDN 清理连接未部署。");

        var prefix = connection.PublicBase.AbsolutePath.TrimEnd('/');
        var edgePaths = paths.Select(path => prefix + path).ToArray();
        if (paths.Count == 0 && !fullSite)
            edgePaths = address.StaticPrefixes.Select(path => prefix + path + "*").ToArray();
        if (paths.Count > 0 && connection.Provider == "cloudflare" && !fullSite && config.Generation != Guid.Empty)
        {
            var version = config.Generation.ToString("N");
            edgePaths = [.. edgePaths, .. edgePaths.Select(path => $"{path}?__np_delivery={version}")];
        }
        return await adapter.PurgeAsync(connection, new CdnEdgeTarget(fullSite, edgePaths, paths.Count == 0, requestId), token);
    }
}

internal sealed class CdnPurgeBatch
{
    public string Origin { get; set; } = "";
    public string Provider { get; set; } = CdnProviders.Mirror;
    public string[] Paths { get; set; } = [];
    public bool FullSite { get; set; }
}

internal sealed class CdnMediaInvalidation(ResourceDeliverySettingsStore settings, CdnAssetInventory inventory, CdnPurgeService purge,
    CdnPushSync push, IJobQueue queue)
{
    internal const string JobType = "total-cache.cdn-media-purge";

    internal async ValueTask InvalidateAsync(IReadOnlyList<MediaItem> items, bool uploaded, CancellationToken token)
    {
        var config = await settings.ReadAsync(token);
        if (!config.CdnMedia || !config.CdnEnabled)
            return;
        var paths = inventory.Paths(items);
        if (paths.Length == 0)
            return;
        if (push.CanSync(config))
        {
            await push.EnqueueAsync(config, "media", paths, force: false, token);
        }
        else if (!uploaded && purge.CanPurge(config, false))
        {
            await queue.EnqueueAsync(JobType, new CdnPurgeBatch { Origin = config.CdnOrigin, Provider = config.CdnProvider, Paths = paths }, cancellationToken: token);
        }
    }
}

internal sealed class CdnMediaPurgeJob(ResourceDeliverySettingsStore settings, DeliveryAddress address, CdnDeployment deployment, CdnPurgeService purge)
    : IJobHandler<CdnPurgeBatch>
{
    public async Task HandleAsync(CdnPurgeBatch payload, JobContext context)
    {
        var token = context.CancellationToken;
        var current = await settings.ReadAsync(token);
        if (payload.FullSite)
        {
            if (deployment.SiteAddress?.AbsoluteUri != payload.Origin)
                return;
            current = current with { CdnFullSiteProvider = payload.Provider };
        }
        else if (!current.CdnEnabled || current.CdnOrigin != payload.Origin || current.CdnProvider != payload.Provider)
        {
            return;
        }

        try
        {
            var paths = payload.Paths.Select(path => payload.FullSite ? SitemapPreloadAddress.ValidatePath(path) : address.PurgePath(path))
                .OfType<string>().Where(path => payload.FullSite || address.CanDistribute(path, current)).ToArray();
            if (paths.Length > 0 || payload.FullSite && payload.Paths.Length == 0)
                await purge.PurgePathsAsync(current, paths, payload.FullSite, context.Job.Id.ToString(CultureInfo.InvariantCulture), token);
        }
        catch (Exception error) when (CdnFailures.IsRemote(error))
        {
            token.ThrowIfCancellationRequested();
            throw new JobRetryException("CDN 未确认清理。", new CdnProviderException("边缘清理连接暂不可用。"));
        }
    }
}
