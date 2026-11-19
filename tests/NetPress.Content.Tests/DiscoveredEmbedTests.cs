using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>在同一站点验证 oEmbed 发现、预览鉴权、保存后重开和访客输出。</summary>
public sealed class DiscoveredEmbedTests
{
    private const string SourceHost = "oembed-source.w148.test";
    private const string EndpointHost = "oembed-endpoint.w148.test";
    private const string DeliveryHost = "oembed-delivery.w148.test";
    private const string Source = "https://" + SourceHost;
    private const string Endpoint = "https://" + EndpointHost;
    private const string RichSource = Source + "/rich?entry=a%2Fb&view=full";
    private const string Player = "https://oembed-player.w148.test";
    private const string RichPlayer = Player + "/card?card=7&mode=compact";
    private const string Photo = "https://oembed-media.w148.test/photo.png";
    private const string LinkTitle = "Read <b>the source</b> & enjoy";
    private const string RejectedMarkup = "iframe[srcdoc], [onload], [onerror], [data-provider], img[src*='tracking'], script[src*='oembed-']";

    [Fact]
    public async Task 站外oEmbed按授权发现并在保存重开与公开访问时安全重建()
    {
        var ct = TestContext.Current.CancellationToken;
        using var transport = new DiscoveryTransport();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], configure: null, theme: null, themesPath: null, install: true, ct,
            hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
                shell.Replace(ServiceDescriptor.Singleton(services => new DiscoveredEmbedResolver(services.GetRequiredService<IObjectCache>(), new HttpClient(transport, disposeHandler: false)))))));
        var users = await TestUsers.CreateAsync(site, ct);
        var parser = new HtmlParser();

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ResolveAsync(RichSource, null)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ResolveAsync(RichSource, users.Subscriber)).StatusCode);
        Assert.Empty(transport.Requests);

        var rich = await ResolveSuccessAsync(RichSource, users.Contributor);
        Assert.Equal("Editorial card", rich.GetProperty("title").GetString());
        using (var document = parser.ParseDocument(rich.GetProperty("html").GetString()!))
        {
            VerifyRich(document);
        }
        VerifyPlayback(rich, RichSource, "rich", 480, 320);
        AssertRequests(0, (SourceHost, "/rich"), (SourceHost, "/story-rich"), (EndpointHost, "/api/rich"), (DeliveryHost, "/api/rich"));
        foreach (var request in transport.Requests.Skip(2))
        {
            VerifyEndpointQuery(request, RichSource, "json");
        }

        var before = transport.Requests.Count;
        var video = await ResolveSuccessAsync(Source + "/video", users.Author);
        using (var document = parser.ParseDocument(video.GetProperty("html").GetString()!))
        {
            VerifyFrame(document, Player + "/video", "XML video", "640", "360");
        }
        VerifyPlayback(video, Source + "/video", "video", 640, 360);
        AssertRequests(before, (SourceHost, "/video"), (EndpointHost, "/api/video"), (EndpointHost, "/api/video"));
        VerifyEndpointQuery(transport.Requests[before + 1], Source + "/video", "json");
        VerifyEndpointQuery(transport.Requests[before + 2], Source + "/video", "xml");

        var photo = await ResolveSuccessAsync(Source + "/photo", users.Author);
        using (var document = parser.ParseDocument(photo.GetProperty("html").GetString()!))
        {
            VerifyPhoto(document);
        }
        var link = await ResolveSuccessAsync(Source + "/link", users.Author);
        using (var document = parser.ParseDocument(link.GetProperty("html").GetString()!))
        {
            VerifyLink(document);
        }

        // 每个拒绝项都核对实际经过的请求，避免网络、解析或路由的其他失败掩盖待测行为。
        (string Path, string[] EndpointPaths)[] rejected =
        [
            ("/source-private-redirect", []),
            ("/endpoint-private", []),
            ("/endpoint-private-redirect", ["/api/endpoint-private-redirect"]),
            ("/body-only", []),
            ("/header-only", []),
            ("/relative-endpoint", []),
            ("/late-head", []),
            ("/endpoint-404", ["/api/endpoint-404"]),
            ("/header-limit", ["/api/header-limit"]),
            ("/stream-limit", ["/api/stream-limit"]),
            ("/dtd", ["/api/dtd", "/api/dtd"]),
            ("/malformed", ["/api/malformed"]),
            ("/unsafe-src", ["/api/unsafe-src"]),
            ("/private-src", ["/api/private-src"]),
            ("/script-only", ["/api/script-only"]),
        ];
        foreach (var (path, endpointPaths) in rejected)
        {
            before = transport.Requests.Count;
            var failure = await ResolveAsync(Source + path, users.Author);
            Assert.True(failure.StatusCode == StatusCodes.Status422UnprocessableEntity, $"{path}: {failure.StatusCode} {failure.Body}");
            AssertRequests(before, [(SourceHost, path), .. endpointPaths.Select(static path => (EndpointHost, path))]);
        }

        before = transport.Requests.Count;
        foreach (var address in new[] { "http://127.0.0.1/embed", "http://[::ffff:192.168.0.1]/embed", "http://office.local/embed" })
        {
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ResolveAsync(address, users.Author)).StatusCode);
        }
        AssertRequests(before);

        before = transport.Requests.Count;
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ResolveAsync(Source + "/recover", users.Author)).StatusCode);
        Assert.Equal("Recovered", (await ResolveSuccessAsync(Source + "/recover", users.Author)).GetProperty("title").GetString());
        AssertRequests(before, (SourceHost, "/recover"), (EndpointHost, "/api/recover"), (SourceHost, "/recover"), (EndpointHost, "/api/recover"));

        var blocks = new[] { RichSource, Source + "/video", Source + "/photo", Source + "/link", Source + "/unsafe-src" }.Select(url => new
        {
            type = "core/embed",
            attrs = new { url, provider = "oembed", allowResponsive = url != RichSource, html = "<iframe src='https://stored-markup.w148.test/forged'></iframe>" },
        }).ToArray();
        var published = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new
        {
            title = "公开 oEmbed 场景",
            slug = "discovered-embed-scene",
            status = "published",
            body = new { v = 1, blocks },
        }, users.Author, cancellationToken: ct);
        Assert.Equal(StatusCodes.Status201Created, published.StatusCode);

        // 上游在重开与访客访问前下线。成功资料应复用，失败地址继续尝试并输出原链接。
        transport.Offline = true;
        before = transport.Requests.Count;
        var reopened = await ApiClient.GetAsync(site, published.Headers.Location.ToString(), users.Author, cancellationToken: ct);
        Assert.Equal(StatusCodes.Status200OK, reopened.StatusCode);
        var tree = ApiClient.Json(reopened).GetProperty("body");
        Assert.Equal(blocks.Select(static block => block.attrs.url), tree.GetProperty("blocks").EnumerateArray().Select(static block => block.GetProperty("attrs").GetProperty("url").GetString()));
        var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { tree }, users.Author, cancellationToken: ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        VerifyRendered(ApiClient.Json(preview).GetProperty("html").GetString()!);
        var visitor = await site.SendAsync("/discovered-embed-scene", ct);
        Assert.Equal(StatusCodes.Status200OK, visitor.StatusCode);
        VerifyRendered(visitor.Body);
        AssertRequests(before, (SourceHost, "/unsafe-src"), (SourceHost, "/unsafe-src"));

        Task<TestResponse> ResolveAsync(string url, ClaimsPrincipal? user) =>
            ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url }, user, cancellationToken: ct);

        async Task<JsonElement> ResolveSuccessAsync(string url, ClaimsPrincipal user)
        {
            var response = await ResolveAsync(url, user);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var result = ApiClient.Json(response);
            Assert.Equal("oembed", result.GetProperty("provider").GetString());
            Assert.Equal(url, result.GetProperty("url").GetString());
            return result;
        }

        void AssertRequests(int start, params (string Host, string Path)[] expected) =>
            Assert.Equal(expected, transport.Requests.Skip(start).Select(static uri => (uri.Host, uri.AbsolutePath)));

        void VerifyRendered(string html)
        {
            using var document = parser.ParseDocument(html);
            var figures = document.QuerySelectorAll("figure.np-embed--oembed");
            Assert.Equal(4, figures.Length);
            Assert.Contains("np-embed--fixed", figures[0].ClassList);
            VerifyRich(figures[0]);
            Assert.Contains("--np-embed-ratio:16/9", figures[1].GetAttribute("style"), StringComparison.Ordinal);
            VerifyFrame(figures[1], Player + "/video", "XML video", "640", "360");
            VerifyPhoto(figures[2]);
            VerifyLink(figures[3]);
            var fallback = Assert.Single(document.QuerySelectorAll($"a[href='{Source}/unsafe-src']"));
            Assert.Equal(Source + "/unsafe-src", fallback.TextContent);
            Assert.Equal("noopener noreferrer", fallback.GetAttribute("rel"));
            Assert.Equal(2, document.QuerySelectorAll("iframe").Length);
            Assert.Empty(document.QuerySelectorAll(RejectedMarkup));
            Assert.DoesNotContain("stored-markup.w148.test", html, StringComparison.Ordinal);
        }
    }

    private static void VerifyEndpointQuery(Uri request, string url, string format)
    {
        var query = QueryHelpers.ParseQuery(request.Query);
        Assert.Equal(6, query.Count);
        Assert.Equal(url, Assert.Single(query["url"]));
        Assert.Equal("500", Assert.Single(query["maxwidth"]));
        Assert.Equal("750", Assert.Single(query["maxheight"]));
        Assert.Equal("1", Assert.Single(query["dnt"]));
        Assert.Equal(format, Assert.Single(query["format"]));
        Assert.Equal("keep", Assert.Single(query["token"]));
    }

    private static void VerifyPlayback(JsonElement result, string url, string kind, int width, int height)
    {
        var playback = result.GetProperty("playback");
        Assert.Equal(url, playback.GetProperty("url").GetString());
        Assert.Equal(kind, playback.GetProperty("kind").GetString());
        Assert.Equal(width, playback.GetProperty("width").GetInt32());
        Assert.Equal(height, playback.GetProperty("height").GetInt32());
    }

    private static void VerifyRich(IParentNode markup)
    {
        var frame = VerifyFrame(markup, RichPlayer, "Safe & title", "480", "320");
        var quote = Assert.Single(markup.QuerySelectorAll("blockquote.wp-embedded-content"));
        Assert.Equal(frame.GetAttribute("data-secret"), quote.GetAttribute("data-secret"));
        Assert.Equal("true", frame.GetAttribute("data-np-embed-fallback"));
        var link = Assert.Single(quote.QuerySelectorAll("a"));
        Assert.Equal(RichSource, link.GetAttribute("href"));
        Assert.Equal("Editorial & notes", link.TextContent);
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
        Assert.Empty(quote.QuerySelectorAll("strong"));
        Assert.Empty(markup.QuerySelectorAll(RejectedMarkup + ", [allowfullscreen]"));
    }

    private static IElement VerifyFrame(IParentNode markup, string player, string title, string width, string height)
    {
        var frame = Assert.Single(markup.QuerySelectorAll("iframe.wp-embedded-content"));
        var secret = frame.GetAttribute("data-secret");
        Assert.Matches("^[0-9a-f]{10}$", secret);
        Assert.Equal(player + "#?secret=" + secret, frame.GetAttribute("src"));
        Assert.Equal(title, frame.GetAttribute("title"));
        Assert.Equal(width, frame.GetAttribute("width"));
        Assert.Equal(height, frame.GetAttribute("height"));
        Assert.Equal("allow-scripts", frame.GetAttribute("sandbox"));
        Assert.Equal("lazy", frame.GetAttribute("loading"));
        Assert.Equal("no-referrer", frame.GetAttribute("referrerpolicy"));
        return frame;
    }

    private static void VerifyPhoto(IParentNode markup)
    {
        var link = Assert.Single(markup.QuerySelectorAll("a"));
        Assert.Equal(Source + "/photo", link.GetAttribute("href"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
        var image = Assert.Single(link.QuerySelectorAll("img"));
        Assert.Equal(Photo, image.GetAttribute("src"));
        Assert.Equal("Photo & portrait", image.GetAttribute("alt"));
        Assert.Equal("360", image.GetAttribute("width"));
        Assert.Equal("240", image.GetAttribute("height"));
        Assert.Equal("lazy", image.GetAttribute("loading"));
        Assert.Equal("no-referrer", image.GetAttribute("referrerpolicy"));
    }

    private static void VerifyLink(IParentNode markup)
    {
        var link = Assert.Single(markup.QuerySelectorAll("a"));
        Assert.Equal(Source + "/link", link.GetAttribute("href"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
        Assert.Equal(LinkTitle, link.TextContent);
        Assert.Empty(link.Children);
    }

    /// <summary>拦截测试专用域名，记录发现页与端点的完整请求，不解析 DNS。</summary>
    private sealed class DiscoveryTransport : HttpMessageHandler
    {
        private const string EndpointQuery = "?token=keep&amp;url=discard&amp;maxwidth=1&amp;maxheight=2&amp;dnt=0&amp;format=discard";
        private static readonly string RichMarkup = $"""
            <blockquote><a href='http://10.0.0.4/private'>Editorial &amp; <strong>notes</strong></a></blockquote>
            <iframe src='{RichPlayer.Replace("&", "&amp;", StringComparison.Ordinal)}#provider' width='480' height='320' title='Safe &amp; title' srcdoc='<script>srcdocAttack()</script>' onload='onloadAttack()' data-provider='remote' allowfullscreen></iframe>
            <img src='https://oembed-media.w148.test/tracking.png' onerror='trackingAttack()'><script src='https://oembed-endpoint.w148.test/remote.js'></script>
            """;

        private bool _recoveryRequested;

        public List<Uri> Requests { get; } = [];

        public bool Offline { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Assert.Equal(HttpMethod.Get, request.Method);
            Requests.Add(uri);
            var response = uri.Host switch
            {
                SourceHost when Offline => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                SourceHost => SourcePage(uri.AbsolutePath),
                EndpointHost when !Offline => ProviderResponse(uri),
                DeliveryHost when !Offline && uri.AbsolutePath == "/api/rich" =>
                    Json(new { type = "rich", title = "Editorial card", width = 123, height = 456, html = RichMarkup }),
                _ => throw new InvalidOperationException($"意外的嵌入请求 {uri}"),
            };
            return Task.FromResult(response);
        }

        private static HttpResponseMessage SourcePage(string path)
        {
            var standard = DiscoveryLink(Endpoint + "/api" + path + EndpointQuery);
            return path switch
            {
                "/rich" => Redirect("/story-rich"),
                "/story-rich" => HtmlPage("<head>" + DiscoveryLink(Endpoint + "/unexpected-xml", "text/xml+oembed")
                    + DiscoveryLink(Endpoint + "/api/rich" + EndpointQuery) + "</head><body>" + new string('x', 160 * 1024)),
                "/source-private-redirect" => Redirect("http://127.0.0.1/embed"),
                "/endpoint-private" => HtmlPage("<head>" + DiscoveryLink("http://10.0.0.5/embed") + "</head>"),
                "/body-only" => HtmlPage("<head></head><body>" + standard + "</body>"),
                "/header-only" => HeaderOnlyPage(),
                "/relative-endpoint" => HtmlPage("<head>" + DiscoveryLink("/api/relative-endpoint") + "</head>"),
                "/late-head" => HtmlPage("<head><!--" + new string('x', 160 * 1024) + "-->" + standard + "</head>"),
                _ => HtmlPage("<head>" + standard + "</head>"),
            };
        }

        private HttpResponseMessage ProviderResponse(Uri uri)
        {
            var format = QueryHelpers.ParseQuery(uri.Query)["format"].ToString();
            return uri.AbsolutePath switch
            {
                "/api/rich" => Redirect("https://" + DeliveryHost + uri.PathAndQuery),
                "/api/video" or "/api/dtd" when format == "json" => new(HttpStatusCode.NotImplemented),
                "/api/video" => Text("""
                    <oembed><type>video</type><title>XML video</title><width>640</width><height>360</height><html><![CDATA[<iframe src="https://oembed-player.w148.test/video"></iframe>]]></html></oembed>
                    """, "text/xml"),
                "/api/dtd" => Text("""
                    <!DOCTYPE oembed [<!ENTITY title "expanded">]><oembed><type>link</type><title>&title;</title></oembed>
                    """, "text/xml"),
                "/api/photo" => Json(new { type = "photo", title = "Photo & portrait", url = Photo, width = 360, height = 240 }),
                "/api/link" => Json(new { type = "link", title = LinkTitle }),
                "/api/endpoint-404" => new(HttpStatusCode.NotFound),
                "/api/endpoint-private-redirect" => Redirect("http://[::ffff:192.168.0.1]/embed"),
                "/api/header-limit" => OversizedHeader(),
                "/api/stream-limit" => OversizedStream(),
                "/api/malformed" => Text("{", "application/json"),
                "/api/unsafe-src" => Json(new { type = "rich", html = "<iframe src='javascript:alert(1)' srcdoc='<iframe src=\"https://oembed-player.w148.test/forged\"></iframe>'></iframe>" }),
                "/api/private-src" => Json(new { type = "video", html = "<iframe src='http://169.254.169.254/latest'></iframe>" }),
                "/api/script-only" => Json(new { type = "rich", html = "<script src='https://oembed-endpoint.w148.test/remote.js'></script>" }),
                "/api/recover" => Recover(),
                _ => throw new InvalidOperationException($"意外的 oEmbed 端点 {uri}"),
            };
        }

        private HttpResponseMessage Recover()
        {
            if (_recoveryRequested)
            {
                return Json(new { type = "link", title = "Recovered" });
            }
            _recoveryRequested = true;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        private static string DiscoveryLink(string href, string type = "application/json+oembed") =>
            $"<link rel='alternate' type='{type}' href='{href}'>";

        private static HttpResponseMessage HeaderOnlyPage()
        {
            var response = HtmlPage("<head></head>");
            response.Headers.TryAddWithoutValidation("Link", $"<{Endpoint}/api/header-only>; rel=alternate; type=application/json+oembed");
            return response;
        }

        private static HttpResponseMessage OversizedHeader()
        {
            var response = Json(new { type = "link", title = "Oversized header" });
            response.Content.Headers.ContentLength = 64 * 1024 + 1;
            return response;
        }

        private static HttpResponseMessage OversizedStream() => new(HttpStatusCode.OK)
        {
            Content = new StreamContent(new NonSeekableStream(Encoding.UTF8.GetBytes("""{"type":"link","title":"Oversized stream"}""" + new string(' ', 64 * 1024)))),
        };

        private static HttpResponseMessage Redirect(string url)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri(url, UriKind.RelativeOrAbsolute);
            return response;
        }

        private static HttpResponseMessage HtmlPage(string html) => Text("<!doctype html><html>" + html + "</html>", "text/html");

        private static HttpResponseMessage Json<T>(T data) => Text(JsonSerializer.Serialize(data), "application/json");

        private static HttpResponseMessage Text(string body, string type) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };

        private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            public override bool CanSeek => false;
        }
    }
}
