using System.Data.Common;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Modules.Posts;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站集中验证品牌图形、真实父子渲染、安全地址与公开及私有迁移。</summary>
public sealed class SocialLinksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Brands = "wordpress fivehundredpx amazon bandcamp behance bluesky chain codepen deviantart discord dribbble dropbox etsy facebook feed flickr foursquare goodreads google github gravatar instagram lastfm linkedin mail mastodon meetup medium patreon pinterest pocket reddit skype snapchat soundcloud spotify telegram threads tiktok tumblr twitch twitter vimeo vk whatsapp x yelp youtube share".Split(' ');

    [Fact]
    public async Task 社交品牌在真实站点遵守父上下文安全与可编辑迁移契约()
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
        var sql = new SqlCapture();
        await using var factory = new SiteFactory(new SceneProvider(new SqliteDatabaseProvider(), sql));
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SocialCachePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var contents = services.GetRequiredService<IContentStore>();
        var registry = services.GetRequiredService<IBlockRegistry>();
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        // 从缓存的原生 social-link.php 独立读取 path.d 后计算；覆盖默认、特殊画布与原生多余闭合标签。
        var nativePaths = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["wordpress"] = "14c32bb6fb0eb13b6ffc769b015e07380afa47857f375d7d9eef6a59363bf5aa",
            ["telegram"] = "66a4c2a79a4bce365547d28ad2bea95c3c5e76174ba02e485fc25d520b78c242",
            ["tiktok"] = "0f68ea20a6e344dda1c2399a0aaaa725856656237cc4c11ad740d0d8ac2cc5d7",
            ["tumblr"] = "df9d41fb802f3c89da977b14e974443512fa43da5710beada6071c64b75e4fb1",
        };
        var native = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:social-links {"anchor":"social-scene","align":"center","className":"author-social is-style-pill-shape","size":"has-large-icon-size","openInNewTab":true,"showLabels":true,"iconColor":"primary","customIconColor":"#123456","iconColorValue":"#654321","customIconBackgroundColor":"#abcdef","metadata":{"name":"社交迁移","future":7},"future":{"keep":true},"layout":{"type":"flex","justifyContent":"center"},"style":{"color":{"background":"#eeeeee"},"spacing":{"padding":{"top":"12px"},"margin":{"bottom":"14px"},"blockGap":"9px"},"border":{"width":"2px","style":"solid","color":"#112233","radius":"8px"}}} -->
            <ul class="wp-block-social-links"><!-- wp:social-link {"service":"wordpress","url":"example.test/profile?a=1&b=2","label":"社交 <script>bad</script> & \"引用\"","rel":"custom sponsored","anchor":"social-wordpress","future":"child"} /--><!-- wp:social-link {"service":"unknown-brand","url":"contact@example.test","label":"0"} /--></ul>
            <!-- /wp:social-links -->
            """).Blocks);
        var second = B("social-links", new { anchor = "social-second", customIconColor = "red", customIconBackgroundColor = "rgb(1, 2, 3)", size = "has-small-icon-size", align = "right", className = "is-style-logos-only" }, [Link("telegram", "#contact", "Telegram")]);
        var empty = B("social-links", new { anchor = "social-empty", align = "left" });
        var tree = new BlockTree { Blocks = [native, second, empty] };
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "社交场景", Slug = "social-scene", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId(), Body = tree }, Ct);
        Assert.False(saved.Vetoed, string.Join(";", saved.Messages));
        var original = saved.Content!;

        await Check("父子定义和48变体及三种样式", () => Sync(() =>
        {
            var parent = registry.Find("core/social-links")!;
            var child = registry.Find("core/social-link")!;
            Assert.Equal(2, registry.All.Count(item => item.Name is "core/social-links" or "core/social-link"));
            Assert.Equal(["core/social-link"], parent.Content.Allowed);
            Assert.Equal(["core/social-links"], child.Parent);
            Assert.Equal(BlockContentKind.None, child.Content.Kind);
            Assert.True(parent.RendersChildren);
            string[] context = ["openInNewTab", "showLabels", "iconColor", "iconColorValue", "iconBackgroundColor", "iconBackgroundColorValue"];
            Assert.Equal(context, parent.ProvidesContext);
            Assert.Equal(context, child.UsesContext);
            Assert.Equal(["left", "center", "right"], parent.Supports.Align);
            Assert.True(parent.Supports.Anchor && parent.Supports.Layout && parent.Supports.Padding && parent.Supports.BlockGap && parent.Supports.BackgroundColor);
            Assert.Equal("flex", parent.Attribute("layout")!.Default!.Value.GetProperty("type").GetString());
            foreach (var name in new[] { "iconColor", "customIconColor", "iconColorValue", "iconBackgroundColor", "customIconBackgroundColor", "iconBackgroundColorValue", "size" })
                Assert.True(parent.Attribute(name)!.Default is null or { ValueKind: JsonValueKind.Null });
            Assert.Equal(48, child.Variations.Count);
            Assert.Equal(Brands.Where(name => name != "share").Order(), child.Variations.Select(item => item.Name).Order());
            Assert.Equal("wordpress", Assert.Single(child.Variations, item => item.IsDefault).Name);
            foreach (var variation in child.Variations)
            {
                Assert.Equal(variation.Name, variation.Attributes.GetProperty("service").GetString());
                Assert.Equal("social:" + variation.Name, variation.Icon);
                Assert.Equal("SocialService." + variation.Name, variation.Title);
            }
            Assert.Equal(new[] { "default", "logos-only", "pill-shape" }.Order(), services.GetRequiredService<IBlockStyleRegistry>().For("core/social-links").Select(item => item.Name).Order());
        }));

        foreach (var brand in Brands)
        {
            await Check("安全品牌SVG " + brand, async () =>
            {
                using var document = Parse((await renderer.RenderBlockAsync(B("social-links", children: [Link(brand)]), cancellationToken: Ct)).Html.Value);
                var li = Assert.Single(document.QuerySelectorAll("li"));
                Assert.Contains("wp-social-link-" + brand, li.ClassList);
                var svg = Assert.Single(li.QuerySelectorAll("svg"));
                Assert.Equal(brand switch { "telegram" => "0 0 128 128", "tiktok" => "0 0 32 32", _ => "0 0 24 24" }, svg.GetAttribute("viewBox"));
                Assert.Equal("true", svg.GetAttribute("aria-hidden"));
                Assert.Equal("false", svg.GetAttribute("focusable"));
                Assert.NotEmpty(svg.Children);
                Assert.All(svg.Children, path =>
                {
                    Assert.Equal("path", path.LocalName);
                    Assert.NotEmpty(path.GetAttribute("d")!);
                    Assert.All(path.Attributes, attr => Assert.Contains(attr.Name, new[] { "d", "fill", "fill-rule" }));
                });
                var pathData = string.Join('|', svg.Children.Select(path => path.GetAttribute("d")));
                Assert.True(shapes.Add(pathData), brand + "不应复用其他品牌路径");
                if (nativePaths.TryGetValue(brand, out var expectedHash))
                    Assert.Equal(expectedHash, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pathData))));
                Assert.Empty(svg.QuerySelectorAll("script, use, image, foreignObject, [href], [style], [onload]"));
                Assert.Contains("screen-reader-text", li.QuerySelector("span")!.ClassList);
                Assert.NotEmpty(li.QuerySelector("span")!.TextContent);
                Assert.Null(li.QuerySelector("a")!.GetAttribute("target"));
            });
        }

        await Check("49个独立品牌图形", () => Sync(() => Assert.Equal(49, shapes.Count)));

        foreach (var preview in new[] { false, true })
        {
            await Check(preview ? "真实预览API" : "真实访客和多父隔离", async () =>
            {
                string html;
                if (preview)
                {
                    var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = B("group", children: tree.Blocks), context = new { postId = original.Id, postType = "post" } }, users.Author, cancellationToken: Ct);
                    Assert.Equal(200, response.StatusCode);
                    html = ApiClient.Json(response).GetProperty("html").GetString()!;
                }
                else
                {
                    var response = await site.SendAsync("/social-scene", Ct);
                    Assert.Equal(200, response.StatusCode);
                    html = response.Body;
                }
                using var doc = Parse(html);
                var parent = doc.QuerySelector("ul#social-scene")!;
                Assert.NotNull(parent);
                foreach (var cls in new[] { "wp-block-social-links", "has-large-icon-size", "aligncenter", "is-style-pill-shape", "author-social", "has-icon-color", "has-icon-background-color" })
                    Assert.Contains(cls, parent.ClassList);
                foreach (var css in new[] { "background-color:#eeeeee", "padding-top:12px", "margin-bottom:14px", "border-width:2px", "border-style:solid", "border-color:#112233", "border-radius:8px" })
                    Assert.Contains(css, parent.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Equal(2, parent.Children.Length);
                Assert.Equal(2, parent.QuerySelectorAll("svg").Length);
                var first = parent.QuerySelector("#social-wordpress")!;
                Assert.Contains("color:var(--np-color-primary,#123456)", first.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Contains("background-color:#abcdef", first.GetAttribute("style"), StringComparison.Ordinal);
                var link = first.QuerySelector("a")!;
                Assert.Equal("https://example.test/profile?a=1&b=2", link.GetAttribute("href"));
                Assert.Equal("_blank", link.GetAttribute("target"));
                Assert.Equal("custom sponsored noopener nofollow", link.GetAttribute("rel"));
                Assert.Equal("社交 <script>bad</script> & \"引用\"", link.QuerySelector("span")!.TextContent);
                Assert.DoesNotContain("screen-reader-text", link.QuerySelector("span")!.ClassList);
                Assert.Empty(parent.QuerySelectorAll("script, [onerror]"));
                Assert.Equal("mailto:contact@example.test", parent.Children[1].QuerySelector("a")!.GetAttribute("href"));
                var other = doc.QuerySelector("#social-second")!;
                Assert.Contains("alignright", other.ClassList);
                Assert.Contains("is-style-logos-only", other.ClassList);
                Assert.Contains("color:red", other.QuerySelector("li")!.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Contains("background-color:rgb(1, 2, 3)", other.QuerySelector("li")!.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Null(other.QuerySelector("a")!.GetAttribute("target"));
                Assert.Contains("screen-reader-text", other.QuerySelector("span")!.ClassList);
                Assert.Equal("#contact", other.QuerySelector("a")!.GetAttribute("href"));
                Assert.Empty(doc.QuerySelector("#social-empty")!.Children);
            });
        }

        foreach (var (raw, expected) in new (string, string)[]
        {
            ("example.test", "https://example.test"), ("a@example.test", "mailto:a@example.test"), ("#fragment", "#fragment"), ("//example.test/path", "//example.test/path"),
            ("https://example.test/?a=1&b=2", "https://example.test/?a=1&b=2"), ("mailto:a@example.test", "mailto:a@example.test"),
            ("https://example.test/?a=\" onclick=\"bad", "https://example.test/?a=\" onclick=\"bad"),
            ("javascript:alert(1)", ""), ("JaVaScRiPt:alert(1)", ""), ("data:text/html,<script>bad</script>", ""), ("file:///secret", ""), ("vbscript:bad", ""),
            ("https://example.test/\r\nattack", ""), ("java\tscript:bad", ""), ("https:\\evil.test", ""), (" ", ""),
        })
        {
            await Check("地址 " + JsonSerializer.Serialize(raw), async () =>
            {
                using var doc = Parse((await renderer.RenderBlockAsync(B("social-links", children: [Link("wordpress", raw, "<img src=x onerror=bad> & \"label\"", "custom\" onmouseover=\"bad")]), cancellationToken: Ct)).Html.Value);
                var link = Assert.Single(doc.QuerySelectorAll("a"));
                Assert.Equal(expected, link.GetAttribute("href"));
                Assert.Equal("custom\" onmouseover=\"bad", link.GetAttribute("rel"));
                Assert.Equal("<img src=x onerror=bad> & \"label\"", link.TextContent);
                Assert.Empty(doc.QuerySelectorAll("img, script, [onclick], [onmouseover], [onerror]"));
            });
        }

        foreach (var protocol in new[] { "http", "https", "ftp", "ftps", "mailto", "news", "irc", "irc6", "ircs", "gopher", "nntp", "feed", "telnet", "mms", "rtsp", "sms", "svn", "tel", "fax", "xmpp", "webcal", "urn" })
        {
            await Check("原生允许协议 " + protocol, async () =>
            {
                var url = protocol + ":example.test/path";
                // 需要 authority 的标准协议使用绝对层次地址。
                if (protocol is "http" or "https" or "ftp" or "ftps" or "gopher" or "nntp" or "telnet")
                    url = protocol + "://example.test/path";
                using var doc = Parse((await renderer.RenderBlockAsync(Link("chain", url), cancellationToken: Ct)).Html.Value);
                Assert.Equal(url, doc.QuerySelector("a")!.GetAttribute("href"));
            });
        }

        await Check("无地址不输出和未知图形回退", async () =>
        {
            foreach (var url in new string?[] { null, "", "0" })
                Assert.Equal("", (await renderer.RenderBlockAsync(Link("wordpress", url), cancellationToken: Ct)).Html.Value);
            using var unknown = Parse((await renderer.RenderBlockAsync(Link("unknown-brand", label: "0"), cancellationToken: Ct)).Html.Value);
            using var share = Parse((await renderer.RenderBlockAsync(Link("share", label: ""), cancellationToken: Ct)).Html.Value);
            Assert.Equal(share.QuerySelector("svg")!.OuterHtml, unknown.QuerySelector("svg")!.OuterHtml);
            Assert.Equal(share.QuerySelector("span")!.TextContent, unknown.QuerySelector("span")!.TextContent);
            Assert.Contains("wp-social-link-unknown-brand", unknown.QuerySelector("li")!.ClassList);
            Assert.DoesNotContain("wordpress", unknown.QuerySelector("svg")!.OuterHtml, StringComparison.Ordinal);
            using var blank = Parse((await renderer.RenderBlockAsync(B("social-links"), cancellationToken: Ct)).Html.Value);
            Assert.Empty(blank.QuerySelector("ul")!.Children);
        });
        foreach (var (custom, fallback, expected) in new[] { ("hsl(120, 50%, 50%)", "#123456", "hsl(120, 50%, 50%)"), ("red;background:url(https://evil.test/a)", "#654321", "#654321"), ("url(https://evil.test/a)", "", ""), ("var(--np-color-primary)", "", "var(--np-color-primary)") })
        {
            await Check("安全单色 " + custom, async () =>
            {
                using var doc = Parse((await renderer.RenderBlockAsync(B("social-links", new { customIconColor = custom, iconColorValue = fallback }, [Link("wordpress")]), cancellationToken: Ct)).Html.Value);
                var style = doc.QuerySelector("li")!.GetAttribute("style") ?? "";
                if (expected.Length == 0)
                    Assert.DoesNotContain("color:", style, StringComparison.Ordinal);
                else
                    Assert.Contains("color:" + expected, style, StringComparison.Ordinal);
                Assert.DoesNotContain("evil.test", doc.DocumentElement.OuterHtml, StringComparison.Ordinal);
            });
        }

        await Check("保存后重读与子约束", async () =>
        {
            var stored = (await contents.FindAsync("post", original.Slug!, Ct))!;
            AssertTree(tree, stored.Body);
            Assert.Equal(["core/social-link"], registry.Find("core/social-links")!.Content.Allowed);
            Assert.Equal(["core/social-links"], registry.Find("core/social-link")!.Parent);
        });
        await Check("静态品牌无内容字段媒体或用户查询", async () =>
        {
            var all = B("social-links", children: Brands.Select(name => Link(name)).ToArray());
            await renderer.RenderBlockAsync(all, cancellationToken: Ct);
            sql.Commands.Clear();
            sql.Active = true;
            try
            { await renderer.RenderBlockAsync(all, cancellationToken: Ct); }
            finally { sql.Active = false; }
            foreach (var table in new[] { "contents", "content_field_index", "media", "users" })
                Assert.DoesNotContain(sql.Commands, command => command.Contains("\"" + table + "\"", StringComparison.OrdinalIgnoreCase));
        });
        await Check("缓存外层随父上下文重新执行", async () =>
        {
            var wrapper = new Block { Type = "tests/social-cached-container", Children = [Link("wordpress")] };
            var initial = CountingContainer.Calls;
            for (var index = 0; index < 2; index++)
            {
                var color = index == 0 ? "red" : "blue";
                using var doc = Parse((await renderer.RenderBlockAsync(wrapper, new BlockRenderOptions { Context = new Dictionary<string, object?> { ["showLabels"] = index == 0, ["openInNewTab"] = index == 0, ["iconColorValue"] = color } }, Ct)).Html.Value);
                Assert.Equal(initial + index + 1, CountingContainer.Calls);
                Assert.Contains("color:" + color, doc.QuerySelector("li")!.GetAttribute("style"), StringComparison.Ordinal);
                Assert.Equal(index == 0 ? "_blank" : null, doc.QuerySelector("a")!.GetAttribute("target"));
                Assert.Equal(index != 0, doc.QuerySelector("span")!.ClassList.Contains("screen-reader-text"));
            }
        });

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var exported = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == original.Slug);
        xml.Descendants("item").Where(item => item != exported).Remove();
        await Check("WXR公开HTML父容器与动态子标记", () => Sync(() =>
        {
            var markup = exported.Element(content + "encoded")!.Value;
            Assert.Contains("<!-- wp:social-links ", markup, StringComparison.Ordinal);
            Assert.Contains("<!-- wp:social-link ", markup, StringComparison.Ordinal);
            Assert.Contains("\"className\":\"is-style-logos-only\"", markup, StringComparison.Ordinal);
            Assert.Contains("/-->", markup, StringComparison.Ordinal);
            using var doc = Parse(markup);
            Assert.Equal(3, doc.QuerySelectorAll("ul.wp-block-social-links").Length);
            Assert.Contains("is-style-pill-shape", doc.QuerySelector("#social-scene")!.ClassList);
            Assert.Contains("is-style-logos-only", doc.QuerySelector("#social-second")!.ClassList);
            Assert.Empty(doc.QuerySelectorAll("a, li, svg"));
            Assert.Contains("unknown-brand", markup, StringComparison.Ordinal);
        }));
        foreach (var keepPrivate in new[] { false, true })
        {
            await Check(keepPrivate ? "私有WXR回读" : "公开WXR回读", async () =>
            {
                var incoming = new XDocument(xml);
                var item = Assert.Single(incoming.Descendants("item"));
                if (!keepPrivate)
                    item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                var slug = keepPrivate ? "social-private-restored" : "social-public-restored";
                item.Element(wp + "post_id")!.Value = "0";
                item.Element(wp + "post_name")!.Value = slug;
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value }, Ct);
                Assert.Empty(report.Problems);
                Assert.Equal(1, report.Contents);
                var restored = (await contents.FindAsync("post", slug, Ct))!;
                AssertTree(original.Body, restored.Body);
                using var doc = Parse((await site.SendAsync("/" + slug, Ct)).Body);
                Assert.Equal(3, doc.QuerySelectorAll("ul.wp-block-social-links").Length);
                Assert.Equal(3, doc.QuerySelectorAll("li.wp-social-link svg").Length);
                Assert.NotNull(doc.QuerySelector(".wp-social-link-unknown-brand"));
                Assert.Contains("is-style-logos-only", doc.QuerySelector("#social-second")!.ClassList);
            });
        }

        Assert.True(checks >= 90);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine + Environment.NewLine, failures));
    }

    private static Block B(string name, object? attrs = null, IReadOnlyList<Block>? children = null) => new() { Type = "core/" + name, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs), Children = children ?? [] };
    private static Block Link(string service, string? url = "https://example.test/profile", string? label = null, string? rel = null) => B("social-link", new { service, url, label, rel });
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private static void AssertTree(BlockTree expected, BlockTree actual)
    {
        Assert.Equal(expected.Blocks.Count, actual.Blocks.Count);
        for (var index = 0; index < expected.Blocks.Count; index++)
            AssertBlock(expected.Blocks[index], actual.Blocks[index]);
        static void AssertBlock(Block expectedBlock, Block actualBlock)
        {
            Assert.Equal(expectedBlock.Type, actualBlock.Type);
            if (expectedBlock.Attrs is { } attrs)
            {
                foreach (var attr in attrs.EnumerateObject())
                {
                    if (attr.Name == "className")
                    {
                        // 原生样式类允许规范为内部 style 字符串；作者自定义类仍必须逐项保留。
                        var actualClasses = (actualBlock.GetString("className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        foreach (var token in attr.Value.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            Assert.True(actualClasses.Contains(token, StringComparer.Ordinal) || (token.StartsWith("is-style-", StringComparison.Ordinal) && actualBlock.GetString("style") == token[9..]), "缺少作者类或有效样式: " + token + " restoredAttrs=" + actualBlock.Attrs);
                    }
                    else
                    {
                        Assert.True(actualBlock.Attrs!.Value.TryGetProperty(attr.Name, out var value) && JsonElement.DeepEquals(attr.Value, value), expectedBlock.Type + ": " + attr.Name + " expected=" + attr.Value + " actual=" + value + " restoredAttrs=" + actualBlock.Attrs);
                    }
                }
            }

            Assert.Equal(expectedBlock.Children.Count, actualBlock.Children.Count);
            for (var index = 0; index < expectedBlock.Children.Count; index++)
                AssertBlock(expectedBlock.Children[index], actualBlock.Children[index]);
        }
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

    /// <summary>登记有缓存声明的测试容器。</summary>
    public sealed class SocialCachePlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Blocks.Add("tests/social-cached-container", block => block.Title("社交缓存容器").Content(BlockContent.Blocks()).Cache(new BlockCache()).RenderWith<CountingContainer>());
        }
    }

    /// <summary>计数以证明社交子树不复用外层缓存。</summary>
    public sealed class CountingContainer : BlockRenderer
    {
        private static int _calls;
        /// <summary>实际调用数。</summary>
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
