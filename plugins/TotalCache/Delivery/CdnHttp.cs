using System.Net;

namespace NetPress.Plugins.TotalCache;

/// <summary>供应商控制面和发布作业共用的无状态 HTTP 传输。</summary>
internal sealed class CdnHttp : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 8,
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    internal Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => SendAsync(request, null, token);

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpStatusCode? allowedStatus, CancellationToken token)
    {
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.IsSuccessStatusCode || response.StatusCode == allowedStatus)
            return response;

        response.Dispose();
        throw new HttpRequestException("CDN 提供方返回了非成功状态。", null, response.StatusCode);
    }

    public void Dispose() => _http.Dispose();
}
