using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个站点集中核对元素颜色能力、实际样式及公开和私有迁移。</summary>
public sealed class BlockSharedAuthoringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 元素颜色从核心与插件清单贯穿保存渲染缓存和公私迁移()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ElementsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        var body = BlockTree.Parse("""
            {"v":1,"future":{"keep":[null,"未知"]},"blocks":[
              {"type":"core/group","id":"elements-group","attrs":{"className":"elements-group","metadata":{"plugin":{"keep":true}},"elements":{
                "link":{"color":{"text":"#123456","background":"#fedcba"},":hover":{"color":{"text":"#654321"}}},
                "heading":{"color":{"text":"#234567","background":"#345678","gradient":"linear-gradient(90deg,#123456,#abcdef)"}},
                "button":{"color":{"text":"#456789","background":"#56789a","gradient":"linear-gradient(120deg,#112233,#aabbcc)"},":hover":{"color":{"text":"#987654"}}},
                "future":{"color":{"text":"#abcdef"},"keep":true},"h6":{"color":{"text":"url(/unsafe-elements)"}}}},
               "children":[{"type":"core/heading","attrs":{"text":"内部标题","level":2}},
                 {"type":"core/paragraph","attrs":{"text":"<a href=\"/inside\">内部链接</a>"}},
                 {"type":"core/buttons","children":[{"type":"core/button","attrs":{"text":"内部按钮","url":"/button"}}]}]},
              {"type":"core/group","attrs":{"className":"elements-sibling"},"children":[{"type":"core/heading","attrs":{"text":"隔离标题"}},{"type":"core/paragraph","attrs":{"text":"<a href=\"/outside\">隔离链接</a>"}}]},
              {"type":"core/paragraph","attrs":{"className":"elements-paragraph","text":"<a href=\"/paragraph\">段落链接</a>","elements":{"link":{"color":{"text":"#102030"},":hover":{"color":{"text":"#304050"}}}}}},
              {"type":"tests/elements-enabled","attrs":{"className":"elements-plugin","text":"<a href=\"/plugin\">插件链接</a>","elements":{"link":{"color":{"text":"#102030"},":hover":{"color":{"text":"#304050"}}}}}},
              {"type":"tests/elements-legacy","attrs":{"className":"elements-legacy","text":"旧插件","elements":{"button":{"color":{"text":"#abc"}}}}},
              {"type":"tests/elements-root","attrs":{"className":"elements-root","elements":{"link":{"color":{"text":"#102030"},":hover":{"color":{"text":"#304050"}}}}}},
              {"type":"tests/elements-default","attrs":{"className":"elements-default","text":"未声明能力","elements":{"link":{"color":{"text":"#789abc"}}}}},
              {"type":"core/paragraph","attrs":{"className":"elements-hover","text":"<a href=\"/hover\">仅悬停</a>","elements":{"link":{":hover":{"color":{"text":"#aabbcc"}}}}}}
            ]}
            """);
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "元素颜色集中场景", slug = "shared-elements", status = "published", body }, StatusCodes.Status201Created);
        var path = $"/api/v1/content/post/{created.GetProperty("id").GetInt64()}";
        var reopened = await RequestAsync(site, "GET", path, users.Admin);
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = body });
        var page = await site.SendAsync("/shared-elements", Ct);

        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var stored = (await store.GetAsync(created.GetProperty("id").GetInt64(), Ct))!;
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == "shared-elements");
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        var backup = item.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Element(wp + "meta_value")!.Value;
        var imports = new List<(bool Private, WxrImportReport Report, BlockTree Body)>();
        foreach (var usePrivate in new[] { true, false })
        {
            foreach (var allowCss in new[] { true, false })
            {
                var incoming = new XDocument(exported);
                var incomingItem = incoming.Descendants("item").Single();
                var slug = $"elements-{usePrivate}-{allowCss}".ToLowerInvariant();
                incomingItem.Element(wp + "post_id")!.Value = "0";
                incomingItem.Element(wp + "post_name")!.Value = slug;
                if (!usePrivate)
                    incomingItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream,
                    new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value, AllowCustomCss = allowCss }, Ct);
                var restored = await store.FindAsync("post", slug, Ct);
                Assert.NotNull(restored);
                imports.Add((usePrivate, report, restored.Body));
            }
        }

        // 收集 API、HTML 和四种迁移结果后，统一核对契约。
        Assert.Empty(new BlockSupports().ElementColors);
        Assert.Empty(BlockSupports.None.ElementColors);
        var samples = new (string Name, string[] Colors)[]
        {
            ("core/paragraph", ["link"]), ("core/cover", ["heading"]),
            ("core/columns", ["link", "heading", "button"]), ("core/column", ["link", "heading", "button"]),
            ("core/group", ["link", "heading", "button"]), ("core/image", []), ("core/quote", ["link", "heading"]),
            ("tests/elements-enabled", ["link", "heading", "button"]), ("tests/elements-root", ["link"]),
            ("tests/elements-legacy", []), ("tests/elements-default", []),
        };
        foreach (var (name, colors) in samples)
        {
            Assert.Equal(colors, registry.Find(name)!.Supports.ElementColors);
            var rest = Assert.Single(definitions.EnumerateArray(), value => value.GetProperty("name").GetString() == name);
            Assert.Equal(colors, rest.GetProperty("supports").GetProperty("elementColors").EnumerateArray().Select(static value => value.GetString()));
        }
        var core = registry.All.Where(static value => value.Name.StartsWith("core/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(CoreBlocks.Names.Order(StringComparer.Ordinal), core.Select(static value => value.Name).Order(StringComparer.Ordinal));
        Assert.Equal(core.Length, core.Select(static value => value.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("core/paragraph", core[0].Name);
        Assert.Contains(core, static value => value.Name == "core/playlist-track");
        Assert.Equal(core.Select(static value => value.Name), definitions.EnumerateArray().Select(static value => value.GetProperty("name").GetString()).Where(static name => name!.StartsWith("core/", StringComparison.Ordinal)));
        Assert.Null(registry.Find("tests/elements-enabled")!.Attribute("elements"));
        foreach (var response in new[] { created, reopened })
            Assert.Equal(body.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());
        Assert.Equal(body.ToJson(), stored.Body.ToJson());
        Assert.Equal(body.ToJson(), backup);

        var groupElements = body.Blocks[0].Attrs!.Value.GetProperty("elements");
        var normalized = BlockElements.Normalize(groupElements)!;
        Assert.False(normalized.ContainsKey("future"));
        Assert.False(normalized.ContainsKey("h6"));
        Assert.Null(normalized["link"]!["color"]!["background"]);
        Assert.Null(normalized["button"]![":hover"]);
        var groupScope = BlockElements.Scoped(groupElements)!.Value;
        Assert.Equal(groupScope, BlockElements.Scoped(JsonSerializer.SerializeToElement(normalized))!.Value);
        var linkScope = BlockElements.Scoped(body.Blocks[2].Attrs!.Value.GetProperty("elements"))!.Value;
        var selector = "." + linkScope.ClassName;
        var excluded = ":not(.np-button,.wp-element-button,.wp-block-button__link)";
        Assert.Contains(selector + " a:where(" + excluded + "){color:#102030}", linkScope.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(selector + ":where(a" + excluded + "){color:#102030}", linkScope.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(selector + " a:where(" + excluded + "):hover{color:#304050}", linkScope.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(selector + ":where(a" + excluded + "):hover{color:#304050}", linkScope.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(" :is(.np-button,.wp-element-button,.wp-block-button__link){color:#456789;background-color:#56789a;background-image:linear-gradient(120deg,#112233,#aabbcc)}", groupScope.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(string.Join(',', Enumerable.Range(1, 6).Select(level => "." + groupScope.ClassName + " h" + level)) + "{color:#234567;background-color:#345678;background-image:linear-gradient(90deg,#123456,#abcdef)}", groupScope.Stylesheet, StringComparison.Ordinal);
        Assert.Contains(".np-block-quote :is(.np-button,.wp-element-button,.wp-block-button__link)", BlockElements.ThemeStyles(groupElements), StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        AssertRendered(page.Body, groupScope, linkScope);
        var previewCss = string.Join('\n', preview.GetProperty("styles").EnumerateArray().Select(static value => value.GetString()));
        AssertRendered("<style>" + previewCss + "</style>" + preview.GetProperty("html").GetString(), groupScope, linkScope);

        Assert.DoesNotContain("np-custom-css-", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("np-custom-css-", backup, StringComparison.Ordinal);
        var start = markup.IndexOf('{', StringComparison.Ordinal);
        var end = markup.IndexOf(" -->", start, StringComparison.Ordinal);
        using var publicAttrs = JsonDocument.Parse(markup[start..end]);
        Assert.Equal(JsonSerializer.Serialize(normalized), JsonSerializer.Serialize(publicAttrs.RootElement.GetProperty("style").GetProperty("elements")));
        foreach (var imported in imports)
        {
            Assert.Equal(1, imported.Report.Contents);
            Assert.Empty(imported.Report.Problems);
            if (imported.Private)
                Assert.Equal(body.ToJson(), imported.Body.ToJson());
            var elements = imported.Body.Blocks[0].Attrs!.Value.GetProperty("elements");
            Assert.Equal(JsonSerializer.Serialize(normalized), JsonSerializer.Serialize(BlockElements.Normalize(elements)));
            Assert.DoesNotContain("np-custom-css-", imported.Body.ToJson(), StringComparison.Ordinal);
        }

        // 缓存父容器命中后仍逐请求收集深层样式，并对重复元素样式去重。
        var cached = new BlockTree { Blocks = [new Block { Type = "tests/elements-cache", Children = body.Blocks }] };
        await RequestAsync(site, "PUT", path, users.Admin, new { body = cached });
        var before = CachedContainer.Calls;
        var cold = await site.SendAsync("/shared-elements", Ct);
        var afterCold = CachedContainer.Calls;
        var warm = await site.SendAsync("/shared-elements", Ct);
        Assert.Equal(before + 1, afterCold);
        Assert.Equal(afterCold, CachedContainer.Calls);
        foreach (var response in new[] { cold, warm })
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            AssertRendered(response.Body, groupScope, linkScope);
        }
    }

    private static void AssertRendered(string html, (string ClassName, string Stylesheet) groupScope, (string ClassName, string Stylesheet) linkScope)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var group = Assert.Single(document.QuerySelectorAll(".elements-group"));
        Assert.Contains(groupScope.ClassName, group.ClassList);
        Assert.NotNull(group.QuerySelector("h2"));
        Assert.NotNull(group.QuerySelector("a[href=\"/inside\"]"));
        Assert.NotNull(group.QuerySelector(".np-button"));
        Assert.DoesNotContain(groupScope.ClassName, document.QuerySelector(".elements-sibling")!.ClassList);
        foreach (var name in new[] { ".elements-paragraph", ".elements-plugin", ".elements-root" })
        {
            Assert.Contains(linkScope.ClassName, document.QuerySelector(name)!.ClassList);
        }
        Assert.Equal("a", document.QuerySelector(".elements-root")!.LocalName);
        Assert.Contains(document.QuerySelector(".elements-legacy")!.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
        Assert.DoesNotContain(document.QuerySelector(".elements-default")!.ClassList, static name => name.StartsWith("np-custom-css-", StringComparison.Ordinal));
        Assert.DoesNotContain("has-link-color", document.QuerySelector(".elements-hover")!.ClassList);
        var css = string.Join('\n', document.QuerySelectorAll("style").Select(static element => element.TextContent));
        Assert.Equal(1, css.Split(groupScope.Stylesheet, StringSplitOptions.None).Length - 1);
        Assert.Equal(1, css.Split(linkScope.Stylesheet, StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("unsafe-elements", css, StringComparison.Ordinal);
        Assert.DoesNotContain("#987654", css, StringComparison.Ordinal);
        Assert.DoesNotContain("#fedcba", css, StringComparison.Ordinal);
    }

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>清单注册隐含能力、旧属性兼容以及真实根链接。</summary>
    public sealed class ElementsPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var manifest in new[]
            {
                """{"name":"tests/elements-enabled","title":"元素插件","attributes":{"text":{"type":"richtext"}},"content":{"kind":"inline","attribute":"text"},"supports":{"color":{"link":true,"heading":true,"button":true}}}""",
                """{"name":"tests/elements-legacy","title":"旧元素插件","attributes":{"text":{"type":"richtext"},"elements":{"type":"object"}},"content":{"kind":"inline","attribute":"text"}}""",
                """{"name":"tests/elements-default","title":"缺省插件","attributes":{"text":{"type":"richtext"}},"content":{"kind":"inline","attribute":"text"}}""",
            })
            {
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
            shell.Blocks.Add(BlockManifestReader.Read("""{"name":"tests/elements-root","title":"根链接","supports":{"color":{"link":true,"heading":false,"button":false}}}""", null) with { Render = BlockRender.With<RootLink>() });
            shell.Blocks.Add("tests/elements-cache", builder => builder.Title("元素缓存容器").Content(BlockContent.Blocks()).Cache(new BlockCache()).RenderWith<CachedContainer>());
        }
    }

    /// <summary>实际根链接消费通用包装器。</summary>
    public sealed class RootLink : BlockRenderer
    {
        /// <inheritdoc />
        public override ValueTask<Html> RenderAsync(BlockRenderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(new Html("<a" + context.Wrapper() + " href=\"/root\">根链接</a>"));
        }
    }

    /// <summary>记录缓存父容器的实际渲染次数。</summary>
    public sealed class CachedContainer : BlockRenderer
    {
        private static int _calls;
        /// <summary>实际渲染次数。</summary>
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
