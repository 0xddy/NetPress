using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Sites;

namespace NetPress.Plugins.TurboCache;

/// <summary>CDN 边缘清理外发 HTTP 抽象，便于生产加固传输与测试隔离。</summary>
internal interface ITurboCdnHttpSender
{
    Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken);
}

/// <summary>CDN 边缘清理默认传输器：禁用重定向/Cookie/代理并限制私网目标。</summary>
internal sealed class TurboCdnHttpSender : ITurboCdnHttpSender, IDisposable
{
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        MaxResponseHeadersLength = 16,
        ConnectCallback = ConnectAsync,
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _client.SendAsync(request, cancellationToken);

    public void Dispose() => _client.Dispose();

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var allowLoopback = context.InitialRequestMessage?.RequestUri?.IsLoopback == true;
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var parsed)
            ? [parsed]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);

        var allowed = addresses.Where(ip => IsAllowedAddress(ip, allowLoopback)).ToArray();
        if (allowed.Length == 0)
            throw new HttpRequestException($"CDN target host '{host}' was blocked by network isolation policy.");

        Exception? lastError = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                socket.Dispose();
                lastError = error;
            }
        }

        throw lastError ?? new HttpRequestException($"Could not connect to CDN target host '{host}'.");
    }

    private static bool IsAllowedAddress(IPAddress address, bool allowLoopback)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return allowLoopback;

        if (allowLoopback)
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] switch
            {
                0 or 10 or 127 => false,
                >= 224 => false,
                100 when bytes[1] is >= 64 and <= 127 => false,
                169 when bytes[1] == 254 => false,
                172 when bytes[1] is >= 16 and <= 31 => false,
                192 when bytes[1] == 168 => false,
                192 when bytes[1] == 0 && (bytes[2] == 0 || bytes[2] == 2) => false,
                198 when bytes[1] is 18 or 19 => false,
                198 when bytes[1] == 51 && bytes[2] == 100 => false,
                203 when bytes[1] == 0 && bytes[2] == 113 => false,
                _ => true,
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6None)
                || address.Equals(IPAddress.IPv6Any)
                || address.IsIPv6LinkLocal
                || address.IsIPv6Multicast
                || address.IsIPv6SiteLocal
                || address.IsIPv6Teredo
                || address.IsIPv6UniqueLocal)
            {
                return false;
            }

            var bytes = address.GetAddressBytes();
            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b)
                return false;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8)
                return false;
            return true;
        }

        return false;
    }
}

/// <summary>CDN 边缘清理辅助服务：支持 Cloudflare、Bunny.net、Fastly 与自定义清理 Webhook，凭据支持加密存储或部署配置回退。</summary>
internal sealed partial class TurboCdnService(
    IConfiguration configuration,
    IDataProtectionProvider protection,
    ISiteInfo site,
    ITurboCdnHttpSender sender,
    ILogger<TurboCdnService> logger,
    IStringLocalizerFactory? localizers = null)
{
    private readonly IStringLocalizer? _localizer = localizers?.Create(TurboCachePlugin.Id, "");
    private const string CloudflareEndpoint = "https://api.cloudflare.com/client/v4/zones/";
    private const string BunnyEndpoint = "https://api.bunny.net/";
    private const string FastlyEndpoint = "https://api.fastly.com/";
    internal const int CloudflareMaxUrlsPerPurge = 30;
    internal const int BunnyMaxUrlsPerPurge = 10;
    internal const int FastlyMaxUrlsPerPurge = 10;

    public static bool IsSupportedProvider(string? provider) =>
        TurboSettingsStore.NormalizeCdnProvider(provider) is "none" or "cloudflare" or "bunny" or "fastly" or "webhook";

    public bool HasDeploymentToken(string? provider, string? webhookUrl = null) =>
        !string.IsNullOrWhiteSpace(DeploymentToken(TurboSettingsStore.NormalizeCdnProvider(provider), webhookUrl));

    public static string EffectiveResourceId(TurboConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.CdnResourceId))
            return config.CdnResourceId.Trim();
        return TurboSettingsStore.NormalizeCdnProvider(config.CdnProvider) == "cloudflare"
            ? config.CloudflareZoneId.Trim()
            : "";
    }

    public Task<TurboCdnPurgeView> PurgeAsync(TurboConfiguration config, string[]? paths, CancellationToken cancellationToken)
    {
        var provider = TurboSettingsStore.NormalizeCdnProvider(config.CdnProvider);
        if (provider == "none")
        {
            return Task.FromResult(new TurboCdnPurgeView(false, "none", L("No CDN provider is selected for edge purging.")));
        }

        var targeted = paths is not null;
        var rawTargets = paths?.Where(static p => !string.IsNullOrWhiteSpace(p)).Select(static p => p.Trim()).ToArray() ?? [];
        var (targetPaths, targetUrls) = NormalizeTargets(rawTargets);
        if (targeted && (rawTargets.Length == 0 || (provider == "webhook" ? targetPaths.Length == 0 && targetUrls.Length == 0 : targetUrls.Length == 0)))
        {
            return Task.FromResult(new TurboCdnPurgeView(false, provider, L("At least one valid site path or HTTPS URL is required for targeted CDN purge.")));
        }

        var maxUrls = provider switch
        {
            "cloudflare" => CloudflareMaxUrlsPerPurge,
            "bunny" => BunnyMaxUrlsPerPurge,
            "fastly" => FastlyMaxUrlsPerPurge,
            _ => 0,
        };
        if (targeted && maxUrls > 0 && targetUrls.Length > maxUrls)
        {
            return Task.FromResult(new TurboCdnPurgeView(false, provider,
                L("Too many URLs for {0} purge: received {1}, maximum allowed per request is {2}.", provider, targetUrls.Length, maxUrls)));
        }

        return provider switch
        {
            "cloudflare" => PurgeCloudflareAsync(config, targetUrls, cancellationToken),
            "bunny" => PurgeBunnyAsync(config, targetUrls, cancellationToken),
            "fastly" => PurgeFastlyAsync(config, targetUrls, cancellationToken),
            "webhook" => PurgeWebhookAsync(config, targetPaths, targetUrls, cancellationToken),
            _ => Task.FromResult(new TurboCdnPurgeView(false, provider, L("Unsupported CDN provider."))),
        };
    }

    private async Task<TurboCdnPurgeView> PurgeCloudflareAsync(TurboConfiguration config, string[] urls, CancellationToken cancellationToken)
    {
        var zoneId = EffectiveResourceId(config);
        var token = ResolveToken(config, "cloudflare");
        if (string.IsNullOrWhiteSpace(zoneId) || string.IsNullOrWhiteSpace(token))
        {
            return new TurboCdnPurgeView(false, "cloudflare", L("Cloudflare Zone ID or API token is not configured."));
        }

        var endpoint = CloudflareEndpoint + Uri.EscapeDataString(zoneId) + "/purge_cache";
        var payload = urls.Length > 0
            ? JsonSerializer.Serialize(new TurboCloudflarePurgeFiles(urls), TurboCacheJson.Default.TurboCloudflarePurgeFiles)
            : JsonSerializer.Serialize(new TurboCloudflarePurgeAll(true), TurboCacheJson.Default.TurboCloudflarePurgeAll);

        var successMessage = urls.Length > 0
            ? L("Cloudflare accepted purge for {0} URLs.", urls.Length)
            : L("Cloudflare accepted full-zone cache purge.");

        return await SendRequestAsync("cloudflare", "Cloudflare", endpoint, payload,
            request => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token),
            successMessage, cancellationToken);
    }

    private async Task<TurboCdnPurgeView> PurgeBunnyAsync(TurboConfiguration config, string[] urls, CancellationToken cancellationToken)
    {
        var pullZoneId = EffectiveResourceId(config);
        var token = ResolveToken(config, "bunny");
        if (string.IsNullOrWhiteSpace(pullZoneId) || string.IsNullOrWhiteSpace(token))
        {
            return new TurboCdnPurgeView(false, "bunny", L("Bunny Pull Zone ID or API key is not configured."));
        }

        if (urls.Length == 0)
        {
            var endpoint = BunnyEndpoint + "pullzone/" + Uri.EscapeDataString(pullZoneId) + "/purgeCache";
            return await SendRequestAsync("bunny", "Bunny.net", endpoint, null,
                request => request.Headers.TryAddWithoutValidation("AccessKey", token),
                L("Bunny.net accepted full pull-zone cache purge."), cancellationToken);
        }

        var count = 0;
        foreach (var url in urls)
        {
            var endpoint = BunnyEndpoint + "purge?url=" + Uri.EscapeDataString(url);
            var step = await SendRequestAsync("bunny", "Bunny.net", endpoint, null,
                request => request.Headers.TryAddWithoutValidation("AccessKey", token),
                "ok", cancellationToken);
            if (!step.Accepted)
                return step;
            count++;
        }

        return new TurboCdnPurgeView(true, "bunny", L("Bunny.net accepted purge for {0} URLs.", count));
    }

    private async Task<TurboCdnPurgeView> PurgeFastlyAsync(TurboConfiguration config, string[] urls, CancellationToken cancellationToken)
    {
        var serviceId = EffectiveResourceId(config);
        var token = ResolveToken(config, "fastly");
        if (string.IsNullOrWhiteSpace(serviceId) || string.IsNullOrWhiteSpace(token))
        {
            return new TurboCdnPurgeView(false, "fastly", L("Fastly Service ID or API token is not configured."));
        }

        if (urls.Length == 0)
        {
            var endpoint = FastlyEndpoint + "service/" + Uri.EscapeDataString(serviceId) + "/purge_all";
            return await SendRequestAsync("fastly", "Fastly", endpoint, null,
                request =>
                {
                    request.Headers.TryAddWithoutValidation("Fastly-Key", token);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                },
                L("Fastly accepted full-service cache purge."), cancellationToken);
        }

        var count = 0;
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
                continue;

            var endpoint = FastlyEndpoint + "purge/" + parsed.Authority + parsed.PathAndQuery;
            var step = await SendRequestAsync("fastly", "Fastly", endpoint, null,
                request =>
                {
                    request.Headers.TryAddWithoutValidation("Fastly-Key", token);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                },
                "ok", cancellationToken);
            if (!step.Accepted)
                return step;
            count++;
        }

        return count > 0
            ? new TurboCdnPurgeView(true, "fastly", L("Fastly accepted purge for {0} URLs.", count))
            : new TurboCdnPurgeView(false, "fastly", L("No valid URLs were resolved for Fastly purge."));
    }

    private async Task<TurboCdnPurgeView> PurgeWebhookAsync(
        TurboConfiguration config,
        string[] paths,
        string[] urls,
        CancellationToken cancellationToken)
    {
        var endpoint = config.CdnWebhookUrl.Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var webhookUri)
            || (webhookUri.Scheme != Uri.UriSchemeHttps && !(webhookUri.Scheme == Uri.UriSchemeHttp && webhookUri.IsLoopback))
            || webhookUri.UserInfo.Length > 0)
        {
            return new TurboCdnPurgeView(false, "webhook", L("CDN purge webhook URL is not configured or invalid."));
        }

        var token = ResolveToken(config, "webhook");
        var mode = paths.Length > 0 || urls.Length > 0 ? "urls" : "all";
        var payload = JsonSerializer.Serialize(
            new TurboWebhookPurgePayload("purge", mode, site.Current.Url ?? "", paths, urls),
            TurboCacheJson.Default.TurboWebhookPurgePayload);
        var successMessage = mode == "urls"
            ? L("CDN purge webhook accepted {0} targets.", Math.Max(paths.Length, urls.Length))
            : L("CDN purge webhook accepted full purge request.");

        return await SendRequestAsync("webhook", "CDN webhook", endpoint, payload,
            request =>
            {
                if (!string.IsNullOrWhiteSpace(token))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            },
            successMessage, cancellationToken);
    }

    private async Task<TurboCdnPurgeView> SendRequestAsync(
        string provider,
        string label,
        string endpoint,
        string? jsonBody,
        Action<HttpRequestMessage> configureRequest,
        string successMessage,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        configureRequest(request);
        if (jsonBody is not null)
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        try
        {
            using var response = await sender.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new TurboCdnPurgeView(true, provider, successMessage);

            return new TurboCdnPurgeView(false, provider, L("{0} responded with HTTP {1}.", label, (int)response.StatusCode));
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            PurgeFailed(logger, provider, error);
            return new TurboCdnPurgeView(false, provider, error.Message);
        }
    }

    private string? ResolveToken(TurboConfiguration config, string provider)
    {
        if (!string.IsNullOrWhiteSpace(config.ProtectedCdnApiToken))
        {
            try
            {
                var unprotected = protection.CreateProtector(TurboSettingsStore.CdnTokenPurpose).Unprotect(config.ProtectedCdnApiToken);
                if (!string.IsNullOrWhiteSpace(unprotected))
                    return unprotected.Trim();
            }
            catch (CryptographicException error)
            {
                TokenDecryptFailed(logger, provider, error);
            }
        }

        return DeploymentToken(provider, config.CdnWebhookUrl);
    }

    private string? DeploymentToken(string provider, string? webhookUrl = null)
    {
        if (provider == "webhook")
        {
            var configuredUrl = TurboSettingsStore.NormalizeWebhookEndpoint(configuration["TurboCache:Webhook:Url"]);
            var targetUrl = TurboSettingsStore.NormalizeWebhookEndpoint(webhookUrl);
            if (configuredUrl is null || targetUrl is null || !string.Equals(configuredUrl, targetUrl, StringComparison.Ordinal))
            {
                return null;
            }
        }

        var raw = provider switch
        {
            "cloudflare" => configuration["TurboCache:Cloudflare:ApiToken"],
            "bunny" => configuration["TurboCache:Bunny:ApiKey"] ?? configuration["TurboCache:Bunny:ApiToken"],
            "fastly" => configuration["TurboCache:Fastly:ApiToken"],
            "webhook" => configuration["TurboCache:Webhook:ApiToken"],
            _ => null,
        };
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private (string[] Paths, string[] Urls) NormalizeTargets(string[] rawTargets)
    {
        if (rawTargets.Length == 0)
            return ([], []);

        var hasSiteBase = Uri.TryCreate(site.Current.Url, UriKind.Absolute, out var siteBase);
        var pathList = new List<string>(rawTargets.Length);
        var urlList = new List<string>(rawTargets.Length);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenUrls = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in rawTargets)
        {
            if (TurboPathRules.IsSitePath(raw))
            {
                if (seenPaths.Add(raw))
                    pathList.Add(raw);
                if (hasSiteBase && siteBase is not null && Uri.TryCreate(siteBase, raw, out var resolved) && seenUrls.Add(resolved.AbsoluteUri))
                    urlList.Add(resolved.AbsoluteUri);
            }
            else if (Uri.TryCreate(raw, UriKind.Absolute, out var abs)
                && (abs.Scheme == Uri.UriSchemeHttps || (abs.Scheme == Uri.UriSchemeHttp && abs.IsLoopback))
                && abs.UserInfo.Length == 0)
            {
                if (seenPaths.Add(abs.PathAndQuery))
                    pathList.Add(abs.PathAndQuery);
                if (seenUrls.Add(abs.AbsoluteUri))
                    urlList.Add(abs.AbsoluteUri);
            }
        }

        return ([.. pathList], [.. urlList]);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "CDN 服务商 {Provider} 边缘缓存清理请求失败。")]
    private static partial void PurgeFailed(ILogger logger, string provider, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "解密 CDN 服务商 {Provider} 的已保存凭据失败，将回退到部署配置。")]
    private static partial void TokenDecryptFailed(ILogger logger, string provider, Exception error);

    private string L(string key, params object[] args)
    {
        if (_localizer is not null)
        {
            return args.Length == 0 ? _localizer[key].Value : _localizer[key, args].Value;
        }

        return args.Length == 0 ? key : string.Format(System.Globalization.CultureInfo.InvariantCulture, key, args);
    }
}
