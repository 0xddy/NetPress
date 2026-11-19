using System.Data.Common;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个真实站点集中核验有界订阅读取、动态输出及两种迁移；假处理器不证明真实 DNS 防护。</summary>
public sealed class RssBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Feed = """
        <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/"><channel>
        <item><title>Older</title><link>javascript:alert(1)</link><pubDate>2025-12-30T00:00:00Z</pubDate><description>Old</description></item>
        <item><title><![CDATA[<b>Newest &amp; safe</b><script>bad-title</script>]]></title><link>/new#fragment</link><dc:creator><![CDATA[<b>Alice</b><script>bad-author</script>]]></dc:creator><pubDate>Wed, 31 Dec 2025 18:30:00 GMT</pubDate><description><![CDATA[<b>天地玄黄宇宙洪荒日月盈昃辰宿列张</b><script>bad-excerpt</script><img src=x onerror=alert(1)>]]></description></item>
        <item><title>0</title><guid>https://feeds.example.test/fallback</guid><pubDate>invalid</pubDate></item>
        </channel></rss>
        """;

    [Fact]
    public async Task 订阅安全读取缓存与真实预览访客及迁移保留配置()
    {
        var failures = new List<string>();
        var checks = 0;
        async Task Check(string name, Func<Task> action)
        {
            checks++;
            try
            { await action(); }
            catch (Exception error) { failures.Add(name + ": " + error); }
        }
        Task Sync(Action action)
        { action(); return Task.CompletedTask; }
        var clock = new SceneClock();
        using var handler = new FeedHandler();
        using var reader = new RssFeedReader(new MemoryObjectCache(clock), new HttpClient(handler));
        const string origin = "https://feeds.example.test";
        var address = new Uri(origin + "/rss");

        await Check("地址边界", () => Sync(() =>
        {
            foreach (var bad in new string?[] { null, "", "/rss", "file:///a", "ftp://example.test/a", "https://user:pass@example.test/a", "https://example.test/" + new string('x', 4096) })
                Assert.False(RssFeedReader.TryAddress(bad, out _), bad);
            Assert.True(RssFeedReader.TryAddress(origin + "/rss#discard", out var normalized));
            Assert.Equal(address, normalized);
        }));
        await Check("RSS2中性解析和顺序", () => Sync(() =>
        {
            var parsed = RssFeedReader.Parse(Encoding.UTF8.GetBytes(Feed), address);
            Assert.Equal(new[] { "Newest & safe", "Older", "0" }, parsed.Items.Select(static item => item.Title));
            Assert.Equal(origin + "/new#fragment", parsed.Items[0].Link);
            Assert.Equal("Alice", parsed.Items[0].Author);
            Assert.Equal(new DateTimeOffset(2025, 12, 31, 18, 30, 0, TimeSpan.Zero), parsed.Items[0].Published);
            Assert.Equal("", parsed.Items[1].Link);
            Assert.Null(parsed.Items[2].Published);
            Assert.EndsWith("/fallback", parsed.Items[2].Link, StringComparison.Ordinal);
            Assert.Throws<NotSupportedException>(() => ((IList<RssFeedItem>)parsed.Items).Clear());
        }));
        await Check("RFC822命名时区不按站点解释", () => Sync(() =>
        {
            // RSS 2.0 使用 RFC 822：CST 在该语境是北美 -0600，不能按中文站点解释成 +0800。
            // https://www.rssboard.org/rss-specification / https://www.rfc-editor.org/info/rfc822/
            foreach (var (zone, utcHour) in new[] { ("UT", 9), ("GMT", 9), ("EST", 14), ("EDT", 13), ("CST", 15), ("CDT", 14), ("MST", 16), ("MDT", 15), ("PST", 17), ("PDT", 16) })
            {
                var source = Encoding.UTF8.GetBytes("<rss><channel><item><title>Zone</title><pubDate>Fri, 21 Nov 1997 09:55:06 " + zone + "</pubDate></item></channel></rss>");
                var item = Assert.Single(RssFeedReader.Parse(source, address).Items);
                Assert.Equal(new DateTimeOffset(1997, 11, 21, utcHour, 55, 6, TimeSpan.Zero), item.Published?.ToUniversalTime());
            }
        }));
        await Check("Atom的base和作者继承", () => Sync(() =>
        {
            var atom = RssFeedReader.Parse(Encoding.UTF8.GetBytes("""
                <feed xmlns="http://www.w3.org/2005/Atom" xml:base="https://atom.example.test/root/"><author><name>Feed author</name></author><entry xml:base="child/"><title type="xhtml"><div xmlns="http://www.w3.org/1999/xhtml"><b>Atom title</b></div></title><link rel="self" href="self"/><link rel="alternate" href="entry"/><updated>2026-01-02T00:00:00Z</updated><summary>Summary</summary></entry></feed>
                """), address);
            var item = Assert.Single(atom.Items);
            Assert.Equal("https://atom.example.test/root/child/entry", item.Link);
            Assert.Equal("Atom title", item.Title);
            Assert.Equal("Feed author", item.Author);
            Assert.Equal("Summary", item.Description);
        }));
        await Check("RDF及条目上限", () => Sync(() =>
        {
            var rdf = RssFeedReader.Parse(Encoding.UTF8.GetBytes("""
                <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/"><item><title>RDF</title><link>/rdf</link><dc:creator>Rdf author</dc:creator><dc:date>2026-01-01T00:00:00Z</dc:date></item></rdf:RDF>
                """), address);
            Assert.Equal("Rdf author", Assert.Single(rdf.Items).Author);
            var many = "<rss><channel>" + string.Concat(Enumerable.Range(0, 110).Select(index => $"<item><title>{index}</title></item>")) + "</channel></rss>";
            Assert.Equal(100, RssFeedReader.Parse(Encoding.UTF8.GetBytes(many), address).Items.Count);
        }));
        await Check("12小时成功缓存与fragment归一", async () =>
        {
            var before = handler.Count("/rss");
            var first = await reader.ReadAsync(origin + "/rss", Ct);
            Assert.Same(first, await reader.ReadAsync(origin + "/rss#other", Ct));
            clock.Advance(TimeSpan.FromHours(12) - TimeSpan.FromSeconds(1));
            Assert.Same(first, await reader.ReadAsync(origin + "/rss", Ct));
            Assert.Equal(before + 1, handler.Count("/rss"));
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.NotSame(first, await reader.ReadAsync(origin + "/rss", Ct));
            Assert.Equal(before + 2, handler.Count("/rss"));
        });
        await Check("站点缓存隔离", async () =>
        {
            using var otherHandler = new FeedHandler();
            using var other = new RssFeedReader(new MemoryObjectCache(clock), new HttpClient(otherHandler));
            await other.ReadAsync(origin + "/rss", Ct);
            Assert.Equal(1, otherHandler.Count("/rss"));
        });
        await Check("HTTP字符集及BOM优先", async () =>
        {
            Assert.Equal("Café", Assert.Single((await reader.ReadAsync(origin + "/latin", Ct)).Items).Title);
            Assert.Equal("中文", Assert.Single((await reader.ReadAsync(origin + "/bom", Ct)).Items).Title);
        });
        foreach (var path in new[] { "/error", "/dtd", "/deep", "/malformed", "/header-size", "/stream-size", "/redirect6", "/bad-redirect", "/html-loop" })
        {
            await Check("拒绝且失败不缓存 " + path, async () =>
            {
                var before = handler.Count(path);
                for (var attempt = 0; attempt < 2; attempt++)
                    await Assert.ThrowsAsync<RssFeedException>(async () => await reader.ReadAsync(origin + path, Ct));
                Assert.Equal(before + 2, handler.Count(path));
            });
        }
        await Check("五次跳转和单次HTML发现", async () =>
        {
            Assert.Equal(3, (await reader.ReadAsync(origin + "/redirect5", Ct)).Items.Count);
            Assert.Equal(3, (await reader.ReadAsync(origin + "/html", Ct)).Items.Count);
            Assert.Equal(1, handler.Count("/discovered/rss"));
            Assert.All(handler.Requests, static request => Assert.Equal("", request.Fragment));
        });
        await Check("调用取消传播及成功缓存命中取消", async () =>
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pending = reader.ReadAsync(origin + "/cancel", cancel.Token).AsTask();
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.ReadAsync(origin + "/rss", cancel.Token));
        });
        await Check("总超时归一", async () =>
        {
            var error = await Assert.ThrowsAsync<RssFeedException>(async () => await reader.ReadAsync(origin + "/timeout", Ct));
            Assert.Equal("timeout", error.Message);
        });
        await Check("真实连接回调拒绝本机私有地址", async () =>
        {
            // 使用真实默认处理器；这些地址在连接前拒绝，不启动服务或访问外站。没有模拟 DNS 解析或证明重绑定防护。
            using var actual = new RssFeedReader(new MemoryObjectCache(clock));
            foreach (var host in new[] { "127.0.0.1", "10.0.0.1", "[::1]", "[::ffff:127.0.0.1]", "localhost", "test.local" })
                await Assert.ThrowsAsync<RssFeedException>(async () => await actual.ReadAsync("http://" + host + "/", Ct));
        });

        var sql = new SqlCapture();
        await using var factory = new SiteFactory(new SceneProvider(new SqliteDatabaseProvider(), sql));
        factory.Fixture.Clock.SetUtcNow(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        using var siteHandler = new FeedHandler();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RssCachePlugin)], configure: null, theme: null, themesPath: null, install: true, Ct,
            hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
                shell.Replace(ServiceDescriptor.Singleton(services => new RssFeedReader(services.GetRequiredService<IObjectCache>(), new HttpClient(siteHandler)))))));
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var store = site.Services.GetRequiredService<SiteStore>();
        var snapshot = (await store.LoadAsync(Ct))!;
        await store.SaveAsync(snapshot.Name, snapshot.PrimaryUrl, "zh-CN", "Asia/Shanghai", snapshot.Description, Ct);
        site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
        var general = services.GetRequiredService<IGeneralSettings>();
        await general.SaveAsync((await general.GetAsync(Ct)) with { DateFormat = "yyyy-MM-dd" }, Ct);
        var native = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:rss {"feedURL":"https://feeds.example.test/rss","blockLayout":"grid","columns":3,"itemsToShow":2,"displayExcerpt":true,"displayAuthor":true,"displayDate":true,"excerptLength":10,"openInNewTab":true,"rel":"nofollow custom","anchor":"rss-scene","align":"center","className":"author-rss","metadata":{"name":"订阅迁移","future":7},"future":{"keep":true},"style":{"color":{"text":"#123456","background":"#abcdef"},"spacing":{"padding":{"top":"12px"},"margin":{"bottom":"14px"}}}} /-->
            """).Blocks);
        var tree = new BlockTree { Blocks = [native] };
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "订阅场景", Slug = "rss-scene", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId(), Body = tree }, Ct);
        Assert.False(saved.Vetoed, string.Join(";", saved.Messages));
        var original = saved.Content!;
        await Check("注册配置", () => Sync(() =>
        {
            var definition = services.GetRequiredService<IBlockRegistry>().All.Single(static definition => definition.Name == "core/rss");
            Assert.True(definition.Supports.Anchor && definition.Supports.TextColor && definition.Supports.BackgroundColor);
            Assert.Empty(definition.UsesContext);
        }));
        await Check("真实renderer无正文SQL", async () =>
        {
            // 预热站点配置和缓存版本查询后，仅检查 RSS 不查询本地正文。
            await renderer.RenderBlockAsync(native, cancellationToken: Ct);
            sql.Commands.Clear();
            sql.Active = true;
            try
            { await renderer.RenderBlockAsync(native, cancellationToken: Ct); }
            finally { sql.Active = false; }
            Assert.DoesNotContain(sql.Commands, static command => command.Contains("\"contents\"", StringComparison.OrdinalIgnoreCase) || command.Contains("\"content_field_index\"", StringComparison.OrdinalIgnoreCase));
        });
        foreach (var preview in new[] { false, true })
        {
            await Check(preview ? "真实API预览" : "真实访客", async () =>
            {
                string html;
                if (preview)
                {
                    var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = native, context = new { postId = original.Id, postType = "post" } }, users.Author, cancellationToken: Ct);
                    Assert.Equal(200, response.StatusCode);
                    html = ApiClient.Json(response).GetProperty("html").GetString()!;
                }
                else
                {
                    var response = await site.SendAsync("/rss-scene", Ct);
                    Assert.Equal(200, response.StatusCode);
                    html = response.Body;
                }
                using var doc = new HtmlParser().ParseDocument(html);
                var list = doc.QuerySelector("ul#rss-scene")!;
                Assert.NotNull(list);
                foreach (var cls in new[] { "wp-block-rss", "is-grid", "columns-3", "has-excerpts", "has-authors", "has-dates", "author-rss", "aligncenter" })
                    Assert.Contains(cls, list.ClassList);
                Assert.Equal(2, list.QuerySelectorAll("li").Length);
                var link = list.QuerySelector("a")!;
                Assert.Equal("Newest & safe", link.TextContent);
                Assert.Equal("_blank", link.GetAttribute("target"));
                Assert.Equal("nofollow custom", link.GetAttribute("rel"));
                Assert.Single(list.QuerySelectorAll("a"));
                Assert.Equal("2026-01-01", list.QuerySelector("time")!.TextContent);
                Assert.Contains("2026-01-01T02:30:00", list.QuerySelector("time")!.GetAttribute("datetime"), StringComparison.Ordinal);
                Assert.Equal("天地玄黄宇宙洪荒日月 […]", list.QuerySelector(".wp-block-rss__item-excerpt")!.TextContent);
                Assert.Contains("Alice", list.QuerySelector(".wp-block-rss__item-author")!.TextContent, StringComparison.Ordinal);
                Assert.Empty(list.QuerySelectorAll("script, img, b, [onerror]"));
                Assert.DoesNotContain("bad-", list.TextContent, StringComparison.Ordinal);
                foreach (var css in new[] { "color:#123456", "background-color:#abcdef", "padding-top:12px", "margin-bottom:14px" })
                    Assert.Contains(css, list.GetAttribute("style"), StringComparison.Ordinal);
            });
        }
        foreach (var path in new[] { "blank", "/empty", "/error", "homepage" })
        {
            await Check("错误和空订阅 " + path, async () =>
            {
                var url = path switch
                {
                    "blank" => "",
                    "homepage" => services.GetRequiredService<ISiteInfo>().Current.Url,
                    _ => origin + path,
                };
                var before = siteHandler.Requests.Count;
                var block = Rss(new { feedURL = url });
                var output = await renderer.RenderBlockAsync(block, cancellationToken: Ct);
                using var doc = new HtmlParser().ParseDocument(output.Html.Value);
                Assert.NotNull(doc.QuerySelector(".notice-error"));
                Assert.Null(doc.QuerySelector("ul"));
                if (path is "blank" or "homepage")
                    Assert.Equal(before, siteHandler.Requests.Count);
                if (path == "/error")
                    Assert.Contains("503", doc.QuerySelector(".notice-error")!.TextContent, StringComparison.Ordinal);
            });
        }
        await Check("显示配置缺省及边界", async () =>
        {
            foreach (var (amount, expected) in new[] { (-1, 1), (999, 3) })
            {
                var output = await renderer.RenderBlockAsync(Rss(new { feedURL = origin + "/rss", itemsToShow = amount, blockLayout = "grid", columns = 99 }), cancellationToken: Ct);
                using var doc = new HtmlParser().ParseDocument(output.Html.Value);
                Assert.Equal(expected, doc.QuerySelectorAll("li").Length);
                Assert.Contains("columns-6", doc.QuerySelector("ul")!.ClassList);
                Assert.Empty(doc.QuerySelectorAll("time, .wp-block-rss__item-author, .wp-block-rss__item-excerpt, [target], [rel]"));
            }
        });
        await Check("公开和私有WXR可编辑往返", async () =>
        {
            using var output = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
            var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
            XNamespace wp = "http://wordpress.org/export/1.2/";
            XNamespace content = "http://purl.org/rss/1.0/modules/content/";
            var exported = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == original.Slug);
            xml.Descendants("item").Where(item => item != exported).Remove();
            var markup = exported.Element(content + "encoded")!.Value;
            Assert.Contains("<!-- wp:rss ", markup, StringComparison.Ordinal);
            Assert.EndsWith("/-->", markup.Trim(), StringComparison.Ordinal);
            foreach (var runtime in new[] { "<ul", "<li", "Newest", "wp-block-rss__item", "bad-excerpt" })
                Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
            foreach (var keepPrivate in new[] { true, false })
            {
                var incoming = new XDocument(xml);
                var item = Assert.Single(incoming.Descendants("item"));
                if (!keepPrivate)
                    item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                var slug = keepPrivate ? "rss-private-restored" : "rss-public-restored";
                item.Element(wp + "post_id")!.Value = "0";
                item.Element(wp + "post_name")!.Value = slug;
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value }, Ct);
                Assert.Empty(report.Problems);
                Assert.Equal(1, report.Contents);
                var restored = (await contents.FindAsync("post", slug, Ct))!;
                var block = Assert.Single(restored.Body.Blocks);
                Assert.Equal("core/rss", block.Type);
                foreach (var attr in original.Body.Blocks[0].Attrs!.Value.EnumerateObject())
                    Assert.True(block.Attrs!.Value.TryGetProperty(attr.Name, out var actual) && JsonElement.DeepEquals(attr.Value, actual), slug + ": " + attr.Name);
                Assert.Contains("wp-block-rss__item", (await site.SendAsync("/" + slug, Ct)).Body, StringComparison.Ordinal);
            }
        });
        await Check("缓存容器每次重渲染RSS但复用订阅至12小时", async () =>
        {
            var wrapper = new Block { Type = "tests/rss-cached-container", Children = [Rss(new { feedURL = origin + "/container" })] };
            var accessor = services.GetRequiredService<IHttpContextAccessor>();
            var previous = accessor.HttpContext;
            var initialCalls = CountingContainer.Calls;
            var rendered = 0;
            async Task<string> RenderAsync()
            {
                var feature = new CacheProbe();
                var http = new DefaultHttpContext { RequestServices = services };
                http.Features.Set<IPageCacheFeature>(feature);
                accessor.HttpContext = http;
                var result = await renderer.RenderBlockAsync(wrapper, cancellationToken: Ct);
                Assert.Equal(initialCalls + ++rendered, CountingContainer.Calls);
                Assert.True(feature.Excluded);
                return result.Html.Value;
            }
            try
            {
                var first = await RenderAsync();
                Assert.Contains("Container initial", first, StringComparison.Ordinal);
                Assert.Equal(first, await RenderAsync());
                Assert.Equal(1, siteHandler.Count("/container"));
                siteHandler.ContainerTitle = "Container refreshed";
                Assert.Equal(first, await RenderAsync());
                Assert.Equal(1, siteHandler.Count("/container"));
                factory.Fixture.Clock.Advance(TimeSpan.FromHours(12) + TimeSpan.FromSeconds(1));
                var updated = await RenderAsync();
                Assert.Contains("Container refreshed", updated, StringComparison.Ordinal);
                Assert.DoesNotContain("Container initial", updated, StringComparison.Ordinal);
                Assert.Equal(2, siteHandler.Count("/container"));
            }
            finally { accessor.HttpContext = previous; }
        });
        await Check("dispose拥有HTTP处理器", () => Sync(() =>
        {
            var disposableHandler = new FeedHandler();
            new RssFeedReader(new MemoryObjectCache(clock), new HttpClient(disposableHandler)).Dispose();
            Assert.True(disposableHandler.Disposed);
        }));
        Assert.True(checks >= 25);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine + Environment.NewLine, failures));
    }

    private static Block Rss(object attrs) => new() { Type = "core/rss", Attrs = JsonSerializer.SerializeToElement(attrs) };

    private sealed class SceneClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public string ContainerTitle { get; set; } = "Container initial";
        public bool Disposed { get; private set; }
        public int Count(string path) => Requests.Count(uri => uri.AbsolutePath == path);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            Assert.Contains("NetPress-Feed", request.Headers.UserAgent.ToString(), StringComparison.Ordinal);
            if (uri.AbsolutePath is "/cancel" or "/timeout")
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            var text = Feed;
            var type = "application/rss+xml";
            if (uri.AbsolutePath.StartsWith("/redirect", StringComparison.Ordinal))
            {
                var remaining = int.Parse(uri.AbsolutePath.AsSpan(9), System.Globalization.CultureInfo.InvariantCulture);
                response.StatusCode = HttpStatusCode.Redirect;
                response.Headers.Location = new Uri(remaining == 1 ? "/rss" : "/redirect" + (remaining - 1), UriKind.Relative);
            }
            switch (uri.AbsolutePath)
            {
                case "/container":
                    text = "<rss><channel><item><title>" + ContainerTitle + "</title></item></channel></rss>";
                    break;
                case "/error":
                    response.StatusCode = HttpStatusCode.ServiceUnavailable;
                    break;
                case "/empty":
                    text = "<rss><channel/></rss>";
                    break;
                case "/malformed":
                    text = "<rss>";
                    break;
                case "/dtd":
                    text = "<!DOCTYPE rss [<!ENTITY a SYSTEM 'file:///never-read'>]><rss><channel><item><title>&a;</title></item></channel></rss>";
                    break;
                case "/deep":
                    text = "<rss>" + string.Concat(Enumerable.Repeat("<n>", 65)) + string.Concat(Enumerable.Repeat("</n>", 65)) + "</rss>";
                    break;
                case "/bad-redirect":
                    response.StatusCode = HttpStatusCode.Redirect;
                    response.Headers.Location = new Uri("file:///never-read");
                    break;
                case "/html":
                    type = "text/html";
                    text = "<html><head><base href='/discovered/'><link rel='alternate' type='application/rss+xml' href='rss#discard'></head></html>";
                    break;
                case "/html-loop":
                    type = "text/html";
                    text = "<link rel='alternate' type='application/rss+xml' href='/html-loop'>";
                    break;
            }
            response.Content = new StringContent(text, Encoding.UTF8, type);
            if (uri.AbsolutePath == "/header-size")
                response.Content.Headers.ContentLength = RssFeedReader.MaxBytes + 1;
            if (uri.AbsolutePath == "/stream-size")
            {
                response.Content.Dispose();
                response.Content = new StreamContent(new NonSeekableStream(new byte[RssFeedReader.MaxBytes + 1]));
            }
            if (uri.AbsolutePath is "/latin" or "/bom")
            {
                response.Content.Dispose();
                var encoding = uri.AbsolutePath == "/latin" ? Encoding.Latin1 : Encoding.Unicode;
                var title = uri.AbsolutePath == "/latin" ? "Café" : "中文";
                response.Content = new ByteArrayContent([.. encoding.GetPreamble(), .. encoding.GetBytes("<rss><channel><item><title>" + title + "</title></item></channel></rss>")]);
                response.Content.Headers.ContentType = new("application/rss+xml") { CharSet = "iso-8859-1" };
            }
            return response;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
    }

    private sealed class SceneProvider(IDatabaseProvider inner, SqlCapture capture) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString) { inner.Configure(options, connectionString); options.AddInterceptors(capture); }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly) { inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly); options.AddInterceptors(capture); }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { if (Active) Commands.Add(command.CommandText); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { if (Active) Commands.Add(command.CommandText); return ValueTask.FromResult(result); }
    }

    private sealed class CacheProbe : IPageCacheFeature
    {
        public bool Excluded { get; private set; }
        public void Exclude() => Excluded = true;
        public void AddTag(string tag) { }
    }

    /// <summary>登记声明 HTML 缓存的容器，RSS 子树必须绕过该缓存。</summary>
    public sealed class RssCachePlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Blocks.Add("tests/rss-cached-container", block => block.Title("订阅缓存容器")
                .Content(BlockContent.Blocks()).Cache(new BlockCache()).RenderWith<CountingContainer>());
        }
    }

    /// <summary>记录真实执行次数并输出子树，以区分 HTML 缓存与订阅数据缓存。</summary>
    public sealed class CountingContainer : BlockRenderer
    {
        private static int _calls;
        /// <summary>实际进入容器渲染器的次数。</summary>
        public static int Calls => Volatile.Read(ref _calls);
        /// <inheritdoc />
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            Interlocked.Increment(ref _calls);
            return ValueTask.FromResult(new Html("<section>" + context.ChildrenHtml.Value + "</section>"));
        }
    }
}
