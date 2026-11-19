using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming.Liquid;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个站点集中验证容器、同根区块与图库表格的作者能力、目标拆分和完整迁移。</summary>
public sealed class BlockContainerAuthoringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Typography = ["customFontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "textTransform", "textDecoration", "letterSpacing"];

    [Fact]
    public async Task 容器同根与图库表格作者能力贯通真实正文预览访客与四种完整迁移()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ContainerPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using (var identityScope = site.CreateScope())
        {
            var db = identityScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var identity = await db.Sites.SingleAsync(Ct);
            identity.Name = "同根动态站点";
            identity.Description = "同根动态副标题";
            await db.SaveChangesAsync(Ct);
            identityScope.ServiceProvider.GetRequiredService<SiteSnapshotProvider>().Refresh();
        }
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        var body = CreateBody();
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "容器作者集中场景", slug = "container-authoring", status = "published", body }, StatusCodes.Status201Created);
        var path = $"/api/v1/content/post/{created.GetProperty("id").GetInt64()}";
        var reopened = await RequestAsync(site, "GET", path, users.Admin);
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = body });
        var unsafeTablePreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new
        {
            tree = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/table","attrs":{"caption":"<em onclick='attack()'>安全图注</em><script>attack()</script>","borderRadius":{"all":"99px"},"rows":[{"cells":["<strong onclick='attack()'>安全单元格</strong><a href='javascript:attack()'>链接</a><script>attack()</script>"]}]}}]}""")
        });
        var page = await site.SendAsync("/container-authoring", Ct);
        using var pageDocument = new HtmlParser().ParseDocument(page.Body);
        var stylesheet = await site.SendAsync(pageDocument.QuerySelector("link#np-styles")!.GetAttribute("href")!, Ct);

        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var stored = (await store.GetAsync(created.GetProperty("id").GetInt64(), Ct))!;
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == "container-authoring");
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        var backup = item.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Element(wp + "meta_value")!.Value;
        var imports = new List<(bool Private, bool AllowCss, WxrImportReport Report, Content? Content)>();
        foreach (var usePrivate in new[] { true, false })
        {
            foreach (var allowCss in new[] { true, false })
            {
                var incoming = new XDocument(exported);
                var incomingItem = incoming.Descendants("item").Single();
                var slug = $"containers-{usePrivate}-{allowCss}".ToLowerInvariant();
                incomingItem.Element(wp + "post_id")!.Value = "0";
                incomingItem.Element(wp + "post_name")!.Value = slug;
                if (!usePrivate)
                    incomingItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream,
                    new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value, AllowCustomCss = allowCss }, Ct);
                imports.Add((usePrivate, allowCss, report, await store.FindAsync("post", slug, Ct)));
            }
        }

        var importedPages = new List<(bool AllowCss, string Html)>();
        foreach (var imported in imports)
            importedPages.Add((imported.AllowCss, (await site.SendAsync("/" + imported.Content!.Slug, Ct)).Body));

        // 缓存命中和比例重置也先收集结果，随后集中断言。
        await RequestAsync(site, "PUT", path, users.Admin, new { body = new BlockTree { Blocks = [new Block { Type = "tests/container-cache", Children = body.Blocks }] } });
        var before = CachedContainer.Calls;
        var cold = await site.SendAsync("/container-authoring", Ct);
        var afterCold = CachedContainer.Calls;
        var warm = await site.SendAsync("/container-authoring", Ct);
        var afterWarm = CachedContainer.Calls;
        // 完整正文包含实时 embed，父 HTML 按既定契约绕过缓存；静态样式子树另核命中。
        var cacheableBody = new BlockTree
        {
            Blocks = [new Block { Type = "tests/container-cache", Children = body.Blocks.Where(static block => block.Type != "core/embed").ToArray() }],
        };
        await RequestAsync(site, "PUT", path, users.Admin, new { body = cacheableBody });
        var beforeStatic = CachedContainer.Calls;
        var staticCold = await site.SendAsync("/container-authoring", Ct);
        var afterStaticCold = CachedContainer.Calls;
        var staticWarm = await site.SendAsync("/container-authoring", Ct);
        var afterStaticWarm = CachedContainer.Calls;
        var resetBody = JsonNode.Parse(body.ToJson())!;
        var coverAttrs = resetBody["blocks"]![2]!["attrs"]!.AsObject();
        coverAttrs["aspectRatio"] = "auto";
        var autoPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = BlockTree.Parse(resetBody.ToJsonString()) });
        coverAttrs.Remove("aspectRatio");
        coverAttrs.Remove("customFontSize");
        var resetPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = BlockTree.Parse(resetBody.ToJsonString()) });
        coverAttrs["fontSize"] = "xl";
        var presetPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = BlockTree.Parse(resetBody.ToJsonString()) });

        Assert.Equal(CoreBlocks.Names.Count, registry.All.Count(static definition => definition.Name.StartsWith("core/", StringComparison.Ordinal)));
        Assert.Null(new BlockSupports().DefaultControls);
        Assert.Null(BlockSupports.None.DefaultControls);
        foreach (var name in new[] { "core/group", "core/columns", "core/column", "core/cover" })
        {
            var supports = registry.Find(name)!.Supports;
            var rest = Assert.Single(definitions.EnumerateArray(), value => value.GetProperty("name").GetString() == name).GetProperty("supports");
            foreach (var flag in new[] { "fontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "textTransform", "textDecoration", "letterSpacing", "padding", "blockGap", "textColor", "shadow" })
                Assert.True(rest.GetProperty(flag).GetBoolean(), name + ":" + flag);
            Assert.True(supports.FontSize && supports.FontFamily && supports.FontWeight && supports.FontStyle && supports.LineHeight && supports.TextTransform && supports.TextDecoration && supports.LetterSpacing);
            Assert.True(supports.Padding && supports.BlockGap && supports.TextColor && supports.Shadow);
            Assert.Equal(name != "core/cover", supports.Gradients);
            Assert.Equal(name != "core/cover", supports.BackgroundColor);
            Assert.Equal(name != "core/columns", supports.Layout);
            Assert.Equal(name == "core/columns", supports.BlockGapAxes);
            Assert.Equal(name == "core/cover", supports.AspectRatio);
            foreach (var (key, expected) in new[] { ("gradients", supports.Gradients), ("backgroundColor", supports.BackgroundColor), ("layout", supports.Layout), ("blockGapAxes", supports.BlockGapAxes), ("aspectRatio", supports.AspectRatio), ("layoutJustification", supports.LayoutJustification) })
                Assert.Equal(expected, rest.GetProperty(key).GetBoolean());
            Assert.Equal(name != "core/cover", supports.LayoutJustification);
            Assert.Equal(new[] { "color", "width", "style", "radius" }, supports.BorderControls);
            Assert.Equal(new[] { "fontSize" }, supports.DefaultControls!["typography"]);
            Assert.Equal(new[] { "padding", "margin", "blockGap" }, supports.DefaultControls["spacing"]);
            Assert.Equal(new[] { "color", "radius", "style", "width" }, supports.DefaultControls["border"]);
            if (name == "core/cover")
            {
                Assert.Empty(supports.DefaultControls["color"]);
                Assert.Equal(new[] { "heading" }, supports.DefaultControls["elements"]);
                Assert.Equal(new[] { "aspectRatio", "minHeight" }, supports.DefaultControls["dimensions"]);
            }
            else
            {
                Assert.Equal(new[] { "background", "text" }, supports.DefaultControls["color"]);
            }
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(supports.DefaultControls), rest.GetProperty("defaultControls")));
        }
        var sharedChecks = new List<Action>
        {
            () => AssertRootSupports(registry, definitions),
            () => AssertGalleryTableSupports(registry, definitions),
        };
        var plugin = registry.Find("tests/container-manifest")!.Supports;
        Assert.True(plugin.Gradients && plugin.AspectRatio && plugin.BlockGapAxes && plugin.Layout && !plugin.LayoutJustification);
        Assert.True(plugin.FontFamily && plugin.FontWeight && plugin.FontStyle && plugin.TextTransform && plugin.TextDecoration && plugin.LetterSpacing);
        Assert.Empty(plugin.DefaultControls!["typography"]);
        Assert.Equal(new[] { "margin", "blockGap" }, plugin.DefaultControls["spacing"]);
        Assert.False(plugin.DefaultControls.ContainsKey("color"));
        var plain = BlockManifestReader.Read("""{"name":"tests/plain-priority","title":"原生别名优先级","supports":{"typography":{"fontFamily":false,"__experimentalFontFamily":true}}}""", null);
        Assert.False(plain.Supports.FontFamily);
        var scalar = BlockManifestReader.Read("""{"name":"tests/scalar-gap","title":"标量间隔","supports":{"spacing":{"blockGap":true}}}""", null).Supports;
        Assert.True(scalar.BlockGap);
        Assert.False(scalar.BlockGapAxes);
        var axes = BlockManifestReader.Read("""{"name":"tests/array-gap","title":"双轴间隔","supports":{"spacing":{"blockGap":["horizontal","vertical"]},"typography":{"__experimentalWritingMode":true}}}""", null).Supports;
        Assert.True(axes.BlockGap && axes.BlockGapAxes && axes.WritingMode);
        var writing = BlockManifestReader.Read("""{"name":"tests/writing-priority","title":"竖排别名优先级","supports":{"typography":{"writingMode":false,"__experimentalWritingMode":true}}}""", null).Supports;
        Assert.False(writing.WritingMode);
        foreach (var response in new[] { created, reopened })
            Assert.Equal(body.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());
        Assert.Equal(body.ToJson(), stored.Body.ToJson());
        Assert.Equal(body.ToJson(), backup);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, stylesheet.StatusCode);
        Assert.Contains(".np-columns{display:flex;flex-wrap:wrap;gap:2em;box-sizing:border-box}", stylesheet.Body, StringComparison.Ordinal);
        Assert.Contains(":where(.np-columns.has-background){padding:1.25em 2.375em}", stylesheet.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-container", stylesheet.Body, StringComparison.Ordinal);
        sharedChecks.Add(() => AssertGalleryTableStylesheet(stylesheet.Body));
        sharedChecks.Add(AssertGalleryTableTheme);
        sharedChecks.Add(AssertNativeGalleryTable);
        sharedChecks.Add(() =>
        {
            var html = PreviewHtml(unsafeTablePreview);
            using var document = new HtmlParser().ParseDocument(html);
            Assert.Equal("安全单元格", document.QuerySelector("td strong")!.TextContent);
            Assert.Equal("安全图注", document.QuerySelector("figcaption em")!.TextContent);
            foreach (var forbidden in new[] { "onclick", "javascript:", "<script", "border-radius:99px" })
                Assert.DoesNotContain(forbidden, html, StringComparison.OrdinalIgnoreCase);
        });
        foreach (var importedPage in importedPages)
        {
            sharedChecks.Add(() => AssertGalleryTableRendered(importedPage.Html, importedPage.AllowCss));
            sharedChecks.Add(() =>
            {
                using var document = new HtmlParser().ParseDocument(importedPage.Html);
                AssertVideoFrames(document);
            });
        }
        foreach (var html in new[] { page.Body, PreviewHtml(preview), cold.Body, warm.Body })
        {
            AssertRendered(html);
            sharedChecks.Add(() => AssertGalleryTableRendered(html, true));
        }
        Assert.Equal(StatusCodes.Status200OK, cold.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, warm.StatusCode);
        Assert.Equal(before + 1, afterCold);
        Assert.Equal(afterCold + 1, afterWarm);
        Assert.Equal(beforeStatic + 1, afterStaticCold);
        Assert.Equal(afterStaticCold, afterStaticWarm);
        sharedChecks.Add(() =>
        {
            foreach (var response in new[] { staticCold, staticWarm })
            {
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                using var document = new HtmlParser().ParseDocument(response.Body);
                foreach (var selector in new[] { ".containers-group", ".containers-column" })
                {
                    var layoutClass = document.QuerySelector(selector)!.ClassList.Single(value => value.StartsWith("np-layout-", StringComparison.Ordinal));
                    Assert.Matches(Regex.Escape("." + layoutClass) + @"(?:>\*)?\{", response.Body);
                }
            }
        });
        foreach (var result in new[] { autoPreview, resetPreview })
        {
            using var document = new HtmlParser().ParseDocument(result.GetProperty("html").GetString()!);
            var cover = document.QuerySelector(".containers-cover")!;
            Assert.DoesNotContain("has-aspect-ratio", cover.ClassList);
            Assert.Contains("min-height:320px", cover.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.DoesNotContain("height:unset", cover.GetAttribute("style")!, StringComparison.Ordinal);
        }
        using (var document = new HtmlParser().ParseDocument(resetPreview.GetProperty("html").GetString()!))
            Assert.Contains("has-default-cover-font", document.QuerySelector(".containers-cover")!.ClassList);
        using (var document = new HtmlParser().ParseDocument(presetPreview.GetProperty("html").GetString()!))
        {
            var cover = document.QuerySelector(".containers-cover")!;
            Assert.DoesNotContain("has-default-cover-font", cover.ClassList);
            Assert.Contains("font-size:var(--np-font-size-xl)", cover.GetAttribute("style")!, StringComparison.Ordinal);
        }
        foreach (var type in new[] { "group", "columns", "column", "cover", "list-item", "buttons", "video", "embed", "site-title", "site-tagline", "gallery", "table" })
            Assert.Contains("<!-- wp:" + type, markup, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:column", markup, StringComparison.Ordinal);
        var migrationChecks = new List<Action>();
        foreach (var imported in imports)
        {
            Assert.Equal(1, imported.Report.Contents);
            Assert.Empty(imported.Report.Problems);
            Assert.NotNull(imported.Content);
            if (imported.Private)
            {
                Assert.Equal(WithCssPermission(body, imported.AllowCss).ToJson(), imported.Content.Body.ToJson());
                continue;
            }
            var restored = imported.Content.Body;
            for (var index = 0; index < 3; index++)
            {
                var expectedContainer = body.Blocks[index];
                var actualContainer = restored.Blocks[index];
                migrationChecks.Add(() => AssertContainer(expectedContainer, actualContainer, imported.AllowCss));
            }
        }
        foreach (var imported in imports.Where(static value => !value.Private))
        {
            for (var index = 10; index < body.Blocks.Count; index++)
            {
                var expected = body.Blocks[index];
                var actual = imported.Content!.Body.Blocks[index];
                migrationChecks.Add(() => AssertRootMigration(expected, actual, imported.AllowCss));
            }
        }
        migrationChecks.Add(() => AssertGalleryTablePublic(markup));
        migrationChecks.Add(() => AssertRootPublic(markup));
        migrationChecks.Add(() => AssertPublicProjection(markup));
        // 原场景的缓存计数与整站导出先核完，再创建追加文章，避免夹具相互污染。
        var remainingChecks = await VerifyRemainingSharedTargetsAsync(site, users.Admin);
        Assert.Multiple(sharedChecks.Concat(migrationChecks).Concat(remainingChecks).ToArray());
    }

    /// <summary>沿同一站点补齐动态日期、特色图、导航与主题文本流的真实作者链。</summary>
    /// <param name="site">复用当前集中验收站点。</param>
    /// <param name="author">执行作者请求的已授权用户。</param>
    /// <returns>交由原场景集中执行的断言。</returns>
    private static async Task<List<Action>> VerifyRemainingSharedTargetsAsync(TestSite site, ClaimsPrincipal author)
    {
        var checks = new List<Action>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", author)).GetProperty("items");
        foreach (var name in new[] { "core/post-date", "core/post-featured-image", "core/navigation" })
        {
            var supports = site.Services.GetRequiredService<IBlockRegistry>().Find(name)!.Supports;
            var rest = definitions.EnumerateArray().Single(value => value.GetProperty("name").GetString() == name).GetProperty("supports");
            checks.Add(() =>
            {
                var defaults = rest.TryGetProperty("defaultControls", out var value) ? value : JsonSerializer.SerializeToElement<object?>(null);
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(supports.DefaultControls), defaults));
            });
            if (name == "core/post-date")
            {
                checks.Add(() => Assert.True(rest.GetProperty("gradients").GetBoolean()));
                checks.Add(() => Assert.Equal(new[] { "color", "width", "style", "radius" }, supports.BorderControls));
                checks.Add(() => Assert.Equal(new[] { "radius", "color", "width", "style" }, supports.DefaultControls!["border"]));
            }
            else if (name == "core/post-featured-image")
            {
                checks.Add(() => Assert.True(rest.GetProperty("padding").GetBoolean()));
                checks.Add(() => Assert.Equal(new[] { "top", "right", "bottom", "left" }, supports.Margin));
                checks.Add(() => Assert.True(supports.Shadow));
                checks.Add(() => Assert.Equal(new[] { "top", "right", "bottom", "left" }, rest.GetProperty("margin").EnumerateArray().Select(static value => value.GetString())));
            }
            else
            {
                checks.Add(() => Assert.True(rest.GetProperty("blockGap").GetBoolean()));
                checks.Add(() => Assert.Equal(new[] { "wide", "full" }, supports.Align));
                checks.Add(() => Assert.Equal(new[] { "wide", "full" }, rest.GetProperty("align").EnumerateArray().Select(static value => value.GetString())));
                checks.Add(() => Assert.Equal(new[] { "blockGap" }, supports.DefaultControls!["spacing"]));
            }
        }

        // 上传真实 PNG；特色图沿当前文章上下文解析，不在动态块中硬塞静态 img。
        var (uploadBody, uploadType) = ApiClient.Multipart("file", "remaining-targets.png", ApiClient.Pixel, "image/png", ("alt", "特色图真实替代文字"));
        var upload = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = uploadBody, ContentType = uploadType, User = author }, Ct);
        checks.Add(() => Assert.Equal(StatusCodes.Status201Created, upload.StatusCode));
        var mediaId = ApiClient.Json(upload).GetProperty("id").GetInt64();
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var menu = (await store.SaveAsync(new ContentDraft(NavigationContent.Type)
        {
            Title = "共享导航原件",
            Slug = "remaining-shared-menu",
            Status = ContentStatus.Published,
            AuthorId = author.GetUserId(),
            Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/navigation-link","id":"shared-menu-link","attrs":{"label":"共享菜单链接","url":"/shared-target"}}]}"""),
        }, Ct)).Content!;
        var linkTarget = (await store.SaveAsync(new ContentDraft("page")
        {
            Title = "导航真实目标页",
            Slug = "remaining-link-target",
            Status = ContentStatus.Published,
            AuthorId = author.GetUserId(),
            Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"导航目标页"}}]}"""),
        }, Ct)).Content!;
        var json = JsonNode.Parse("""
            {"v":1,"future":{"keep":[null,"动态未知"]},"blocks":[
              {"type":"core/post-date","id":"remaining-date-id","attrs":{"anchor":"remaining-date","className":"remaining-date","wpDateFormat":"Y-m-d","customGradient":"linear-gradient(90deg,#123456,#abcdef)","borderTop":{"width":"2px","style":"solid","color":"#123456"},"borderRight":{"width":"3px","style":"dashed","color":"#234567"},"borderBottom":{"width":"4px","style":"dotted","color":"#345678"},"borderLeft":{"width":"5px","style":"solid","color":"#456789"},"borderRadius":{"topLeft":"6px","topRight":"7px","bottomRight":"8px","bottomLeft":"9px"},"customCss":"&{opacity:0.81}","metadata":{"vendor":{"keep":[true,"日期"]}}},"bindings":{"datetime":{"source":"netpress/content","args":{"key":"date"}}}},
              {"type":"core/post-date"},
              {"type":"core/post-featured-image","attrs":{"anchor":"remaining-image-wide","className":"remaining-image-wide","align":"wide","size":"full","isLink":true,"border":{"width":"3px","color":"#345678"},"borderRadius":{"all":"10px"},"shadow":"1px 2px 3px #123456","customCss":"&{opacity:0.82}","metadata":{"vendor":{"keep":[true,"图片"]}}}},
              {"type":"core/post-featured-image","attrs":{"anchor":"remaining-image-full","className":"remaining-image-full","align":"full","size":"full"}},
              {"type":"core/navigation","id":"remaining-nav-id","attrs":{"anchor":"remaining-nav-wide","align":"wide","overlayMenu":"never","blockGap":"small","customBlockGap":"21px","layout":{"type":"flex","orientation":"horizontal","justifyContent":"right","flexWrap":"nowrap"},"customCss":"&{opacity:0.83}","metadata":{"vendor":{"keep":[true,"导航"]}}},"children":[{"type":"core/navigation-link","id":"remaining-link-id","attrs":{"label":"内联导航链接","url":"/inline-target","kind":"custom","anchor":"remaining-link","description":"身份不变"}},{"type":"core/navigation-submenu","attrs":{"label":"子菜单","url":"/submenu"},"children":[{"type":"core/navigation-link","attrs":{"label":"内层链接","url":"/nested-target"}}]}]},
              {"type":"core/navigation","attrs":{"anchor":"remaining-nav-full","align":"full","overlayMenu":"never","layout":{"type":"flex"}}},
              {"type":"core/paragraph","attrs":{"anchor":"remaining-inherited","text":"主题文本流继承"}},
              {"type":"core/paragraph","attrs":{"anchor":"remaining-local","text":"局部覆盖主题","textIndent":"3em","textColumns":2,"writingMode":"horizontal-tb"}}
            ]}
            """)!;
        // 本站绑定常量与导入后的公共声明使用相同来源，不依赖硬编码别名。
        json["blocks"]![0]!["bindings"]!["datetime"]!["source"] = BlockBindingSources.Content;
        json["blocks"]![5]!["attrs"]!["ref"] = menu.Id;
        json["blocks"]![4]!["children"]![0]!["attrs"]!["targetId"] = linkTarget.Id;
        json["blocks"]![4]!["children"]![0]!["attrs"]!["entityType"] = "page";
        json["blocks"]![4]!["children"]![0]!["attrs"]!["kind"] = "post-type";
        json["blocks"]![4]!["children"]![0]!["attrs"]!["url"] = "/" + linkTarget.Slug;
        foreach (var index in new[] { 2, 3 })
        {
            var attrs = json["blocks"]![index]!["attrs"]!.AsObject();
            foreach (var (side, value) in new[] { ("Top", "11px"), ("Right", "12px"), ("Bottom", "13px"), ("Left", "14px") })
            {
                attrs["customPadding" + side] = value;
                attrs["customMargin" + side] = value;
            }
        }
        var body = BlockTree.Parse(json.ToJsonString());
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", author,
            new { title = "剩余共享作者链", slug = "remaining-shared-targets", status = "published", featuredMediaId = mediaId, publishedAt = "2025-06-18T04:05:06Z", body }, StatusCodes.Status201Created);
        var id = created.GetProperty("id").GetInt64();
        var reopened = await RequestAsync(site, "GET", $"/api/v1/content/post/{id}", author);
        var stored = (await store.GetAsync(id, Ct))!;
        foreach (var result in new[] { created, reopened })
            checks.Add(() => Assert.Equal(body.ToJson(), BlockTree.Parse(result.GetProperty("body").GetRawText()).ToJson()));
        checks.Add(() => Assert.Equal(body.ToJson(), stored.Body.ToJson()));
        checks.Add(() => Assert.Equal(mediaId, stored.FeaturedMediaId));
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", author, new { tree = body, context = new { contentId = id, contentType = "post" } });
        var visitor = await site.SendAsync("/remaining-shared-targets", Ct);
        foreach (var html in new[] { PreviewHtml(preview), visitor.Body })
            AddRemainingRenderedChecks(checks, html);

        // 设置经过真实存储和主题运行时；nested typography 与显式平面值/null 的优先级都留证据。
        var theme = JsonSerializer.Deserialize<JsonElement>("""
            {"styles":{"typography":{"textIndent":"1em","textColumns":3,"writingMode":"vertical-rl"},"blocks":{
              "core/paragraph":{"typography":{"textIndent":"2em","textColumns":4,"writingMode":"vertical-lr"},"textIndent":"1.5em","textColumns":null},
              "core/post-date":{"typography":{"textIndent":"4px","writingMode":"vertical-rl"}},
              "core/post-featured-image":{"margin":"16px"},
              "core/navigation":{"blockGap":"26px"},
              "core/heading":{"textIndent":"url(/unsafe-flow)","textColumns":0,"writingMode":"sideways-unsafe"}
            }}}
            """);
        var savedTheme = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora", new ThemeSettings { Styles = theme }, Ct);
        checks.Add(() => Assert.False(savedTheme.Vetoed, string.Join("；", savedTheme.Messages)));
        var themedVisitor = await site.SendAsync("/remaining-shared-targets", Ct);
        using (var themedDocument = new HtmlParser().ParseDocument(themedVisitor.Body))
        {
            var css = await site.SendAsync(themedDocument.QuerySelector("link#np-styles")!.GetAttribute("href")!, Ct);
            checks.Add(() => Assert.Equal(StatusCodes.Status200OK, css.StatusCode));
            checks.Add(() => Assert.Contains("text-indent:1em", css.Body, StringComparison.Ordinal));
            checks.Add(() => Assert.Contains("column-count:3", css.Body, StringComparison.Ordinal));
            checks.Add(() => Assert.Contains("writing-mode:vertical-rl", css.Body, StringComparison.Ordinal));
            checks.Add(() => Assert.Contains(".np-post-date{text-indent:4px;writing-mode:vertical-rl}", css.Body, StringComparison.Ordinal));
            checks.Add(() => Assert.Contains(".np-post-featured-image{margin:16px}", css.Body, StringComparison.Ordinal));
            checks.Add(() => Assert.Contains(".np-navigation{--np-style-block-gap:26px}", css.Body, StringComparison.Ordinal));
            checks.Add(() =>
            {
                var rule = Regex.Match(css.Body, @"(?m)^\.np-block-paragraph\{([^}]+)\}").Groups[1].Value;
                Assert.Contains("text-indent:1.5em", rule, StringComparison.Ordinal);
                Assert.Contains("writing-mode:vertical-lr", rule, StringComparison.Ordinal);
                Assert.DoesNotContain("column-count", rule, StringComparison.Ordinal);
                Assert.DoesNotContain("text-indent:2em", rule, StringComparison.Ordinal);
            });
            foreach (var unsafeValue in new[] { "unsafe-flow", "column-count:0", "sideways-unsafe" })
                checks.Add(() => Assert.DoesNotContain(unsafeValue, css.Body, StringComparison.Ordinal));
            var inherited = themedDocument.QuerySelector("#remaining-inherited")!.GetAttribute("style") ?? "";
            var local = themedDocument.QuerySelector("#remaining-local")!.GetAttribute("style") ?? "";
            checks.Add(() => Assert.DoesNotContain("text-indent", inherited, StringComparison.Ordinal));
            foreach (var declaration in new[] { "text-indent:3em", "column-count:2", "writing-mode:horizontal-tb" })
                checks.Add(() => Assert.Contains(declaration, local, StringComparison.Ordinal));
        }

        using var output = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == stored.Slug);
        var selectedSlugs = new HashSet<string>(StringComparer.Ordinal) { stored.Slug, menu.Slug, linkTarget.Slug };
        exported.Descendants("item").Where(element => !selectedSlugs.Contains(element.Element(wp + "post_name")?.Value ?? "")).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        checks.Add(() => Assert.DoesNotContain("<time", markup, StringComparison.Ordinal));
        checks.Add(() => Assert.DoesNotContain("<img", markup, StringComparison.Ordinal));
        checks.Add(() => Assert.Contains("<!-- wp:post-date /-->", markup, StringComparison.Ordinal));
        var publicTree = new HtmlBlockConverter().Convert(markup);
        checks.Add(() => Assert.Equal(body.Blocks.Count, publicTree.Blocks.Count));
        foreach (var index in new[] { 0, 2, 3, 4, 5 })
        {
            var original = body.Blocks[index];
            var nativeMatch = Regex.Matches(markup, @"<!-- wp:[\w-]+ (?<attrs>\{.*?\}) /-->").Cast<Match>()
                .FirstOrDefault(match => match.Groups["attrs"].Value.Contains(original.GetString("anchor")!, StringComparison.Ordinal));
            if (index != 4)
                checks.Add(() => Assert.NotNull(nativeMatch));
        }
        // 直接核原生 style JSON，防止以本站平面私有字段冒充公共投影。
        var dateComment = Regex.Match(markup, @"<!-- wp:post-date (?<attrs>\{.*?\}) /-->").Groups["attrs"].Value;
        checks.Add(() =>
        {
            var attrs = JsonSerializer.Deserialize<JsonElement>(dateComment);
            Assert.Equal("Y-m-d", attrs.GetProperty("format").GetString());
            Assert.Equal("linear-gradient(90deg,#123456,#abcdef)", attrs.GetProperty("style").GetProperty("color").GetProperty("gradient").GetString());
            Assert.Equal("2px", attrs.GetProperty("style").GetProperty("border").GetProperty("top").GetProperty("width").GetString());
            Assert.True(attrs.GetProperty("metadata").GetProperty("bindings").TryGetProperty("datetime", out _));
        });
        var imageComment = Regex.Match(markup, @"<!-- wp:post-featured-image (?<attrs>\{.*?\}) /-->").Groups["attrs"].Value;
        checks.Add(() =>
        {
            var attrs = JsonSerializer.Deserialize<JsonElement>(imageComment);
            Assert.Equal("wide", attrs.GetProperty("align").GetString());
            Assert.Equal("11px", attrs.GetProperty("style").GetProperty("spacing").GetProperty("padding").GetProperty("top").GetString());
            Assert.Equal("14px", attrs.GetProperty("style").GetProperty("spacing").GetProperty("margin").GetProperty("left").GetString());
        });
        foreach (var usePrivate in new[] { true, false })
        {
            foreach (var allowCss in new[] { true, false })
            {
                var incoming = new XDocument(exported);
                var incomingItem = incoming.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == stored.Slug);
                var slug = $"remaining-{usePrivate}-{allowCss}".ToLowerInvariant();
                // 四个权限/格式组合是独立来源；相同来源 ID 的重复导入应按产品契约幂等跳过。
                incoming.Root!.Element("channel")!.Element(wp + "base_site_url")!.Value = $"https://{slug}.example.test";
                incomingItem.Element(wp + "post_name")!.Value = slug;
                incoming.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == menu.Slug).Element(wp + "post_name")!.Value = slug + "-menu";
                incoming.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == linkTarget.Slug).Element(wp + "post_name")!.Value = slug + "-target";
                if (!usePrivate)
                    incoming.Descendants(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream,
                    new WxrImportOptions { FallbackAuthorId = author.GetUserId()!.Value, AllowCustomCss = allowCss }, Ct);
                var imported = await store.FindAsync("post", slug, Ct);
                checks.Add(() => Assert.Empty(report.Problems));
                checks.Add(() => Assert.NotNull(imported));
                if (imported is null)
                    continue;
                var importedMenu = (await store.FindAsync(NavigationContent.Type, slug + "-menu", Ct))!;
                var importedTarget = (await store.FindAsync("page", slug + "-target", Ct))!;
                var expectedJson = JsonNode.Parse(body.ToJson())!;
                expectedJson["blocks"]![5]!["attrs"]!["ref"] = importedMenu.Id;
                expectedJson["blocks"]![4]!["children"]![0]!["attrs"]!["targetId"] = importedTarget.Id;
                var expectedBody = BlockTree.Parse(expectedJson.ToJsonString());
                // 三个动态块未登记 customCss，它是惰性的未知属性；实际 CSS 权限仍由上方已登记容器场景验证。
                if (usePrivate)
                {
                    checks.Add(() => Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(expectedBody.ToJson()), JsonSerializer.Deserialize<JsonElement>(imported.Body.ToJson())),
                        $"完整私有迁移 AllowCustomCss={allowCss}：预期 {expectedBody.ToJson()}；实际 {imported.Body.ToJson()}"));
                }
                else
                {
                    AddRemainingMigrationChecks(checks, expectedBody, imported.Body);
                }
                var importedPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", author,
                    new { tree = imported.Body, context = new { contentId = imported.Id, contentType = "post", draft = new { featuredMediaId = mediaId } } });
                AddRemainingRenderedChecks(checks, PreviewHtml(importedPreview));
                // 当前片段携带文章、导航和目标页，不携带附件；恢复媒体上下文后核动态特色图访客结果。
                await store.SaveAsync(imported.ToDraft() with { FeaturedMediaId = mediaId }, Ct);
                var importedVisitor = await site.SendAsync("/" + slug, Ct);
                AddRemainingRenderedChecks(checks, importedVisitor.Body);
                checks.Add(() => Assert.Equal(StatusCodes.Status200OK, importedVisitor.StatusCode));
            }
        }
        return checks;
    }

    /// <summary>分别收集共享目标断言，单个边界失败不遮蔽其他区块。</summary>
    /// <param name="checks">原场景的集中断言收集器。</param>
    /// <param name="html">实际预览或访客页面的渲染结果。</param>
    private static void AddRemainingRenderedChecks(List<Action> checks, string html)
    {
        checks.Add(() =>
        {
            using var document = new HtmlParser().ParseDocument(html);
            var date = document.QuerySelector("#remaining-date")!;
            Assert.Equal("2025-06-18", date.QuerySelector("time")!.TextContent);
            var style = date.GetAttribute("style")!;
            foreach (var declaration in new[] { "background-image:linear-gradient(90deg,#123456,#abcdef)", "border-top-width:2px", "border-right-width:3px", "border-bottom-width:4px", "border-left-width:5px", "border-top-left-radius:6px" })
                Assert.Contains(declaration, style, StringComparison.Ordinal);
        });
        foreach (var width in new[] { "wide", "full" })
        {
            checks.Add(() =>
            {
                using var document = new HtmlParser().ParseDocument(html);
                var image = document.QuerySelector(".remaining-image-" + width)!;
                Assert.Equal("FIGURE", image.TagName);
                Assert.Contains("align" + width, image.ClassList);
                var outer = image.GetAttribute("style")!;
                foreach (var declaration in new[] { "padding-top:11px", "padding-right:12px", "padding-bottom:13px", "padding-left:14px", "margin-top:11px", "margin-right:12px", "margin-bottom:13px", "margin-left:14px" })
                    Assert.Contains(declaration, outer, StringComparison.Ordinal);
                var inner = image.QuerySelector("img")!;
                Assert.Equal("特色图真实替代文字", inner.GetAttribute("alt"));
                Assert.DoesNotContain("padding", inner.GetAttribute("style") ?? "", StringComparison.Ordinal);
                Assert.DoesNotContain("margin", inner.GetAttribute("style") ?? "", StringComparison.Ordinal);
                if (width == "wide")
                {
                    Assert.Contains("border-width:3px", inner.GetAttribute("style")!, StringComparison.Ordinal);
                    Assert.Contains("box-shadow:1px 2px 3px #123456", inner.GetAttribute("style")!, StringComparison.Ordinal);
                    Assert.DoesNotContain("box-shadow", outer, StringComparison.Ordinal);
                    Assert.DoesNotContain("border-width", outer, StringComparison.Ordinal);
                }
            });
            checks.Add(() =>
            {
                using var document = new HtmlParser().ParseDocument(html);
                var nav = document.QuerySelector("#remaining-nav-" + width)!;
                Assert.Equal("NAV", nav.TagName);
                Assert.Contains("align" + width, nav.ClassList);
                Assert.DoesNotContain("is-layout-flex", nav.ClassList);
                var list = nav.QuerySelector("ul")!;
                Assert.Contains("is-layout-flex", list.ClassList);
                Assert.Equal(width == "wide" ? "内联导航链接" : "共享菜单链接", list.QuerySelector("a .np-navigation-item__label")!.TextContent);
                Assert.DoesNotContain("gap:", nav.GetAttribute("style") ?? "", StringComparison.Ordinal);
                var layoutClass = list.ClassList.Single(value => value.StartsWith("np-layout-", StringComparison.Ordinal));
                var rule = Regex.Match(html, Regex.Escape("." + layoutClass) + @"\{([^}]+)\}").Groups[1].Value;
                if (width == "wide")
                {
                    Assert.Contains("gap:var(--np-spacing-small)", rule, StringComparison.Ordinal);
                    Assert.Contains("justify-content:flex-end", rule, StringComparison.Ordinal);
                    Assert.Contains("flex-wrap:nowrap", rule, StringComparison.Ordinal);
                    Assert.DoesNotContain("gap:21px", rule, StringComparison.Ordinal);
                }
                else
                {
                    // 默认规则须让位于主题逐轴设置，不能与局部作者间距共用正常权重。
                    Assert.DoesNotContain("gap:", rule, StringComparison.Ordinal);
                    var inheritedRule = Regex.Match(html, Regex.Escape(":where(." + layoutClass + ")") + @"\{([^}]+)\}").Groups[1].Value;
                    Assert.Equal("gap:var(--np-style-block-gap,.5em)", inheritedRule);
                }
            });
        }
    }

    /// <summary>公共 WXR 按动态配置核对，未知元数据、绑定和导航身份一并保留。</summary>
    /// <param name="checks">原场景的集中断言收集器。</param>
    /// <param name="expected">迁移前的完整作者区块树。</param>
    /// <param name="actual">公共 WXR 导入后的区块树。</param>
    private static void AddRemainingMigrationChecks(List<Action> checks, BlockTree expected, BlockTree actual)
    {
        checks.Add(() => Assert.Equal(expected.Blocks.Count, actual.Blocks.Count));
        foreach (var index in new[] { 0, 2, 3, 4, 5 })
        {
            var before = expected.Blocks[index];
            var after = actual.Blocks[index];
            checks.Add(() => Assert.Equal(before.GetString("anchor"), after.GetString("anchor")));
            checks.Add(() => Assert.Equal(before.GetString("align"), after.GetString("align")));
            if (index is 0 or 2 or 4)
            {
                checks.Add(() => Assert.True(JsonElement.DeepEquals(before.Attrs!.Value.GetProperty("metadata").GetProperty("vendor"), after.Attrs!.Value.GetProperty("metadata").GetProperty("vendor"))));
                checks.Add(() => Assert.Equal(before.GetString("customCss"), after.GetString("customCss")));
            }
            if (index is 2 or 3)
            {
                foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
                {
                    foreach (var spacing in new[] { "Padding", "Margin" })
                    {
                        var key = "custom" + spacing + side;
                        checks.Add(() => Assert.Equal(before.GetString(key), after.GetString(key)));
                    }
                }
            }
        }
        checks.Add(() => Assert.Equal("Y-m-d", actual.Blocks[0].GetString("wpDateFormat")));
        checks.Add(() => Assert.Equal(BlockBindingSources.Content, actual.Blocks[0].Bindings!["datetime"].Source));
        checks.Add(() => Assert.Equal("date", actual.Blocks[0].Bindings!["datetime"].Args!.Value.GetProperty("key").GetString()));
        checks.Add(() => Assert.Equal(expected.Blocks[5].Attrs!.Value.GetProperty("ref").GetInt64(), actual.Blocks[5].Attrs!.Value.GetProperty("ref").GetInt64()));
        checks.Add(() => Assert.True(JsonElement.DeepEquals(expected.Blocks[4].Attrs!.Value.GetProperty("layout"), actual.Blocks[4].Attrs!.Value.GetProperty("layout"))));
        checks.Add(() => Assert.Equal(expected.Blocks[4].Children[0].GetString("anchor"), actual.Blocks[4].Children[0].GetString("anchor")));
        checks.Add(() => Assert.Equal("post-type", actual.Blocks[4].Children[0].GetString("kind")));
        checks.Add(() => Assert.Equal("page", actual.Blocks[4].Children[0].GetString("entityType")));
        checks.Add(() => Assert.Equal(expected.Blocks[4].Children[0].Attrs!.Value.GetProperty("targetId").GetInt64(), actual.Blocks[4].Children[0].Attrs!.Value.GetProperty("targetId").GetInt64()));
        checks.Add(() => Assert.Equal("small", actual.Blocks[4].GetString("blockGap")));
        checks.Add(() => Assert.Equal("内联导航链接", actual.Blocks[4].Children[0].GetString("label")));
        checks.Add(() => Assert.Equal("/nested-target", actual.Blocks[4].Children[1].Children[0].GetString("url")));
    }

    private static BlockTree CreateBody()
    {
        var tree = JsonNode.Parse("""
            {"v":1,"future":{"keep":[null,"未知"]},"blocks":[
              {"type":"core/group","id":"container-group","attrs":{"className":"containers-group","tagName":"section","customGradient":"linear-gradient(90deg,#123456,#abcdef)","customBlockGap":"19px","layout":{"type":"constrained","contentSize":"620px","wideSize":"900px","justifyContent":"left"},"elements":{"link":{"color":{"text":"#123456"}},"heading":{"color":{"text":"#234567"}}}},"children":[{"type":"core/heading","attrs":{"text":"分组标题","level":2}},{"type":"core/paragraph","attrs":{"text":"<a href=\"/container-link\">分组链接</a>"}}]},
              {"type":"core/columns","attrs":{"anchor":"containers-columns-anchor","align":"wide","className":"containers-columns","verticalAlign":"center","blockGap":{"top":"13px","left":"var:preset|spacing|small"},"customGradient":"linear-gradient(120deg,#123456,#abcdef)"},"children":[{"type":"core/column","attrs":{"className":"containers-column","width":"37%","verticalAlign":"bottom","customGradient":"linear-gradient(140deg,#123456,#abcdef)","customBlockGap":"17px","layout":{"type":"flex","orientation":"vertical","verticalAlignment":"bottom","justifyContent":"center","flexWrap":"nowrap"}},"children":[{"type":"core/heading","attrs":{"text":"单栏标题","level":3}},{"type":"core/paragraph","attrs":{"text":"列内文字"}}]},{"type":"core/column","attrs":{"className":"containers-empty","width":"63%"},"children":[]}]},
              {"type":"core/cover","attrs":{"className":"containers-cover","src":"https://example.test/container-cover.png","alt":"安全封面","aspectRatio":"16/9","minHeight":"320px","customBlockGap":"23px","layout":{"type":"grid","columnCount":2},"customTextColor":"#102030"},"children":[{"type":"core/heading","attrs":{"text":"封面标题","level":2}},{"type":"core/paragraph","attrs":{"text":"封面正文"}}]},
              {"type":"core/group","attrs":{"className":"containers-sibling"},"children":[{"type":"core/paragraph","attrs":{"text":"隔离相邻内容"}}]},
              {"type":"core/columns","attrs":{"className":"containers-default"},"children":[{"type":"core/column","children":[]}]},
              {"type":"core/columns","attrs":{"className":"containers-legacy","blockGap":"small","customBlockGap":"99px"},"children":[]},
              {"type":"core/columns","attrs":{"className":"containers-unsafe","blockGap":{"top":"url(/axis)","left":"-8px"},"customGradient":"url(/unsafe-container)","customFontSize":"1px;color:red","fontFamily":"url(/unsafe-container)","border":{"width":"1px;color:red","color":"url(/unsafe-container)","style":"url(/unsafe-container)"}},"children":[]},
              {"type":"core/cover","attrs":{"className":"containers-unsafe-ratio","aspectRatio":"4/0","minHeight":"240px","customGradient":"linear-gradient(90deg,#badbad,#badbad)","customBackgroundColor":"#badbad"},"children":[]},
              {"type":"tests/container-unsupported","attrs":{"className":"containers-unsupported","text":"无能力块","customFontSize":"99px","customGradient":"linear-gradient(90deg,#badbad,#badbad)","blockGap":{"top":"44px","left":"55px"},"aspectRatio":"3/2","customPaddingTop":"88px"}},
              {"type":"tests/container-manifest","attrs":{"className":"containers-manifest","text":"插件容器能力","customGradient":"linear-gradient(30deg,#112233,#aabbcc)","aspectRatio":"3/2","blockGap":{"top":"15px","left":"21px"},"fontFamily":"serif","fontWeight":"700","fontStyle":"italic","textTransform":"uppercase","textDecoration":"underline","letterSpacing":"2px"}}
            ]}
            """)!;
        // 真实作者字段保持在四种容器上，不能因导出缺口缩减夹具。
        foreach (var node in new[] { tree["blocks"]![0]!, tree["blocks"]![1]!, tree["blocks"]![1]!["children"]![0]!, tree["blocks"]![2]! })
        {
            var attrs = node["attrs"]!.AsObject();
            var common = JsonNode.Parse("""
                {"customFontSize":"27px","fontFamily":"serif","fontWeight":"650","fontStyle":"italic","lineHeight":"1.7","textTransform":"uppercase","textDecoration":"underline","letterSpacing":"1.25px","customPaddingTop":"11px","customPaddingRight":"12px","customPaddingBottom":"13px","customPaddingLeft":"14px","border":{"width":"2px","color":"#345678","style":"solid"},"borderTop":{"width":"3px","color":"#456789","style":"dashed"},"borderRight":{"width":"4px","color":"#56789a","style":"dotted"},"borderBottom":{"width":"5px","color":"#6789ab","style":"solid"},"borderLeft":{"width":"6px","color":"#789abc","style":"solid"},"borderRadius":{"all":"7px"},"shadow":"1px 2px 3px #123456","metadata":{"name":"作者容器","plugin":{"keep":[true,"未知"]}},"futureContainer":{"preserve":true}}
                """)!.AsObject();
            foreach (var property in common)
                attrs[property.Key] = property.Value?.DeepClone();
        }
        var roots = JsonNode.Parse("""
            [
              {"type":"core/list","children":[{"type":"core/list-item","attrs":{"text":"列表<strong>重点</strong><a href=\"/root-link\">链接</a>","elements":{"link":{"color":{"text":"#123456"}}}},"children":[{"type":"core/list","attrs":{"ordered":true},"children":[{"type":"core/list-item","attrs":{"text":"嵌套<em>子项</em>"}}]}]}]},
              {"type":"core/buttons","attrs":{"layout":{"type":"flex","justifyContent":"center","orientation":"horizontal","flexWrap":"wrap"},"buttonGap":{"top":"15px","left":"21px"}},"children":[{"type":"core/button","attrs":{"text":"按钮<strong>动作</strong>","url":"/root-action"}}]},
              {"type":"core/video","attrs":{"src":"https://example.test/root.mp4","poster":"https://example.test/root.png","caption":"视频<em>说明</em>","controls":true,"autoplay":true,"loop":true,"muted":true,"playsInline":true,"preload":"metadata","align":"left","tracks":[{"src":"/root.vtt","kind":"captions","label":"中文字幕","srcLang":"zh","default":true}]}},
              {"type":"core/embed","attrs":{"url":"https://www.youtube.com/watch?v=dQw4w9WgXcQ","provider":"youtube","align":"right"}},
              {"type":"core/site-title","attrs":{"level":2,"textAlign":"center","linkTarget":"_blank","writingMode":"vertical-rl","elements":{"link":{"color":{"text":"#123456"}}}}},
              {"type":"core/site-tagline","attrs":{"level":3,"textAlign":"right","writingMode":"vertical-lr"}}
            ]
            """)!.AsArray();
        foreach (var root in roots)
        {
            var node = root!["type"]!.GetValue<string>() == "core/list" ? root["children"]![0]! : root;
            var type = node["type"]!.GetValue<string>();
            var attrs = node["attrs"]!.AsObject();
            attrs["anchor"] = "root-" + type[5..];
            attrs["className"] = "roots-" + type[5..];
            var appearance = JsonNode.Parse("""
                {"customFontSize":"27px","fontFamily":"serif","fontWeight":"650","fontStyle":"italic","lineHeight":"1.7","textTransform":"uppercase","textDecoration":"underline","letterSpacing":"1.25px","customGradient":"linear-gradient(90deg,#123456,#abcdef)","customBackgroundColor":"#abcdef","customTextColor":"#102030","border":{"width":"2px","color":"#345678","style":"solid"},"borderTop":{"width":"3px","color":"#456789","style":"dashed"},"borderRight":{"width":"4px","color":"#56789a","style":"dotted"},"borderBottom":{"width":"5px","color":"#6789ab","style":"solid"},"borderLeft":{"width":"6px","color":"#789abc","style":"solid"},"borderRadius":{"all":"7px"}}
                """)!.AsObject();
            if (type is not ("core/video" or "core/embed"))
            {
                foreach (var property in appearance)
                {
                    if (type != "core/buttons" || property.Key != "customTextColor")
                        attrs[property.Key] = property.Value?.DeepClone();
                }
            }
            foreach (var (side, size) in new[] { ("Top", "11px"), ("Right", "12px"), ("Bottom", "13px"), ("Left", "14px") })
            {
                if (type != "core/embed")
                    attrs["customPadding" + side] = size;
                if (type != "core/buttons" || side is "Top" or "Bottom")
                    attrs["customMargin" + side] = size;
            }
            tree["blocks"]!.AsArray().Add(root.DeepClone());
        }
        tree["blocks"]!.AsArray().Add(JsonNode.Parse("""
            {"type":"core/video","attrs":{"className":"roots-video-controls-off","anchor":"root-video-controls-off","src":"https://example.test/controls-off.mp4","controls":false}}
            """));
        tree["blocks"]!.AsArray().Add(JsonNode.Parse("""
            {"type":"core/video","attrs":{"className":"roots-video-empty","anchor":"root-video-empty","keepEmptyFrame":true,"playsInline":false}}
            """));
        AddGalleryTable(tree["blocks"]!.AsArray());
        return BlockTree.Parse(tree.ToJsonString());
    }

    private static void AssertContainer(Block expected, Block actual, bool allowCss)
    {
        Assert.Equal(expected.Type, actual.Type);
        Assert.Equal(expected.Children.Count, actual.Children.Count);
        var attrs = expected.Attrs!.Value;
        var checks = new List<Action>();
        foreach (var field in Typography.Concat(new[] { "anchor", "align", "className", "customPaddingTop", "customPaddingRight", "customPaddingBottom", "customPaddingLeft", "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "shadow", "metadata", "layout", "customBlockGap", "blockGap", "customGradient", "tagName", "width", "verticalAlign", "src", "alt", "aspectRatio", "minHeight", "customTextColor", "elements" }))
        {
            if (attrs.TryGetProperty(field, out var value))
            {
                checks.Add(() => Assert.True(actual.Attrs!.Value.TryGetProperty(field, out var restored) && JsonElement.DeepEquals(value, restored), $"公开迁移 AllowCustomCss={allowCss} {expected.Type} 丢失或改变 {field}：{actual.Attrs}"));
            }
        }
        for (var index = 0; index < expected.Children.Count; index++)
        {
            var child = expected.Children[index];
            var restored = actual.Children[index];
            Assert.Equal(child.Type, restored.Type);
            if (child.Type == "core/column")
            {
                checks.Add(() => AssertContainer(child, restored, allowCss));
            }
            else
            {
                Assert.Equal(child.GetString("text"), restored.GetString("text"));
                if (child.Type == "core/heading")
                    Assert.Equal(child.GetInt32("level"), restored.GetInt32("level"));
            }
        }
        Assert.Multiple(checks.ToArray());
    }

    private static string PreviewHtml(JsonElement preview) => "<style>" + string.Join('\n', preview.GetProperty("styles").EnumerateArray().Select(static value => value.GetString())) + "</style>" + preview.GetProperty("html").GetString();

    private static void AssertPublicProjection(string markup)
    {
        using var document = new HtmlParser().ParseDocument(markup);
        var columns = Assert.Single(document.QuerySelectorAll(".wp-block-columns.containers-columns"));
        Assert.Equal("containers-columns-anchor", columns.Id);
        Assert.Contains("alignwide", columns.ClassList);
        Assert.Contains("are-vertically-aligned-center", columns.ClassList);
        Assert.DoesNotContain("is-vertically-aligned-center", columns.ClassList);
        var column = Assert.Single(columns.Children, static element => element.ClassList.Contains("containers-column"));
        Assert.Contains("wp-block-column", column.ClassList);
        Assert.Contains("is-vertically-aligned-bottom", column.ClassList);
        Assert.DoesNotContain("are-vertically-aligned-bottom", column.ClassList);
        foreach (var element in document.QuerySelectorAll(".wp-block-group,.wp-block-columns,.wp-block-column,.wp-block-cover"))
            Assert.DoesNotContain(element.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal));
        var css = string.Join('\n', document.QuerySelectorAll("[style]").Select(static element => element.GetAttribute("style")))
            + string.Join('\n', document.QuerySelectorAll("style").Select(static element => element.TextContent));
        var cssSlots = new List<string> { css };
        // 注释中的原始作者字段可无损保存，标准 style 槽才是公开 CSS 投影。
        foreach (Match match in Regex.Matches(markup, @"<!-- wp:[^\s]+ (?<attrs>\{(?:(?!-->).)*\}) /?-->", RegexOptions.Singleline))
        {
            using var attrs = JsonDocument.Parse(match.Groups["attrs"].Value);
            if (attrs.RootElement.TryGetProperty("style", out var style))
                cssSlots.Add(style.GetRawText());
        }
        foreach (var slot in cssSlots)
        {
            foreach (var unsafeValue in new[] { "unsafe-container", "1px;color:red", "4/0", "url(/axis)", "-8px" })
                Assert.DoesNotContain(unsafeValue, slot, StringComparison.Ordinal);
        }
    }

    private static void AssertRendered(string html)
    {
        using var document = new HtmlParser().ParseDocument(html);
        AssertRootRendered(html);

        var group = document.QuerySelector("section.containers-group")!;
        Assert.NotNull(group);
        Assert.NotNull(group.QuerySelector("h2"));
        Assert.NotNull(group.QuerySelector("a[href='/container-link']"));
        foreach (var selector in new[] { ".containers-group", ".containers-columns", ".containers-column", ".containers-cover" })
        {
            var element = Assert.Single(document.QuerySelectorAll(selector));
            var style = element.GetAttribute("style")!;
            foreach (var declaration in new[] { "font-size:27px", "font-family:var(--np-font-family-serif)", "font-weight:650", "font-style:italic", "line-height:1.7", "text-transform:uppercase", "text-decoration:underline", "letter-spacing:1.25px", "padding-top:11px", "padding-right:12px", "padding-bottom:13px", "padding-left:14px", "border-top-width:3px", "border-right-width:4px", "border-bottom-width:5px", "border-left-width:6px", "border-radius:7px", "box-shadow:1px 2px 3px #123456" })
                Assert.Contains(declaration, style, StringComparison.Ordinal);
            Assert.Single(element.Attributes, static attribute => attribute.Name == "style");
        }
        Assert.Contains("background-image:linear-gradient(90deg,#123456,#abcdef)", group.GetAttribute("style")!, StringComparison.Ordinal);
        var column = document.QuerySelector(".containers-column")!;
        Assert.Contains("flex-basis:37%", column.GetAttribute("style")!, StringComparison.Ordinal);
        var columns = document.QuerySelector(".containers-columns")!;
        Assert.Equal("containers-columns-anchor", columns.Id);
        Assert.Contains("alignwide", columns.ClassList);
        Assert.Contains("is-vertically-aligned-center", columns.ClassList);
        Assert.Contains("row-gap:13px;column-gap:var(--np-spacing-small)", columns.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.DoesNotContain(columns.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal));
        Assert.Contains("row-gap:var(--np-spacing-small);column-gap:var(--np-spacing-small)", document.QuerySelector(".containers-legacy")!.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.DoesNotContain("gap", document.QuerySelector(".containers-default")!.GetAttribute("style") ?? "", StringComparison.Ordinal);
        var cover = document.QuerySelector(".containers-cover")!;
        Assert.Contains("has-aspect-ratio", cover.ClassList);
        Assert.DoesNotContain("has-default-cover-font", cover.ClassList);
        Assert.Contains("aspect-ratio:16/9;min-height:unset;height:unset", cover.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.DoesNotContain("min-height:320px", cover.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.Equal("https://example.test/container-cover.png", cover.QuerySelector(".np-cover__media")!.GetAttribute("src"));
        var inner = cover.QuerySelector(".np-cover__inner")!;
        Assert.Contains("is-layout-grid", inner.ClassList);
        Assert.DoesNotContain(cover.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal) || value.StartsWith("is-layout-", StringComparison.Ordinal));
        foreach (var layer in cover.QuerySelectorAll(".np-cover__media,.np-cover__overlay"))
            Assert.DoesNotContain(layer.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal) || value.StartsWith("is-layout-", StringComparison.Ordinal));
        var css = string.Join('\n', document.QuerySelectorAll("style").Select(static element => element.TextContent));
        foreach (var (element, fragment) in new[] { (group, "--np-parent-content:620px"), (column, "display:flex"), (inner, "display:grid;gap:23px;grid-template-columns:repeat(2,minmax(0,1fr))") })
        {
            var key = Assert.Single(element.ClassList, static value => value.StartsWith("np-layout-", StringComparison.Ordinal));
            var selector = "." + key + (element == group ? ">*" : "") + "{";
            var start = css.IndexOf(selector, StringComparison.Ordinal);
            Assert.True(start >= 0, "布局样式必须落在实际目标：" + selector);
            Assert.Contains(fragment, css[start..css.IndexOf('}', start)], StringComparison.Ordinal);
            Assert.DoesNotContain(key, document.QuerySelector(".containers-sibling")!.ClassList);
        }
        foreach (var selector in new[] { ".containers-unsafe", ".containers-unsupported" })
        {
            var style = document.QuerySelector(selector)!.GetAttribute("style") ?? "";
            foreach (var invalid in new[] { "unsafe-container", "url(/axis)", "-8px", "font-size", "background-image", "row-gap", "column-gap", "aspect-ratio", "padding-top:88px" })
                Assert.DoesNotContain(invalid, style, StringComparison.Ordinal);
        }
        var invalidRatio = document.QuerySelector(".containers-unsafe-ratio")!;
        Assert.DoesNotContain("has-aspect-ratio", invalidRatio.ClassList);
        Assert.Contains("min-height:240px", invalidRatio.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.DoesNotContain("badbad", html, StringComparison.Ordinal);
        var plugin = document.QuerySelector(".containers-manifest")!;
        foreach (var declaration in new[] { "background-image:linear-gradient(30deg,#112233,#aabbcc)", "aspect-ratio:3/2", "row-gap:15px;column-gap:21px", "font-family:var(--np-font-family-serif)", "font-weight:700", "font-style:italic", "text-transform:uppercase", "text-decoration:underline", "letter-spacing:2px" })
            Assert.Contains(declaration, plugin.GetAttribute("style")!, StringComparison.Ordinal);
    }

    private static void AssertRootSupports(IBlockRegistry registry, JsonElement definitions)
    {
        foreach (var type in new[] { "list-item", "buttons", "video", "embed", "site-title", "site-tagline" })
        {
            var name = "core/" + type;
            var supports = registry.Find(name)!.Supports;
            var rest = Assert.Single(definitions.EnumerateArray(), value => value.GetProperty("name").GetString() == name).GetProperty("supports");
            var text = type is not ("video" or "embed");
            foreach (var flag in new[] { "fontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "textTransform", "textDecoration", "letterSpacing", "gradients", "backgroundColor" })
                Assert.Equal(text, rest.GetProperty(flag).GetBoolean());
            Assert.Equal(text, supports.FontSize && supports.FontFamily && supports.FontWeight && supports.FontStyle && supports.LineHeight && supports.TextTransform && supports.TextDecoration && supports.LetterSpacing);
            Assert.Equal(text, supports.Gradients);
            Assert.Equal(text, supports.BackgroundColor);
            Assert.Equal(text && type != "buttons", supports.TextColor);
            Assert.Equal(supports.TextColor, rest.GetProperty("textColor").GetBoolean());
            Assert.Equal(type != "embed", supports.Padding);
            Assert.Equal(supports.Padding, rest.GetProperty("padding").GetBoolean());
            Assert.Equal(type is "site-title" or "site-tagline", supports.WritingMode);
            Assert.Equal(supports.WritingMode, rest.GetProperty("writingMode").GetBoolean());
            Assert.True(supports.Anchor);
            Assert.True(rest.GetProperty("anchor").GetBoolean());
            // B1 按原生证据启用按钮组布局；间距仍由专用 buttonGap 承载，共享间距能力保持关闭。
            Assert.Equal(type == "buttons", supports.Layout);
            Assert.False(supports.BlockGap);
            Assert.False(supports.BlockGapAxes);
            Assert.Equal(type == "buttons", rest.GetProperty("layout").GetBoolean());
            Assert.False(rest.GetProperty("blockGap").GetBoolean());
            Assert.False(rest.GetProperty("blockGapAxes").GetBoolean());
            Assert.Equal(type == "buttons" ? new[] { "top", "bottom" } : new[] { "top", "right", "bottom", "left" }, supports.Margin);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(supports.Margin), rest.GetProperty("margin")));
            Assert.Equal(text ? new[] { "color", "width", "style", "radius" } : [], supports.BorderControls);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(supports.BorderControls), rest.GetProperty("borderControls")));
            Assert.Equal(type == "buttons" ? new[] { "padding", "margin", "blockGap" } : type == "embed" ? new[] { "margin" } : [], supports.DefaultControls!["spacing"]);
            if (text)
                Assert.Equal(type == "buttons" ? new[] { "color", "width", "style", "radius" } : [], supports.DefaultControls["border"]);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(supports.DefaultControls), rest.GetProperty("defaultControls")));
            Assert.Equal(type is "list-item" or "site-title" ? new[] { "link" } : [], supports.ElementColors);
        }
    }

    private static void AssertRootMigration(Block expected, Block actual, bool allowCss)
    {
        Assert.Equal(expected.Type, actual.Type);
        Assert.Equal(expected.Children.Count, actual.Children.Count);
        var checks = new List<Action>();
        if (expected.Type == "core/table")
        {
            var expectedFields = expected.Attrs!.Value.EnumerateObject().Select(static field => field.Name).Where(field => allowCss || field != "customCss")
                .Append("footerRowCount").Append("hasFixedLayout").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var actualFields = actual.Attrs!.Value.EnumerateObject().Select(static field => field.Name).Order(StringComparer.Ordinal);
            checks.Add(() => Assert.Equal(expectedFields, actualFields));
            checks.Add(() => Assert.Equal(expected.GetInt32("footerRowCount"), actual.GetInt32("footerRowCount")));
            checks.Add(() => Assert.Equal(expected.GetBoolean("hasFixedLayout"), actual.GetBoolean("hasFixedLayout")));
        }
        if (expected.Attrs is { } attrs)
        {
            foreach (var field in attrs.EnumerateObject())
            {
                if (field.Name == "customCss" && !allowCss)
                {
                    checks.Add(() => Assert.False(actual.Attrs!.Value.TryGetProperty("customCss", out _)));
                    continue;
                }
                if (expected.Type == "core/video" && field.Name == "controls")
                {
                    // WordPress 省略默认开启的 controls，重开仍应保持开启语义。
                    checks.Add(() => Assert.Equal(expected.GetBoolean("controls", true), actual.GetBoolean("controls", true)));
                    continue;
                }
                checks.Add(() => Assert.True(actual.Attrs is { } restored && restored.TryGetProperty(field.Name, out var value) && JsonElement.DeepEquals(field.Value, value),
                    $"同根公开迁移 AllowCustomCss={allowCss} {expected.Type} {expected.GetString("className")} 丢失或改变 {field.Name}：{actual.Attrs}"));
            }
        }
        for (var index = 0; index < expected.Children.Count; index++)
        {
            var child = expected.Children[index];
            var restored = actual.Children[index];
            checks.Add(() => AssertRootMigration(child, restored, allowCss));
        }
        Assert.Multiple(checks.ToArray());
    }

    private static void AssertRootRendered(string html)
    {
        using var document = new HtmlParser().ParseDocument(html);
        foreach (var type in new[] { "list-item", "buttons", "video", "embed", "site-title", "site-tagline" })
        {
            var element = Assert.Single(document.QuerySelectorAll(".roots-" + type));
            Assert.Equal("root-" + type, element.Id);
            var style = element.GetAttribute("style")!;
            foreach (var declaration in new[] { "margin-top:11px", "margin-bottom:13px" })
                Assert.Contains(declaration, style, StringComparison.Ordinal);
            if (type != "buttons")
            {
                foreach (var declaration in new[] { "margin-right:12px", "margin-left:14px" })
                    Assert.Contains(declaration, style, StringComparison.Ordinal);
            }
            if (type != "embed")
            {
                foreach (var declaration in new[] { "padding-top:11px", "padding-right:12px", "padding-bottom:13px", "padding-left:14px" })
                    Assert.Contains(declaration, style, StringComparison.Ordinal);
            }
            if (type is not ("video" or "embed"))
            {
                foreach (var declaration in new[] { "font-size:27px", "font-family:var(--np-font-family-serif)", "font-weight:650", "font-style:italic", "line-height:1.7", "text-transform:uppercase", "text-decoration:underline", "letter-spacing:1.25px", "background-image:linear-gradient(90deg,#123456,#abcdef)", "background-color:#abcdef", "border-top-width:3px", "border-right-width:4px", "border-bottom-width:5px", "border-left-width:6px", "border-radius:7px" })
                    Assert.Contains(declaration, style, StringComparison.Ordinal);
            }
            Assert.Single(element.Attributes, static attribute => attribute.Name == "style");
        }
        var item = document.QuerySelector("li.roots-list-item")!;
        Assert.Equal("重点", item.QuerySelector("strong")!.TextContent);
        Assert.NotNull(item.QuerySelector("a[href='/root-link']"));
        Assert.Equal("子项", item.QuerySelector("ol li em")!.TextContent);
        Assert.NotNull(document.QuerySelector(".roots-buttons a[href='/root-action'] strong"));
        var buttons = document.QuerySelector(".roots-buttons")!;
        Assert.Contains("row-gap:15px;column-gap:21px", buttons.GetAttribute("style")!, StringComparison.Ordinal);
        var video = document.QuerySelector("figure.roots-video video")!;
        Assert.Equal("https://example.test/root.mp4", video.GetAttribute("src"));
        Assert.Equal("https://example.test/root.png", video.GetAttribute("poster"));
        foreach (var flag in new[] { "controls", "autoplay", "loop", "muted", "playsinline" })
            Assert.True(video.HasAttribute(flag));
        AssertVideoFrames(document);
        Assert.Equal("metadata", video.GetAttribute("preload"));
        var track = Assert.Single(video.QuerySelectorAll("track"));
        Assert.Equal("/root.vtt", track.GetAttribute("src"));
        Assert.Equal("zh", track.GetAttribute("srclang"));
        Assert.Equal("中文字幕", track.GetAttribute("label"));
        Assert.True(track.HasAttribute("default"));
        Assert.Equal("说明", document.QuerySelector(".roots-video figcaption em")!.TextContent);
        Assert.NotNull(document.QuerySelector("figure.roots-embed iframe"));
        Assert.Equal("同根动态站点", document.QuerySelector("h2.roots-site-title a")!.TextContent);
        Assert.Equal("_blank", document.QuerySelector(".roots-site-title a")!.GetAttribute("target"));
        Assert.Equal("同根动态副标题", document.QuerySelector("h3.roots-site-tagline")!.TextContent);
        Assert.Contains("writing-mode:vertical-rl", document.QuerySelector(".roots-site-title")!.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.Contains("writing-mode:vertical-lr", document.QuerySelector(".roots-site-tagline")!.GetAttribute("style")!, StringComparison.Ordinal);
    }

    /// <summary>验证公开标记保留两个视频外壳的锚点、关闭的控件和空框。</summary>
    /// <param name="document">访客页、预览或 WXR 正文的解析结果。</param>
    private static void AssertVideoFrames(IParentNode document)
    {
        var controlsOff = Assert.Single(document.QuerySelectorAll("figure.roots-video-controls-off"));
        Assert.Equal("root-video-controls-off", controlsOff.Id);
        Assert.False(Assert.Single(controlsOff.QuerySelectorAll("video")).HasAttribute("controls"));

        var emptyVideo = Assert.Single(document.QuerySelectorAll("figure.roots-video-empty"));
        Assert.Equal("root-video-empty", emptyVideo.Id);
        Assert.Empty(emptyVideo.ChildNodes);
    }

    private static void AssertRootPublic(string markup)
    {
        using var document = new HtmlParser().ParseDocument(markup);
        foreach (var type in new[] { "list-item", "buttons", "video", "embed" })
        {
            var element = Assert.Single(document.QuerySelectorAll(".roots-" + type));
            Assert.Equal(type == "list-item" ? "li" : type == "buttons" ? "div" : "figure", element.LocalName);
            Assert.Equal("root-" + type, element.Id);
            Assert.Contains("margin-top:11px", element.GetAttribute("style")!, StringComparison.Ordinal);
            var match = Regex.Match(markup, @"<!-- wp:" + type + @" (?<attrs>\{.*?\}) -->", RegexOptions.Singleline);
            Assert.True(match.Success, type);
            using var attrs = JsonDocument.Parse(match.Groups["attrs"].Value);
            Assert.Equal("11px", attrs.RootElement.GetProperty("style").GetProperty("spacing").GetProperty("margin").GetProperty("top").GetString());
        }
        AssertVideoFrames(document);
        Assert.NotNull(document.QuerySelector("figure.wp-block-video#root-video-empty"));
        var embed = document.QuerySelector(".roots-embed")!;
        Assert.Empty(embed.QuerySelectorAll("iframe,script"));
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", embed.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
        foreach (var type in new[] { "site-title", "site-tagline" })
        {
            Assert.Empty(document.QuerySelectorAll(".roots-" + type));
            var match = Regex.Match(markup, @"<!-- wp:" + type + @" (?<attrs>\{.*?\}) /-->", RegexOptions.Singleline);
            Assert.True(match.Success, type + " 必须动态自闭合保存");
            using var attrs = JsonDocument.Parse(match.Groups["attrs"].Value);
            Assert.Contains("vertical-", attrs.RootElement.GetProperty("style").GetProperty("typography").GetProperty("writingMode").GetString()!, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("同根动态", markup, StringComparison.Ordinal);
    }

    private static void AddGalleryTable(JsonArray blocks)
    {
        var additions = JsonNode.Parse("""
            [
              {"type":"core/gallery","attrs":{"className":"shared-gallery","anchor":"shared-gallery-anchor","columns":2,"imageCrop":false,"caption":"图库<em>图注</em>","blockGap":{"top":"17px","left":"var:preset|spacing|small"},"customCss":"outline:2px solid #112233"},"children":[{"type":"core/image","attrs":{"src":"https://example.test/first.png","alt":"第一张","anchor":"shared-image-first","caption":"图片<strong>一</strong>","border":{"width":"9px","color":"#ff0000","style":"solid"},"borderRadius":{"all":"10px"},"shadow":"2px 3px 4px #223344"}},{"type":"core/image","attrs":{"src":"https://example.test/second.png","alt":"第二张","anchor":"shared-image-second","caption":"图片<em>二</em>"}}]},
              {"type":"core/table","attrs":{"className":"shared-table","anchor":"shared-table-anchor","align":"center","style":"stripes","hasHeader":true,"caption":"表格<em>独立图注</em>","customCss":"outline:3px solid #223344","rows":[{"cells":["标题<strong>甲</strong>","标题乙"],"alignments":["center","right"],"spans":[{"colspan":2},null]},{"cells":["<a href=\"/table-link\">安全链接</a>","<em>合并格</em>"],"alignments":["left","right"],"spans":[null,{"rowspan":2}]},{"cells":["末行"],"alignments":["center"]}]}}
            ]
            """)!.AsArray();
        foreach (var node in additions)
        {
            var attrs = node!["attrs"]!.AsObject();
            var common = JsonNode.Parse("""
                {"customBackgroundColor":"#abcdef","customGradient":"linear-gradient(90deg,#123456,#abcdef)","border":{"width":"2px","color":"#345678","style":"solid"},"borderTop":{"width":"3px","color":"#456789","style":"dashed"},"borderRight":{"width":"4px","color":"#56789a","style":"dotted"},"borderBottom":{"width":"5px","color":"#6789ab","style":"solid"},"borderLeft":{"width":"6px","color":"#789abc","style":"solid"}}
                """)!.AsObject();
            foreach (var property in common)
                attrs[property.Key] = property.Value?.DeepClone();
            if (node["type"]!.GetValue<string>() == "core/table")
            {
                var typography = JsonNode.Parse("""
                    {"customFontSize":"27px","fontFamily":"serif","fontWeight":"650","fontStyle":"italic","lineHeight":"1.7","textTransform":"uppercase","textDecoration":"underline","letterSpacing":"1.25px","customTextColor":"#102030"}
                    """)!.AsObject();
                foreach (var property in typography)
                    attrs[property.Key] = property.Value?.DeepClone();
            }
            else
            {
                attrs["borderRadius"] = JsonNode.Parse("""{"all":"7px"}""");
            }
            foreach (var (side, value) in new[] { ("Top", "11px"), ("Right", "12px"), ("Bottom", "13px"), ("Left", "14px") })
            {
                attrs["customPadding" + side] = value;
                attrs["customMargin" + side] = value;
            }
            blocks.Add(node.DeepClone());
        }
        foreach (var (suffix, gap) in new[] { ("top", """{"top":"21px"}"""), ("left", """{"left":"var:preset|spacing|small"}"""), ("scalar", "\"small\""), ("default", "null") })
        {
            var attrs = new JsonObject { ["className"] = "shared-gallery-" + suffix };
            if (gap != "null")
                attrs["blockGap"] = JsonNode.Parse(gap);
            blocks.Add(new JsonObject { ["type"] = "core/gallery", ["attrs"] = attrs, ["children"] = new JsonArray(JsonNode.Parse("""{"type":"core/image","attrs":{"src":"https://example.test/compat.png","alt":"兼容"}}""")) });
        }
        foreach (var type in new[] { "gallery", "table" })
        {
            foreach (var mode in new[] { "width", "color-none" })
            {
                var attrs = new JsonObject
                {
                    ["className"] = "shared-" + type + "-border-" + mode,
                    ["border"] = mode == "width" ? JsonNode.Parse("""{"width":"8px"}""") : JsonNode.Parse("""{"color":"#112233","style":"none"}"""),
                    ["borderLeft"] = mode == "width" ? JsonNode.Parse("""{"width":"9px"}""") : JsonNode.Parse("""{"color":"#223344","style":"none"}""")
                };
                var block = new JsonObject { ["type"] = "core/" + type, ["attrs"] = attrs };
                if (type == "table")
                {
                    attrs["rows"] = JsonNode.Parse("""[{"cells":["默认边框"]}]""");
                }
                else
                {
                    block["children"] = JsonNode.Parse("""[{"type":"core/image","attrs":{"src":"https://example.test/border.png","alt":"边框"}}]""");
                }
                blocks.Add(block);
            }
        }
        foreach (var align in new[] { "left", "right", "wide", "full" })
            blocks.Add(JsonNode.Parse("""{"type":"core/table","attrs":{"className":"shared-table-ALIGN","align":"ALIGN","rows":[{"cells":["对齐"]}]}}""".Replace("ALIGN", align, StringComparison.Ordinal)));
    }

    private static BlockTree WithCssPermission(BlockTree tree, bool allowCss)
    {
        var json = JsonNode.Parse(tree.ToJson())!;
        if (!allowCss)
            RemoveCss(json);
        return BlockTree.Parse(json.ToJsonString());

        static void RemoveCss(JsonNode node)
        {
            if (node is JsonObject record)
            {
                record.Remove("customCss");
                foreach (var child in record.Select(static item => item.Value).OfType<JsonNode>())
                    RemoveCss(child);
            }
            else if (node is JsonArray array)
            {
                foreach (var child in array.OfType<JsonNode>())
                    RemoveCss(child);
            }
        }
    }

    private static void AssertGalleryTableSupports(IBlockRegistry registry, JsonElement definitions)
    {
        foreach (var name in new[] { "core/gallery", "core/table" })
        {
            var table = name == "core/table";
            var supports = registry.Find(name)!.Supports;
            var rest = Assert.Single(definitions.EnumerateArray(), value => value.GetProperty("name").GetString() == name).GetProperty("supports");
            foreach (var flag in new[] { "fontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "textTransform", "textDecoration", "letterSpacing", "textColor" })
                Assert.Equal(table, rest.GetProperty(flag).GetBoolean());
            Assert.Equal(table, supports.FontSize && supports.FontFamily && supports.FontWeight && supports.FontStyle && supports.LineHeight && supports.TextTransform && supports.TextDecoration && supports.LetterSpacing);
            Assert.Equal(table, supports.TextColor);
            Assert.True(supports.BackgroundColor && supports.Gradients && supports.Padding && supports.Anchor);
            foreach (var flag in new[] { "backgroundColor", "gradients", "padding", "anchor" })
                Assert.True(rest.GetProperty(flag).GetBoolean(), name + ":" + flag);
            Assert.False(supports.Layout);
            Assert.False(rest.GetProperty("layout").GetBoolean());
            Assert.Equal(!table, supports.BlockGap && supports.BlockGapAxes);
            Assert.Equal(!table, rest.GetProperty("blockGap").GetBoolean());
            Assert.Equal(!table, rest.GetProperty("blockGapAxes").GetBoolean());
            Assert.Equal(new[] { "top", "right", "bottom", "left" }, supports.Margin);
            Assert.Equal(table ? new[] { "color", "width", "style" } : new[] { "color", "width", "style", "radius" }, supports.BorderControls);
            Assert.Equal(table ? new[] { "background", "text" } : [], supports.DefaultControls!["color"]);
            Assert.Equal(table ? new[] { "color", "width", "style" } : new[] { "color", "radius" }, supports.DefaultControls["border"]);
            Assert.Equal(table ? [] : new[] { "blockGap" }, supports.DefaultControls["spacing"]);
            if (table)
            {
                Assert.Equal(new[] { "fontSize" }, supports.DefaultControls["typography"]);
                Assert.Equal(new[] { "left", "center", "right", "wide", "full" }, supports.Align);
            }
            else
            {
                Assert.False(supports.DefaultControls.ContainsKey("typography"));
            }
            foreach (var (key, value) in new[] { ("margin", JsonSerializer.SerializeToElement(supports.Margin)), ("borderControls", JsonSerializer.SerializeToElement(supports.BorderControls)), ("align", JsonSerializer.SerializeToElement(supports.Align)), ("defaultControls", JsonSerializer.SerializeToElement(supports.DefaultControls)) })
                Assert.True(JsonElement.DeepEquals(value, rest.GetProperty(key)), name + ":" + key);
        }
    }

    private static void AssertGalleryTableRendered(string html, bool allowCss)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var gallery = Assert.Single(document.QuerySelectorAll("figure.shared-gallery"));
        var shell = Assert.Single(document.QuerySelectorAll("figure.np-block-table.shared-table"));
        var table = Assert.Single(shell.QuerySelectorAll(":scope>table.np-table"));
        Assert.Equal("shared-gallery-anchor", gallery.Id);
        Assert.Equal("shared-table-anchor", shell.Id);
        Assert.Contains("is-style-stripes", shell.ClassList);
        Assert.Contains("aligncenter", shell.ClassList);

        foreach (var target in new[] { gallery, shell })
        {
            var style = target.GetAttribute("style")!;
            foreach (var (side, size) in new[] { ("top", "11px"), ("right", "12px"), ("bottom", "13px"), ("left", "14px") })
            {
                Assert.Contains("padding-" + side + ":" + size, style, StringComparison.Ordinal);
                Assert.Contains("margin-" + side + ":" + size, style, StringComparison.Ordinal);
            }
            Assert.Single(target.Attributes, static attribute => attribute.Name == "style");
        }
        foreach (var target in new[] { gallery, table })
        {
            var style = target.GetAttribute("style")!;
            foreach (var fragment in new[] { "background-color:#abcdef", "background-image:linear-gradient(90deg,#123456,#abcdef)", "border-color:#345678", "border-width:2px", "border-style:solid", "border-top-width:3px", "border-right-width:4px", "border-bottom-width:5px", "border-left-width:6px" })
                Assert.Contains(fragment, style, StringComparison.Ordinal);
            Assert.Equal(allowCss, target.ClassList.Contains("has-custom-css"));
            Assert.Equal(allowCss, style.Contains("outline:", StringComparison.Ordinal));
        }
        foreach (var fragment in new[] { "font-size:27px", "font-family:var(--np-font-family-serif)", "font-weight:650", "font-style:italic", "line-height:1.7", "text-transform:uppercase", "text-decoration:underline", "letter-spacing:1.25px" })
            Assert.Contains(fragment, shell.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.Contains("color:#102030", table.GetAttribute("style")!, StringComparison.Ordinal);
        foreach (var fragment in new[] { "color:", "background", "border", "outline:" })
            Assert.DoesNotContain(fragment, shell.GetAttribute("style")!, StringComparison.Ordinal);
        foreach (var fragment in new[] { "padding-", "margin-", "border-radius", "font-", "line-height", "letter-spacing", "text-decoration", "text-transform" })
            Assert.DoesNotContain(fragment, table.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.Null(table.GetAttribute("id"));
        Assert.DoesNotContain("shared-table", table.ClassList);
        Assert.Equal("独立图注", shell.QuerySelector(":scope>figcaption em")!.TextContent);
        Assert.Null(shell.QuerySelector(":scope>figcaption")!.GetAttribute("style"));
        Assert.Null(table.QuerySelector("caption,figcaption"));
        Assert.Equal("甲", table.QuerySelector("thead th strong")!.TextContent);
        Assert.Equal("2", table.QuerySelector("thead th")!.GetAttribute("colspan"));
        Assert.Contains("has-text-align-center", table.QuerySelector("thead th")!.ClassList);
        Assert.Equal("2", table.QuerySelector("tbody tr td:nth-child(2)")!.GetAttribute("rowspan"));
        Assert.NotNull(table.QuerySelector("td.has-text-align-left a[href='/table-link']"));
        Assert.Equal("合并格", table.QuerySelector("td.has-text-align-right em")!.TextContent);
        Assert.Contains("row-gap:17px;column-gap:var(--np-spacing-small)", gallery.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.Contains("border-radius:7px", gallery.GetAttribute("style")!, StringComparison.Ordinal);
        Assert.DoesNotContain("font-size", gallery.GetAttribute("style")!, StringComparison.Ordinal);
        var images = gallery.QuerySelectorAll(":scope>figure.np-image");
        Assert.Equal(new[] { "shared-image-first", "shared-image-second" }, images.Select(static image => image.Id));
        Assert.Equal(new[] { "https://example.test/first.png", "https://example.test/second.png" }, images.Select(static image => image.QuerySelector("img")!.GetAttribute("src")));
        var imageStyle = images[0].QuerySelector("img")!.GetAttribute("style")!;
        foreach (var fragment in new[] { "border-width:9px", "border-radius:10px", "box-shadow:2px 3px 4px #223344" })
            Assert.Contains(fragment, imageStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("#345678", imageStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("border", images[0].GetAttribute("style") ?? "", StringComparison.Ordinal);
        Assert.Equal("一", images[0].QuerySelector("figcaption strong")!.TextContent);
        Assert.Equal("二", images[1].QuerySelector("figcaption em")!.TextContent);
        Assert.Equal("图注", gallery.QuerySelector(":scope>figcaption em")!.TextContent);
        foreach (var (suffix, present, absent) in new[] { ("top", "row-gap:21px", "column-gap"), ("left", "column-gap:var(--np-spacing-small)", "row-gap"), ("scalar", "row-gap:var(--np-spacing-small);column-gap:var(--np-spacing-small)", "99px") })
        {
            var style = document.QuerySelector(".shared-gallery-" + suffix)!.GetAttribute("style")!;
            Assert.Contains(present, style, StringComparison.Ordinal);
            Assert.DoesNotContain(absent, style, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("gap", document.QuerySelector(".shared-gallery-default")!.GetAttribute("style") ?? "", StringComparison.Ordinal);
        foreach (var type in new[] { "gallery", "table" })
        {
            foreach (var mode in new[] { "width", "color-none" })
            {
                var shellWithBorder = document.QuerySelector(".shared-" + type + "-border-" + mode)!;
                var target = type == "table" ? shellWithBorder.QuerySelector("table")! : shellWithBorder;
                var style = target.GetAttribute("style")!;
                Assert.DoesNotContain("solid", style, StringComparison.Ordinal);
                if (mode == "width")
                {
                    Assert.Contains("border-width:8px", style, StringComparison.Ordinal);
                    Assert.Contains("border-left-width:9px", style, StringComparison.Ordinal);
                    Assert.DoesNotContain("border-style", style, StringComparison.Ordinal);
                }
                else
                {
                    Assert.Contains("border-color:#112233", style, StringComparison.Ordinal);
                    Assert.Contains("border-style:none", style, StringComparison.Ordinal);
                    Assert.Contains("border-left-color:#223344", style, StringComparison.Ordinal);
                    Assert.Contains("border-left-style:none", style, StringComparison.Ordinal);
                }
            }
        }
        foreach (var align in new[] { "left", "right", "wide", "full" })
            Assert.Contains("align" + align, document.QuerySelector("figure.shared-table-" + align)!.ClassList);
    }

    private static void AssertGalleryTablePublic(string markup)
    {
        using var document = new HtmlParser().ParseDocument(markup);
        foreach (var type in new[] { "gallery", "table" })
        {
            var shell = Assert.Single(document.QuerySelectorAll("figure.wp-block-" + type + ".shared-" + type));
            Assert.Equal("shared-" + type + "-anchor", shell.Id);
            var match = Regex.Match(markup, @"<!-- wp:" + type + @" (?<attrs>\{.*?\}) -->", RegexOptions.Singleline);
            Assert.True(match.Success);
            using var attrs = JsonDocument.Parse(match.Groups["attrs"].Value);
            var style = attrs.RootElement.GetProperty("style");
            Assert.Equal("11px", style.GetProperty("spacing").GetProperty("padding").GetProperty("top").GetString());
            Assert.Equal("14px", style.GetProperty("spacing").GetProperty("margin").GetProperty("left").GetString());
            Assert.Equal("#abcdef", style.GetProperty("color").GetProperty("background").GetString());
            var appearance = type == "table" ? shell.QuerySelector(":scope>table")! : shell;
            Assert.Contains("border-width:2px", appearance.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("background:linear-gradient(90deg,#123456,#abcdef)", appearance.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.NotNull(shell.QuerySelector(":scope>figcaption em"));
            if (type == "table")
            {
                Assert.Equal("center", attrs.RootElement.GetProperty("align").GetString());
                Assert.Contains("is-style-stripes", shell.ClassList);

                Assert.False(attrs.RootElement.GetProperty("hasFixedLayout").GetBoolean());
                Assert.DoesNotContain("has-fixed-layout", appearance.ClassList);
                Assert.Contains("has-serif-font-family", shell.ClassList);
                Assert.DoesNotContain(appearance.ClassList, static token => token.EndsWith("-font-size", StringComparison.Ordinal) || token.EndsWith("-font-family", StringComparison.Ordinal));
                foreach (var fragment in new[] { "font-size:27px", "font-weight:650", "font-style:italic", "line-height:1.7", "text-transform:uppercase", "text-decoration:underline", "letter-spacing:1.25px" })
                    Assert.Contains(fragment, shell.GetAttribute("style")!, StringComparison.Ordinal);
                foreach (var fragment in new[] { "font-", "line-height", "letter-spacing", "text-transform", "text-decoration", "padding", "margin" })
                    Assert.DoesNotContain(fragment, appearance.GetAttribute("style")!, StringComparison.Ordinal);
                foreach (var cell in appearance.QuerySelectorAll("th,td"))
                {
                    var direction = Assert.Single(cell.ClassList, static token => token.StartsWith("has-text-align-", StringComparison.Ordinal))[15..];
                    Assert.Equal(direction, cell.GetAttribute("data-align"));
                }
                Assert.Null(shell.QuerySelector(":scope>figcaption")!.GetAttribute("style"));
                Assert.DoesNotContain(shell.QuerySelector(":scope>figcaption")!.ClassList, static token => token.Contains("color", StringComparison.Ordinal) || token.Contains("border", StringComparison.Ordinal));
                Assert.Equal("27px", style.GetProperty("typography").GetProperty("fontSize").GetString());
                Assert.NotNull(appearance.QuerySelector("thead th[colspan='2'] strong"));
                Assert.NotNull(appearance.QuerySelector("td[rowspan='2'] em"));
                Assert.Null(appearance.QuerySelector("caption,figcaption"));
            }
            else
            {
                Assert.Equal("17px", style.GetProperty("spacing").GetProperty("blockGap").GetProperty("top").GetString());
                Assert.Equal("var:preset|spacing|small", style.GetProperty("spacing").GetProperty("blockGap").GetProperty("left").GetString());
                Assert.Equal(new[] { "shared-image-first", "shared-image-second" }, shell.QuerySelectorAll(":scope>figure").Select(static image => image.Id));
            }
        }
    }

    private static void AssertGalleryTableStylesheet(string css)
    {
        // 原生把显式边框继承放在条纹默认边框之后，相同权重时仍由作者边色获胜。
        const string stripes = ".np-block-table.is-style-stripes th";
        const string explicitBorder = ".np-block-table .has-border-color";
        Assert.Contains(stripes, css, StringComparison.Ordinal);
        Assert.True(css.IndexOf(explicitBorder, StringComparison.Ordinal) > css.IndexOf(stripes, StringComparison.Ordinal));
        Assert.Contains(".np-gallery{display:grid;gap:var(--np-gallery-gap-default,var(--np-style-block-gap,.5em))", css, StringComparison.Ordinal);
        Assert.Contains(":where(.has-border-color){border-style:solid}", css, StringComparison.Ordinal);
        foreach (var side in new[] { "", "-top", "-right", "-bottom", "-left" })
        {
            foreach (var value in new[] { "color", "width" })
            {
                var property = "border" + side + "-" + value;
                var selector = ":where([style^=\"" + property + "\"],[style*=\";" + property + "\"],[style*=\"; " + property + "\"])";
                Assert.Contains(selector + "{border" + side + "-style:solid}", css, StringComparison.Ordinal);
                using var matching = new HtmlParser().ParseDocument("<figure style=\"" + property + ":" + (value == "color" ? "#123456" : "2px") + "\"></figure>");
                Assert.Single(matching.QuerySelectorAll(selector));
            }
        }
        // 与 native-table-style.css 相同：行、格继承 table 的边色/线型/宽；每边颜色保留首末行/格规则。
        using var document = new HtmlParser().ParseDocument("""<figure class="np-block-table"><table class="has-border-color" style="border-color:#345678;border-width:2px;border-style:solid;border-top-color:#456789;border-right-color:#56789a;border-bottom-color:#6789ab;border-left-color:#789abc"><thead><tr><th>头</th></tr></thead><tbody><tr><td>甲</td><td>乙</td></tr><tr><td>丙</td><td>丁</td></tr></tbody></table></figure>""");
        foreach (var (selector, declaration) in new[]
        {
            (".np-block-table .has-border-color td", "border-color:inherit"),
            (".np-block-table .has-border-color th", "border-color:inherit"),
            (".np-block-table table[style*=border-style] tr", "border-style:inherit"),
            (".np-block-table table[style*=border-width] td", "border-width:inherit;border-style:inherit"),
            (".np-block-table table[style*=border-top-color] tr:first-child th", "border-top-color:inherit"),
            (".np-block-table table[style*=border-top-color] tr:not(:first-child)", "border-top-color:currentColor"),
            (".np-block-table table[style*=border-bottom-color] tr:last-child td", "border-bottom-color:inherit"),
            (".np-block-table table[style*=border-bottom-color] tr:not(:last-child)", "border-bottom-color:currentColor"),
            (".np-block-table table[style*=border-right-color] td:last-child", "border-right-color:inherit"),
            (".np-block-table table[style*=border-left-color] td:first-child", "border-left-color:inherit")
        })
        {
            Assert.NotEmpty(document.QuerySelectorAll(selector));
            Assert.Contains(Regex.Matches(css, @"(?<selectors>[^{}]+)\{(?<declarations>[^{}]+)\}").Cast<Match>(), rule =>
                rule.Groups["selectors"].Value.Trim().Split(',').Contains(selector, StringComparer.Ordinal) && rule.Groups["declarations"].Value.Contains(declaration, StringComparison.Ordinal));
        }
    }

    private static void AssertGalleryTableTheme()
    {
        var styles = JsonSerializer.Deserialize<JsonElement>("""{"blocks":{"core/table":{"margin":"11px","padding":"12px","fontSize":"29px","fontFamily":"serif","color":"#123456","backgroundColor":"#abcdef","borderWidth":"3px","borderStyle":"dashed","borderColor":"#345678"},"core/gallery":{"padding":"13px","backgroundColor":"#fedcba","borderWidth":"4px"}}}""");
        var css = StyleCss.Compile(styles, null)!;
        var outer = Regex.Match(css, @"(?m)^\.np-block-table\{([^}]+)\}").Groups[1].Value;
        var inner = Regex.Match(css, @"(?m)^\.np-block-table>table\{([^}]+)\}").Groups[1].Value;
        Assert.Equal("margin:11px;padding:12px", outer);
        foreach (var declaration in new[] { "font-size:29px", "font-family:serif", "color:#123456", "background-color:#abcdef", "border-width:3px", "border-style:dashed", "border-color:#345678" })
            Assert.Contains(declaration, inner, StringComparison.Ordinal);
        Assert.DoesNotContain("padding", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("margin", inner, StringComparison.Ordinal);
        Assert.Contains(".np-gallery{padding:13px;background-color:#fedcba;border-width:4px}", css, StringComparison.Ordinal);
    }

    private static void AssertNativeGalleryTable()
    {
        var reader = new HtmlBlockConverter();
        var regular = Assert.Single(reader.Convert("<figure class=\"wp-block-table is-style-regular\"><table><tbody><tr><td>常规</td></tr></tbody></table></figure>").Blocks);
        Assert.Null(regular.GetString("style"));
        Assert.Null(regular.GetString("className"));
        // 无注释的经典 HTML 也从真实 figure 读取排版，不能靠注释中的 style JSON 补回。
        var classic = reader.Convert("""
            <figure class="wp-block-table alignwide native-classic is-style-stripes" id="native-classic-table" style="font-size:2em;line-height:1.8;margin-top:9px;padding-left:10px"><table style="color:#123456;border-color:#345678;border-width:3px;border-style:dashed"><tbody><tr><td>经典<strong>正文</strong></td></tr></tbody></table><figcaption>经典<em>图注</em></figcaption></figure>
            """);
        var expectedClassic = BlockTree.Parse("""
            {"v":1,"blocks":[{"type":"core/table","attrs":{"anchor":"native-classic-table","align":"wide","className":"native-classic","style":"stripes","customFontSize":"2em","lineHeight":"1.8","customMarginTop":"9px","customPaddingLeft":"10px","customTextColor":"#123456","border":{"color":"#345678","width":"3px","style":"dashed"},"hasFixedLayout":true,"rows":[{"cells":["经典<strong>正文</strong>"]}],"caption":"经典<em>图注</em>"}}]}
            """);
        AssertRootMigration(Assert.Single(expectedClassic.Blocks), Assert.Single(classic.Blocks), true);
        var tree = reader.Convert("""
            <!-- wp:gallery {"style":{"spacing":{"blockGap":{"top":"19px","left":"var:preset|spacing|small"},"padding":{"left":"14px"}},"color":{"background":"#abcdef"}}} -->
            <figure class="wp-block-gallery has-nested-images" id="native-gallery"><!-- wp:image --><figure class="wp-block-image"><img src="https://example.test/native.png" alt="原生"/></figure><!-- /wp:image --></figure><!-- /wp:gallery -->
            <!-- wp:table {"style":{"spacing":{"margin":{"top":"15px"},"padding":{"left":"16px"}},"typography":{"fontSize":"31px"},"color":{"text":"#102030"},"border":{"color":"#345678","width":"3px","style":"dashed"}}} -->
            <figure class="wp-block-table alignwide native-author is-style-stripes" id="native-table" style="margin-top:15px;padding-left:16px;font-size:31px"><table style="color:#102030;border-color:#345678;border-width:3px;border-style:dashed"><thead><tr><th colspan="2">头<strong>甲</strong></th></tr></thead><tbody><tr><td class="has-text-align-right">格<em>乙</em></td></tr></tbody></table><figcaption>原生<em>图注</em></figcaption></figure><!-- /wp:table -->
            """);
        Assert.Equal(2, tree.Blocks.Count);
        var gallery = tree.Blocks[0];
        Assert.Equal("core/gallery", gallery.Type);
        Assert.Equal("19px", gallery.Attrs!.Value.GetProperty("blockGap").GetProperty("top").GetString());
        Assert.Equal("var:preset|spacing|small", gallery.Attrs.Value.GetProperty("blockGap").GetProperty("left").GetString());
        Assert.Equal("14px", gallery.GetString("customPaddingLeft"));
        var table = tree.Blocks[1];
        Assert.Equal("core/table", table.Type);
        foreach (var (key, value) in new[] { ("anchor", "native-table"), ("align", "wide"), ("className", "native-author"), ("style", "stripes"), ("customMarginTop", "15px"), ("customPaddingLeft", "16px"), ("customFontSize", "31px"), ("customTextColor", "#102030"), ("caption", "原生<em>图注</em>") })
            Assert.Equal(value, table.GetString(key));
        Assert.True(table.GetBoolean("hasHeader"));
        var rows = table.Attrs!.Value.GetProperty("rows");
        Assert.Equal(2, rows[0].GetProperty("spans")[0].GetProperty("colspan").GetInt32());
        Assert.Equal("right", rows[1].GetProperty("alignments")[0].GetString());
        foreach (var (gap, top, left) in new[] { ("\"var:preset|spacing|small\"", "var:preset|spacing|small", "var:preset|spacing|small"), ("{\"top\":\"20px\"}", "20px", (string?)null), ("{\"left\":\"22px\"}", (string?)null, "22px") })
        {
            var native = reader.Convert("<!-- wp:gallery {\"style\":{\"spacing\":{\"blockGap\":" + gap + "}}} --><figure class=\"wp-block-gallery\"></figure><!-- /wp:gallery -->");
            var blockGap = Assert.Single(native.Blocks).Attrs!.Value.GetProperty("blockGap");
            if (blockGap.ValueKind == JsonValueKind.Object)
            {
                Assert.Equal(top, blockGap.TryGetProperty("top", out var vertical) ? vertical.GetString() : null);
                Assert.Equal(left, blockGap.TryGetProperty("left", out var horizontal) ? horizontal.GetString() : null);
            }
            else
            {
                Assert.Equal("small", blockGap.GetString());
            }
        }
    }

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>清单注册真实原生能力与缺省提示，并提供缓存父容器。</summary>
    public sealed class ContainerPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Blocks.Add(BlockManifestReader.Read("""{"name":"tests/container-manifest","title":"原生容器能力","supports":{"color":{"gradients":true},"dimensions":{"aspectRatio":true},"spacing":{"blockGap":{"sides":["horizontal","vertical"]},"__experimentalDefaultControls":{"blockGap":true,"padding":false}},"layout":{"allowJustification":false},"typography":{"__experimentalFontFamily":true,"__experimentalFontWeight":true,"__experimentalFontStyle":true,"__experimentalTextTransform":true,"__experimentalTextDecoration":true,"__experimentalLetterSpacing":true,"__experimentalDefaultControls":{}}}}""", null) with { Render = BlockRender.With<ParagraphBlock>() });
            shell.Blocks.Add(BlockManifestReader.Read("""{"name":"tests/container-unsupported","title":"未声明容器能力","attributes":{"text":{"type":"richtext"}},"content":{"kind":"inline","attribute":"text"}}""", null) with { Render = BlockRender.With<ParagraphBlock>() });
            shell.Blocks.Add("tests/container-cache", builder => builder.Title("容器缓存").Content(BlockContent.Blocks()).Cache(new BlockCache()).RenderWith<CachedContainer>());
        }
    }

    /// <summary>记录父缓存实际渲染次数。</summary>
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
