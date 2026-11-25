using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace NetPress.Plugins.TurboCache;

/// <summary>轻量现代 CDN 辅助：Cloudflare Zone 精准/全量清理，凭据仅从部署配置读取。</summary>
internal sealed partial class TurboCdnService(IConfiguration configuration, ILogger<TurboCdnService> logger)
{
    private const string TokenKey = "TurboCache:Cloudflare:ApiToken";
    private const string EndpointBase = "https://api.cloudflare.com/client/v4/zones/";

    public bool IsCloudflareTokenConfigured => !string.IsNullOrWhiteSpace(configuration[TokenKey]);

    public async Task<TurboCdnPurgeView> PurgeCloudflareAsync(TurboConfiguration config, string[]? paths, CancellationToken cancellationToken)
    {
        var token = configuration[TokenKey];
        if (string.IsNullOrWhiteSpace(config.CloudflareZoneId) || string.IsNullOrWhiteSpace(token))
        {
            return new TurboCdnPurgeView(false, "cloudflare", "Cloudflare Zone ID or deployment API token is not configured.");
        }

        var endpoint = EndpointBase + Uri.EscapeDataString(config.CloudflareZoneId.Trim()) + "/purge_cache";
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        var payload = paths is { Length: > 0 }
            ? JsonSerializer.Serialize(new { files = paths.Take(30).ToArray() })
            : """{"purge_everything":true}""";
        request.Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new TurboCdnPurgeView(true, "cloudflare", paths is { Length: > 0 }
                    ? $"Cloudflare accepted purge for {Math.Min(paths.Length, 30)} URLs."
                    : "Cloudflare accepted full-zone cache purge.");
            }

            return new TurboCdnPurgeView(false, "cloudflare", $"Cloudflare responded with HTTP {(int)response.StatusCode}.");
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            PurgeFailed(logger, error);
            return new TurboCdnPurgeView(false, "cloudflare", error.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cloudflare 边缘缓存清理请求失败。")]
    private static partial void PurgeFailed(ILogger logger, Exception error);
}
