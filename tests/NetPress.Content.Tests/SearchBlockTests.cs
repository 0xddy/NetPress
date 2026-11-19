using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个站点贯通搜索表单布局、真实搜索、无障碍脚本与公开迁移。</summary>
public sealed class SearchBlockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 搜索四种布局提交真实查询且动态迁移不固化运行时状态()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var registry = services.GetRequiredService<IBlockRegistry>();
        Assert.Equal(CoreBlocks.Names.Order(StringComparer.Ordinal), registry.All.Select(static definition => definition.Name).Order(StringComparer.Ordinal));
        Assert.Equal(registry.All.Count, registry.All.Select(static definition => definition.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(registry.All, static definition => definition.Name == "core/search");
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:search {"anchor":"search-outside","align":"left","className":"search-scene","label":"<strong>寻找</strong><script>alert(1)</script>","buttonText":"<em>开始</em><img src=x onerror=alert(1)>","placeholder":"输入 \"词\" <>&","buttonPosition":"button-outside","width":65,"widthUnit":"%","query":{"keep":"a&b","count":2,"flag":true,"off":false,"q":"hijacked","s":"hijacked","nested":{"bad":1},"list":[1],"nil":null},"future":{"keep":7},"metadata":{"name":"搜索入口","bindings":{"future":{"source":"future/source","args":{"key":"scene"}}}},"style":{"border":{"radius":"8px","width":"2px","color":"#123456","style":"solid"},"color":{"background":"#abcdef","text":"#654321","future":"color-kept"},"typography":{"fontSize":"21px"},"future":{"keep":8}}} /-->
            <!-- wp:search {"label":"","buttonText":"","buttonPosition":"button-inside","style":{"border":{"radius":"8px","width":"2px","color":"#123456","style":"solid"}}} /-->
            <!-- wp:search {"showLabel":false,"buttonPosition":"no-button","query":{"post_type":"page"},"style":{"color":{"background":"#abcdef","text":"#654321"}}} /-->
            <!-- wp:search {"buttonPosition":"button-only","buttonUseIcon":true,"tagName":"search"} /-->
            <!-- wp:search {"buttonPosition":"button-only"} /-->
            <!-- wp:search {"buttonPosition":"future-position","tagName":"script"} /-->
            <!-- wp:search /-->
            """);
        Assert.Equal(7, tree.Blocks.Count);
        Assert.All(tree.Blocks, static block => Assert.Equal("core/search", block.Type));
        Assert.True(tree.Blocks[0].Attrs!.Value.TryGetProperty("wpBindingDeclarations", out _));
        Assert.Equal("left", tree.Blocks[0].GetString("align"));
        Assert.False(tree.Blocks[0].Attrs!.Value.TryGetProperty("textAlign", out _));
        Assert.False(tree.Blocks[0].Attrs!.Value.TryGetProperty("blockWidth", out _));
        var persisted = await SaveAsync("搜索场景", "search-scene", tree);
        var response = await site.SendAsync("/search-scene", Ct);
        Assert.Equal(200, response.StatusCode);
        using var page = Parse(response.Body);
        var roots = page.QuerySelectorAll(".np-block-search");
        Assert.Equal(7, roots.Length);
        var ids = roots.Select(static root => root.QuerySelector("input[type=search]")!.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        foreach (var root in roots)
        {
            var form = root.LocalName == "form" ? root : root.QuerySelector("form")!;
            Assert.Equal("get", form.GetAttribute("method"), ignoreCase: true);
            Assert.Equal("/search", form.GetAttribute("action"));
            var input = form.QuerySelector("input[type=search]")!;
            Assert.Equal("q", input.GetAttribute("name"));
            Assert.True(input.HasAttribute("required"));
            Assert.Equal(input.Id, form.QuerySelector("label")!.GetAttribute("for"));
            Assert.Null(root.QuerySelector("script, [onerror], img"));
        }
        Assert.Equal("search-outside", roots[0].Id);
        Assert.Contains("search-scene", roots[0].ClassList);
        Assert.NotNull(roots[0].QuerySelector("label strong"));
        Assert.NotNull(roots[0].QuerySelector("button em"));
        Assert.Equal("输入 \"词\" <>&", roots[0].QuerySelector("input")!.GetAttribute("placeholder"));
        Assert.Contains("width:65%", roots[0].QuerySelector(".wp-block-search__inside-wrapper")!.GetAttribute("style"), StringComparison.Ordinal);
        foreach (var control in roots[0].QuerySelectorAll("input[type=search], button"))
        {
            Assert.Contains("border-width:2px", control.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("border-color:#123456", control.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("border-radius:8px", control.GetAttribute("style"), StringComparison.Ordinal);
        }
        Assert.DoesNotContain("border-", roots[0].GetAttribute("style") ?? "", StringComparison.Ordinal);
        var hidden = roots[0].QuerySelectorAll("input[type=hidden]").ToDictionary(static field => field.GetAttribute("name")!, static field => field.GetAttribute("value"));
        Assert.Equal(5, hidden.Count);
        Assert.Equal("a&b", hidden["keep"]);
        Assert.Equal("2", hidden["count"]);
        Assert.Equal("1", hidden["flag"]);
        Assert.Equal("", hidden["off"]);
        Assert.Equal("", hidden["nil"]);
        var inside = roots[1].QuerySelector(".wp-block-search__inside-wrapper")!;
        Assert.Contains("border-width:2px", inside.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("border-radius:calc(8px + 4px)", inside.GetAttribute("style"), StringComparison.Ordinal);
        foreach (var control in roots[1].QuerySelectorAll("input, button"))
        {
            Assert.Contains("border-radius:8px", control.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("border-width", control.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("border-color", control.GetAttribute("style"), StringComparison.Ordinal);
        }
        Assert.Contains("screen-reader-text", roots[1].QuerySelector("label")!.ClassList);
        Assert.NotEmpty(roots[1].QuerySelector("label")!.TextContent);
        Assert.Equal("", roots[1].QuerySelector("button")!.TextContent);
        Assert.Null(roots[2].QuerySelector("button"));
        Assert.Contains("background-color:#abcdef", roots[2].QuerySelector("input")!.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("color:#654321", roots[2].QuerySelector("input")!.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("screen-reader-text", roots[2].QuerySelector("label")!.ClassList);
        foreach (var root in roots.Skip(3).Take(2))
        {
            Assert.Contains("wp-block-search__searchfield-hidden", root.ClassList);
            var input = root.QuerySelector("input")!;
            var button = root.QuerySelector("button")!;
            Assert.Equal("true", input.GetAttribute("aria-hidden"));
            Assert.Equal("-1", input.GetAttribute("tabindex"));
            Assert.Equal("false", button.GetAttribute("aria-expanded"));
            Assert.Equal(input.Id, button.GetAttribute("aria-controls"));
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.NotEmpty(button.GetAttribute("aria-label")!);
        }
        Assert.Equal("search", roots[3].LocalName);
        Assert.NotNull(roots[3].QuerySelector("svg[aria-hidden=true]"));
        Assert.Equal("form", roots[5].LocalName);
        Assert.Contains("wp-block-search__button-outside", roots[5].ClassList);
        var fallback = roots[6].QuerySelector("label")!.TextContent;
        Assert.Contains(fallback, new[] { "Search", "搜索" });
        Assert.Equal(fallback, roots[6].QuerySelector("button")!.TextContent);
        var script = Assert.Single(page.QuerySelectorAll("script"), static element => element.TextContent.Contains("npSearchReady", StringComparison.Ordinal));
        Assert.NotEmpty(script.GetAttribute("nonce")!);

        // 同一站点真实 GET 搜索只返回匹配的已发布内容，并回显当前词。
        await SaveAsync("NeedleScene 已发布", "search-found", BlockTree.FromText("命中的正文"));
        await SaveAsync("NeedleScene 草稿", "search-draft", BlockTree.FromText("草稿正文"), ContentStatus.Draft);
        await SaveAsync("NeedleScene 页面", "search-page", BlockTree.FromText("匹配的页面"), type: "page");
        await SaveAsync("不匹配内容", "search-unrelated", BlockTree.FromText("其它正文"));
        var queryTree = new BlockTree { Blocks = [tree.Blocks[6], new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { inherit = true }), Children = [new Block { Type = "core/post-template", Children = [new Block { Type = "core/post-title" }] }] }] };
        var template = "<main>{% blocks '" + queryTree.ToJson() + "' %}</main>";
        Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/search.liquid", template, Ct)).Vetoed);
        var results = await site.SendAsync(roots[0].GetAttribute("action") + "?q=NeedleScene&keep=a%26b", Ct);
        Assert.Equal(200, results.StatusCode);
        using (var document = Parse(results.Body))
        {
            Assert.Equal("NeedleScene", document.QuerySelector("main input[type=search]")!.GetAttribute("value"));
            Assert.Contains("NeedleScene 已发布", document.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
            Assert.Contains("NeedleScene 页面", document.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("NeedleScene 草稿", document.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("不匹配内容", document.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
        }
        var pageType = roots[2].QuerySelector("input[type=hidden][name=post_type]")!.GetAttribute("value");
        var pagesOnly = await site.SendAsync("/search?q=NeedleScene&post_type=" + Uri.EscapeDataString(pageType!), Ct);
        Assert.Equal(200, pagesOnly.StatusCode);
        using (var document = Parse(pagesOnly.Body))
        {
            Assert.Contains("NeedleScene 页面", document.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("NeedleScene 已发布", document.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
        }
        Assert.Equal(404, (await site.SendAsync("/search?q=NeedleScene&post_type=missing", Ct)).StatusCode);
        using (var preview = Parse((await renderer.RenderBlockAsync(tree.Blocks[3], new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
        {
            Assert.Null(preview.QuerySelector("script"));
            Assert.Equal("", preview.QuerySelector("input")!.GetAttribute("value"));
        }

        // 搬移生成样式不能吞掉作者额外写在外层的同名 CSS 覆盖。
        var styled = new HtmlBlockConverter().Convert("""
            <!-- wp:search {"customCss":"color:#102030;border-width:5px;font-size:33px","style":{"color":{"text":"#654321"},"typography":{"fontSize":"21px"},"border":{"width":"2px"}}} /-->
            """);
        var styledAttrs = styled.Blocks[0].Attrs!.Value.EnumerateObject().ToDictionary(static field => field.Name, static field => field.Value);
        styledAttrs["className"] = JsonSerializer.SerializeToElement("has-text-color has-border-color");
        var styledBlock = new Block { Type = "core/search", Attrs = JsonSerializer.SerializeToElement(styledAttrs) };
        using (var custom = Parse((await renderer.RenderBlockAsync(styledBlock, new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
        {
            var root = custom.QuerySelector(".np-block-search")!;
            Assert.Contains("has-text-color", root.ClassList);
            Assert.Contains("has-border-color", root.ClassList);
            Assert.Contains("color:#102030", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("border-width:5px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("font-size:33px", root.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("color:#654321", root.QuerySelector("button")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("font-size:21px", root.QuerySelector("input")!.GetAttribute("style"), StringComparison.Ordinal);
        }

        // 动态公开内容只有配置；分别保留和移除私有树回导同站。
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == "search-scene");
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(7, markup.Split("<!-- wp:search", StringSplitOptions.None).Length - 1);
        Assert.Equal(7, markup.Split("/-->", StringSplitOptions.None).Length - 1);
        foreach (var runtime in new[] { "<form", "<input", "np-search-", "npSearchReady", "wpBindingDeclarations" })
            Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
        foreach (var privateTree in new[] { true, false })
        {
            var imported = new XDocument(exported);
            var importedItem = Assert.Single(imported.Descendants("item"));
            if (!privateTree)
                importedItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            var slug = privateTree ? "search-private-restored" : "search-public-restored";
            importedItem.Element(wp + "post_id")!.Value = "0";
            importedItem.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(imported.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value }, Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            var restored = (await contents.FindAsync("post", slug, Ct))!;
            Assert.Equal(tree.Blocks.Count, restored.Body.Blocks.Count);
            Assert.False(restored.Body.Blocks[0].Attrs!.Value.TryGetProperty("textAlign", out _));
            Assert.False(restored.Body.Blocks[0].Attrs!.Value.TryGetProperty("blockWidth", out _));
            for (var i = 0; i < tree.Blocks.Count; i++)
            {
                Assert.Equal("core/search", restored.Body.Blocks[i].Type);
                if (persisted.Body.Blocks[i].Attrs is not { } attrs)
                    continue;
                foreach (var attr in attrs.EnumerateObject())
                    Assert.True(restored.Body.Blocks[i].Attrs!.Value.TryGetProperty(attr.Name, out var value) && JsonElement.DeepEquals(attr.Value, value), slug + ": " + attr.Name);
            }
            using var reopened = Parse((await site.SendAsync("/" + slug, Ct)).Body);
            Assert.Equal(7, reopened.QuerySelectorAll(".np-block-search").Length);
        }

        async Task<Content> SaveAsync(string title, string slug, BlockTree body, string status = ContentStatus.Published, string type = "post")
        {
            var saved = await contents.SaveAsync(new ContentDraft(type) { Title = title, Slug = slug, Body = body, Status = status, AuthorId = users.Admin.GetUserId()!.Value }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }
    }

    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}
