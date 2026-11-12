using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using NetPress.Caching;
using NetPress.Kernel.Networking;

namespace NetPress.Blocks;

/// <summary>发现未登记站点的 oEmbed 端点，缓存校验后的媒体资料并重新生成安全标记。</summary>
internal sealed class DiscoveredEmbedResolver : IDisposable
{
    internal const string Provider = "oembed";
    private const int DiscoveryLimit = 150 * 1024;
    private const int ResponseLimit = 64 * 1024;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromDays(1);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(8);
    private readonly IObjectCache _cache;
    private readonly HttpClient _client;

    public DiscoveredEmbedResolver(IObjectCache cache) : this(cache, new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 32,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = DownloadConnection.ConnectPublicAsync,
    })
    { Timeout = Timeout.InfiniteTimeSpan })
    {
    }

    internal DiscoveredEmbedResolver(IObjectCache cache, HttpClient client)
    {
        _cache = cache;
        _client = client;
    }

    internal async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (PublicAddress(url) is not { } source)
            return null;
        var key = "discovered-oembed:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.AbsoluteUri)));
        var result = await _cache.GetOrCreateAsync(key, token => DiscoverAsync(source, token), [], CacheDuration, cancellationToken).ConfigureAwait(false);
        return result is null ? null : Render(result, source, url);
    }

    private async ValueTask<Media?> DiscoverAsync(Uri source, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FetchTimeout);
        try
        {
            var token = timeout.Token;
            var page = await FetchAsync(source, DiscoveryLimit, token, prefixOnly: true).ConfigureAwait(false);
            if (page is not { Status: HttpStatusCode.OK, Bytes.Length: > 0 } || Endpoint(page.Bytes) is not { } provider)
                return null;
            var response = await FetchAsync(RequestAddress(provider, source, "json"), ResponseLimit, token).ConfigureAwait(false);
            var xml = response?.Status == HttpStatusCode.NotImplemented;
            if (xml)
                response = await FetchAsync(RequestAddress(provider, source, "xml"), ResponseLimit, token).ConfigureAwait(false);
            if (response is not { Status: HttpStatusCode.OK, Bytes.Length: > 0 })
                return null;
            var data = xml ? ReadXml(response.Bytes) : ReadJson(response.Bytes);
            return ParseMedia(data, source);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or XmlException)
        {
            return null;
        }
    }

    private async Task<Response?> FetchAsync(Uri address, int limit, CancellationToken cancellationToken, bool prefixOnly = false)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var redirects = 0; redirects <= 5 && seen.Add(address.AbsoluteUri); redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("NetPress-oEmbed/1.0");
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(address, location, out var next) ||
                    PublicAddress(next.AbsoluteUri) is not { } safe)
                {
                    return null;
                }
                address = safe;
                continue;
            }

            if (response.StatusCode != HttpStatusCode.OK)
                return new Response(response.StatusCode, []);
            if (!prefixOnly && response.Content.Headers.ContentLength > limit)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > limit)
                {
                    if (!prefixOnly)
                        return null;
                    output.Write(buffer, 0, limit - (int)output.Length);
                    break;
                }
                output.Write(buffer, 0, count);
                if (prefixOnly && output.Length == limit)
                    break;
            }
            return new Response(response.StatusCode, output.ToArray());
        }
        return null;
    }

    private static Uri? Endpoint(byte[] bytes)
    {
        using var html = new HtmlParser().ParseDocument(Encoding.UTF8.GetString(bytes));
        Uri? xml = null;
        if (html.Head is null)
            return null;
        foreach (var link in html.Head.QuerySelectorAll("link[href][type]"))
        {
            var type = link.GetAttribute("type");
            if (type == "application/json+oembed")
                return PublicAddress(link.GetAttribute("href"));
            if (type is "text/xml+oembed" or "application/xml+oembed")
                xml = PublicAddress(link.GetAttribute("href"));
        }
        return xml;
    }

    private static Uri RequestAddress(Uri endpoint, Uri source, string format)
    {
        var query = QueryHelpers.ParseQuery(endpoint.Query);
        query["url"] = source.AbsoluteUri;
        query["maxwidth"] = "500";
        query["maxheight"] = "750";
        query["dnt"] = "1";
        query["format"] = format;
        return new UriBuilder(endpoint) { Query = QueryString.Create(query).Value }.Uri;
    }

    private static Dictionary<string, string> ReadJson(byte[] bytes)
    {
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in json.RootElement.EnumerateObject())
            {
                if (item.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    data[item.Name] = item.Value.ToString();
            }
        }
        return data;
    }

    private static Dictionary<string, string> ReadXml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = ResponseLimit,
            IgnoreWhitespace = true,
            IgnoreComments = true,
        });
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "oembed" || reader.IsEmptyElement)
            return data;
        reader.ReadStartElement("oembed");
        while (reader.MoveToContent() == XmlNodeType.Element && reader.Depth == 1)
        {
            var name = reader.Name;
            data[name] = reader.ReadElementContentAsString();
        }
        reader.ReadEndElement();
        while (reader.Read())
        {
        }
        return data;
    }

    private static Media? ParseMedia(Dictionary<string, string> data, Uri source)
    {
        var kind = data.GetValueOrDefault("type");
        var title = Text(WebUtility.HtmlDecode(data.GetValueOrDefault("title")));
        var width = Dimension(data.GetValueOrDefault("width"));
        var height = Dimension(data.GetValueOrDefault("height"));
        if (kind == "link")
            return title is null ? null : new Media(kind, title, null, 0, 0);
        if (kind == "photo")
        {
            return PublicAddress(data.GetValueOrDefault("url")) is { } image && width > 0 && height > 0
                ? new Media(kind, title ?? "", image, width, height) : null;
        }
        if (kind is not ("video" or "rich") || data.GetValueOrDefault("html") is not { Length: > 0 } markup)
            return null;
        using var html = new HtmlParser().ParseDocument(markup);
        var frame = html.QuerySelector("iframe[src]");
        if (frame is null || PublicAddress(frame.GetAttribute("src")) is not { } player)
            return null;
        var quote = html.QuerySelector("blockquote");
        return new Media(kind, title ?? Text(frame.GetAttribute("title")) ?? source.IdnHost, player,
            Dimension(frame.GetAttribute("width")) is > 0 and var frameWidth ? frameWidth : width > 0 ? width : 500,
            Dimension(frame.GetAttribute("height")) is > 0 and var frameHeight ? frameHeight : height > 0 ? height : 282)
        {
            FrameTitle = Text(frame.GetAttribute("title")),
            Quote = Text(quote?.TextContent),
            QuoteLink = PublicAddress(quote?.QuerySelector("a[href]")?.GetAttribute("href")),
        };
    }

    private static EmbedResult Render(Media media, Uri source, string url)
    {
        var title = Html.Escape(media.Title);
        var href = Html.Escape(source.AbsoluteUri);
        if (media.Kind == "link")
            return new EmbedResult(Provider, new Html($"<a href=\"{href}\" rel=\"noopener noreferrer\">{title}</a>"), media.Title, url);
        if (media.Kind == "photo")
        {
            return new EmbedResult(Provider, new Html(FormattableString.Invariant(
                $"""<a href="{href}" rel="noopener noreferrer"><img src="{Html.Escape(media.Address!.AbsoluteUri)}" width="{media.Width}" height="{media.Height}" alt="{title}" loading="lazy" referrerpolicy="no-referrer"></a>""")), media.Title, url);
        }

        // WordPress 的播放器从片段中读取恰好十位的握手标记。
        var secret = RandomNumberGenerator.GetHexString(10, lowercase: true);
        var player = new UriBuilder(media.Address!) { Fragment = "?secret=" + secret }.Uri;
        var fallback = media.Quote is null ? "" :
            $"""<blockquote class="wp-embedded-content" data-secret="{secret}"><a href="{Html.Escape((media.QuoteLink ?? source).AbsoluteUri)}" rel="noopener noreferrer">{Html.Escape(media.Quote)}</a></blockquote>""";
        var visibility = media.Quote is null ? "" : """ data-np-embed-fallback="true" style="position:absolute;visibility:hidden" """;
        var frameTitle = Html.Escape(media.FrameTitle ?? media.Title);
        var html = FormattableString.Invariant($"""<iframe class="wp-embedded-content" data-secret="{secret}" src="{Html.Escape(player.AbsoluteUri)}" width="{media.Width}" height="{media.Height}" title="{frameTitle}" sandbox="allow-scripts" loading="lazy" referrerpolicy="no-referrer"{visibility}></iframe>""");
        return new EmbedResult(Provider, new Html(fallback + html), media.Title, url)
        {
            Playback = new EmbedPlayback(url, media.Width, media.Height, media.Kind),
        };
    }

    private static Uri? PublicAddress(string? value) =>
        value is { Length: > 0 and <= 4096 } && !value.Contains('\\', StringComparison.Ordinal) && !value.Any(char.IsControl) &&
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var address) && address.Scheme is "http" or "https" &&
        address.UserInfo.Length == 0 && address.Port is 80 or 443 or 8080 && DownloadConnection.IsPublicHost(address.IdnHost)
            ? address : null;

    private static string? Text(string? value) => value?.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, 512)] : null;

    private static int Dimension(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var dimension) && dimension is > 0 and <= 4096 ? dimension : 0;

    public void Dispose() => _client.Dispose();

    private sealed record Response(HttpStatusCode Status, byte[] Bytes);
    private sealed record Media(string Kind, string Title, Uri? Address, int Width, int Height)
    {
        public string? FrameTitle { get; init; }
        public string? Quote { get; init; }
        public Uri? QuoteLink { get; init; }
    }
}
