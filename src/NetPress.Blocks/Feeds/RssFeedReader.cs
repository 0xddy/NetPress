using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using NetPress.Caching;
using NetPress.Kernel.Networking;

namespace NetPress.Blocks;

/// <summary>远端订阅的中性数据；缓存只保存不可变文本和地址，不保存页面 HTML。</summary>
internal sealed record RssFeedItem(string Title, string Link, string Author, string Description, DateTimeOffset? Published);

/// <summary>有界的订阅快照；错误不写入成功缓存。</summary>
internal sealed record RssFeed(IReadOnlyList<RssFeedItem> Items);

/// <summary>订阅读取的稳定错误，不向访客暴露网络异常或服务器内部地址。</summary>
internal sealed class RssFeedException(string message, Exception? inner = null, HttpStatusCode? status = null) : Exception(message, inner)
{
    /// <summary>HTTP 响应状态。连接失败时不包含外部消息或内部地址。</summary>
    internal HttpStatusCode? Status { get; } = status;
}

/// <summary>按站点缓存 RSS/Atom；公开地址检查绑定实际连接，并限制重定向、时长、解压后大小和 XML 深度。</summary>
internal sealed class RssFeedReader : IDisposable
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    internal static readonly TimeSpan CacheDuration = TimeSpan.FromHours(12);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);
    private readonly IObjectCache _cache;
    private readonly HttpClient _http;

    public RssFeedReader(IObjectCache cache) : this(cache, new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        ConnectCallback = DownloadConnection.ConnectPublicAsync,
        MaxResponseHeadersLength = 32,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = Timeout.InfiniteTimeSpan })
    {
    }

    internal RssFeedReader(IObjectCache cache, HttpClient http)
    {
        _cache = cache;
        _http = http;
    }

    /// <summary>读取相同地址时复用站点对象缓存；失败和调用方取消不会变成成功快照。</summary>
    internal ValueTask<RssFeed> ReadAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryAddress(url, out var address))
            throw new RssFeedException("address");
        var key = "rss:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)));
        return _cache.GetOrCreateAsync(key, token => FetchAsync(address, token), [], CacheDuration, cancellationToken);
    }

    private async ValueTask<RssFeed> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FetchTimeout);
        try
        {
            var current = address;
            var discovered = false;
            var redirects = 0;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                if (!visited.Add(current.AbsoluteUri))
                    throw new RssFeedException("redirect");
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd("NetPress-Feed/1.0");
                request.Headers.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml, text/xml, text/html;q=0.5");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (++redirects > 5 || response.Headers.Location is not { } location ||
                        !Uri.TryCreate(current, location, out var next) || !TryAddress(next.AbsoluteUri, out var safe))
                    {
                        throw new RssFeedException("redirect");
                    }
                    current = safe;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new RssFeedException("fetch", status: response.StatusCode);
                if (response.Content.Headers.ContentLength > MaxBytes)
                    throw new RssFeedException("size");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var body = new MemoryStream();
                var buffer = new byte[16384];
                int count;
                while ((count = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    if (body.Length + count > MaxBytes)
                        throw new RssFeedException("size");
                    body.Write(buffer, 0, count);
                }
                var bytes = body.ToArray();
                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (mediaType is "text/html" or "application/xhtml+xml")
                {
                    if (discovered)
                        throw new RssFeedException("format");
                    using var html = new HtmlParser().ParseDocument(DecodeHtml(bytes, response.Content.Headers.ContentType?.CharSet));
                    Uri basis = current;
                    if (html.QuerySelector("base[href]")?.GetAttribute("href") is { } baseHref && Uri.TryCreate(current, baseHref, out var htmlBase))
                        basis = htmlBase;
                    var href = html.QuerySelectorAll("link[href]").FirstOrDefault(element =>
                        (element.GetAttribute("rel") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("alternate", StringComparer.OrdinalIgnoreCase) &&
                        element.GetAttribute("type") is "application/rss+xml" or "application/atom+xml")?.GetAttribute("href");
                    if (href is null || !Uri.TryCreate(basis, href, out var feedAddress) || !TryAddress(feedAddress.AbsoluteUri, out var feedSafe))
                        throw new RssFeedException("format");
                    discovered = true;
                    current = feedSafe;
                    continue;
                }
                return Parse(bytes, current, response.Content.Headers.ContentType?.CharSet);
            }
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RssFeedException("timeout", error);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or XmlException or InvalidOperationException or ArgumentException)
        {
            throw new RssFeedException("fetch", error);
        }
    }

    /// <summary>解析 RSS 2、RSS 1/RDF 和 Atom；外部实体、DTD 与过深文档在构树前拒绝。</summary>
    internal static RssFeed Parse(byte[] bytes, Uri address, string? charset = null)
    {
        if (bytes.Length > MaxBytes)
            throw new RssFeedException("size");
        Encoding? encoding = null;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            { encoding = Encoding.GetEncoding(charset.Trim('"')); }
            catch (ArgumentException) { /* 未知 HTTP 字符集时仍允许 XML 自带声明。 */ }
        }
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes, IgnoreComments = true, CloseInput = true };
        using (var bounded = Reader())
        {
            var nodes = 0;
            while (bounded.Read())
            {
                if (bounded.Depth > 64 || ++nodes > 32768)
                    throw new RssFeedException("depth");
            }
        }
        using var reader = Reader();
        var document = XDocument.Load(reader);
        var root = document.Root ?? throw new RssFeedException("format");
        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace rss1 = "http://purl.org/rss/1.0/";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var isAtom = root.Name == atom + "feed";
        IEnumerable<XElement> entries;
        if (isAtom)
            entries = root.Elements(atom + "entry");
        else if (root.Name == "rss" && root.Element("channel") is { } channel)
            entries = channel.Elements("item");
        else if (root.Name == XName.Get("RDF", "http://www.w3.org/1999/02/22-rdf-syntax-ns#"))
            entries = root.Elements(rss1 + "item");
        else
            throw new RssFeedException("format");
        var items = new List<RssFeedItem>();
        // 先只排元数据，最多对展示快照的一百项解析 HTML，避免大量空 item 反复创建 HTML 文档。
        foreach (var item in entries.OrderByDescending(Published).Take(100))
        {
            var ns = isAtom ? atom : item.Name.Namespace;
            var title = Text(item.Element(ns + "title"));
            var description = isAtom ? Text(item.Element(atom + "summary") ?? item.Element(atom + "content")) : (item.Element(content + "encoded") ?? item.Element(ns + "description"))?.Value ?? "";
            var author = isAtom ? (item.Element(atom + "author") ?? root.Element(atom + "author"))?.Element(atom + "name")?.Value ?? "" : (item.Element(dc + "creator") ?? item.Element(ns + "author"))?.Value ?? "";
            var link = isAtom ? item.Elements(atom + "link").FirstOrDefault(element => element.Attribute("rel")?.Value is null or "alternate") : item.Element(ns + "link");
            var linkValue = isAtom ? link?.Attribute("href")?.Value : link?.Value;
            if (string.IsNullOrWhiteSpace(linkValue) && !isAtom && item.Element(ns + "guid") is { } guid && guid.Attribute("isPermaLink")?.Value != "false")
                linkValue = guid.Value;
            var resolved = "";
            if (!string.IsNullOrWhiteSpace(linkValue) && Uri.TryCreate(BaseAddress(link ?? item, address), linkValue.Trim(), out var target) && TryAddress(target.AbsoluteUri, out _))
                resolved = target.AbsoluteUri;
            items.Add(new RssFeedItem(PlainText(title), resolved, PlainText(author), description, Published(item)));
        }
        return new RssFeed(items.AsReadOnly());

        XmlReader Reader() => encoding is null ? XmlReader.Create(new MemoryStream(bytes, writable: false), settings, address.AbsoluteUri)
            : XmlReader.Create(new StreamReader(new MemoryStream(bytes, writable: false), encoding, detectEncodingFromByteOrderMarks: true), settings, address.AbsoluteUri);

        DateTimeOffset? Published(XElement item)
        {
            var date = isAtom ? (item.Element(atom + "published") ?? item.Element(atom + "updated"))?.Value : (item.Element(item.Name.Namespace + "pubDate") ?? item.Element(dc + "date"))?.Value;
            return PublishedDate(date);
        }
    }

    /// <summary>RSS 的 RFC 822 北美时区缩写具有固定偏移，不依赖宿主或站点的时区解释。</summary>
    internal static DateTimeOffset? PublishedDate(string? value)
    {
        if (value is null)
            return null;
        var date = value.Trim();
        var space = date.LastIndexOfAny([' ', '\t', '\r', '\n']);
        if (space > 0)
        {
            var offset = date[(space + 1)..].ToUpperInvariant() switch
            {
                "UT" or "GMT" => "+0000",
                "EST" => "-0500",
                "EDT" => "-0400",
                "CST" => "-0600",
                "CDT" => "-0500",
                "MST" => "-0700",
                "MDT" => "-0600",
                "PST" => "-0800",
                "PDT" => "-0700",
                _ => null,
            };
            if (offset is not null)
                date = date[..(space + 1)] + offset;
        }
        return DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    internal static bool TryAddress(string? value, out Uri address)
    {
        address = null!;
        if (value is not { Length: > 0 and <= 4096 } || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Host.Length == 0)
        {
            return false;
        }
        address = new UriBuilder(uri) { Fragment = "" }.Uri;
        return true;
    }

    internal static string PlainText(string value)
    {
        using var html = new HtmlParser().ParseDocument(WebUtility.HtmlDecode(value));
        foreach (var node in html.QuerySelectorAll("script,style,template"))
            node.Remove();
        return (html.Body?.TextContent ?? "").Trim();
    }

    private static string Text(XElement? element) => element?.Attribute("type")?.Value == "xhtml" ? string.Concat(element.Nodes().Select(node => node.ToString())) : element?.Value ?? "";

    private static Uri BaseAddress(XElement element, Uri address)
    {
        foreach (var parent in element.AncestorsAndSelf().Reverse())
        {
            if (parent.Attribute(XNamespace.Xml + "base")?.Value is { } value && Uri.TryCreate(address, value, out var basis))
                address = basis;
        }
        return address;
    }

    private static string DecodeHtml(byte[] bytes, string? charset)
    {
        if (charset is not null)
        {
            try
            { return Encoding.GetEncoding(charset.Trim('"')).GetString(bytes); }
            catch (ArgumentException) { /* 未知字符集按 UTF-8 处理。 */ }
        }
        return Encoding.UTF8.GetString(bytes);
    }

    public void Dispose() => _http.Dispose();
}
