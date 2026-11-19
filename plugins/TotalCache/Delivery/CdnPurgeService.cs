using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetPress.Jobs;
using NetPress.Media;

namespace NetPress.Plugins.TotalCache;

internal enum CdnPurgeOutcome { Completed, Disabled, InvalidPath, Unavailable }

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

internal sealed partial class CdnPurgeService(ResourceDeliverySettingsStore settings, DeliveryAddress address,
    CdnPurgeTransport transport, ILogger<CdnPurgeService> logger)
{
    internal bool IsConfigured => transport.IsConfigured;

    internal async Task<CdnPurgeOutcome> PurgeAsync(string? addressToPurge, CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!IsConfigured || !config.CdnEnabled || !DeliveryAddress.TryOrigin(config.CdnOrigin, out var cdn))
            return CdnPurgeOutcome.Disabled;

        var path = addressToPurge is null ? null : address.PurgePath(addressToPurge);
        if (addressToPurge is not null && path is null)
            return CdnPurgeOutcome.InvalidPath;

        try
        {
            await transport.SendAsync(cdn, path, cancellationToken);
            return CdnPurgeOutcome.Completed;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EdgeRejected(logger, error is HttpRequestException { StatusCode: { } code } ? (int)code : null);
            return CdnPurgeOutcome.Unavailable;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "CDN 静态缓存未确认清理（HTTP {Status}）。")]
    private static partial void EdgeRejected(ILogger logger, int? status);
}

internal sealed class CdnPurgeBatch
{
    public string Origin { get; set; } = "";
    public string[] Paths { get; set; } = [];
}

internal sealed class CdnMediaInvalidation(ResourceDeliverySettingsStore settings, DeliveryAddress address, CdnPurgeTransport transport,
    IMediaLibrary media, IJobQueue queue)
{
    internal const string JobType = "total-cache.cdn-media-purge";

    internal async ValueTask InvalidateAsync(IReadOnlyList<MediaItem> items, CancellationToken token)
    {
        if (!transport.IsConfigured)
            return;
        var config = await settings.ReadAsync(token);
        if (!config.CdnMedia || !config.CdnEnabled || !DeliveryAddress.TryOrigin(config.CdnOrigin, out _))
            return;

        var paths = items.Where(static item => item.Storage == "local").SelectMany(Addresses)
            .Select(address.PurgePath).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length > 0)
            await queue.EnqueueAsync(JobType, new CdnPurgeBatch { Origin = config.CdnOrigin, Paths = paths }, cancellationToken: token);
    }

    private IEnumerable<string> Addresses(MediaItem item)
    {
        yield return item.Url;
        foreach (var size in item.Variants.Keys)
            yield return media.UrlFor(item, size);
        if (item.OriginalPath is { } original)
            yield return address.LocalMediaAddress(original);
        if (item.AnimatedVideoUrl is { } video)
            yield return video;
        if (item.AnimatedVideoPosterUrl is { } poster)
            yield return poster;
    }
}

internal sealed class CdnMediaPurgeJob(ResourceDeliverySettingsStore settings, DeliveryAddress address, CdnPurgeTransport transport)
    : IJobHandler<CdnPurgeBatch>
{
    public async Task HandleAsync(CdnPurgeBatch payload, JobContext context)
    {
        var token = context.CancellationToken;
        var current = await settings.ReadAsync(token);
        if (!current.CdnEnabled || !current.CdnMedia || !string.Equals(current.CdnOrigin, payload.Origin, StringComparison.Ordinal) ||
            !DeliveryAddress.TryOrigin(payload.Origin, out var cdn))
        {
            return;
        }
        if (!transport.IsConfigured)
            throw new JobRetryException("CDN 清理入口不可用。", new InvalidOperationException("部署未配置清理控制面。"));
        try
        {
            await Task.WhenAll(payload.Paths.Select(address.PurgePath).OfType<string>().Select(path => transport.SendAsync(cdn, path, token)));
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new JobRetryException("CDN 未确认清理媒体。", error);
        }
    }
}
