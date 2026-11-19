using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Transfer;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个真实站点集中验证图片和特色图的边框阴影、正文持久化与四种迁移。</summary>
public sealed class BlockImageEffectsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 图片效果从清单贯穿真实媒体文章预览访客和公私迁移()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(BorderPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var registry = site.Services.GetRequiredService<IBlockRegistry>();
        var definitions = (await RequestAsync(site, "GET", "/api/v1/blocks", users.Admin)).GetProperty("items");
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var upload = await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "image-effects.png",
            Content = new MemoryStream(ApiClient.Pixel),
            Alt = "真实特色图",
            AuthorId = users.Admin.GetUserId(),
        }, Ct);
        var media = upload.Item!;
        var body = BlockTree.Parse("""
            {"v":1,"future":{"keep":[null,"未知"]},"blocks":[
              {"type":"core/image","id":"effects-main","attrs":{"src":"/main-effects.png","alt":"主图片","caption":"图注<strong>原样</strong>","title":"图片标题","className":"effects-main author-image","marginTop":"small","customMarginBottom":"12px","metadata":{"plugin":{"keep":true}},"aspectRatio":"4/3","width":320,"height":"180px","scale":"cover","focalPoint":{"x":0.25,"y":0.75},"link":"/image-target","linkDestination":"custom","linkTarget":"_blank","rel":"nofollow","linkClass":"author-link","duotone":["#123456","#abcdef"],"border":{"color":"var:preset|color|primary","width":"3px","style":"solid"},"borderTop":{"color":"#112233","width":"4px","style":"dashed"},"borderRight":{"color":"#223344","width":"0","style":"none"},"borderBottom":{"color":"#334455","width":"2em","style":"dotted"},"borderLeft":{"color":"#445566","width":"1rem","style":"solid"},"borderRadius":{"topLeft":"5px","topRight":"6px","bottomLeft":"7px","bottomRight":"8px"},"shadow":"var:preset|shadow|deep","futureEffect":{"keep":true}}},
              {"type":"core/post-featured-image","attrs":{"className":"effects-featured","isLink":true,"useFirstImageFromPost":true,"size":"full","border":{"color":"#abcdef","width":"2px","style":"solid"},"borderRadius":{"all":"9px"},"shadow":"inset 1px 2px 3px #123456"}},
              {"type":"core/gallery","children":[{"type":"core/image","attrs":{"src":"/gallery-effects.png","alt":"图库图片","caption":"图库图注","className":"effects-gallery","borderRadius":{"all":"10px"},"shadow":"none"}}]},
              {"type":"core/image","attrs":{"src":"/unsafe-effects.png","className":"effects-unsafe","border":{"color":"url(/unsafe-border)","width":"1px;color:red","style":"url(/unsafe-line)"},"borderRadius":{"all":"url(/unsafe-radius)"},"shadow":"url(/unsafe-shadow)"}},
              {"type":"core/image","attrs":{"src":"/declarations-effects.png","className":"effects-declarations","border":{"width":"0","style":"none"},"shadow":"1px 1px #fff;color:red"}},
              {"type":"core/image","attrs":{"src":"/decorative-effects.png","className":"effects-decorative","isDecorative":true,"alt":"","title":"装饰标题","borderRadius":{"all":"0"},"shadow":"none"}},
              {"type":"tests/border-implicit","attrs":{"text":"隐含属性","border":{"color":"#123456","width":"2px","style":"solid"},"borderTop":{"width":"0"},"borderRight":{"width":"0"},"borderBottom":{"width":"0"},"borderLeft":{"width":"0"},"borderRadius":{"all":"3px"},"shadow":"none"}},
              {"type":"tests/border-legacy","attrs":{"text":"旧属性兼容","className":"effects-legacy","border":{"color":"#abcdef","width":"1px","style":"solid"}}}
            ]}
            """);
        var created = await RequestAsync(site, "POST", "/api/v1/content/post", users.Admin,
            new { title = "图片效果集中场景", slug = "image-effects", status = "published", featuredMediaId = media.Id, body }, StatusCodes.Status201Created);
        var id = created.GetProperty("id").GetInt64();
        var reopened = await RequestAsync(site, "GET", $"/api/v1/content/post/{id}", users.Admin);
        var preview = await RequestAsync(site, "POST", "/api/v1/blocks/render", users.Admin, new { tree = body, context = new { contentId = id } });
        var page = await site.SendAsync("/image-effects", Ct);
        var store = services.GetRequiredService<IContentStore>();
        var stored = (await store.GetAsync(id, Ct))!;

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == "image-effects");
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
                var slug = $"image-effects-{usePrivate}-{allowCss}".ToLowerInvariant();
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

        // 全部站点操作结束后集中断言；迁移不得以清空作者字段的夹具掩盖既有缺口。
        Assert.NotNull(upload.Item);
        Assert.False(upload.Vetoed);
        Assert.Empty(new BlockSupports().BorderControls);
        Assert.Empty(BlockSupports.None.BorderControls);
        foreach (var (name, controls) in new (string, string[])[]
        {
            ("core/image", ["color", "width", "radius"]), ("core/post-featured-image", ["color", "width", "radius"]),
            ("tests/border-implicit", ["color", "width", "style", "radius"]), ("tests/border-legacy", []), ("tests/border-default", []),
        })
        {
            Assert.Equal(controls, registry.Find(name)!.Supports.BorderControls);
            var rest = Assert.Single(definitions.EnumerateArray(), value => value.GetProperty("name").GetString() == name);
            Assert.Equal(controls, rest.GetProperty("supports").GetProperty("borderControls").EnumerateArray().Select(static value => value.GetString()));
        }
        var shadowEnabled = new[] { "core/accordion", "core/accordion-heading", "core/accordion-item", "core/accordion-panel", "core/button", "core/column", "core/columns", "core/cover", "core/group", "core/image", "core/post-featured-image" };
        Assert.Equal(shadowEnabled, registry.All.Where(static block => block.Name.StartsWith("core/", StringComparison.Ordinal) && block.Supports.Shadow).Select(static block => block.Name).Order(StringComparer.Ordinal));
        Assert.Equal(shadowEnabled, definitions.EnumerateArray().Where(static block => block.GetProperty("name").GetString()!.StartsWith("core/", StringComparison.Ordinal) && block.GetProperty("supports").GetProperty("shadow").GetBoolean()).Select(static block => block.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        foreach (var name in new[] { "core/image", "core/post-featured-image", "tests/border-implicit" })
        {
            Assert.True(registry.Find(name)!.Supports.Shadow);
            var rest = Assert.Single(definitions.EnumerateArray(), value => value.GetProperty("name").GetString() == name);
            Assert.True(rest.GetProperty("supports").GetProperty("shadow").GetBoolean());
        }
        foreach (var name in new[] { "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "shadow" })
            Assert.Null(registry.Find("tests/border-implicit")!.Attribute(name));
        foreach (var response in new[] { created, reopened })
            Assert.Equal(body.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());
        Assert.Equal(body.ToJson(), stored.Body.ToJson());
        Assert.Equal(media.Id, stored.FeaturedMediaId);
        Assert.Equal(body.ToJson(), backup);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        foreach (var html in new[] { preview.GetProperty("html").GetString()!, page.Body })
        {
            using var document = new HtmlParser().ParseDocument(html);
            var main = Assert.Single(document.QuerySelectorAll("figure.effects-main"));
            Assert.Contains("author-image", main.ClassList);
            Assert.Contains("has-margin-top-small", main.ClassList);
            Assert.Contains("has-custom-border", main.ClassList);
            Assert.Contains("margin-bottom:12px", main.GetAttribute("style") ?? "", StringComparison.Ordinal);
            var image = Assert.Single(main.QuerySelectorAll("a.author-link > img"));
            Assert.Contains("has-border-color", image.ClassList);
            Assert.Contains("has-primary-border-color", image.ClassList);
            foreach (var declaration in BlockBorder.Declarations(body.Blocks[0].Attrs!.Value))
                Assert.Contains(declaration.Key + ":" + declaration.Value, image.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("box-shadow:var(--np-shadow-deep)", image.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("aspect-ratio:4/3", image.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("object-position:25% 75%", image.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("width:320px", image.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("height:180px", image.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Equal("图片标题", image.GetAttribute("title"));
            Assert.Equal("/image-target", image.ParentElement!.GetAttribute("href"));
            Assert.Equal("图注<strong>原样</strong>", main.QuerySelector("figcaption")!.InnerHtml);
            var featured = Assert.Single(document.QuerySelectorAll("figure.effects-featured"));
            var featuredImage = Assert.Single(featured.QuerySelectorAll("a > img"));
            Assert.Equal(media.Url, featuredImage.GetAttribute("src"));
            Assert.Equal("真实特色图", featuredImage.GetAttribute("alt"));
            Assert.Contains("border-radius:9px", featuredImage.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("box-shadow:inset 1px 2px 3px #123456", featuredImage.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("width:100%;max-width:100%;height:auto;object-fit:cover", featuredImage.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Equal("/image-effects", featuredImage.ParentElement!.GetAttribute("href"));
            var gallery = Assert.Single(document.QuerySelectorAll("figure.effects-gallery"));
            Assert.Contains("border-radius:10px", gallery.QuerySelector("img")!.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("box-shadow:none", gallery.QuerySelector("img")!.GetAttribute("style")!, StringComparison.Ordinal);
            foreach (var figure in new[] { main, featured, gallery })
            {
                Assert.DoesNotContain("border-", figure.GetAttribute("style") ?? "", StringComparison.Ordinal);
                Assert.DoesNotContain("box-shadow", figure.GetAttribute("style") ?? "", StringComparison.Ordinal);
                Assert.DoesNotContain("has-border-color", figure.ClassList);
                foreach (var caption in figure.QuerySelectorAll("figcaption"))
                {
                    Assert.DoesNotContain("border", caption.GetAttribute("style") ?? "", StringComparison.Ordinal);
                    Assert.DoesNotContain("shadow", caption.GetAttribute("style") ?? "", StringComparison.Ordinal);
                }
            }
            var unsafeImage = document.QuerySelector(".effects-unsafe img")!;
            Assert.DoesNotContain("border", unsafeImage.GetAttribute("style") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("shadow", unsafeImage.GetAttribute("style") ?? "", StringComparison.Ordinal);
            var declarations = document.QuerySelector(".effects-declarations img")!.GetAttribute("style")!;
            Assert.Contains("border-width:0", declarations, StringComparison.Ordinal);
            Assert.Contains("border-style:none", declarations, StringComparison.Ordinal);
            Assert.DoesNotContain("box-shadow", declarations, StringComparison.Ordinal);
            var decorative = document.QuerySelector(".effects-decorative img")!;
            Assert.Equal("", decorative.GetAttribute("alt"));
            Assert.Equal("none", decorative.GetAttribute("role"));
            Assert.Contains("border-radius:0", decorative.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("border-color:#abcdef", document.QuerySelector(".effects-legacy")!.GetAttribute("style")!, StringComparison.Ordinal);
        }

        var start = markup.IndexOf('{', StringComparison.Ordinal);
        var end = markup.IndexOf(" -->", start, StringComparison.Ordinal);
        using var publicAttrs = JsonDocument.Parse(markup[start..end]);
        Assert.Equal("primary", publicAttrs.RootElement.GetProperty("borderColor").GetString());
        Assert.Equal("3px", publicAttrs.RootElement.GetProperty("style").GetProperty("border").GetProperty("width").GetString());
        Assert.Equal("var:preset|shadow|deep", publicAttrs.RootElement.GetProperty("style").GetProperty("shadow").GetString());
        Assert.Contains("box-shadow:var(--wp--preset--shadow--deep)", markup, StringComparison.Ordinal);
        Assert.Contains("has-primary-border-color", markup, StringComparison.Ordinal);
        using (var publicDocument = new HtmlParser().ParseDocument(markup))
        {
            var publicFigure = publicDocument.QuerySelector("figure.wp-block-image")!;
            Assert.Contains("has-custom-border", publicFigure.ClassList);
            Assert.DoesNotContain("box-shadow", publicFigure.GetAttribute("style") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("border", publicFigure.GetAttribute("style") ?? "", StringComparison.Ordinal);
            var publicImage = publicFigure.QuerySelector("img")!;
            Assert.Contains("has-primary-border-color", publicImage.ClassList);
            Assert.Contains("border-top-color:#112233", publicImage.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Contains("box-shadow:var(--wp--preset--shadow--deep)", publicImage.GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Equal("图注<strong>原样</strong>", publicFigure.QuerySelector("figcaption")!.InnerHtml);
        }
        foreach (var unsafeValue in new[] { "unsafe-border", "unsafe-line", "unsafe-radius", "unsafe-shadow", "1px 1px #fff;color:red" })
            Assert.DoesNotContain(unsafeValue, markup, StringComparison.Ordinal);
        foreach (var imported in imports)
        {
            Assert.Equal(1, imported.Report.Contents);
            Assert.Empty(imported.Report.Problems);
            Assert.NotNull(imported.Content);
            var restored = imported.Content.Body;
            if (imported.Private)
            {
                Assert.Equal(body.ToJson(), restored.ToJson());
                continue;
            }
            var restoredImage = restored.Blocks[0];
            foreach (var field in new[] { "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "shadow", "src", "alt", "caption", "title", "aspectRatio", "scale", "link", "linkDestination", "linkTarget", "rel", "linkClass", "duotone", "focalPoint" })
                Assert.True(JsonElement.DeepEquals(body.Blocks[0].Attrs!.Value.GetProperty(field), restoredImage.Attrs!.Value.GetProperty(field)), $"公开迁移 AllowCustomCss={imported.AllowCss} 丢失或改变图片属性 {field}");
            Assert.Equal(320, restoredImage.GetInt32("width"));
            Assert.Equal(180, restoredImage.GetInt32("height"));
            Assert.Equal("core/post-featured-image", restored.Blocks[1].Type);
            Assert.True(restored.Blocks[1].GetBoolean("useFirstImageFromPost"));
            Assert.Equal("full", restored.Blocks[1].GetString("size"));
            Assert.True(restored.Blocks[1].GetBoolean("isLink"));
            Assert.Equal("effects-featured", restored.Blocks[1].GetString("className"));
            foreach (var field in new[] { "border", "borderRadius", "shadow" })
            {
                Assert.True(JsonElement.DeepEquals(body.Blocks[1].Attrs!.Value.GetProperty(field), restored.Blocks[1].Attrs!.Value.GetProperty(field)), $"公开迁移改变特色图属性 {field}");
            }
            Assert.True(restored.Blocks[5].GetBoolean("isDecorative"));
            var restoredGalleryImage = Assert.Single(restored.Blocks[2].Children);
            Assert.Equal("图库图注", restoredGalleryImage.GetString("caption"));
            Assert.Equal("none", restoredGalleryImage.GetString("shadow"));
            Assert.Equal("10px", restoredGalleryImage.Attrs!.Value.GetProperty("borderRadius").GetProperty("all").GetString());
            // 作者公共信息同样是保存正文的一部分，不因新增图片效果而允许丢失。
            foreach (var field in new[] { "className", "marginTop", "customMarginBottom", "metadata" })
                Assert.Equal(body.Blocks[0].Attrs!.Value.GetProperty(field).GetRawText(), restoredImage.Attrs!.Value.GetProperty(field).GetRawText());
        }
    }

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null, int status = StatusCodes.Status200OK)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == status, $"{method} {path} 应为 {status}，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>真实清单分别覆盖隐含、旧显式属性与默认边框能力。</summary>
    public sealed class BorderPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            foreach (var manifest in new[]
            {
                """{"name":"tests/border-implicit","title":"隐含边框","attributes":{"text":{"type":"richtext"}},"supports":{"__experimentalBorder":{"color":true,"width":true,"style":true,"radius":true},"shadow":true}}""",
                """{"name":"tests/border-legacy","title":"旧边框","attributes":{"text":{"type":"richtext"},"border":{"type":"object"}}}""",
                """{"name":"tests/border-default","title":"缺省边框"}""",
            })
            {
                shell.Blocks.Add(BlockManifestReader.Read(manifest, null) with { Render = BlockRender.With<ParagraphBlock>() });
            }
        }
    }
}
