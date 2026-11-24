using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace NetPress.Plugins.Redirection;

/// <summary>外部透传仅获取公共 HTTP(S) 文档；DNS 校验与实际连接绑定，不携带当前用户 Cookie 或认证信息。</summary>
internal sealed class RemotePassThrough : IDisposable
{
    private readonly HttpClient _client;
    private readonly TimeProvider _clock;
    private const int MaxBytes = 2 * 1024 * 1024;

    public RemotePassThrough(TimeProvider clock)
    {
        _clock = clock;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            MaxResponseHeadersLength = 32,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectAsync,
        };
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("NetPress-Redirection/1.0");
    }

    public async Task ExecuteAsync(HttpContext http, Uri target)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20), _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, budget.Token);
        try
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            for (var hop = 0; hop < 8; hop++)
            {
                if (target.Scheme is not ("http" or "https") || target.UserInfo.Length > 0 || target.Port is not (80 or 443) || !visited.Add(target.AbsoluteUri))
                {
                    http.Response.StatusCode = StatusCodes.Status502BadGateway;
                    return;
                }
                using var request = new HttpRequestMessage(HttpMethods.IsHead(http.Request.Method) ? HttpMethod.Head : HttpMethod.Get, target);
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    var nextTarget = location.IsAbsoluteUri ? location : new Uri(target, location);
                    if (target.Scheme == Uri.UriSchemeHttps && nextTarget.Scheme == Uri.UriSchemeHttp)
                    {
                        http.Response.StatusCode = StatusCodes.Status502BadGateway;
                        return;
                    }
                    target = nextTarget;
                    continue;
                }
                if (response.Content.Headers.ContentLength > MaxBytes)
                    throw new HttpRequestException("Remote response is too large.");
                await using var body = await response.Content.ReadAsStreamAsync(linked.Token);
                using var buffer = new MemoryStream();
                var bytes = new byte[16384];
                int read;
                while ((read = await body.ReadAsync(bytes, linked.Token)) > 0)
                {
                    if (buffer.Length + read > MaxBytes)
                        throw new HttpRequestException("Remote response is too large.");
                    await buffer.WriteAsync(bytes.AsMemory(0, read), linked.Token);
                }
                http.Response.StatusCode = (int)response.StatusCode;
                var mediaType = response.Content.Headers.ContentType?.MediaType;
                http.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                if (IsActiveMarkupType(mediaType))
                    http.Response.Headers["Content-Security-Policy"] = "sandbox";
                if (!HttpMethods.IsHead(http.Request.Method))
                {
                    http.Response.ContentLength = buffer.Length;
                    buffer.Position = 0;
                    // 远端文档已完整取得；客户端写出只受原请求取消控制，不能在头部发出后改写超时状态。
                    await buffer.CopyToAsync(http.Response.Body, http.RequestAborted);
                }
                return;
            }
            http.Response.StatusCode = StatusCodes.Status508LoopDetected;
        }
        catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
        {
            http.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
        }
        catch (HttpRequestException)
        {
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
        }
    }

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (addresses.Length == 0 || addresses.Any(static address => !IsPublic(address)))
            throw new HttpRequestException("Remote pass-through requires a public address.");
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                if (ct.IsCancellationRequested)
                    throw;
            }
        }
        throw new HttpRequestException("Could not connect to the remote host.");
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return false;
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 16)
            return (bytes[0] & 0xe0) == 0x20 && !IpRanges.Contains("2001:db8::/32", address) && !IpRanges.Contains("2001::/32", address) && !IpRanges.Contains("2002::/16", address);
        return !BlockedV4.Any(range => IpRanges.Contains(range, address));
    }

    private static readonly string[] BlockedV4 = ["0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4"];

    private static bool IsActiveMarkupType(string? mediaType) =>
        string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "image/svg+xml", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "application/xml", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "text/xml", StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _client.Dispose();
}
