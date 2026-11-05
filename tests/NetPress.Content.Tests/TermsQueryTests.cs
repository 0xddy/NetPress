using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>同站完成术语查询、层级范围、动态叶子、真实归档与公开及私有 WXR 身份往返。</summary>
public sealed class TermsQueryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 术语模板保留动态上下文层级筛选顺序和跨站所选身份()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var admin = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var terms = services.GetRequiredService<ITermStore>();
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var parent = (await terms.SaveAsync(new TermDraft("category") { Name = "A 父项", Slug = "terms-parent", Description = "归档首段\n\n归档末段" }, Ct)).Term!;
        var child = (await terms.SaveAsync(new TermDraft("category") { Name = "B 子项", Slug = "terms-child", ParentId = parent.Id }, Ct)).Term!;
        var grandchild = (await terms.SaveAsync(new TermDraft("category") { Name = "C 孙项", Slug = "terms-grandchild", ParentId = child.Id, Description = "含<strong>格式</strong><script>bad()</script>" }, Ct)).Term!;
        var empty = (await terms.SaveAsync(new TermDraft("category") { Name = "Z 真正空项", Slug = "terms-empty" }, Ct)).Term!;
        var tag = (await terms.SaveAsync(new TermDraft("tag") { Name = "扁平标签", Slug = "terms-tag" }, Ct)).Term!;
        var savedPost = await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "关联术语文章",
            Slug = "terms-post",
            AuthorId = admin,
            Status = ContentStatus.Published,
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [grandchild.Id], ["tag"] = [tag.Id] },
        }, Ct);
        Assert.False(savedPost.Vetoed);

        var top = await terms.QueryAsync(TermQuery.For("category") with { HideEmpty = true, IncludeEmptyAncestors = true, TopLevel = true, PageSize = 1 }, Ct);
        Assert.Equal(parent.Id, Assert.Single(top.Items).Id);
        Assert.Equal(0, top.Items[0].Count);
        var descendants = await terms.QueryAsync(TermQuery.For("category") with { AncestorId = parent.Id, HideEmpty = true, Unpaged = true }, Ct);
        Assert.Equal(grandchild.Id, Assert.Single(descendants.Items).Id);
        descendants = await terms.QueryAsync(TermQuery.For("category") with { AncestorId = parent.Id, HideEmpty = true, IncludeEmptyAncestors = true, Unpaged = true }, Ct);
        Assert.Equal([child.Id, grandchild.Id], descendants.Items.Select(static term => term.Id));
        var order = await terms.QueryAsync(TermQuery.For("category") with { Ids = [grandchild.Id, parent.Id, grandchild.Id, 0, child.Id], Order = TermOrder.Include, PageSize = 2 }, Ct);
        Assert.Equal(3, order.Total);
        Assert.Equal([grandchild.Id, parent.Id], order.Items.Select(static term => term.Id));
        var second = await terms.QueryAsync(TermQuery.For("category") with { Ids = [grandchild.Id, parent.Id, child.Id], Order = TermOrder.Include, PageSize = 2, Page = 2 }, Ct);
        Assert.Equal(child.Id, Assert.Single(second.Items).Id);
        Assert.Empty((await terms.QueryAsync(TermQuery.For("category") with { Page = int.MaxValue }, Ct)).Items);

        var converter = new HtmlBlockConverter();
        var defaults = Query(new { perPage = 0, hideEmpty = true });
        using (var document = Parse((await renderer.RenderAsync(defaults, cancellationToken: Ct)).Value))
        {
            var items = document.QuerySelectorAll(".np-term-template > li");
            Assert.Single(items);
            Assert.Equal("A 父项", items[0].QuerySelector(".np-term-name")!.TextContent);
            Assert.Equal("(0)", items[0].QuerySelector(".np-term-count")!.TextContent);
            Assert.Equal("/category/terms-parent", items[0].QuerySelector(".np-term-name a")!.GetAttribute("href"));
        }
        var nested = Query(new { perPage = 0, hideEmpty = true, showNested = true });
        using (var document = Parse((await renderer.RenderAsync(nested, cancellationToken: Ct)).Value))
        {
            Assert.Equal(3, document.QuerySelectorAll(".np-term-template > li").Length);
            Assert.Null(document.QuerySelector(".np-term-template li ul"));
            Assert.Equal("[1]", document.QuerySelectorAll(".np-term-template > li")[2].QuerySelectorAll(".np-term-count")[1].TextContent);
            Assert.Equal("格式", document.QuerySelector(".np-term-description strong")!.TextContent);
            Assert.Null(document.QuerySelector("script"));
        }
        var selected = Query(new { taxonomy = "category", perPage = 2, hideEmpty = true, showNested = false, order = "desc", orderBy = "name", include = new[] { grandchild.Id, parent.Id, grandchild.Id, empty.Id, 999999999L } });
        selected.Blocks[0].Children[0].Children[0].Attrs = JsonSerializer.SerializeToElement(new { isLink = true, level = 3, textAlign = "right", customFontSize = "25px" });
        var result = await renderer.RenderDocumentAsync(selected, cancellationToken: Ct);
        using (var document = Parse(result.Html.Value))
            Assert.Equal(["C 孙项", "A 父项"], document.QuerySelectorAll(".np-term-name").Select(static element => element.TextContent));
        Assert.Contains("term:" + grandchild.Id.ToString(CultureInfo.InvariantCulture), result.CacheTags);
        Assert.Contains(result.Styles, static style => style.Contains("1.25em", StringComparison.Ordinal));
        Assert.Equal("", (await renderer.RenderAsync(new BlockTree { Blocks = [new Block { Type = "core/term-template", Children = [new Block { Type = "core/term-name" }] }] }, cancellationToken: Ct)).Value);
        Assert.Equal("", (await renderer.RenderAsync(new BlockTree { Blocks = [new Block { Type = "core/term-name" }, new Block { Type = "core/term-count" }, new Block { Type = "core/term-description" }] }, cancellationToken: Ct)).Value);

        var inherited = Query(new { taxonomy = "tag", perPage = 0, inherit = true, showNested = true, hideEmpty = true, include = new[] { empty.Id } });
        var templates = services.GetRequiredService<ITemplateOverrideStore>();
        var archiveBody = new BlockTree { Blocks = [new Block { Type = "core/term-name" }, new Block { Type = "core/term-description" }, .. inherited.Blocks] };
        Assert.False((await templates.SaveAsync("aurora", "templates/taxonomy-category.liquid", "{% layout 'base' %}{% blocks '" + archiveBody.ToJson() + "' %}", Ct)).Vetoed);
        Assert.False((await templates.SaveAsync("aurora", "templates/taxonomy-tag.liquid", "{% layout 'base' %}{% blocks '" + inherited.ToJson() + "' %}", Ct)).Vetoed);
        using (var document = Parse((await site.SendAsync("/category/terms-parent", Ct)).Body))
        {
            Assert.Equal("A 父项", document.QuerySelector(".np-term-name")!.TextContent);
            Assert.Equal(2, document.QuerySelectorAll(".np-term-description p").Length);
            Assert.Equal(["B 子项", "C 孙项"], document.QuerySelectorAll(".np-term-template .np-term-name").Select(static element => element.TextContent));
        }
        using (var document = Parse((await site.SendAsync("/tag/terms-tag", Ct)).Body))
            Assert.Equal("扁平标签", document.QuerySelector(".np-term-template .np-term-name")!.TextContent);

        var owner = (await contents.SaveAsync(new ContentDraft("post") { Title = "动态术语宿主", Slug = "terms-widget", AuthorId = admin, Status = ContentStatus.Published, Body = selected }, Ct)).Content!;
        Assert.Contains("np-term-template", (await site.SendAsync("/terms-widget", Ct)).Body, StringComparison.Ordinal);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:terms-query", markup, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:term-template", markup, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:term-name", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<li", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("C 孙项", markup, StringComparison.Ordinal);
        var sourceId = grandchild.Id.ToString(CultureInfo.InvariantCulture);
        exported.Descendants(wp + "category").Single(element => element.Element(wp + "term_id")?.Value == sourceId).Element(wp + "term_id")!.Value = "910022";
        // 仅重写查询中的 ID；导出分类定义和数据库身份由真正的 WXR 导入器配对。
        item.Element(content + "encoded")!.Value = markup.Replace("\"include\":[" + sourceId + ",", "\"include\":[910022,", StringComparison.Ordinal).Replace("," + sourceId + ",", ",910022,", StringComparison.Ordinal);
        var privateMeta = new XElement(item.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks"));
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "terms-widget-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "terms-widget-public", Ct))!;
        Assert.Equal("core/terms-query", Assert.Single(restored.Body.Blocks).Type);
        Assert.Equal("core/term-template", Assert.Single(restored.Body.Blocks[0].Children).Type);
        Assert.Equal("section", restored.Body.Blocks[0].GetString("tagName"));
        Assert.Equal("术语测试模板", restored.Body.Blocks[0].Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        Assert.Equal("25px", restored.Body.Blocks[0].Children[0].Children[0].GetString("customFontSize"));
        Assert.Equal("right", restored.Body.Blocks[0].Children[0].Children[0].GetString("textAlign"));
        Assert.Equal(grandchild.Id, restored.Body.Blocks[0].Attrs!.Value.GetProperty("termQuery").GetProperty("include")[0].GetInt64());
        using (var document = Parse((await renderer.RenderAsync(restored.Body, cancellationToken: Ct)).Value))
            Assert.Equal(["C 孙项", "A 父项"], document.QuerySelectorAll(".np-term-name").Select(static element => element.TextContent));
        var privateTree = JsonNode.Parse(privateMeta.Element(wp + "meta_value")!.Value)!.AsObject();
        privateTree["blocks"]![0]!["attrs"]!["termQuery"]!["include"]![0] = 910022;
        privateMeta.Element(wp + "meta_value")!.Value = privateTree.ToJsonString();
        item.Add(privateMeta);
        item.Element(wp + "post_name")!.Value = "terms-widget-private";
        using var privateIncoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        Assert.Empty((await services.GetRequiredService<IWxrImporter>().ImportAsync(privateIncoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct)).Problems);
        var privateRestored = (await contents.FindAsync("post", "terms-widget-private", Ct))!;
        Assert.Equal(grandchild.Id, privateRestored.Body.Blocks[0].Attrs!.Value.GetProperty("termQuery").GetProperty("include")[0].GetInt64());
        var rekeyed = converter.Convert("<!-- wp:terms-query {\"termQuery\":{\"taxonomy\":\"post_tag\",\"include\":[55,99]}} /-->", new HtmlConvertOptions { MapTermId = (taxonomy, id) => taxonomy == "tag" && id == 55 ? tag.Id : null });
        var remapped = rekeyed.Blocks[0].Attrs!.Value.GetProperty("termQuery");
        Assert.Equal("tag", remapped.GetProperty("taxonomy").GetString());
        Assert.Equal(0, remapped.GetProperty("include")[1].GetInt64());
    }

    private static BlockTree Query(object query)
    {
        var template = new Block
        {
            Type = "core/term-template",
            Children =
            [
                new Block { Type = "core/term-name", Attrs = JsonSerializer.SerializeToElement(new { isLink = true, level = 3 }) },
                new Block { Type = "core/term-count" },
                new Block { Type = "core/term-count", Attrs = JsonSerializer.SerializeToElement(new { bracketType = "square" }) },
                new Block { Type = "core/term-description" },
            ],
        };
        return new BlockTree { Blocks = [new Block { Type = "core/terms-query", Attrs = JsonSerializer.SerializeToElement(new { termQuery = query, tagName = "section", metadata = new { name = "术语测试模板" } }), Children = [template] }] };
    }

    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}
