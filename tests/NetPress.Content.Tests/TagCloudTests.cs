using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站走过真实计数、热门选择与自然排序、原生字号刻度、API主题单位、访客和公开WXR。</summary>
public sealed class TagCloudTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 标签云保留热门术语自然顺序原生字号和主题单位并公开往返()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CloudTaxonomiesPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var admin = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var terms = services.GetRequiredService<ITermStore>();
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var first = (await terms.SaveAsync(new TermDraft("tag") { Name = "Item 2", Slug = "cloud-first" }, Ct)).Term!;
        var middle = (await terms.SaveAsync(new TermDraft("tag") { Name = "item 10", Slug = "cloud-middle" }, Ct)).Term!;
        var last = (await terms.SaveAsync(new TermDraft("tag") { Name = "item 01", Slug = "cloud-last" }, Ct)).Term!;
        var empty = (await terms.SaveAsync(new TermDraft("tag") { Name = "没有文章", Slug = "cloud-empty" }, Ct)).Term!;
        var parent = (await terms.SaveAsync(new TermDraft("category") { Name = "A 父级", Slug = "cloud-parent" }, Ct)).Term!;
        var child = (await terms.SaveAsync(new TermDraft("category") { Name = "B 子级", Slug = "cloud-child", ParentId = parent.Id }, Ct)).Term!;
        for (var index = 0; index < 9; index++)
        {
            var ids = new List<long> { last.Id };
            if (index < 4)
                ids.Add(middle.Id);
            if (index == 0)
                ids.Add(first.Id);
            Assert.False((await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "标签云计数文章 " + index.ToString(CultureInfo.InvariantCulture),
                Slug = "cloud-count-" + index.ToString(CultureInfo.InvariantCulture),
                AuthorId = admin,
                Status = ContentStatus.Published,
                Terms = new Dictionary<string, IReadOnlyList<long>> { ["tag"] = ids, ["category"] = [child.Id] },
            }, Ct)).Vetoed);
        }
        Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "草稿不进入标签计数", Status = ContentStatus.Draft, Terms = new Dictionary<string, IReadOnlyList<long>> { ["tag"] = [empty.Id] } }, Ct)).Vetoed);
        var block = Cloud(new { numberOfTags = 3, showTagCounts = true });
        var result = await renderer.RenderBlockAsync(block, cancellationToken: Ct);
        using (var document = Parse(result.Html.Value))
        {
            var links = document.QuerySelectorAll(".np-block-tag-cloud > a");
            Assert.Equal(["item 01 (9)", "Item 2 (1)", "item 10 (4)"], links.Select(static item => item.TextContent));
            Assert.Equal(["font-size:22pt;", "font-size:8pt;", "font-size:16pt;"], links.Select(static item => item.GetAttribute("style")));
            Assert.Equal("/tag/cloud-last", links[0].GetAttribute("href"));
            Assert.Contains("9", links[0].GetAttribute("aria-label"), StringComparison.Ordinal);
            Assert.Contains("tag-link-position-3", links[2].ClassList);
            Assert.Equal(3, document.QuerySelectorAll(".tag-link-count").Length);
            Assert.DoesNotContain("没有文章", document.Body!.TextContent, StringComparison.Ordinal);
        }
        Assert.Contains("term:" + first.Id.ToString(CultureInfo.InvariantCulture), result.CacheTags);
        using (var document = Parse((await renderer.RenderBlockAsync(Cloud(new { numberOfTags = 2 }), cancellationToken: Ct)).Html.Value))
            Assert.Equal(["item 01", "item 10"], document.QuerySelectorAll(".np-block-tag-cloud a").Select(static item => item.TextContent));
        using (var document = Parse((await renderer.RenderBlockAsync(Cloud(new { taxonomy = "category", showTagCounts = true }), cancellationToken: Ct)).Html.Value))
            Assert.Equal(["A 父级 (0)", "B 子级 (9)"], document.QuerySelectorAll(".np-block-tag-cloud a").Select(static item => item.TextContent));
        using (var document = Parse((await renderer.RenderBlockAsync(Cloud(new { smallestFontSize = "1.5em", largestFontSize = "1.5em", showTagCounts = false }), cancellationToken: Ct)).Html.Value))
        {
            Assert.All(document.QuerySelectorAll("a"), static item =>
            {
                Assert.Equal("font-size:1.5em;", item.GetAttribute("style"));
                Assert.Null(item.GetAttribute("aria-label"));
            });
        }
        using (var document = Parse((await renderer.RenderBlockAsync(Cloud(new { smallestFontSize = "22pt", largestFontSize = "8px" }), cancellationToken: Ct)).Html.Value))
        {
            Assert.Equal("font-size:23pt;", document.QuerySelector("a")!.GetAttribute("style"));
            Assert.NotNull(document.QuerySelector("a")!.GetAttribute("aria-label"));
        }
        using (var document = Parse((await renderer.RenderBlockAsync(Cloud(new { smallestFontSize = "8pt;color:red", largestFontSize = "22pt;position:fixed" }), cancellationToken: Ct)).Html.Value))
            Assert.All(document.QuerySelectorAll("a"), static item => Assert.DoesNotContain("color", item.GetAttribute("style"), StringComparison.Ordinal));
        Assert.Equal("", (await renderer.RenderBlockAsync(Cloud(new { taxonomy = "cloud-excluded" }), cancellationToken: Ct)).Html.Value);
        using (var document = Parse((await renderer.RenderBlockAsync(Cloud(new { taxonomy = "missing" }), new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
        {
            Assert.NotNull(document.QuerySelector("p.np-block-tag-cloud"));
            Assert.Null(document.QuerySelector("a"));
            Assert.Contains("此处尚没有可显示的内容", document.Body!.TextContent, StringComparison.Ordinal);
        }

        var taxonomyResponse = await ApiClient.GetAsync(site, "/api/v1/taxonomies", users.Admin, cancellationToken: Ct);
        Assert.Equal(200, taxonomyResponse.StatusCode);
        var definitions = ApiClient.Json(taxonomyResponse).EnumerateArray().ToArray();
        Assert.True(definitions.Single(static item => item.GetProperty("name").GetString() == "tag").GetProperty("showTagCloud").GetBoolean());
        Assert.False(definitions.Single(static item => item.GetProperty("name").GetString() == "cloud-excluded").GetProperty("showTagCloud").GetBoolean());
        Assert.True(definitions.Single(static item => item.GetProperty("name").GetString() == "cloud-extra").GetProperty("showTagCloud").GetBoolean());
        Assert.False(definitions.Single(static item => item.GetProperty("name").GetString() == "cloud-internal").GetProperty("showTagCloud").GetBoolean());
        var themes = services.GetRequiredService<IThemeSettingsStore>();
        Assert.False((await themes.SaveAsync("aurora", new ThemeSettings { Styles = JsonSerializer.SerializeToElement(new { settings = new { spacing = new { units = new[] { "px", "em" } } } }) }, Ct)).Vetoed);
        var palette = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Admin, cancellationToken: Ct));
        Assert.Equal(["px", "em"], palette.GetProperty("spacingUnits").EnumerateArray().Select(static item => item.GetString()));
        Assert.False((await themes.SaveAsync("aurora", new ThemeSettings { Styles = JsonSerializer.SerializeToElement(new { settings = new { spacing = new { units = Array.Empty<string>() } } }) }, Ct)).Vetoed);
        palette = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Admin, cancellationToken: Ct));
        Assert.Empty(palette.GetProperty("spacingUnits").EnumerateArray());

        var converter = new HtmlBlockConverter();
        var imported = converter.Convert("<!-- wp:tag-cloud {\"taxonomy\":\"post_tag\",\"numberOfTags\":3,\"showTagCounts\":true,\"smallestFontSize\":\"1em\",\"largestFontSize\":\"3em\",\"align\":\"center\",\"className\":\"is-style-outline custom-cloud\",\"metadata\":{\"name\":\"动态热门项\"},\"style\":{\"spacing\":{\"padding\":{\"top\":\"12px\"}}}} /-->");
        var widget = Assert.Single(imported.Blocks);
        Assert.Equal("core/tag-cloud", widget.Type);
        Assert.Equal("tag", widget.GetString("taxonomy"));
        Assert.Equal("outline", widget.GetString("style"));
        Assert.Equal("center", widget.GetString("align"));
        using (var document = Parse((await renderer.RenderAsync(imported, cancellationToken: Ct)).Value))
        {
            var root = document.QuerySelector("p.np-block-tag-cloud.is-style-outline.aligncenter.custom-cloud")!;
            Assert.NotNull(root);
            Assert.Contains("padding-top:12px", root.GetAttribute("style"), StringComparison.Ordinal);
        }
        var owner = (await contents.SaveAsync(new ContentDraft("post") { Title = "热门项宿主", Slug = "cloud-widget", AuthorId = admin, Status = ContentStatus.Published, Body = imported }, Ct)).Content!;
        var visitor = await site.SendAsync("/cloud-widget", Ct);
        Assert.Equal(200, visitor.StatusCode);
        Assert.Contains("np-block-tag-cloud", visitor.Body, StringComparison.Ordinal);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:tag-cloud", markup, StringComparison.Ordinal);
        Assert.Contains("\"taxonomy\":\"post_tag\"", markup, StringComparison.Ordinal);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<a", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "cloud-widget-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "cloud-widget-public", Ct))!;
        var restoredBlock = Assert.Single(restored.Body.Blocks);
        Assert.Equal("core/tag-cloud", restoredBlock.Type);
        Assert.Equal("tag", restoredBlock.GetString("taxonomy"));
        Assert.Equal("1em", restoredBlock.GetString("smallestFontSize"));
        Assert.Equal("3em", restoredBlock.GetString("largestFontSize"));
        Assert.Equal("outline", restoredBlock.GetString("style"));
        Assert.Equal("center", restoredBlock.GetString("align"));
        Assert.Equal("动态热门项", restoredBlock.Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        using (var document = Parse((await renderer.RenderAsync(restored.Body, cancellationToken: Ct)).Value))
            Assert.Equal(3, document.QuerySelectorAll(".np-block-tag-cloud.is-style-outline > a").Length);
    }

    private static Block Cloud(object attrs) => new() { Type = "core/tag-cloud", Attrs = JsonSerializer.SerializeToElement(attrs) };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}

/// <summary>验证标签云入口显式设置与后台可见性的缺省继承。</summary>
public sealed class CloudTaxonomiesPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        shell.Taxonomies.Add("cloud-excluded", static taxonomy => taxonomy.Label("不供标签云选择").Public("cloud-excluded").TagCloud(false).For("post"));
        shell.Taxonomies.Add("cloud-extra", static taxonomy => taxonomy.Label("专用管理的标签云").Public("cloud-extra").HideFromAdmin().TagCloud().For("post"));
        shell.Taxonomies.Add("cloud-internal", static taxonomy => taxonomy.Label("隐藏默认入口").Internal().HideFromAdmin());
    }
}
