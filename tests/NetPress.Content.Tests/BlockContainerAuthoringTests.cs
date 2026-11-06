using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个站点集中验证容器与六类同根区块的作者能力、布局目标和完整迁移。</summary>
public sealed class BlockContainerAuthoringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Typography = ["customFontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "textTransform", "textDecoration", "letterSpacing"];

    [Fact]
    public async Task 容器与六类同根作者能力贯通真实正文预览访客与四种完整迁移()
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

        // 缓存命中和比例重置也先收集结果，随后集中断言。
        await RequestAsync(site, "PUT", path, users.Admin, new { body = new BlockTree { Blocks = [new Block { Type = "tests/container-cache", Children = body.Blocks }] } });
        var before = CachedContainer.Calls;
        var cold = await site.SendAsync("/container-authoring", Ct);
        var afterCold = CachedContainer.Calls;
        var warm = await site.SendAsync("/container-authoring", Ct);
        var resetBody = JsonNode.Parse(body.ToJson())!;
        var coverAttrs = resetBody["blocks"]![2]!["attrs"]!.AsObject();
        coverAttrs["aspectRatio"] = "auto";
        var autoPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = BlockTree.Parse(resetBody.ToJsonString()) });
        coverAttrs.Remove("aspectRatio");
        coverAttrs.Remove("customFontSize");
        var resetPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = BlockTree.Parse(resetBody.ToJsonString()) });
        coverAttrs["fontSize"] = "xl";
        var presetPreview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = BlockTree.Parse(resetBody.ToJsonString()) });

        Assert.Equal(94, registry.All.Count(static definition => definition.Name.StartsWith("core/", StringComparison.Ordinal)));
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
                Assert.False(supports.DefaultControls.ContainsKey("color"));
            else
                Assert.Equal(new[] { "background", "text" }, supports.DefaultControls["color"]);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(supports.DefaultControls), rest.GetProperty("defaultControls")));
        }
        AssertRootSupports(registry, definitions);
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
        Assert.Contains(".np-columns{display:flex;flex-wrap:wrap;gap:2em}", stylesheet.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-container", stylesheet.Body, StringComparison.Ordinal);
        foreach (var html in new[] { page.Body, PreviewHtml(preview), cold.Body, warm.Body })
            AssertRendered(html);
        Assert.Equal(StatusCodes.Status200OK, cold.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, warm.StatusCode);
        Assert.Equal(before + 1, afterCold);
        Assert.Equal(afterCold, CachedContainer.Calls);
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
        foreach (var type in new[] { "group", "columns", "column", "cover", "list-item", "buttons", "video", "embed", "site-title", "site-tagline" })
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
                Assert.Equal(body.ToJson(), imported.Content.Body.ToJson());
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
        migrationChecks.Add(() => AssertRootPublic(markup));
        migrationChecks.Add(() => AssertPublicProjection(markup));
        Assert.Multiple(migrationChecks.ToArray());
    }

    private static BlockTree CreateBody()
    {
        var tree = JsonNode.Parse("""
            {"v":1,"future":{"keep":[null,"未知"]},"blocks":[
              {"type":"core/group","id":"container-group","attrs":{"className":"containers-group","tagName":"section","customGradient":"linear-gradient(90deg,#123456,#abcdef)","customBlockGap":"19px","layout":{"type":"constrained","contentSize":"620px","wideSize":"900px","justifyContent":"left"},"elements":{"link":{"color":{"text":"#123456"}},"heading":{"color":{"text":"#234567"}}}},"children":[{"type":"core/heading","attrs":{"text":"分组标题","level":2}},{"type":"core/paragraph","attrs":{"text":"<a href=\"/container-link\">分组链接</a>"}}]},
              {"type":"core/columns","attrs":{"className":"containers-columns","verticalAlign":"center","blockGap":{"top":"13px","left":"var:preset|spacing|small"},"customGradient":"linear-gradient(120deg,#123456,#abcdef)"},"children":[{"type":"core/column","attrs":{"className":"containers-column","width":"37%","verticalAlign":"bottom","customGradient":"linear-gradient(140deg,#123456,#abcdef)","customBlockGap":"17px","layout":{"type":"flex","orientation":"vertical","verticalAlignment":"bottom","justifyContent":"center","flexWrap":"nowrap"}},"children":[{"type":"core/heading","attrs":{"text":"单栏标题","level":3}},{"type":"core/paragraph","attrs":{"text":"列内文字"}}]},{"type":"core/column","attrs":{"className":"containers-empty","width":"63%"},"children":[]}]},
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
            {"type":"core/video","attrs":{"className":"roots-video-controls-off","src":"https://example.test/controls-off.mp4","controls":false}}
            """));
        return BlockTree.Parse(tree.ToJsonString());
    }

    private static void AssertContainer(Block expected, Block actual, bool allowCss)
    {
        Assert.Equal(expected.Type, actual.Type);
        Assert.Equal(expected.Children.Count, actual.Children.Count);
        var attrs = expected.Attrs!.Value;
        var checks = new List<Action>();
        foreach (var field in Typography.Concat(new[] { "className", "customPaddingTop", "customPaddingRight", "customPaddingBottom", "customPaddingLeft", "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "shadow", "metadata", "layout", "customBlockGap", "blockGap", "customGradient", "tagName", "width", "verticalAlign", "src", "alt", "aspectRatio", "minHeight", "customTextColor", "elements" }))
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
            Assert.False(supports.Layout);
            Assert.False(supports.BlockGap);
            Assert.False(supports.BlockGapAxes);
            foreach (var flag in new[] { "layout", "blockGap", "blockGapAxes" })
                Assert.False(rest.GetProperty(flag).GetBoolean());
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
        if (expected.Attrs is { } attrs)
        {
            foreach (var field in attrs.EnumerateObject())
            {
                if (expected.Type == "core/video" && field.Name == "controls")
                {
                    // WordPress 省略默认开启的 controls，重开仍应保持开启语义。
                    Assert.Equal(expected.GetBoolean("controls", true), actual.GetBoolean("controls", true));
                    continue;
                }
                Assert.True(actual.Attrs is { } restored && restored.TryGetProperty(field.Name, out var value) && JsonElement.DeepEquals(field.Value, value),
                    $"同根公开迁移 AllowCustomCss={allowCss} {expected.Type} 丢失或改变 {field.Name}：{actual.Attrs}");
            }
        }
        for (var index = 0; index < expected.Children.Count; index++)
            AssertRootMigration(expected.Children[index], actual.Children[index], allowCss);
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
        Assert.False(document.QuerySelector(".roots-video-controls-off video")!.HasAttribute("controls"));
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
        Assert.False(document.QuerySelector(".roots-video-controls-off video")!.HasAttribute("controls"));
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
