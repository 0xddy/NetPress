using System.Net;
using System.Net.Http.Headers;
using System.Xml;
using System.Xml.Linq;

namespace NetPress.Plugins.TotalCache;

/// <summary>使用独立的匿名 HTTP 客户端读取站点地图与页面。</summary>
internal sealed class SitemapPreloadHttp : IDisposable
{
    private const int MaximumBodyBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ActivityHeadersPropagator = null,
        Credentials = null,
        UseCookies = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public async Task<XDocument> ReadSitemapAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(RequestTimeout);
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, budget.Token);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("站点地图请求未返回 200。", null, response.StatusCode);
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, "application/xml", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "text/xml", StringComparison.OrdinalIgnoreCase)
            && mediaType?.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) != true)
        {
            throw new InvalidDataException("预热站点地图响应的媒体类型不是 XML。");
        }

        await response.Content.LoadIntoBufferAsync(MaximumBodyBytes, budget.Token);
        await using var body = await response.Content.ReadAsStreamAsync(budget.Token);
        using var reader = XmlReader.Create(body, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumBodyBytes,
        });
        return await XDocument.LoadAsync(reader, LoadOptions.None, budget.Token);
    }

    public async Task<bool> WarmAsync(Uri uri, TimeProvider time, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(RequestTimeout);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            if ((int)response.StatusCode >= 500)
                throw new HttpRequestException("预热页面返回服务器错误。", null, response.StatusCode);
            // 跳过重定向、空响应及 404 等非 200 响应。
            if (response.StatusCode != HttpStatusCode.OK)
                return false;

            await response.Content.LoadIntoBufferAsync(MaximumBodyBytes, budget.Token);
            if (!response.Headers.TryGetValues("Cache-Status", out var statuses))
                return false;

            var parameters = CacheStatusParts(statuses).ToArray();
            ThrowIfCacheUnavailable(parameters);
            if (parameters.Any(static parts => parts.Contains("hit", StringComparer.Ordinal)))
                return true;
            if (!parameters.Any(static parts => parts.Contains("fwd=uri-miss", StringComparer.Ordinal)))
                return false;
            if (attempt < 2)
                await Task.Delay(TimeSpan.FromMilliseconds(100), time, budget.Token);
        }

        return false;
    }

    public async Task RegenerateAsync(Uri uri, TimeProvider time, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(RequestTimeout);
        if (await ProbePageAsync(uri, false, budget.Token) != PageProbe.Stale
            || await ProbePageAsync(uri, true, budget.Token) == PageProbe.Skipped)
        {
            return;
        }

        // 响应正文完成时，宿主可能正在提交缓存。确认队列完成前可见到新版命中。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), time, budget.Token);
            if (await ProbePageAsync(uri, false, budget.Token) is PageProbe.Fresh or PageProbe.Skipped)
            {
                return;
            }
        }

        throw new IOException("强制再生后未能确认新版页面缓存的命中。");
    }

    private async Task<PageProbe> ProbePageAsync(Uri uri, bool refresh, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (refresh)
        {
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)response.StatusCode >= 500)
        {
            throw new HttpRequestException("页面再生返回服务器错误。", null, response.StatusCode);
        }
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return PageProbe.Skipped;
        }

        await response.Content.LoadIntoBufferAsync(MaximumBodyBytes, token);
        var parameters = response.Headers.TryGetValues("Cache-Status", out var statuses)
            ? CacheStatusParts(statuses).ToArray() : [];
        ThrowIfCacheUnavailable(parameters);
        if (parameters.Any(IsEditorialHit))
        {
            return PageProbe.Stale;
        }
        if (parameters.Any(static parts => parts.Contains("hit", StringComparer.Ordinal)))
        {
            return PageProbe.Fresh;
        }

        return parameters.Any(static parts => parts.Contains("fwd=uri-miss", StringComparer.Ordinal)) ? PageProbe.Miss : PageProbe.Skipped;
    }

    public static bool IsEditorialStale(IEnumerable<string?> statuses) => CacheStatusParts(statuses).Any(IsEditorialHit);

    private static IEnumerable<string[]> CacheStatusParts(IEnumerable<string?> statuses) => statuses.OfType<string>()
        .SelectMany(static value => value.Split(','))
        .Select(static value => value.Split(';', StringSplitOptions.TrimEntries))
        .Where(static parts => parts[0] == "NetPress");

    private static bool IsEditorialHit(string[] parts) => parts.Contains("hit", StringComparer.Ordinal)
        && parts.Contains("detail=editorial-stale", StringComparer.Ordinal);

    private static void ThrowIfCacheUnavailable(string[][] parameters)
    {
        if (parameters.Any(static parts => parts.Contains("fwd=bypass", StringComparer.Ordinal)
            && parts.Contains("detail=store-unavailable", StringComparer.Ordinal)))
        {
            throw new IOException("页面缓存存储暂不可用。");
        }
    }

    private enum PageProbe
    {
        Skipped,
        Miss,
        Stale,
        Fresh,
    }

    public void Dispose() => _http.Dispose();
}
