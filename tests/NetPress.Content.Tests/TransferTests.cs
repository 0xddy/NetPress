using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Menus;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 核心功能补齐第 6 周：WXR 导出与导入。一条场景走完整条链——站点 A 建好作者 / 分类 / 标签 / 媒体 / 文章（区块正文、特色图、置顶、密码）/ 子页面 / 三条评论，
/// 导成 WXR（REST 下载也走一遍，权限 403）；站点 B 导入（附件由假下载器给），每一样都在且一字不差；再导一次全部跳过；
/// 最后导一份手写的 WordPress 文件：Gutenberg 注释块与经典 HTML 都转成区块、作者按分配归到已有用户、菜单项之类跳过并列出。
/// </summary>
public sealed class TransferTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 同一测试站中比较两个不同源文章的导入选项；分别给它们明确的来源身份。
    private static void SetVariant(XElement item, XNamespace wp, string slug, bool first)
    {
        item.Element(wp + "post_id")!.Value = first ? "9100001" : "9100002";
        item.Element(wp + "post_name")!.Value = slug;
    }

    [Fact]
    public async Task WordPress剪贴板保留混合正文与原有读取行为()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IWordPressBlockReader>();
        const string markup = """
            <html><body>
            <p>经典开头 <em>强调</em></p>

            <!-- wp:paragraph {"metadata":{"bindings":{"content":{"source":"vendor/custom-source","args":{"key":"headline","options":[1,null]}}}}} -->
            <p>区块 <strong>原文</strong></p>
            <!-- /wp:paragraph -->

            <!-- wp:paragraph -->
            <p></p>
            <!-- /wp:paragraph -->

            <!-- wp:vendor/callout {"tone":"warning"} -->
            <div class="wp-block-vendor-callout">插件 <em>原文</em></div>
            <!-- /wp:vendor/callout -->

            <p>经典结尾 &amp; 后文</p>
            </body></html>
            """;

        var clipboard = reader.ReadClipboard(markup).Blocks;
        Assert.Equal(["core/freeform", "core/paragraph", "core/paragraph", "vendor/callout", "core/freeform"],
            clipboard.Select(static block => block.Type));
        Assert.Equal("<p>经典开头 <em>强调</em></p>", clipboard[0].GetString("html"));
        Assert.Equal("区块 <strong>原文</strong>", clipboard[1].GetString("text"));
        var binding = clipboard[1].Attrs!.Value.GetProperty("wpBindingDeclarations").GetProperty("content");
        Assert.Equal("vendor/custom-source", binding.GetProperty("source").GetString());
        var options = binding.GetProperty("args").GetProperty("options");
        Assert.Equal(1, options[0].GetInt32());
        Assert.Equal(JsonValueKind.Null, options[1].ValueKind);
        Assert.Equal("", clipboard[2].GetString("text"));
        var callout = clipboard[3];
        Assert.Equal("warning", callout.GetString("tone"));
        var fallback = Assert.Single(callout.Attrs!.Value.GetProperty("_netpressWpMarkup").EnumerateArray());
        Assert.Equal("""<div class="wp-block-vendor-callout">插件 <em>原文</em></div>""", fallback.GetString()!.Trim());
        Assert.Equal("<p>经典结尾 &amp; 后文</p>", clipboard[4].GetString("html"));

        var legacy = reader.Read(markup).Blocks;
        Assert.Equal(["core/paragraph", "core/paragraph", "vendor/callout", "core/paragraph"], legacy.Select(static block => block.Type));
        Assert.Equal("经典开头 <em>强调</em>", legacy[0].GetString("text"));
        Assert.Equal("经典结尾 &amp; 后文", legacy[3].GetString("text"));
    }

    [Fact]
    public async Task WXR页面缺省关闭评论并往返保留显式状态()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var cases = new (string Slug, string Type, string? SourceStatus, string ExportedStatus)[]
        {
            ("page-default", "page", null, "closed"),
            ("page-open", "page", " OPEN ", "open"),
            ("page-closed", "page", " ClOsEd ", "closed"),
            ("post-default", "post", null, "open"),
        };
        XNamespace wp = "http://wordpress.org/export/1.2/";
        var items = cases.Select((entry, index) => new XElement("item",
            new XElement("title", entry.Slug),
            new XElement(wp + "post_id", index + 1),
            new XElement(wp + "post_name", entry.Slug),
            new XElement(wp + "post_type", entry.Type),
            entry.SourceStatus is { } status ? new XElement(wp + "comment_status", status) : null));
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XElement("channel",
            new XElement(wp + "base_site_url", "https://old.example.com"), items)));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Empty(report.Problems);
        Assert.Equal(cases.Length, report.Contents);

        var store = services.GetRequiredService<IContentStore>();
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        foreach (var entry in cases)
        {
            var content = await store.FindAsync(entry.Type, entry.Slug, Ct);
            Assert.NotNull(content);
            Assert.Equal(entry.ExportedStatus == "open", content.CommentsOpen);
            var item = Assert.Single(exported.Descendants("item"), item => item.Element(wp + "post_name")?.Value == entry.Slug);
            Assert.Equal(entry.ExportedStatus, item.Element(wp + "comment_status")?.Value);
        }
    }

    [Fact]
    public async Task WXR外部正文编辑合并未改区块并兼容旧快照()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var body = BlockTree.Parse("""
            {"v":1,"blocks":[
              {"id":"root-keep","type":"core/paragraph","attrs":{"text":"Keep root"}},
              {"id":"root-edit","type":"core/paragraph","attrs":{"text":"Before edit"}},
              {"id":"root-delete","type":"core/paragraph","attrs":{"text":"Delete root"}},
              {"id":"duplicate-first","type":"core/paragraph","attrs":{"text":"Duplicate"}},
              {"id":"duplicate-second","type":"core/paragraph","attrs":{"text":"Duplicate"}},
              {"id":"group","type":"core/group","children":[
                {"id":"child-keep","type":"core/paragraph","attrs":{"text":"Keep child","dropCap":true}},
                {"id":"child-edit","type":"core/paragraph","attrs":{"text":"Before child<sup data-fn=\"7ca62faa-f99e-4513-9bb8-fb12049f0c70\" class=\"fn\"><a href=\"#7ca62faa-f99e-4513-9bb8-fb12049f0c70\" id=\"7ca62faa-f99e-4513-9bb8-fb12049f0c70-link\">1</a></sup>"}}
              ]},
              {"id":"footnotes","type":"core/footnotes","attrs":{"notes":[{"id":"7ca62faa-f99e-4513-9bb8-fb12049f0c70","content":"Exported note"}]}}
            ]}
            """);
        var saved = await store.SaveAsync(new ContentDraft("post") { Title = "源正文", Slug = "body-source", AuthorId = author, Status = ContentStatus.Published, Body = body }, Ct);
        Assert.NotNull(saved.Content);
        using var output = new MemoryStream();
        Assert.Equal(1, await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct));

        var document = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var original = Assert.Single(document.Descendants("item"));
        var html = original.Element(content + "encoded")!.Value;
        var snapshot = saved.Content.Body.ToJson();
        Assert.Equal(snapshot, Meta(original, "_netpress_blocks").Element(wp + "meta_value")!.Value);
        Assert.NotEmpty(Meta(original, "_netpress_body_projection").Element(wp + "meta_value")!.Value);
        Assert.Contains("Exported note", Meta(original, "footnotes").Element(wp + "meta_value")!.Value, StringComparison.Ordinal);

        var unchanged = Variant("body-unchanged", 9100001);
        var edited = Variant("body-edited", 9100002);
        SetBody(edited, html.Replace(Paragraph("Keep root"), "", StringComparison.Ordinal)
            .Replace(Paragraph("Before edit"), Paragraph("After edit") + "\n\n" + Paragraph("Inserted"), StringComparison.Ordinal)
            .Replace(Paragraph("Delete root"), "", StringComparison.Ordinal)
            .Replace("Before child", "After child", StringComparison.Ordinal) + "\n\n" + Paragraph("Keep root"));
        var cleared = Variant("body-cleared", 9100003);
        SetBody(cleared, "");
        var legacy = Variant("body-legacy", 9100004);
        Meta(legacy, "_netpress_body_projection").Remove();
        SetBody(legacy, Paragraph("Legacy public body"));
        var missing = Variant("body-missing", 9100005);
        missing.Element(content + "encoded")!.Remove();
        var tampered = Variant("body-tampered", 9100006);
        Meta(tampered, "_netpress_blocks").Element(wp + "meta_value")!.Value = """
            {"v":1,"blocks":[{"id":"tampered","type":"core/paragraph","attrs":{"text":"Tampered private body"}}]}
            """;
        original.ReplaceWith(unchanged, edited, cleared, legacy, missing, tampered);

        var report = await ImportAsync();
        Assert.Empty(report.Problems);
        Assert.Equal(6, report.Contents);
        Assert.Equal(snapshot, (await ReadBody("body-unchanged")).ToJson());
        Assert.Equal(snapshot, (await ReadBody("body-legacy")).ToJson());
        Assert.Equal(snapshot, (await ReadBody("body-missing")).ToJson());
        Assert.Empty((await ReadBody("body-cleared")).Blocks);
        var publicBody = await ReadBody("body-tampered");
        Assert.Equal("Keep root", publicBody.Blocks[0].GetString("text"));
        Assert.NotEqual("root-keep", publicBody.Blocks[0].Id);

        var merged = await ReadBody("body-edited");
        Assert.Equal(["After edit", "Inserted", "Duplicate", "Duplicate", null, null, "Keep root"],
            merged.Blocks.Select(static block => block.GetString("text")));
        Assert.DoesNotContain(merged.Flatten(), static block => block.Id is "root-edit" or "root-delete" or "duplicate-first" or "duplicate-second" or "child-edit");
        Assert.Equal("root-keep", merged.Blocks[^1].Id);
        var group = merged.Blocks[4];
        Assert.Equal("group", group.Id);
        Assert.Equal("child-keep", group.Children[0].Id);
        Assert.True(group.Children[0].GetBoolean("dropCap"));
        Assert.StartsWith("After child", group.Children[1].GetString("text"), StringComparison.Ordinal);
        Assert.Equal("footnotes", merged.Blocks[5].Id);

        document.Descendants("item").Where(item => item != edited).Remove();
        SetBody(edited, Paragraph("Reimported body"));
        var repeated = await ImportAsync();
        Assert.Empty(repeated.Problems);
        Assert.Equal(0, repeated.Contents);
        Assert.Equal(1, repeated.Skipped);
        Assert.Equal(merged.ToJson(), (await ReadBody("body-edited")).ToJson());

        static string Paragraph(string value) => $"<!-- wp:paragraph -->\n<p>{value}</p>\n<!-- /wp:paragraph -->";
        XElement Meta(XElement item, string key) => Assert.Single(item.Elements(wp + "postmeta"), meta => meta.Element(wp + "meta_key")?.Value == key);
        void SetBody(XElement item, string value) => item.Element(content + "encoded")!.ReplaceNodes(new XCData(value));
        XElement Variant(string slug, long id)
        {
            var item = new XElement(original);
            item.Element("title")!.Value = slug;
            item.Element(wp + "post_id")!.Value = id.ToString(CultureInfo.InvariantCulture);
            item.Element(wp + "post_name")!.Value = slug;
            return item;
        }

        async Task<WxrImportReport> ImportAsync()
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting)));
            return await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        }

        async Task<BlockTree> ReadBody(string slug) => (await store.FindAsync("post", slug, Ct))!.Body;
    }

    [Fact]
    public async Task 查询分页经公开WXR保留原版共享编号并隔离本站查询()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var body = BlockTree.Parse("""
            {"v":1,"blocks":[
              {"type":"core/query","attrs":{"queryId":7,"perPage":2}},
              {"type":"core/group","children":[
                {"type":"core/query","attrs":{"query":{"inherit":false},"queryId":7}},
                {"type":"core/query","attrs":{"query":{"inherit":false},"queryId":7}},
                {"type":"core/query","attrs":{"query":{"inherit":false}}}
              ]},
              {"type":"core/query","attrs":{"query":{"inherit":false}}},
              {"type":"core/query","attrs":{"query":{"inherit":false},"metadata":{"netpressQuery":{"version":1}}}}
            ]}
            """);
        await store.SaveAsync(new ContentDraft("post") { Title = "共享查询", Slug = "shared-queries", AuthorId = author, Status = ContentStatus.Published, Body = body }, Ct);
        using var output = new MemoryStream();
        Assert.Equal(1, await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct));

        var document = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        var item = Assert.Single(document.Descendants("item"));
        SetVariant(item, wp, "public-shared-queries", first: true);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting)));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Empty(report.Problems);
        var imported = (await store.FindAsync("post", "public-shared-queries", Ct))!.Body;
        Assert.Equal([0, 7, 7, -1, -1, 1], imported.Flatten().Where(static block => block.Type == "core/query").Select(static block => block.GetInt32("queryId", -1)));
        var rendered = await services.GetRequiredService<IBlockRenderer>().RenderAsync(imported, cancellationToken: Ct);
        using var html = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(rendered.Value);
        Assert.Equal([null, "query-7-page", "query-7-page", "query-page", "query-page", null],
            html.QuerySelectorAll(".np-query").Select(static node => node.GetAttribute("data-np-query-shared")));
    }

    [Fact]
    public async Task 最新文章保留动态筛选全文样式和公开WXR的原站身份映射()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var admin = users.Admin.GetUserId()!.Value;
        var writer = users.Author.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var terms = services.GetRequiredService<ITermStore>();
        var library = services.GetRequiredService<IMediaLibrary>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var category = (await terms.SaveAsync(new TermDraft("category") { Name = "最新文章分类", Slug = "latest-filter" }, Ct)).Term!;
        var otherCategory = (await terms.SaveAsync(new TermDraft("category") { Name = "其它分类", Slug = "latest-other" }, Ct)).Term!;
        var childCategory = (await terms.SaveAsync(new TermDraft("category") { Name = "子分类", ParentId = category.Id }, Ct)).Term!;
        var image = (await library.UploadAsync(new MediaUpload { FileName = "latest-cover.png", Content = new MemoryStream(ApiClient.Pixel), Alt = "最新文章封面", AuthorId = admin }, Ct)).Item!;
        await library.UploadAsync(new MediaUpload { FileName = "latest-unrelated.png", Content = new MemoryStream(ApiClient.Pixel), AuthorId = admin }, Ct);
        var selectedImages = await library.QueryAsync(new MediaQuery { Ids = [image.Id], PageSize = 1 }, Ct);
        Assert.Equal(1, selectedImages.Total);
        Assert.Equal(image.Id, Assert.Single(selectedImages.Items).Id);
        var body = new BlockTree { Blocks = [new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(new { layout = new { type = "grid", columnCount = 2 } }), Children = [new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = string.Concat(Enumerable.Repeat("正文😀内容 ", 30)) }) }, new Block { Type = "core/read-more" }] }] };
        var first = await Save("A 筛选文章", "latest-first", writer, category.Id, ContentStatus.Published, body);
        await Save("B 手写摘要", "latest-manual", writer, category.Id, ContentStatus.Published, BlockTree.FromText("短正文"), "手写<strong>摘要</strong>不强行截断");
        await Save("C 密码文章", "latest-protected", writer, category.Id, ContentStatus.Published, BlockTree.FromText("不泄漏的密码正文"), password: "secret");
        await Save("错误作者", "latest-wrong-author", admin, category.Id, ContentStatus.Published, BlockTree.Empty);
        await Save("错误分类", "latest-wrong-category", writer, otherCategory.Id, ContentStatus.Published, BlockTree.Empty);
        await Save("仅子分类", "latest-child-category", writer, childCategory.Id, ContentStatus.Published, BlockTree.Empty);
        await Save("草稿不列出", "latest-draft", writer, category.Id, ContentStatus.Draft, BlockTree.Empty);
        var converter = new HtmlBlockConverter();
        var settings = new { categories = new[] { new { id = category.Id, name = category.Name } }, selectedAuthor = writer, postsToShow = 3, order = "asc", orderBy = "title", displayPostContent = true, displayPostContentRadio = "excerpt", excerptLength = 10, displayAuthor = true, displayPostDate = true, displayFeaturedImage = true, featuredImageSizeSlug = "full", featuredImageAlign = "right", featuredImageSizeWidth = 120, featuredImageSizeHeight = 80, addLinkToFeaturedImage = true, layout = new { type = "grid", columnCount = 2 }, metadata = new { name = "动态最新文章" }, style = new { typography = new { fontSize = "21px" } } };
        var tree = converter.Convert("<!-- wp:latest-posts " + JsonSerializer.Serialize(settings) + " /-->");
        var widget = Assert.Single(tree.Blocks);
        Assert.Equal("core/latest-posts", widget.Type);
        var owner = (await store.SaveAsync(new ContentDraft("post") { Title = "最新文章宿主", Slug = "latest-widget", Status = ContentStatus.Published, AuthorId = admin, Body = tree }, Ct)).Content!;
        var result = await renderer.RenderDocumentAsync(owner.Body, new BlockRenderOptions { Context = PostData.ContextFor(owner) }, Ct);
        using (var document = Parse(result.Html.Value))
        {
            var items = document.QuerySelectorAll("ul.np-block-latest-posts > li");
            Assert.Equal(3, items.Length);
            Assert.Equal("A 筛选文章", items[0].QuerySelector(".np-block-latest-posts__post-title")!.TextContent);
            Assert.NotNull(items[0].QuerySelector(".np-block-latest-posts__post-excerpt .np-block-latest-posts__read-more .screen-reader-text"));
            Assert.NotNull(items[0].QuerySelector(".np-block-latest-posts__post-author"));
            Assert.NotNull(items[0].QuerySelector("time[datetime]"));
            var cover = items[0].QuerySelector(".np-block-latest-posts__featured-image.alignright img")!;
            Assert.Equal(image.Url, cover.GetAttribute("src"));
            Assert.Contains("max-width:120px", cover.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("max-height:80px", cover.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal("/latest-first", cover.ParentElement!.GetAttribute("href"));
            Assert.Equal("摘要", items[1].QuerySelector(".np-block-latest-posts__post-excerpt strong")!.TextContent);
            Assert.Null(items[1].QuerySelector(".np-block-latest-posts__read-more"));
            Assert.DoesNotContain("不泄漏", document.Body!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("错误", document.Body.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("草稿", document.Body.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("仅子分类", document.Body.TextContent, StringComparison.Ordinal);
        }
        Assert.Contains("media:" + image.Id.ToString(CultureInfo.InvariantCulture), result.CacheTags);
        Assert.Contains("content:" + first.Id.ToString(CultureInfo.InvariantCulture), result.CacheTags);
        var previewExcerpt = await renderer.RenderAsync(owner.Body, new BlockRenderOptions { Preview = true }, Ct);
        using (var document = Parse(previewExcerpt.Value))
        {
            Assert.Null(document.QuerySelector(".np-block-latest-posts__post-excerpt strong"));
            Assert.Contains("手写摘要不强行截断", document.Body!.TextContent, StringComparison.Ordinal);
        }
        var fullAttrs = JsonNode.Parse(widget.Attrs!.Value.GetRawText())!.AsObject();
        fullAttrs["displayPostContentRadio"] = "full_post";
        var fullTree = new BlockTree { Blocks = [new Block { Type = "core/latest-posts", Attrs = JsonSerializer.SerializeToElement(fullAttrs) }, new Block { Type = "core/read-more" }] };
        var full = await renderer.RenderDocumentAsync(fullTree, new BlockRenderOptions { Context = PostData.ContextFor(owner), Preview = true }, Ct);
        Assert.Contains(full.Styles, static css => css.Contains("grid-template-columns", StringComparison.Ordinal));
        Assert.DoesNotContain("<style", full.Html.Value, StringComparison.Ordinal);
        using (var document = Parse(full.Html.Value))
        {
            Assert.Equal("/latest-first", document.QuerySelector(".np-block-latest-posts__post-full-content .np-block-read-more")!.GetAttribute("href"));
            Assert.Equal("/latest-widget", document.Body!.Children[document.Body.ChildElementCount - 1].GetAttribute("href"));
        }
        Assert.Contains("np-block-latest-posts", (await site.SendAsync("/latest-widget", Ct)).Body, StringComparison.Ordinal);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:latest-posts", markup, StringComparison.Ordinal);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<li", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("latest-first", markup, StringComparison.Ordinal);
        // 模拟另一个站点的数字身份，真正走公开 WXR 映射；不依赖本站原始正文元数据。
        var originalAuthor = writer.ToString(CultureInfo.InvariantCulture);
        var originalCategory = category.Id.ToString(CultureInfo.InvariantCulture);
        item.Element(content + "encoded")!.Value = markup.Replace("\"selectedAuthor\":" + originalAuthor, "\"selectedAuthor\":910001", StringComparison.Ordinal).Replace("\"id\":" + originalCategory + ",", "\"id\":910002,", StringComparison.Ordinal);
        exported.Descendants(wp + "author").Single(element => element.Element(wp + "author_id")?.Value == originalAuthor).Element(wp + "author_id")!.Value = "910001";
        exported.Descendants(wp + "category").Single(element => element.Element(wp + "term_id")?.Value == originalCategory).Element(wp + "term_id")!.Value = "910002";
        var privateMeta = new XElement(item.Elements(wp + "postmeta").Single(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks"));
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "latest-widget-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await store.FindAsync("post", "latest-widget-public", Ct))!;
        var restoredWidget = Assert.Single(restored.Body.Blocks);
        Assert.Equal("core/latest-posts", restoredWidget.Type);
        Assert.Equal(writer, restoredWidget.Attrs!.Value.GetProperty("selectedAuthor").GetInt64());
        Assert.Equal(category.Id, restoredWidget.Attrs.Value.GetProperty("categories")[0].GetProperty("id").GetInt64());
        Assert.Equal("动态最新文章", restoredWidget.Attrs.Value.GetProperty("metadata").GetProperty("name").GetString());
        Assert.Equal("21px", restoredWidget.GetString("customFontSize"));
        using (var document = Parse((await renderer.RenderAsync(restored.Body, cancellationToken: Ct)).Value))
            Assert.Equal(3, document.QuerySelectorAll("ul.np-block-latest-posts > li").Length);
        var privateTree = JsonNode.Parse(privateMeta.Element(wp + "meta_value")!.Value)!.AsObject();
        var privateAttrs = privateTree["blocks"]![0]!["attrs"]!.AsObject();
        privateAttrs["selectedAuthor"] = 910001;
        privateAttrs["categories"]![0]!["id"] = 910002;
        privateMeta.Element(wp + "meta_value")!.Value = privateTree.ToJsonString();
        item.Add(privateMeta);
        item.Element(wp + "post_name")!.Value = "latest-widget-private";
        using var privateIncoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var privateReport = await services.GetRequiredService<IWxrImporter>().ImportAsync(privateIncoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
        Assert.Equal(1, privateReport.Contents);
        Assert.Empty(privateReport.Problems);
        var privateRestored = (await store.FindAsync("post", "latest-widget-private", Ct))!.Body.Blocks[0];
        Assert.Equal(writer, privateRestored.Attrs!.Value.GetProperty("selectedAuthor").GetInt64());
        Assert.Equal(category.Id, privateRestored.Attrs.Value.GetProperty("categories")[0].GetProperty("id").GetInt64());
        Assert.Equal("21px", privateRestored.GetString("customFontSize"));
        var missing = converter.Convert("<!-- wp:latest-posts {\"categories\":[{\"id\":999,\"name\":\"缺失分类\"}],\"selectedAuthor\":999} /-->", new HtmlConvertOptions { MapTermId = static (_, _) => null, MapAuthorId = static _ => null });
        Assert.DoesNotContain("<li>", (await renderer.RenderAsync(missing, cancellationToken: Ct)).Value, StringComparison.Ordinal);
        Assert.Equal("", (await renderer.RenderAsync(missing, new BlockRenderOptions { Preview = true }, Ct)).Value);
        var legacy = converter.Convert("<!-- wp:latest-posts {\"postLayout\":\"grid\",\"columns\":4} /-->");
        Assert.Equal(4, legacy.Blocks[0].Attrs!.Value.GetProperty("layout").GetProperty("columnCount").GetInt32());
        var recursive = new BlockTree { Blocks = [new Block { Type = "core/latest-posts", Attrs = JsonSerializer.SerializeToElement(new { postsToShow = 1, orderBy = "title", order = "asc", selectedAuthor = writer, categories = new[] { new { id = category.Id } }, displayPostContent = true, displayPostContentRadio = "full_post" }) }] };
        await store.SaveAsync(first.ToDraft() with { Body = recursive }, Ct);
        var bounded = await renderer.RenderAsync(recursive, cancellationToken: Ct);
        Assert.True(bounded.Value.Length < 10000);
        Assert.Contains("A 筛选文章", bounded.Value, StringComparison.Ordinal);

        // 查询出口独立用页面承载，复用本站作者和术语；同时核对公开保存与导入结构。
        var queryAlignments = new[] { "left", "center", "right", "wide", "full" };
        var queries = Enumerable.Range(0, queryAlignments.Length).Select(QueryFixture).ToArray();
        var queryTree = new BlockTree
        {
            Blocks = [BlockOf("cover", new JsonObject { ["src"] = image.Url, ["alt"] = "查询封面祖先" }, queries[0]),
                BlockOf("media-text", new JsonObject { ["mediaUrl"] = image.Url, ["mediaAlt"] = "查询媒体文字祖先" }, queries[1]),
                new Block { Type = "core/group", Children = [queries[2], new Block { Type = "core/group", Children = [queries[3], queries[4]] }] },
                BlockOf("post-template", new JsonObject()), BlockOf("query-pagination", new JsonObject()), BlockOf("query-no-results", new JsonObject())],
        };
        var querySource = queryTree.ToJson();
        var queryPage = (await store.SaveAsync(new ContentDraft("page") { Title = "查询公开出口", Slug = "query-public-save", AuthorId = writer, Status = ContentStatus.Published, Body = queryTree, AllowCustomCss = true }, Ct)).Content!;
        var persistedSource = queryPage.Body.ToJson();
        Assert.Equal("color: red;", queryPage.Body.Flatten().First(static block => block.Type == "core/query").GetString("customCss"));
        using var queryOutput = new MemoryStream();
        var queryRenderer = new QueryExportRendererGuard(renderer);
        var queryExporter = ActivatorUtilities.CreateInstance<NetPress.Transfer.Wxr.WxrExporter>(services, queryRenderer);
        Assert.Equal(1, await queryExporter.ExportAsync(queryOutput, new WxrExportOptions { Content = "page" }, Ct));
        Assert.Contains("core/cover", queryRenderer.RenderedBlockTypes);
        Assert.Contains("core/media-text", queryRenderer.RenderedBlockTypes);
        var queryExport = XDocument.Parse(Encoding.UTF8.GetString(queryOutput.ToArray()));
        var queryItem = Assert.Single(queryExport.Descendants("item"));
        Assert.Equal(queryPage.Slug, queryItem.Element(wp + "post_name")!.Value);
        Assert.Contains(queryItem.Elements(wp + "postmeta"), meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks");
        var queryMarkup = queryItem.Element(content + "encoded")!.Value;
        queryItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        Assert.DoesNotContain(queryItem.Elements(wp + "postmeta"), meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true);
        Assert.Equal(queryMarkup, queryItem.Element(content + "encoded")!.Value);
        Assert.Equal(querySource, queryTree.ToJson());
        Assert.Equal(persistedSource, queryPage.Body.ToJson());
        Assert.Equal(persistedSource, (await store.FindAsync("page", queryPage.Slug, Ct))!.Body.ToJson());
        Assert.DoesNotContain("A 筛选文章", queryMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("latest-first", queryMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("<ul", queryMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("<nav", queryMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("page-numbers", queryMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("?query-", queryMarkup, StringComparison.Ordinal);
        using (var queryDocument = Parse(queryMarkup))
        {
            Assert.Equal(5, queryDocument.QuerySelectorAll("section.wp-block-query").Length);
            Assert.Null(queryDocument.QuerySelector("ul, nav, h1, h2, time"));
            Assert.Equal(image.Url, queryDocument.QuerySelector(".wp-block-cover img")!.GetAttribute("src"));
            Assert.Equal(image.Url, queryDocument.QuerySelector(".wp-block-media-text__media img")!.GetAttribute("src"));
            for (var index = 0; index < queries.Length; index++)
            {
                var shell = queryDocument.QuerySelector("#query-save-" + index.ToString(CultureInfo.InvariantCulture))!;
                Assert.Equal(new[] { "p", "p" }, shell.Children.Select(static element => element.LocalName));
                Assert.Equal("安全富文本", shell.QuerySelector("p strong")!.TextContent);
                Assert.Equal("无结果仍保留", shell.Children[1].TextContent);
            }
        }
        var savedQueries = QueryComments("query");
        Assert.Equal(5, savedQueries.Length);
        var queryIds = savedQueries.Select(static attrs => attrs["queryId"]!.GetValue<int>()).ToArray();
        Assert.Equal(5, queryIds.Distinct().Count());
        Assert.Equal(7, queryIds[1]);
        Assert.NotEqual(7, queryIds[2]);
        Assert.All(queryIds, static id => Assert.True(id >= 0));
        for (var index = 0; index < queries.Length; index++)
        {
            var saved = savedQueries[index];
            var native = saved["query"]!.AsObject();
            var original = JsonNode.Parse(queries[index].Attrs!.Value.GetRawText())!.AsObject();
            Assert.Equal(index == 1, native["inherit"]!.GetValue<bool>());
            Assert.Equal(10, native["perPage"]!.GetValue<int>());
            Assert.Equal(writer, native["author"]!.GetValue<long>());
            Assert.Equal(index == 2 ? "没有命中的查询出口关键词" : "", native["search"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(original["query"]!["futureNative"], native["futureNative"]));
            Assert.Equal(index % 2 == 0 ? "wide" : "full", saved["align"]!.GetValue<string>());
            Assert.Equal("section", saved["tagName"]!.GetValue<string>());
            Assert.Equal("constrained", saved["layout"]!["type"]!.GetValue<string>());
            Assert.Equal("query-save-" + index.ToString(CultureInfo.InvariantCulture), saved["anchor"]!.GetValue<string>());
            Assert.False(saved.ContainsKey("fontSize"));
            Assert.False(saved.ContainsKey("textColor"));
            Assert.False(saved.ContainsKey("backgroundColor"));
            Assert.Null(saved["style"]?["typography"]);
            Assert.Null(saved["style"]?["color"]);
            Assert.Null(saved["style"]?["border"]);
            Assert.Null(saved["style"]?["spacing"]);
            Assert.True(saved["style"]?["css"]?.GetValue<string>() == "color: red;", saved.ToJsonString());
            AssertBinding(saved);
            var snapshot = saved["metadata"]!["netpressQuery"]!;
            Assert.Equal(1, snapshot["version"]!.GetValue<int>());
            Assert.True(JsonNode.DeepEquals(native, snapshot["nativeQuery"]));
            foreach (var field in new[] { "author", "inherit", "search", "taxonomy", "terms", "termFilters" })
                Assert.True(JsonNode.DeepEquals(original[field], snapshot["attributes"]![field]));
        }
        var included = new[] { category.Id, childCategory.Id }.Order().ToArray();
        Assert.Equal(included, savedQueries[0]["query"]!["taxQuery"]!["include"]!["category"]!.AsArray().Select(static id => id!.GetValue<long>()));
        Assert.Equal(included, savedQueries[1]["query"]!["taxQuery"]!["include"]!["category"]!.AsArray().Select(static id => id!.GetValue<long>()));
        Assert.Null(savedQueries[2]["query"]!["taxQuery"]!["include"]);
        Assert.Equal(new[] { category.Id }, savedQueries[2]["query"]!["taxQuery"]!["exclude"]!["category"]!.AsArray().Select(static id => id!.GetValue<long>()));
        Assert.Equal(new[] { category.Id, otherCategory.Id }.Order(), savedQueries[3]["query"]!["taxQuery"]!["exclude"]!["category"]!.AsArray().Select(static id => id!.GetValue<long>()));
        Assert.Equal(new long[] { 0 }, savedQueries[4]["query"]!["taxQuery"]!["include"]!["category"]!.AsArray().Select(static id => id!.GetValue<long>()));
        foreach (var name in new[] { "post-template", "query-pagination", "query-no-results" })
        {
            var comments = QueryComments(name);
            Assert.Equal(5, comments.Length);
            Assert.Single(QueryComments(name, selfClosing: true));
            for (var index = 0; index < comments.Length; index++)
            {
                var saved = comments[index];
                AssertBinding(saved);
                Assert.False(saved.ContainsKey("tagName"));
                Assert.Equal(name == "post-template" ? (index % 2 == 0 ? "full" : "wide") : queryAlignments[index], saved["align"]!.GetValue<string>());
                if (name == "post-template")
                {
                    Assert.Equal("grid", saved["layout"]!["type"]!.GetValue<string>());
                    Assert.Equal(2, saved["layout"]!["columnCount"]!.GetValue<int>());
                    foreach (var side in new[] { "top", "right", "bottom", "left" })
                    {
                        Assert.Equal("3px", saved["style"]!["spacing"]!["margin"]![side]!.GetValue<string>());
                        Assert.Equal("5px", saved["style"]!["spacing"]!["padding"]![side]!.GetValue<string>());
                        Assert.Equal("2px", saved["style"]!["border"]![side]!["width"]!.GetValue<string>());
                    }
                    Assert.Equal("9px", saved["style"]!["spacing"]!["blockGap"]!.GetValue<string>());
                }
                else if (name == "query-pagination")
                {
                    Assert.Equal("chevron", saved["paginationArrow"]!.GetValue<string>());
                    Assert.False(saved["showLabel"]!.GetValue<bool>());
                }
            }
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(queryMarkup, @"<!-- wp:" + name + @" .*? -->(?<body>.*?)<!-- /wp:" + name + @" -->", System.Text.RegularExpressions.RegexOptions.Singleline))
            {
                Assert.StartsWith("<!-- wp:", match.Groups["body"].Value.Trim(), StringComparison.Ordinal);
                using var childrenDocument = Parse(match.Groups["body"].Value);
                Assert.Equal(name == "query-pagination" ? 0 : 1, childrenDocument.Body!.ChildElementCount);
            }
        }
        foreach (var name in new[] { "query-pagination-previous", "query-pagination-numbers", "query-pagination-next", "post-title", "post-date", "post-excerpt", "post-author" })
        {
            var comments = QueryComments(name, selfClosing: true);
            Assert.Equal(5, comments.Length);
            Assert.DoesNotContain("<!-- /wp:" + name + " -->", queryMarkup, StringComparison.Ordinal);
            if (name.StartsWith("query-pagination-", StringComparison.Ordinal))
            {
                foreach (var saved in comments)
                {
                    AssertBinding(saved);
                    Assert.False(saved.ContainsKey("textColor"));
                    Assert.Null(saved["style"]?["spacing"]);
                    if (name == "query-pagination-numbers")
                        Assert.Equal(4, saved["midSize"]!.GetValue<int>());
                    else
                        Assert.Equal(name.EndsWith("previous", StringComparison.Ordinal) ? "自定上一页" : "自定下一页", saved["label"]!.GetValue<string>());
                }
            }
            else if (name == "post-date")
            {
                Assert.All(comments, static saved => Assert.Equal("Y-m-d", saved["format"]!.GetValue<string>()));
            }
            else if (name == "post-title")
            {
                Assert.All(comments, static saved => Assert.Equal(3, saved["level"]!.GetValue<int>()));
            }
            else if (name == "post-excerpt")
            {
                Assert.All(comments, static saved => Assert.Equal(17, saved["excerptLength"]!.GetValue<int>()));
            }
            else if (name == "post-author")
            {
                Assert.All(comments, static saved => Assert.False(saved["showAvatar"]!.GetValue<bool>()));
            }
        }

        // 同一场景继续导入公开动态模板；不依赖私有正文，不把已导出的页面当作已有项跳过。
        queryItem.Element(wp + "post_id")!.Value = "9400001";
        queryItem.Element(wp + "post_name")!.Value = "query-public-import";
        using var queryIncoming = new MemoryStream(Encoding.UTF8.GetBytes(queryExport.ToString()));
        var queryReport = await services.GetRequiredService<IWxrImporter>().ImportAsync(queryIncoming, new WxrImportOptions { FallbackAuthorId = admin, AllowCustomCss = true }, Ct);
        Assert.Equal(1, queryReport.Contents);
        Assert.Empty(queryReport.Problems);
        var importedQuery = (await store.FindAsync("page", "query-public-import", Ct))!;
        var importedLoops = importedQuery.Body.Flatten().Where(static block => block.Type == "core/query").ToArray();
        Assert.Equal(5, importedLoops.Length);
        Assert.Equal(writer, importedLoops[0].Attrs!.Value.GetProperty("author").GetInt64());
        Assert.Equal(category.Slug, importedLoops[0].GetString("terms"));
        Assert.Equal("color: red;", importedLoops[0].GetString("customCss"));
        Assert.True(importedLoops[0].Attrs!.Value.GetProperty("query").GetProperty("futureNative").GetProperty("flag").GetBoolean());
        foreach (var name in new[] { "post-template", "query-pagination", "query-no-results", "query-pagination-previous", "query-pagination-numbers", "query-pagination-next" })
            Assert.Equal(queryPage.Body.Flatten().Count(block => block.Type == "core/" + name), importedQuery.Body.Flatten().Count(block => block.Type == "core/" + name));

        // 快照未改时恢复本站扩展；原生修改查询后必须采用新查询，并在源身份比较之后映射。
        var pristine = savedQueries[0].DeepClone().AsObject();
        var mapping = new HtmlConvertOptions { MapAuthorId = id => id == writer ? 950001 : null, MapTermId = (_, id) => id == category.Id ? 950002 : id == childCategory.Id ? 950003 : null };
        var intact = converter.Convert("<!-- wp:query " + pristine.ToJsonString() + " /-->", mapping).Blocks[0];
        Assert.Equal(950001, intact.Attrs!.Value.GetProperty("author").GetInt64());
        Assert.Equal(category.Slug, intact.GetString("terms"));
        pristine["query"]!["search"] = "原生后来编辑";
        var edited = converter.Convert("<!-- wp:query " + pristine.ToJsonString() + " /-->", mapping).Blocks[0];
        Assert.Equal("原生后来编辑", edited.GetString("search"));
        Assert.Equal("", edited.GetString("terms"));
        Assert.False(edited.Attrs!.Value.GetProperty("termFilters")[0].GetProperty("includeChildren").GetBoolean());
        Assert.Equal(new long[] { 950002, 950003 }.Order(), edited.Attrs.Value.GetProperty("termFilters")[0].GetProperty("ids").EnumerateArray().Select(static id => id.GetInt64()).Order());

        // 当前项早于目标页面；公开和私有原生配置都必须在登记全部内容后回填，不能沿用本地同号。
        foreach (var privateBody in new[] { false, true })
        {
            var referenceExport = new XDocument(queryExport);
            var referenceItem = Assert.Single(referenceExport.Descendants("item"));
            referenceItem.Parent!.Add(new XElement(exported.Descendants(wp + "author").Single(element => element.Element(wp + "author_id")?.Value == admin.ToString(CultureInfo.InvariantCulture))));
            var sourceId = privateBody ? 9400011L : 9400021L;
            var targetId = sourceId + 1;
            var nativeAttrs = new JsonObject { ["query"] = new JsonObject { ["postType"] = "page", ["inherit"] = false, ["perPage"] = null, ["author"] = new JsonArray(writer, admin), ["parents"] = new JsonArray(0, targetId), ["exclude"] = new JsonArray(targetId) } };
            referenceItem.Element(wp + "post_id")!.Value = sourceId.ToString(CultureInfo.InvariantCulture);
            var slug = privateBody ? "query-reference-private" : "query-reference-public";
            referenceItem.Element(wp + "post_name")!.Value = slug;
            referenceItem.Element(content + "encoded")!.Value = "<!-- wp:query " + nativeAttrs.ToJsonString() + " --><!-- wp:post-template --><!-- wp:post-title /--><!-- /wp:post-template --><!-- /wp:query -->";
            if (privateBody)
            {
                var privateBodyTree = new BlockTree { Blocks = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(nativeAttrs), Children = [new Block { Type = "core/post-template", Children = [new Block { Type = "core/post-title" }] }] }] };
                referenceItem.Add(new XElement(wp + "postmeta", new XElement(wp + "meta_key", "_netpress_blocks"), new XElement(wp + "meta_value", privateBodyTree.ToJson())));
            }
            var targetItem = new XElement(referenceItem);
            targetItem.Element(wp + "post_id")!.Value = targetId.ToString(CultureInfo.InvariantCulture);
            targetItem.Element(wp + "post_name")!.Value = slug + "-target";
            targetItem.Element(content + "encoded")!.Value = "<!-- wp:paragraph --><p>前向目标</p><!-- /wp:paragraph -->";
            targetItem.Elements(wp + "postmeta").Remove();
            referenceItem.Parent!.Add(targetItem);
            using var referenceIncoming = new MemoryStream(Encoding.UTF8.GetBytes(referenceExport.ToString()));
            var referenceReport = await services.GetRequiredService<IWxrImporter>().ImportAsync(referenceIncoming, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
            Assert.Equal(2, referenceReport.Contents);
            Assert.Empty(referenceReport.Problems);
            var targetContent = (await store.FindAsync("page", slug + "-target", Ct))!;
            var referenceLoop = (await store.FindAsync("page", slug, Ct))!.Body.Blocks[0];
            var mapped = referenceLoop.Attrs!.Value;
            Assert.Equal(new[] { writer, admin }.Order(), mapped.GetProperty("authors").EnumerateArray().Select(static id => id.GetInt64()).Order());
            Assert.Equal(new[] { 0L, targetContent.Id }, mapped.GetProperty("parents").EnumerateArray().Select(static id => id.GetInt64()));
            Assert.Equal(targetContent.Id, mapped.GetProperty("exclude")[0].GetInt64());
            Assert.Equal(targetContent.Id, mapped.GetProperty("query").GetProperty("exclude")[0].GetInt64());
            Assert.False(mapped.TryGetProperty("wpPendingQueryTargets", out _));
            Assert.Equal(JsonValueKind.Null, mapped.GetProperty("perPage").ValueKind);
        }

        // 首轮缺目标，即使本站有同号页面也不能误连；同一源重导才允许未编辑条件回填。
        var pendingExport = new XDocument(queryExport);
        var pendingItem = Assert.Single(pendingExport.Descendants("item"));
        var pendingTarget = queryPage.Id;
        SetQueryItem(pendingItem, 9700001, "query-pending-untouched", pendingTarget);
        var editedItem = new XElement(pendingItem);
        SetQueryItem(editedItem, 9700002, "query-pending-edited", pendingTarget);
        pendingItem.Parent!.Add(editedItem);
        foreach (var (id, slug) in new[] { (9700003L, "query-pending-type-edited"), (9700004L, "query-pending-other-origin"), (9700005L, "query-pending-type-null") })
        {
            var variant = new XElement(pendingItem);
            SetQueryItem(variant, id, slug, pendingTarget);
            pendingItem.Parent.Add(variant);
        }
        var pendingReport = await ImportQueryDocument(pendingExport);
        Assert.Equal(5, pendingReport.Contents);
        Assert.Equal(5, pendingReport.Problems.Count);
        foreach (var slug in new[] { "query-pending-untouched", "query-pending-edited" })
        {
            var pendingLoop = (await store.FindAsync("page", slug, Ct))!.Body.Blocks[0];
            Assert.Equal(-1, pendingLoop.Attrs!.Value.GetProperty("exclude")[0].GetInt64());
            Assert.True(pendingLoop.Attrs.Value.TryGetProperty("wpPendingQueryTargets", out _));
            Assert.DoesNotContain("np-post-template__item", (await renderer.RenderAsync(new BlockTree { Blocks = [pendingLoop] }, cancellationToken: Ct)).Value, StringComparison.Ordinal);
        }
        var changedPage = (await store.FindAsync("page", "query-pending-edited", Ct))!;
        var changedBody = BlockTree.Parse(changedPage.Body.ToJson());
        var changedAttrs = JsonNode.Parse(changedBody.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
        changedAttrs["exclude"] = new JsonArray();
        changedAttrs["parents"] = new JsonArray();
        changedBody.Blocks[0].Attrs = JsonSerializer.SerializeToElement(changedAttrs);
        await store.SaveAsync(changedPage.ToDraft() with { Body = changedBody }, Ct);
        foreach (var slug in new[] { "query-pending-type-edited", "query-pending-other-origin", "query-pending-type-null" })
        {
            var changed = (await store.FindAsync("page", slug, Ct))!;
            var treeCopy = BlockTree.Parse(changed.Body.ToJson());
            var attrsCopy = JsonNode.Parse(treeCopy.Blocks[0].Attrs!.Value.GetRawText())!.AsObject();
            if (slug == "query-pending-type-edited")
                attrsCopy["postType"] = "post";
            else if (slug == "query-pending-type-null")
                attrsCopy["postType"] = null;
            else
                attrsCopy["wpPendingQueryTargets"]!["origin"] = "https://different-source.invalid|9700004";
            treeCopy.Blocks[0].Attrs = JsonSerializer.SerializeToElement(attrsCopy);
            await store.SaveAsync(changed.ToDraft() with { Body = treeCopy }, Ct);
        }
        var pendingTargetItem = new XElement(pendingItem);
        pendingTargetItem.Element(wp + "post_id")!.Value = pendingTarget.ToString(CultureInfo.InvariantCulture);
        pendingTargetItem.Element(wp + "post_name")!.Value = "query-pending-target";
        pendingTargetItem.Element("title")!.Value = "查询迟到的目标";
        pendingTargetItem.Element(content + "encoded")!.Value = "<!-- wp:paragraph --><p>迟到的目标</p><!-- /wp:paragraph -->";
        pendingItem.Parent!.Add(pendingTargetItem);
        var refillReport = await ImportQueryDocument(pendingExport);
        Assert.Equal(1, refillReport.Contents);
        Assert.Equal(2, refillReport.Problems.Count);
        var actualTarget = (await store.FindAsync("page", "query-pending-target", Ct))!;
        Assert.NotEqual(pendingTarget, actualTarget.Id);
        var untouchedAttrs = (await store.FindAsync("page", "query-pending-untouched", Ct))!.Body.Blocks[0].Attrs!.Value;
        Assert.Equal(actualTarget.Id, untouchedAttrs.GetProperty("exclude")[0].GetInt64());
        Assert.False(untouchedAttrs.TryGetProperty("wpPendingQueryTargets", out _));
        var editedAttrs = (await store.FindAsync("page", "query-pending-edited", Ct))!.Body.Blocks[0].Attrs!.Value;
        Assert.Empty(editedAttrs.GetProperty("exclude").EnumerateArray());
        Assert.False(editedAttrs.TryGetProperty("wpPendingQueryTargets", out _));

        var typeEditedAttrs = (await store.FindAsync("page", "query-pending-type-edited", Ct))!.Body.Blocks[0].Attrs!.Value;
        Assert.Equal(-1, typeEditedAttrs.GetProperty("exclude")[0].GetInt64());
        Assert.False(typeEditedAttrs.TryGetProperty("wpPendingQueryTargets", out _));
        var typeResetAttrs = (await store.FindAsync("page", "query-pending-type-null", Ct))!.Body.Blocks[0].Attrs!.Value;
        Assert.Equal(-1, typeResetAttrs.GetProperty("exclude")[0].GetInt64());
        Assert.False(typeResetAttrs.TryGetProperty("wpPendingQueryTargets", out _));
        var foreignAttrs = (await store.FindAsync("page", "query-pending-other-origin", Ct))!.Body.Blocks[0].Attrs!.Value;
        Assert.Equal(-1, foreignAttrs.GetProperty("exclude")[0].GetInt64());
        Assert.Equal("https://different-source.invalid|9700004", foreignAttrs.GetProperty("wpPendingQueryTargets").GetProperty("origin").GetString());

        // 两条源记录同号时不能任选其一，包含与排除均保留未解析身份。
        var ambiguousExport = new XDocument(queryExport);
        var ambiguousQuery = Assert.Single(ambiguousExport.Descendants("item"));
        SetQueryItem(ambiguousQuery, 9700010, "query-ambiguous", 9700011);
        foreach (var suffix in new[] { "a", "b" })
        {
            var duplicate = new XElement(pendingTargetItem);
            duplicate.Element(wp + "post_id")!.Value = "9700011";
            duplicate.Element(wp + "post_name")!.Value = "query-duplicate-" + suffix;
            duplicate.Element("title")!.Value = "重复来源 " + suffix;
            ambiguousQuery.Parent!.Add(duplicate);
        }
        var ambiguousReport = await ImportQueryDocument(ambiguousExport);
        Assert.Equal(3, ambiguousReport.Contents);
        Assert.Contains(ambiguousReport.Problems, static problem => problem.Contains("歧义", StringComparison.Ordinal));
        var ambiguousAttrs = (await store.FindAsync("page", "query-ambiguous", Ct))!.Body.Blocks[0].Attrs!.Value;
        Assert.Equal(-1, ambiguousAttrs.GetProperty("exclude")[0].GetInt64());
        Assert.Equal(-1, ambiguousAttrs.GetProperty("parents")[0].GetInt64());

        // 独立迁移组统一收集结果，前一组断言失败不能遮住后续整批场景。
        var transferFailures = new List<string>();
        foreach (var (name, run) in new (string Name, Func<Task> Run)[]
        {
            ("文章叶子", () => VerifyPostLeafTransferAsync(services, writer, admin)),
            ("作者名称", () => VerifyAuthorNameTransferAsync(services, writer, admin)),
            ("动态正文", () => VerifyPostContentTransferAsync(services, writer, admin)),
            ("B1容器", () => VerifyB1ContainerTransferAsync(services, writer, admin)),
            ("查询与导航布局", () => VerifyQueryLayoutNavigationTransferAsync(services, writer, admin)),
            ("嵌入图注", () => VerifyEmbedCaptionTransferAsync(services, writer, admin)),
            ("音频附件", () => VerifyAudioAttachmentTransferAsync(services, admin)),
            ("详情手风琴与标签页", () => VerifyFiniteContainerTransferAsync(services, writer)),
            ("简码", VerifyShortcodeTransferAsync),
        })
        {
            try
            { await run(); }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                transferFailures.Add(name + "：" + exception);
            }
        }
        Assert.True(transferFailures.Count == 0, string.Join(Environment.NewLine, transferFailures));

        void SetQueryItem(XElement sourceItem, long sourceId, string slug, long target)
        {
            sourceItem.Element(wp + "post_id")!.Value = sourceId.ToString(CultureInfo.InvariantCulture);
            sourceItem.Element(wp + "post_name")!.Value = slug;
            sourceItem.Element("title")!.Value = slug;
            var attrs = new JsonObject { ["query"] = new JsonObject { ["postType"] = "page", ["inherit"] = false, ["exclude"] = new JsonArray(target), ["parents"] = new JsonArray(target) } };
            sourceItem.Element(content + "encoded")!.Value = "<!-- wp:query " + attrs.ToJsonString() + " --><!-- wp:post-template --><!-- wp:post-title /--><!-- /wp:post-template --><!-- /wp:query -->";
        }

        async Task<WxrImportReport> ImportQueryDocument(XDocument sourceDocument)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(sourceDocument.ToString()));
            return await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = admin }, Ct);
        }

        JsonObject[] QueryComments(string name, bool selfClosing = false) =>
            System.Text.RegularExpressions.Regex.Matches(queryMarkup, @"<!-- wp:" + name + @" (?<attrs>\{.*?\})" + (selfClosing ? " /-->" : " -->"))
                .Select(static match => JsonNode.Parse(match.Groups["attrs"].Value)!.AsObject()).ToArray();

        static void AssertBinding(JsonObject saved)
        {
            Assert.Equal("出口命名", saved["metadata"]!["name"]!.GetValue<string>());
            Assert.Equal("vendor/query-source", saved["metadata"]!["bindings"]!["customSlot"]!["source"]!.GetValue<string>());
            Assert.False(saved.ContainsKey("wpBindingDeclarations"));
        }

        Block QueryFixture(int index)
        {
            var attrs = Appearance(new JsonObject
            {
                ["tagName"] = "section",
                ["anchor"] = "query-save-" + index.ToString(CultureInfo.InvariantCulture),
                ["align"] = index % 2 == 0 ? "wide" : "full",
                ["layout"] = new JsonObject { ["type"] = "constrained" },
                ["author"] = writer,
                ["query"] = new JsonObject { ["futureNative"] = new JsonObject { ["flag"] = true, ["values"] = new JsonArray(1, "opaque") } },
                ["fontSize"] = "large",
                ["textColor"] = "primary",
                ["backgroundColor"] = "secondary",
                ["style"] = JsonNode.Parse("{\"typography\":{\"fontSize\":\"28px\"},\"color\":{\"text\":\"#123456\"},\"border\":{\"width\":\"2px\",\"style\":\"solid\"},\"spacing\":{\"padding\":{\"top\":\"8px\"}}}"),
                ["customCss"] = "color: red;",
            });
            if (index is 1 or 2)
                attrs["queryId"] = 7;
            if (index == 0)
            {
                attrs["taxonomy"] = "category";
                attrs["terms"] = category.Slug;
            }
            else
            {
                attrs["inherit"] = index == 1;
                attrs["search"] = index == 2 ? "没有命中的查询出口关键词" : "";
                if (index is 1 or 2)
                {
                    attrs["termFilters"] = new JsonArray(new JsonObject { ["taxonomy"] = "category", ["ids"] = new JsonArray(category.Id), ["slugs"] = new JsonArray(category.Slug), ["includeChildren"] = index == 1, ["exclude"] = index == 2 });
                }
                else if (index == 3)
                {
                    attrs["termFilters"] = new JsonArray(
                        new JsonObject { ["taxonomy"] = "category", ["ids"] = new JsonArray(category.Id), ["includeChildren"] = false, ["exclude"] = true },
                        new JsonObject { ["taxonomy"] = "category", ["ids"] = new JsonArray(otherCategory.Id), ["includeChildren"] = false, ["exclude"] = true });
                }
                else if (index == 4)
                {
                    attrs["termFilters"] = new JsonArray(new JsonObject { ["taxonomy"] = "category", ["ids"] = new JsonArray(0), ["includeChildren"] = false });
                }
            }
            var template = Appearance(new JsonObject { ["align"] = index % 2 == 0 ? "full" : "wide", ["layout"] = new JsonObject { ["type"] = "grid", ["columnCount"] = 2 }, ["customBlockGap"] = "9px" });
            foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
            {
                template["customMargin" + side] = "3px";
                template["customPadding" + side] = "5px";
                template["border" + side] = new JsonObject { ["width"] = "2px", ["style"] = "solid", ["color"] = "#123456" };
            }
            return BlockOf("query", attrs,
                BlockOf("post-template", template, BlockOf("paragraph", new JsonObject { ["text"] = "模板<strong>安全富文本</strong>" }),
                    BlockOf("post-title", new JsonObject { ["level"] = 3, ["isLink"] = true }), BlockOf("post-date", new JsonObject { ["format"] = "yyyy-MM-dd" }),
                    BlockOf("post-excerpt", new JsonObject { ["excerptLength"] = 17 }), BlockOf("post-author", new JsonObject { ["showAvatar"] = false })),
                BlockOf("query-pagination", Appearance(new JsonObject { ["align"] = queryAlignments[index], ["paginationArrow"] = "chevron", ["showLabel"] = false }),
                    PaginationLeaf("previous", new JsonObject { ["label"] = "自定上一页" }), PaginationLeaf("numbers", new JsonObject { ["midSize"] = 4 }), PaginationLeaf("next", new JsonObject { ["label"] = "自定下一页" })),
                BlockOf("query-no-results", Appearance(new JsonObject { ["align"] = queryAlignments[index] }), BlockOf("paragraph", new JsonObject { ["text"] = "无结果<strong>仍保留</strong>" })));
        }

        static Block PaginationLeaf(string name, JsonObject attrs)
        {
            attrs["textColor"] = "primary";
            attrs["customPaddingTop"] = "13px";
            attrs["customMarginLeft"] = "14px";
            return BlockOf("query-pagination-" + name, Appearance(attrs));
        }

        static JsonObject Appearance(JsonObject attrs)
        {
            attrs["metadata"] = new JsonObject { ["name"] = "出口命名" };
            attrs["wpBindingDeclarations"] = new JsonObject { ["customSlot"] = new JsonObject { ["source"] = "vendor/query-source", ["args"] = new JsonObject { ["key"] = "original" } } };
            return attrs;
        }

        static Block BlockOf(string name, JsonObject attrs, params Block[] children) => new() { Type = "core/" + name, Attrs = JsonSerializer.SerializeToElement(attrs), Children = children };

        async Task<Content> Save(string title, string slug, long author, long term, string status, BlockTree contentBody, string? excerpt = null, string? password = null) =>
            (await store.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, AuthorId = author, Status = status, Body = contentBody, Excerpt = excerpt, Password = password, FeaturedMediaId = image.Id, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [term] } }, Ct)).Content!;
        static AngleSharp.Dom.IDocument Parse(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
    }

    /// <summary>显式简码的原文身份、公私往返与跨站媒体引用独立验证，导出不执行插件。</summary>
    private static async Task VerifyShortcodeTransferAsync()
    {
        var failures = new List<string>();
        async Task Check(string name, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failures.Add(name + ": " + error);
            }
        }
        await using var factory = new SiteFactory();
        await using var source = await factory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], cancellationToken: Ct);
        await using var scope = source.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var library = services.GetRequiredService<IMediaLibrary>();
        var converter = new HtmlBlockConverter();
        var audio = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio", "tone.mp3"), Ct);
        var media = new List<MediaItem>();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (name, bytes) in new[] { ("shortcode-transfer.png", ApiClient.Pixel), ("shortcode-transfer.mp3", audio) })
        {
            using var input = new MemoryStream(bytes);
            var item = (await library.UploadAsync(new MediaUpload { FileName = name, Content = input, ExtractEmbeddedArtwork = false }, Ct)).Item!;
            media.Add(item);
            files[Path.GetFileName(new Uri("https://example.invalid" + item.Url).AbsolutePath)] = bytes;
        }
        var image = media.Single(item => item.IsImage);
        var track = media.Single(item => !item.IsImage);
        var texts = new[]
        {
            "[unknown foo='单引号' bar=\"双引号\"]原文[/unknown]",
            "[[np_scope]]",
            "[np_raw][np_scope][/np_raw]",
            "  \n[np_probe\n title='多行']正文\n第二行[/np_probe]\n\n  ",
            "[gallery ids='" + image.Id.ToString(CultureInfo.InvariantCulture) + "']",
            "[playlist ids=\"" + track.Id.ToString(CultureInfo.InvariantCulture) + "\"]",
            "[np_export_probe]",
        };
        var body = new BlockTree
        {
            Blocks = texts.Select((text, index) => new Block
            {
                Id = "shortcode-" + index.ToString(CultureInfo.InvariantCulture),
                Type = "core/shortcode",
                Name = "简码命名" + index.ToString(CultureInfo.InvariantCulture),
                Attrs = JsonSerializer.SerializeToElement(new { text, @lock = new { move = true, remove = true }, future = new { opaque = new object?[] { 7, null, "未知" } }, wpBindingDeclarations = new { text = new { source = "vendor/opaque-shortcode", args = new { key = "_raw", payload = new object?[] { null, 9 } } } } }),
            }).Concat(new[]
        {
            new Block { Type = "core/html", Attrs = JsonSerializer.SerializeToElement(new { html = "<div>[np_export_probe]</div>" }) },
            new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = image.Id, src = image.Url, caption = "图片说明 [np_export_probe]" }) },
        }).ToArray()
        };
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "简码迁移", Slug = "shortcode-transfer", Status = ContentStatus.Published, Body = body }, Ct)).Content!;
        var beforeProbe = PipelinePlugin.ShortcodeCalls;
        var probe = await services.GetRequiredService<IBlockRenderer>().RenderBlockAsync(saved.Body.Blocks[6], cancellationToken: Ct);
        Assert.Contains("data-np-export", probe.Html.Value, StringComparison.Ordinal);
        Assert.Equal(beforeProbe + 1, PipelinePlugin.ShortcodeCalls);
        var original = saved.Body.ToJson();
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        async Task<XDocument> Export(IServiceProvider provider, string slug)
        {
            var calls = PipelinePlugin.ShortcodeCalls;
            using var output = new MemoryStream();
            await provider.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
            Assert.Equal(calls, PipelinePlugin.ShortcodeCalls);
            var document = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
            document.Descendants("item").Where(item => item.Element(wp + "post_name")?.Value != slug && item.Element(wp + "post_type")?.Value != "attachment").Remove();
            return document;
        }
        var exported = await Export(services, saved.Slug);
        var exportedItem = exported.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == saved.Slug && item.Element(wp + "post_type")?.Value == "post");
        var markup = exportedItem.Element(content + "encoded")!.Value;
        await Check("显式块保持身份及保存属性", () =>
        {
            Assert.Equal(texts.Length, CountOf(markup, "<!-- wp:shortcode"));
            Assert.DoesNotContain("data-np-export", markup, StringComparison.Ordinal);
            Assert.Contains("<div>[np_export_probe]</div>", markup, StringComparison.Ordinal);
            Assert.Contains("图片说明 [np_export_probe]", markup, StringComparison.Ordinal);
            AssertSources(converter.Convert(markup), texts);
            Assert.Equal("core/gallery", Assert.Single(converter.Convert("[gallery ids='71,72']").Blocks).Type);
            return Task.CompletedTask;
        });
        foreach (var privateBackup in new[] { true, false })
        {
            foreach (var includeAttachments in new[] { true, false })
            {
                await Check($"公私跨站 private={privateBackup}, attachments={includeAttachments}", async () =>
                {
                    var incoming = new XDocument(exported);
                    if (!privateBackup)
                    {
                        incoming.Descendants(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                    }
                    if (!includeAttachments)
                    {
                        incoming.Descendants("item").Where(item => item.Element(wp + "post_type")?.Value == "attachment").Remove();
                    }
                    await using var targetFactory = new SiteFactory();
                    await using var target = await targetFactory.CreateAsync([typeof(PostsPlugin), typeof(PipelinePlugin)], configure: null, theme: null, themesPath: null, install: true, cancellationToken: Ct,
                        hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<IAttachmentFetcher>(new AudioTransferFetcher(files)))));
                    await using var targetScope = target.CreateScope();
                    var targetServices = targetScope.ServiceProvider;
                    var targetLibrary = targetServices.GetRequiredService<IMediaLibrary>();
                    var targetContents = targetServices.GetRequiredService<IContentStore>();
                    // 先占用源站数字 ID，防止没有附件时意外拿到本地同号图片或音轨。
                    while ((await targetLibrary.QueryAsync(new MediaQuery { PageSize = 100 }, Ct)).Items.All(item => item.Id <= media.Max(entry => entry.Id)))
                    {
                        using var bytes = new MemoryStream(ApiClient.Pixel);
                        var local = (await targetLibrary.UploadAsync(new MediaUpload { FileName = "collision.png", Content = bytes }, Ct)).Item!;
                        if (local.Id > media.Max(entry => entry.Id))
                        {
                            break;
                        }
                    }
                    using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                    var report = await targetServices.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FetchAttachments = includeAttachments }, Ct);
                    Assert.Equal(1, report.Contents);
                    Assert.Empty(report.Problems);
                    var restored = (await targetContents.FindAsync("post", saved.Slug, Ct))!;
                    var expected = texts.ToArray();
                    if (includeAttachments)
                    {
                        var importedMedia = (await targetLibrary.QueryAsync(new MediaQuery { PageSize = 100 }, Ct)).Items;
                        var mappedImage = Assert.Single(importedMedia, item => item.Title == image.Title);
                        var mappedTrack = Assert.Single(importedMedia, item => item.Title == track.Title);
                        Assert.NotEqual(image.Id, mappedImage.Id);
                        Assert.NotEqual(track.Id, mappedTrack.Id);
                        expected[4] = "[gallery ids='" + mappedImage.Id.ToString(CultureInfo.InvariantCulture) + "']";
                        expected[5] = "[playlist ids=\"" + mappedTrack.Id.ToString(CultureInfo.InvariantCulture) + "\"]";
                    }
                    else
                    {
                        // 未解析引用必须保留失效身份，不能使用原数字命中本站附件。
                        Assert.DoesNotContain(image.Id.ToString(CultureInfo.InvariantCulture), restored.Body.Blocks[4].GetString("text")!.Split('\''));
                        Assert.DoesNotContain(track.Id.ToString(CultureInfo.InvariantCulture), restored.Body.Blocks[5].GetString("text")!.Split('"'));
                        var result = await targetServices.GetRequiredService<IBlockRenderer>().RenderDocumentAsync(new BlockTree { Blocks = [restored.Body.Blocks[4], restored.Body.Blocks[5]] }, cancellationToken: Ct);
                        Assert.DoesNotContain("<img", result.Html.Value, StringComparison.Ordinal);
                        Assert.DoesNotContain("<audio", result.Html.Value, StringComparison.Ordinal);
                        expected[4] = "[gallery ids='0']";
                        expected[5] = "[playlist ids=\"0\"]";
                    }
                    AssertSources(restored.Body, expected);
                    // 连续公开导出和转换三轮，前后空白不因框架换行而增长。
                    for (var round = 0; round < 3; round++)
                    {
                        var next = await Export(targetServices, restored.Slug);
                        var item = next.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == restored.Slug && entry.Element(wp + "post_type")?.Value == "post");
                        var nextBody = converter.Convert(item.Element(content + "encoded")!.Value);
                        AssertSources(nextBody, expected);
                        restored = (await targetContents.SaveAsync(restored.ToDraft() with { Body = nextBody }, Ct)).Content!;
                    }
                });
            }
        }
        Assert.Equal(original, (await contents.GetAsync(saved.Id, Ct))!.Body.ToJson());
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        static void AssertSources(BlockTree tree, IReadOnlyList<string> expected)
        {
            Assert.Equal(expected.Count + 2, tree.Blocks.Count);
            for (var index = 0; index < expected.Count; index++)
            {
                var block = tree.Blocks[index];
                Assert.Equal("core/shortcode", block.Type);
                Assert.Equal(expected[index], block.GetString("text"));
                Assert.Equal("简码命名" + index.ToString(CultureInfo.InvariantCulture), block.Name);
                var attrs = block.Attrs!.Value;
                Assert.True(attrs.GetProperty("lock").GetProperty("move").GetBoolean());
                Assert.True(attrs.GetProperty("lock").GetProperty("remove").GetBoolean());
                Assert.Equal("未知", attrs.GetProperty("future").GetProperty("opaque")[2].GetString());
                Assert.Equal("vendor/opaque-shortcode", attrs.GetProperty("wpBindingDeclarations").GetProperty("text").GetProperty("source").GetString());
                Assert.Equal(9, attrs.GetProperty("wpBindingDeclarations").GetProperty("text").GetProperty("args").GetProperty("payload")[1].GetInt32());
            }
        }
    }

    /// <summary>公共保存结构和私有备份分别跨站迁移，背景媒体映射与正文保存独立验证。</summary>
    private static async Task VerifyFiniteContainerTransferAsync(IServiceProvider services, long authorId)
    {
        var failures = new List<string>();
        async Task Check(string name, Func<Task> verify)
        {
            try
            { await verify(); }
            catch (Exception error) when (error is not OperationCanceledException) { failures.Add(name + ": " + error); }
        }
        Block Make(string type, string attrs = "{}", params Block[] children) => new() { Type = "core/" + type, Attrs = JsonSerializer.Deserialize<JsonElement>(attrs), Children = children };
        var converter = new HtmlBlockConverter();
        var library = services.GetRequiredService<IMediaLibrary>();
        var image = (await library.UploadAsync(new MediaUpload { FileName = "finite-background.png", Content = new MemoryStream(ApiClient.Pixel), AuthorId = authorId }, Ct)).Item!;
        var sourceUrl = services.GetRequiredService<ISiteInfo>().Current.Absolute(image.Url);
        var background = JsonSerializer.Serialize(new { backgroundImage = new { id = image.Id, url = sourceUrl, source = "file", title = "背景" }, backgroundSize = "cover", backgroundPosition = "20% 30%", backgroundRepeat = "no-repeat", backgroundAttachment = "fixed", iconPosition = "left", showIcon = false, headingLevel = 2, autoclose = true, levelOptions = new[] { 2, 4 }, ariaLabel = "折叠问答", anchor = "authored-accordion", customPaddingTop = "19px", layout = new { type = "constrained" } });
        var heading = Make("accordion-heading", """{"title":"标题<strong>加粗</strong>","customPaddingTop":"13px","border":{"width":"2px","style":"solid"},"shadow":"2px 3px 4px #123456","letterSpacing":"2px","textDecoration":"underline"}""");
        var details = Make("details", """{"summary":"摘要<em>斜体</em>","name":"保存组","showContent":true,"placeholder":"占位文字","allowedBlocks":["core/paragraph"],"anchor":"authored-details","className":"author-detail","customTextColor":"#123456","customPaddingTop":"7px","lock":{"move":true},"layout":{"type":"constrained"}}""", Make("paragraph", """{"text":"详情保存正文"}"""));
        details.Name = "详情名称";
        details.Visibility = JsonSerializer.SerializeToElement(false);
        details.Bindings = new Dictionary<string, BlockBinding> { ["summary"] = new() { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(new { key = "finite_summary" }) } };
        var accordion = Make("accordion", background, Make("accordion-item", """{"openByDefault":true}""", heading,
            Make("accordion-panel", """{"templateLock":"all","allowedBlocks":["core/paragraph","core/details"]}""", Make("paragraph", """{"text":"面板保存正文"}"""), Make("details", """{"summary":"嵌套摘要"}""", Make("paragraph", """{"text":"嵌套详情正文"}""")))));
        var tabs = Make("tabs", """{"activeTabIndex":1,"anchor":"authored-tabs","align":"wide","customPaddingTop":"9px","layout":{"type":"constrained"}}""",
            Make("tab-list", """{"tabs":[{"label":"甲<em>斜体</em>"},{"label":"乙<strong>加粗</strong>"}],"ariaLabel":"标签导航","customTextColor":"#123456","customBackgroundColor":"#abcdef","customPaddingTop":"11px","border":{"width":"3px","style":"solid"},"customBlockGap":"17px","customFontSize":"21px"}"""),
            Make("tab-panels", """{"customPaddingTop":"5px"}""", Make("tab-panel", """{"label":"首面板","anchor":"authored-panel"}""", Make("paragraph", """{"text":"第一标签正文"}""")), Make("tab-panel", """{"label":"次面板","lock":{"remove":true}}""", Make("paragraph", """{"text":"第二标签正文"}"""))));
        var file = Make("file", JsonSerializer.Serialize(new { media = image.Id, href = sourceUrl, fileId = "authored-file", fileName = "附件<em>原件</em>", textLinkHref = "/file-article", textLinkTarget = "_blank", downloadButtonText = "取<strong>原件</strong>", showDownloadButton = true, anchor = "authored-file-shell", className = "author-file", customPaddingTop = "14px", style = new { typography = new { writingMode = "vertical-rl" } }, @lock = new { move = true } }));
        file.Id = "file-stable-source";
        file.Name = "附件名称";
        file.Visibility = JsonSerializer.SerializeToElement(false);
        file.Bindings = new Dictionary<string, BlockBinding> { ["fileName"] = new() { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(new { key = "file_label" }) } };
        var tree = new BlockTree
        {
            Blocks = [details, accordion, tabs, Make("details"), Make("accordion"), Make("tabs"), file,
            Make("file", """{"href":"/manual.pdf","fileName":"PDF &amp; <em>说明</em>","downloadButtonText":"","displayPreview":true,"previewHeight":720}"""),
            Make("file", """{"href":"/hidden.zip","fileName":"隐藏下载","showDownloadButton":false,"displayPreview":false}"""),
            Make("file", """{"href":"/nameless.zip","fileName":"","fileId":"unused-name"}""") ]
        };
        var store = services.GetRequiredService<IContentStore>();
        var saved = await store.SaveAsync(new ContentDraft("page") { Title = "有限容器保存迁移", Slug = "finite-export", AuthorId = authorId, Status = ContentStatus.Published, Body = tree }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var original = saved.Content!.Body.ToJson();
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "finite-export");
        var attachment = exported.Descendants("item").Single(entry => entry.Element(wp + "post_type")?.Value == "attachment" && entry.Element(wp + "post_id")?.Value == image.Id.ToString(CultureInfo.InvariantCulture));
        var markup = item.Element(content + "encoded")!.Value;
        await Check("公开语义和原树", () =>
        {
            foreach (var type in new[] { "details", "accordion", "accordion-item", "accordion-heading", "accordion-panel", "tabs", "tab-list", "tab-panels", "tab-panel", "paragraph" })
            {
                Assert.Contains("<!-- wp:" + type, markup, StringComparison.Ordinal);
                Assert.Contains("<!-- /wp:" + type + " -->", markup, StringComparison.Ordinal);
            }
            using var document = Parse(markup);
            Assert.Equal(3, document.QuerySelectorAll("details").Length);
            Assert.Equal("摘要斜体", document.QuerySelector("#authored-details > summary")!.TextContent);
            Assert.NotNull(document.QuerySelector("h2.wp-block-accordion-heading strong"));
            Assert.Null(document.QuerySelector(".wp-block-accordion-heading__toggle-icon"));
            Assert.Equal("group", document.QuerySelector("#authored-accordion")!.GetAttribute("role"));
            Assert.Equal(2, document.QuerySelectorAll("section[role=tabpanel][tabindex='0']").Length);
            Assert.NotNull(document.QuerySelector("#authored-panel"));
            Assert.Equal("PDF & <em>说明</em>", document.QuerySelector("object[data='/manual.pdf']")!.GetAttribute("aria-label"));
            foreach (var element in document.QuerySelectorAll("*"))
            {
                Assert.DoesNotContain(element.Attributes, attribute => attribute.Name.StartsWith("data-np-", StringComparison.Ordinal) || attribute.Name.StartsWith("data-wp-", StringComparison.Ordinal));
                Assert.False(element.HasAttribute("hidden"));
                Assert.False(element.HasAttribute("aria-selected"));
                Assert.False(element.HasAttribute("aria-expanded"));
                Assert.False(element.HasAttribute("aria-controls"));
                Assert.False(element.HasAttribute("aria-labelledby"));
                if (element.HasAttribute("id"))
                {
                    Assert.StartsWith("authored-", element.Id, StringComparison.Ordinal);
                }
            }
            Assert.Contains("详情保存正文", document.Body!.TextContent, StringComparison.Ordinal);
            Assert.Contains("嵌套详情正文", document.Body.TextContent, StringComparison.Ordinal);
            Assert.Equal(original, saved.Content.Body.ToJson());
            Assert.Null(saved.Content.Body.Blocks[1].Children[0].Children[0].GetString("iconPosition"));
            Assert.Equal(0, saved.Content.Body.Blocks[1].Children[0].Children[0].GetInt32("level"));
            return Task.CompletedTask;
        });
        await Check("公开配置和富文本", () =>
        {
            AssertFinite(converter.Convert(markup), image.Id, sourceUrl, publicCopy: true);
            using var document = Parse(markup);
            Assert.Contains("padding-top:13px", document.QuerySelector(".wp-block-accordion-heading button")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("letter-spacing:2px", document.QuerySelector(".wp-block-accordion-heading__toggle-title")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("background-color:#abcdef", document.QuerySelector(".wp-block-tab-list button")!.GetAttribute("style"), StringComparison.Ordinal);
            return Task.CompletedTask;
        });
        await Check("文件公开保存去除运行时属性", () =>
        {
            using var document = Parse(markup);
            AssertFiles(converter.Convert(markup), image.Id, sourceUrl);
            var shells = document.QuerySelectorAll(".wp-block-file");
            Assert.Equal(4, shells.Length);
            Assert.NotNull(document.QuerySelector("#authored-file-shell.author-file"));
            Assert.Contains("padding-top:14px", shells[0].GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal("authored-file", shells[0].QuerySelector("a[download]")!.GetAttribute("aria-describedby"));
            Assert.Equal("", shells[1].QuerySelector("a[download]")!.TextContent);
            Assert.Equal("application/pdf", shells[1].QuerySelector("object")!.GetAttribute("type"));
            Assert.Null(shells[2].QuerySelector("a[download],object"));
            Assert.Null(shells[3].QuerySelector("a:not([download]),[aria-describedby]"));
            foreach (var element in shells.SelectMany(shell => shell.QuerySelectorAll("*").Prepend(shell)))
            {
                Assert.DoesNotContain(element.Attributes, attribute => attribute.Name.StartsWith("data-np-", StringComparison.Ordinal));
                Assert.DoesNotContain(element.ClassList, BlockCss.IsScopeClass);
            }
            return Task.CompletedTask;
        });
        await Check("经典文件HTML与原生源字段", () =>
        {
            const string shell = """<div class="wp-block-file"><object data="/preview.pdf" type="application/pdf" style="height:720px"></object><a id="classic-file" href="/article" target="_blank">文<em>件</em></a><a class="wp-block-file__button" href="/download.pdf" download>取<strong>件</strong></a></div>""";
            var classic = Assert.Single(converter.Convert(shell).Blocks);
            Assert.Equal("core/file", classic.Type);
            Assert.Equal("/download.pdf", classic.GetString("href"));
            Assert.Equal("文<em>件</em>", classic.GetString("fileName"));
            Assert.Equal("classic-file", classic.GetString("fileId"));
            Assert.Equal("/article", classic.GetString("textLinkHref"));
            Assert.Equal("_blank", classic.GetString("textLinkTarget"));
            Assert.Equal("取<strong>件</strong>", classic.GetString("downloadButtonText"));
            Assert.True(classic.GetBoolean("displayPreview"));
            Assert.Equal(720, classic.GetInt32("previewHeight"));
            var configured = Assert.Single(converter.Convert("""<!-- wp:file {"id":15,"fileName":"注释假值","fileId":"fake","textLinkHref":"/fake","downloadButtonText":"假","displayPreview":false,"previewHeight":880,"showDownloadButton":false} -->""" + shell + "<!-- /wp:file -->", new HtmlConvertOptions { MapMediaId = id => id == 15 ? 91 : null }).Blocks);
            Assert.Equal(91, configured.GetInt32("media"));
            Assert.NotEqual("15", configured.Id);
            Assert.Equal("文<em>件</em>", configured.GetString("fileName"));
            Assert.Equal("classic-file", configured.GetString("fileId"));
            Assert.Equal("/article", configured.GetString("textLinkHref"));
            Assert.Equal("取<strong>件</strong>", configured.GetString("downloadButtonText"));
            Assert.False(configured.GetBoolean("displayPreview", true));
            Assert.False(configured.GetBoolean("showDownloadButton", true));
            Assert.Equal(880, configured.GetInt32("previewHeight"));
            return Task.CompletedTask;
        });
        foreach (var id in new[] { "15", "\"bad\"", "{}", "1e100", "null" })
        {
            await Check("文件恶意源ID " + id, () =>
            {
                var calls = new List<long>();
                var converted = converter.Convert("<!-- wp:file {\"id\":" + id + "} --><div class=\"wp-block-file\"><a href=\"/safe.zip\" download>下载</a></div><!-- /wp:file --><!-- wp:paragraph --><p>文件后正文</p><!-- /wp:paragraph -->", new HtmlConvertOptions { MapMediaId = value => { calls.Add(value); return null; } });
                Assert.Equal(new[] { "core/file", "core/paragraph" }, converted.Blocks.Select(block => block.Type));
                Assert.Equal("文件后正文", converted.Blocks[1].GetString("text"));
                Assert.Equal("/safe.zip", converted.Blocks[0].GetString("href"));
                Assert.False(converted.Blocks[0].Attrs!.Value.TryGetProperty("media", out _));
                Assert.NotEqual("15", converted.Blocks[0].Id);
                Assert.Equal(id == "15" ? new long[] { 15 } : [], calls);
                return Task.CompletedTask;
            });
        }
        foreach (var privateBackup in new[] { true, false })
        {
            foreach (var includeAttachment in new[] { true, false })
            {
                await Check($"跨站 private={privateBackup}, attachment={includeAttachment}", async () =>
                {
                    var transfer = new XDocument(exported);
                    transfer.Descendants("item").Remove();
                    var importedItem = new XElement(item);
                    if (!privateBackup)
                    {
                        importedItem.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                    }
                    transfer.Root!.Element("channel")!.Add(importedItem);
                    if (includeAttachment)
                    {
                        transfer.Root.Element("channel")!.Add(new XElement(attachment));
                    }
                    await using var factory = new SiteFactory();
                    await using var target = await factory.CreateAsync([typeof(PostsPlugin)], configure: null, theme: null, themesPath: null, install: true, cancellationToken: Ct,
                        hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<IAttachmentFetcher>(new FakeFetcher(ApiClient.Pixel)))));
                    await using var scope = target.CreateScope();
                    var targetServices = scope.ServiceProvider;
                    var targetLibrary = targetServices.GetRequiredService<IMediaLibrary>();
                    // 占满源站 ID，避免把原站标识误认成目标站已有附件。
                    for (var index = 0L; index <= image.Id; index++)
                    {
                        await targetLibrary.UploadAsync(new MediaUpload { FileName = "occupied-" + index.ToString(CultureInfo.InvariantCulture) + ".png", Content = new MemoryStream(ApiClient.Pixel) }, Ct);
                    }
                    using var input = new MemoryStream(Encoding.UTF8.GetBytes(transfer.ToString()));
                    var report = await targetServices.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FetchAttachments = includeAttachment }, Ct);
                    Assert.Equal(1, report.Contents);
                    Assert.Empty(report.Problems);
                    var restored = (await targetServices.GetRequiredService<IContentStore>().FindAsync("page", "finite-export", Ct))!.Body;
                    long? mapped = null;
                    var expectedUrl = sourceUrl;
                    if (includeAttachment)
                    {
                        var importedImage = Assert.Single((await targetLibrary.QueryAsync(new MediaQuery { Search = image.FileName, PageSize = 100 }, Ct)).Items, value => value.FileName == image.FileName);
                        mapped = importedImage.Id;
                        expectedUrl = targetServices.GetRequiredService<ISiteInfo>().Current.Absolute(importedImage.Url);
                        Assert.NotEqual(image.Id, mapped);
                    }
                    await Check($"文件跨站 private={privateBackup}, attachment={includeAttachment}", () =>
                    {
                        AssertFiles(restored, mapped, expectedUrl);
                        return Task.CompletedTask;
                    });
                    AssertFinite(restored, mapped, expectedUrl, publicCopy: !privateBackup);
                });
            }
        }
        await Check("嵌套查询只保存原始子注释", async () =>
        {
            var query = Make("query", """{"query":{"postType":"post","perPage":2,"inherit":false}}""", Make("post-template", children: [Make("post-title")]));
            var body = new BlockTree { Blocks = [Make("details", """{"summary":"查询外壳"}""", Make("accordion", children: [Make("accordion-item", children: [Make("accordion-heading", """{"title":"查询标题"}"""), Make("accordion-panel", children: [query])])]))] };
            var querySaved = await store.SaveAsync(new ContentDraft("page") { Title = "有限容器内查询", Slug = "finite-query-export", AuthorId = authorId, Body = body }, Ct);
            Assert.False(querySaved.Vetoed, string.Join("；", querySaved.Messages));
            var guard = new QueryExportRendererGuard(services.GetRequiredService<IBlockRenderer>());
            var exporter = ActivatorUtilities.CreateInstance<NetPress.Transfer.Wxr.WxrExporter>(services, guard);
            using var stream = new MemoryStream();
            await exporter.ExportAsync(stream, new WxrExportOptions { Content = "page" }, Ct);
            var document = XDocument.Parse(Encoding.UTF8.GetString(stream.ToArray()));
            var savedMarkup = document.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "finite-query-export").Element(content + "encoded")!.Value;
            Assert.Equal(1, CountOf(savedMarkup, "<!-- wp:query "));
            Assert.Equal(1, CountOf(savedMarkup, "<!-- wp:post-template"));
            Assert.Equal(1, CountOf(savedMarkup, "<!-- wp:post-title"));
            var reopened = converter.Convert(savedMarkup);
            Assert.Equal("core/query", reopened.Blocks[0].Children[0].Children[0].Children[1].Children[0].Type);
            Assert.Contains("core/details", guard.RenderedBlockTypes);
            Assert.Contains("core/accordion", guard.RenderedBlockTypes);
        });
        await Check("经典HTML及空容器", () =>
        {
            var classic = converter.Convert("""<details name="经典组" open><summary>经典<strong>标题</strong></summary><p>经典正文</p></details><div class="wp-block-tabs"><div class="wp-block-tab-list" role="tablist"><button>原生<em>标签</em></button></div><div class="wp-block-tab-panels"><section class="wp-block-tab-panel" role="tabpanel"><p>原生标签正文</p></section></div></div><details></details><div class="wp-block-accordion"></div><div class="wp-block-tabs"></div>""");
            Assert.Equal(new[] { "core/details", "core/tabs", "core/details", "core/accordion", "core/tabs" }, classic.Blocks.Select(block => block.Type));
            Assert.Equal("经典<strong>标题</strong>", classic.Blocks[0].GetString("summary"));
            Assert.True(classic.Blocks[0].GetBoolean("showContent"));
            Assert.Equal("经典组", classic.Blocks[0].GetString("name"));
            Assert.Equal("经典正文", classic.Blocks[0].Children[0].GetString("text"));
            Assert.Equal("原生<em>标签</em>", classic.Blocks[1].Children[0].Attrs!.Value.GetProperty("tabs")[0].GetProperty("label").GetString());
            Assert.Equal("原生标签正文", classic.Blocks[1].Children[1].Children[0].Children[0].GetString("text"));
            Assert.All(classic.Blocks.Skip(2), block => Assert.Empty(block.Children));
            var backgroundBlock = Assert.Single(converter.Convert("""<div class="wp-block-accordion" style="background-image:url('/classic.png');background-size:cover;background-position:20% 30%;background-repeat:no-repeat;background-attachment:fixed"></div>""").Blocks);
            Assert.Equal("core/accordion", backgroundBlock.Type);
            Assert.Equal("/classic.png", backgroundBlock.Attrs!.Value.GetProperty("backgroundImage").GetProperty("url").GetString());
            Assert.Equal("cover", backgroundBlock.GetString("backgroundSize"));
            Assert.Equal("20% 30%", backgroundBlock.GetString("backgroundPosition"));
            Assert.Equal("no-repeat", backgroundBlock.GetString("backgroundRepeat"));
            Assert.Equal("fixed", backgroundBlock.GetString("backgroundAttachment"));
            return Task.CompletedTask;
        });
        foreach (var id in new[] { "15", "\"invalid\"", "{}", "1e100", "null" })
        {
            await Check("背景映射 " + id, () =>
            {
                var source = "<!-- wp:accordion {\"style\":{\"background\":{\"backgroundImage\":{\"id\":" + id + ",\"url\":\"/source.png\"},\"backgroundSize\":\"cover\",\"backgroundPosition\":\"20% 30%\",\"backgroundRepeat\":\"no-repeat\",\"backgroundAttachment\":\"fixed\"}}} --><div class=\"wp-block-accordion\"></div><!-- /wp:accordion --><!-- wp:paragraph --><p>后续正文</p><!-- /wp:paragraph -->";
                foreach (var mapped in new long?[] { 91, null })
                {
                    var calls = new List<long>();
                    var converted = converter.Convert(source, new HtmlConvertOptions { MapMediaId = value => { calls.Add(value); return value == 15 ? mapped : -100; }, RewriteUrl = value => value == "/source.png" ? "/target.png" : value });
                    Assert.Equal(new[] { "core/accordion", "core/paragraph" }, converted.Blocks.Select(block => block.Type));
                    Assert.Equal("后续正文", converted.Blocks[1].GetString("text"));
                    var attrs = converted.Blocks[0].Attrs!.Value;
                    Assert.Equal("/target.png", attrs.GetProperty("backgroundImage").GetProperty("url").GetString());
                    Assert.Equal("fixed", converted.Blocks[0].GetString("backgroundAttachment"));
                    if (id == "15")
                    {
                        Assert.Equal(new long[] { 15 }, calls);
                        if (mapped.HasValue)
                        {
                            Assert.Equal(mapped.Value, attrs.GetProperty("backgroundImage").GetProperty("id").GetInt64());
                        }
                        else
                        {
                            Assert.False(attrs.GetProperty("backgroundImage").TryGetProperty("id", out _));
                        }
                    }
                    else
                    {
                        Assert.Empty(calls);
                    }
                }
                return Task.CompletedTask;
            });
        }
        await Check("设备背景映射", () =>
        {
            var converted = converter.Convert(
                """<!-- wp:group {"style":{"@mobile":{"background":{"backgroundImage":{"id":15,"url":"/source.png"},"backgroundSize":"cover"},"future":{"keep":true}}}} --><div class="wp-block-group"><!-- wp:paragraph --><p>手机背景</p><!-- /wp:paragraph --></div><!-- /wp:group -->""",
                new HtmlConvertOptions { MapMediaId = value => value == 15 ? 91 : null, RewriteUrl = value => value == "/source.png" ? "/target.png" : value });
            var mobile = Assert.Single(converted.Blocks).Attrs!.Value.GetProperty("viewportStyles").GetProperty("@mobile");
            var image = mobile.GetProperty("background").GetProperty("backgroundImage");
            Assert.Equal(91, image.GetProperty("id").GetInt64());
            Assert.Equal("/target.png", image.GetProperty("url").GetString());
            Assert.True(mobile.GetProperty("future").GetProperty("keep").GetBoolean());
            return Task.CompletedTask;
        });
        Assert.Equal(original, (await store.GetAsync(saved.Content.Id, Ct))!.Body.ToJson());
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        static AngleSharp.Dom.IDocument Parse(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);

        void AssertFiles(BlockTree restored, long? mediaId, string url)
        {
            var restoredFile = restored.Blocks[6];
            Assert.Equal(url, restoredFile.GetString("href"));
            if (mediaId.HasValue)
            {
                Assert.Equal(mediaId.Value, restoredFile.Attrs!.Value.GetProperty("media").GetInt64());
            }
            else
            {
                Assert.False(restoredFile.Attrs!.Value.TryGetProperty("media", out _));
            }
            Assert.NotEqual(image.Id.ToString(CultureInfo.InvariantCulture), restoredFile.Id);
            Assert.Equal("附件<em>原件</em>", restoredFile.GetString("fileName"));
            Assert.Equal("authored-file", restoredFile.GetString("fileId"));
            Assert.Equal("/file-article", restoredFile.GetString("textLinkHref"));
            Assert.Equal("_blank", restoredFile.GetString("textLinkTarget"));
            Assert.Equal("取<strong>原件</strong>", restoredFile.GetString("downloadButtonText"));
            Assert.Equal("附件名称", restoredFile.Name);
            Assert.Equal(JsonValueKind.False, restoredFile.Visibility!.Value.ValueKind);
            Assert.Equal("file_label", restoredFile.Bindings!["fileName"].Arg("key"));
            Assert.True(restoredFile.Attrs!.Value.GetProperty("lock").GetProperty("move").GetBoolean());
            Assert.Equal("author-file", restoredFile.GetString("className"));
            Assert.Equal("14px", restoredFile.GetString("customPaddingTop"));
            var writingMode = restoredFile.GetString("writingMode");
            if (writingMode is null && restoredFile.Attrs.Value.TryGetProperty("style", out var style) &&
                style.TryGetProperty("typography", out var typography) && typography.TryGetProperty("writingMode", out var originalMode))
            {
                writingMode = originalMode.GetString();
            }
            Assert.Equal("vertical-rl", writingMode);
            Assert.Equal("", restored.Blocks[7].GetString("downloadButtonText"));
            Assert.True(restored.Blocks[7].GetBoolean("displayPreview"));
            Assert.Equal(720, restored.Blocks[7].GetInt32("previewHeight"));
            Assert.False(restored.Blocks[8].GetBoolean("showDownloadButton", true));
            Assert.False(restored.Blocks[8].GetBoolean("displayPreview", true));
            Assert.Equal("", restored.Blocks[9].GetString("fileName"));
        }

        void AssertFinite(BlockTree restored, long? mediaId, string url, bool publicCopy)
        {
            Assert.Equal(new[] { "core/details", "core/accordion", "core/tabs", "core/details", "core/accordion", "core/tabs", "core/file", "core/file", "core/file", "core/file" }, restored.Blocks.Select(block => block.Type));
            var detail = restored.Blocks[0];
            Assert.Equal("摘要<em>斜体</em>", detail.GetString("summary"));
            Assert.Equal("保存组", detail.GetString("name"));
            Assert.True(detail.GetBoolean("showContent"));
            Assert.Equal("占位文字", detail.GetString("placeholder"));
            Assert.Equal("详情名称", detail.Name);
            Assert.Equal(JsonValueKind.False, detail.Visibility!.Value.ValueKind);
            Assert.Equal(BlockBindingSources.Field, detail.Bindings!["summary"].Source);
            Assert.Equal("finite_summary", detail.Bindings["summary"].Arg("key"));
            Assert.Equal("authored-details", detail.GetString("anchor"));
            Assert.Equal("author-detail", detail.GetString("className"));
            Assert.Equal("7px", detail.GetString("customPaddingTop"));
            Assert.True(detail.Attrs!.Value.GetProperty("lock").GetProperty("move").GetBoolean());
            Assert.Equal("详情保存正文", Assert.Single(detail.Children).GetString("text"));
            var root = restored.Blocks[1];
            Assert.Equal("left", root.GetString("iconPosition"));
            Assert.False(root.GetBoolean("showIcon", true));
            Assert.True(root.GetBoolean("autoclose"));
            Assert.Equal(2, root.GetInt32("headingLevel"));
            Assert.Equal(new[] { 2, 4 }, root.Attrs!.Value.GetProperty("levelOptions").EnumerateArray().Select(value => value.GetInt32()));
            Assert.Equal("19px", root.GetString("customPaddingTop"));
            Assert.Equal("constrained", root.Attrs.Value.GetProperty("layout").GetProperty("type").GetString());
            var bg = root.Attrs.Value.GetProperty("backgroundImage");
            Assert.Equal(url, bg.GetProperty("url").GetString());
            if (mediaId.HasValue)
            {
                Assert.Equal(mediaId.Value, bg.GetProperty("id").GetInt64());
            }
            else
            {
                Assert.False(bg.TryGetProperty("id", out _));
            }
            Assert.Equal("cover", root.GetString("backgroundSize"));
            Assert.Equal("20% 30%", root.GetString("backgroundPosition"));
            Assert.Equal("no-repeat", root.GetString("backgroundRepeat"));
            Assert.Equal("fixed", root.GetString("backgroundAttachment"));
            var itemBlock = Assert.Single(root.Children);
            Assert.True(itemBlock.GetBoolean("openByDefault"));
            Assert.Equal(new[] { "core/accordion-heading", "core/accordion-panel" }, itemBlock.Children.Select(block => block.Type));
            Assert.Equal("标题<strong>加粗</strong>", itemBlock.Children[0].GetString("title"));
            if (publicCopy)
            {
                Assert.Equal("left", itemBlock.Children[0].GetString("iconPosition"));
                Assert.Equal(2, itemBlock.Children[0].GetInt32("level"));
            }
            Assert.Equal("all", itemBlock.Children[1].GetString("templateLock"));
            Assert.Equal("面板保存正文", itemBlock.Children[1].Children[0].GetString("text"));
            Assert.Equal("嵌套摘要", itemBlock.Children[1].Children[1].GetString("summary"));
            var tabRoot = restored.Blocks[2];
            Assert.Equal(1, tabRoot.GetInt32("activeTabIndex"));
            Assert.Equal("wide", tabRoot.GetString("align"));
            Assert.Equal(new[] { "core/tab-list", "core/tab-panels" }, tabRoot.Children.Select(block => block.Type));
            Assert.Equal(new[] { "甲<em>斜体</em>", "乙<strong>加粗</strong>" }, tabRoot.Children[0].Attrs!.Value.GetProperty("tabs").EnumerateArray().Select(value => value.GetProperty("label").GetString()));
            Assert.Equal("11px", tabRoot.Children[0].GetString("customPaddingTop"));
            Assert.Equal("17px", tabRoot.Children[0].GetString("customBlockGap"));
            Assert.Equal("#abcdef", tabRoot.Children[0].GetString("customBackgroundColor"));
            Assert.Equal(new[] { "core/tab-panel", "core/tab-panel" }, tabRoot.Children[1].Children.Select(block => block.Type));
            Assert.Equal("首面板", tabRoot.Children[1].Children[0].GetString("label"));
            Assert.Equal("authored-panel", tabRoot.Children[1].Children[0].GetString("anchor"));
            Assert.Equal("第一标签正文", tabRoot.Children[1].Children[0].Children[0].GetString("text"));
            Assert.Equal("第二标签正文", tabRoot.Children[1].Children[1].Children[0].GetString("text"));
            Assert.All(restored.Blocks.Skip(3), block => Assert.Empty(block.Children));
        }
    }

    /// <summary>公开 WXR 保留嵌入地址与长富文本图注，导入时回填随文件迁入的同源目标及其图注链接。</summary>
    private static async Task VerifyEmbedCaptionTransferAsync(IServiceProvider services, long authorId, long fallbackAuthorId)
    {
        var store = services.GetRequiredService<IContentStore>();
        var converter = new HtmlBlockConverter();
        const string sourceSite = "https://embed-source.example";
        const string sourceTarget = sourceSite + "/embed-caption-target";
        const string targetSlug = "embed-caption-imported-target";
        const string externalCaptionUrl = "https://example.org/details";
        var longText = string.Concat(Enumerable.Repeat("本站嵌入说明😀不应被截断。", 180));
        var captionText = "加粗斜体说明链接嵌入目标" + longText;
        var variants = new[]
        {
            (Url: sourceTarget, Provider: "wordpress", Responsive: false),
            (Url: sourceTarget, Provider: "wordpress", Responsive: true),
            (Url: "https://youtu.be/dQw4w9WgXcQ", Provider: "youtube", Responsive: true),
            (Url: "https://vimeo.com/76979871", Provider: "vimeo", Responsive: false),
            (Url: "https://unknown.example/article?x=1&y=2", Provider: "unknown", Responsive: false),
        };
        var tree = converter.Convert(string.Concat(variants.Select(variant =>
            "<!-- wp:embed " + JsonSerializer.Serialize(new
            {
                url = variant.Url,
                providerNameSlug = variant.Provider,
                allowResponsive = variant.Responsive,
                className = variant.Provider == "youtube" ? "wp-embed-aspect-4-3 wp-has-aspect-ratio author-embed" : null,
            }) + " -->"
            + "<figure class=\"wp-block-embed\"><div class=\"wp-block-embed__wrapper\">" + WebUtility.HtmlEncode(variant.Url)
            + "</div><figcaption class=\"wp-element-caption\"><strong>加粗</strong><em>斜体</em>"
            + $"<a href=\"{externalCaptionUrl}\">说明链接</a><a href=\"{WebUtility.HtmlEncode(variant.Url)}\">嵌入目标</a>" + longText
            + "<script>importCaptionAttack()</script><img src=x onerror=\"captionAttack()\"></figcaption></figure><!-- /wp:embed -->")));
        Assert.Equal(variants.Length, tree.Blocks.Count);
        var saved = await store.SaveAsync(new ContentDraft("post")
        {
            Title = "嵌入说明公开迁移",
            Slug = "embed-caption-export",
            AuthorId = authorId,
            Status = ContentStatus.Published,
            Body = tree,
        }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var owner = saved.Content!;
        AssertCaptions(owner.Body);
        var original = owner.Body.ToJson();
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(entry => entry != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.DoesNotContain("<iframe", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("wp-embedded-content", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("captionAttack", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", markup, StringComparison.OrdinalIgnoreCase);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup))
        {
            var captions = document.QuerySelectorAll("figure.wp-block-embed > figcaption");
            Assert.Equal(variants.Length, captions.Length);
            Assert.All(captions, element => Assert.Equal(captionText, element.TextContent));
            Assert.NotNull(document.QuerySelector("figure.wp-block-embed-youtube.is-type-video.wp-embed-aspect-4-3.wp-has-aspect-ratio.author-embed"));
            var fixedVideo = document.QuerySelector("figure.wp-block-embed-vimeo.is-type-video");
            Assert.NotNull(fixedVideo);
            Assert.DoesNotContain("wp-has-aspect-ratio", fixedVideo.ClassList);
            var local = document.QuerySelectorAll("figure.wp-block-embed-wordpress.is-type-wp-embed");
            Assert.Equal(2, local.Length);
            Assert.DoesNotContain("wp-has-aspect-ratio", local[0].ClassList);
            Assert.Contains("wp-embed-aspect-16-9", local[1].ClassList);
        }
        AssertCaptions(converter.Convert(markup));
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "9810091";
        item.Element(wp + "post_name")!.Value = "embed-caption-public-import";
        item.SetElementValue("link", sourceSite + "/embed-caption-export");
        var channel = item.Parent!;
        channel.SetElementValue("link", sourceSite);
        channel.SetElementValue(wp + "base_site_url", sourceSite);
        channel.SetElementValue(wp + "base_blog_url", sourceSite);
        channel.Add(new XElement("item", new XElement("title", "随文件迁入的嵌入目标"), new XElement("link", sourceTarget),
            new XElement(wp + "post_id", 9810092), new XElement(wp + "post_type", "post"),
            new XElement(wp + "post_name", targetSlug), new XElement(wp + "status", "publish")));
        // 外站 WXR 的 figcaption 不可信；走真正导入器的保存清洗，不能只验证转换器。
        item.Element(content + "encoded")!.Value = markup.Replace("</figcaption>", "<script>publicCaptionAttack()</script><a href=\"javascript:captionAttack()\" onclick=\"captionAttack()\"></a></figcaption>", StringComparison.Ordinal);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = fallbackAuthorId }, Ct);
        Assert.Equal(2, report.Contents);
        Assert.Empty(report.Problems);
        var target = await store.FindAsync("post", targetSlug, Ct);
        Assert.NotNull(target);
        var targetPath = services.GetRequiredService<IPermalinkRouter>().PermalinkFor(target);
        Assert.NotNull(targetPath);
        var mappedTarget = services.GetRequiredService<ISiteInfo>().Current.Absolute(targetPath);
        Assert.NotEqual(sourceTarget, mappedTarget);
        var imported = (await store.FindAsync("post", "embed-caption-public-import", Ct))!;
        AssertCaptions(imported.Body, mappedTarget);
        Assert.DoesNotContain("captionAttack", imported.Body.ToJson(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", imported.Body.ToJson(), StringComparison.Ordinal);
        using var secondOutput = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(secondOutput, new WxrExportOptions { Content = "post" }, Ct);
        var secondDocument = XDocument.Parse(Encoding.UTF8.GetString(secondOutput.ToArray()));
        var secondMarkup = secondDocument.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == imported.Slug).Element(content + "encoded")!.Value;
        AssertCaptions(converter.Convert(secondMarkup), mappedTarget);
        Assert.DoesNotContain("<iframe", secondMarkup, StringComparison.Ordinal);
        Assert.Equal(original, (await store.GetAsync(owner.Id, Ct))!.Body.ToJson());
        var defaults = Assert.Single(converter.Convert("""<!-- wp:embed {"url":"https://youtu.be/dQw4w9WgXcQ"} --><figure class="wp-block-embed"><div class="wp-block-embed__wrapper">https://youtu.be/dQw4w9WgXcQ</div><figcaption>默认尺寸说明</figcaption></figure><!-- /wp:embed -->""").Blocks);
        Assert.True(defaults.GetBoolean("allowResponsive", fallback: true));
        Assert.Equal("默认尺寸说明", defaults.GetString("caption"));

        void AssertCaptions(BlockTree actual, string? importedTargetUrl = null)
        {
            Assert.Equal(variants.Length, actual.Blocks.Count);
            for (var index = 0; index < variants.Length; index++)
            {
                var block = actual.Blocks[index];
                var url = variants[index].Url;
                var expectedUrl = url == sourceTarget ? importedTargetUrl ?? url : url;
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(expectedUrl, block.GetString("url"));
                Assert.Equal(variants[index].Responsive, block.GetBoolean("allowResponsive", fallback: true));
                using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(block.GetString("caption")!);
                Assert.Equal(captionText, document.Body!.TextContent);
                Assert.Equal("加粗", document.QuerySelector("strong")!.TextContent);
                Assert.Equal("斜体", document.QuerySelector("em")!.TextContent);
                Assert.Equal(new[] { externalCaptionUrl, expectedUrl }, document.QuerySelectorAll("a[href]").Select(link => link.GetAttribute("href")));
            }
        }
    }

    [Fact]
    public async Task 视频与播客经公开WXR往返保留可编辑嵌入()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var converter = new HtmlBlockConverter();
        const string slug = "w99-public-embeds";
        const string caption = "<strong>播放说明</strong>";
        const string tiktok = "https://www.tiktok.com/@scout2015/video/6718335390845095173";
        const string youtubeShorts = "https://www.youtube.com/shorts/dQw4w9WgXcQ";
        const string portraitAspect = "wp-embed-aspect-9-16";
        var embeds = new (string Provider, string Url, string Type, bool Responsive, string? Aspect)[]
        {
            ("videopress", "https://videopress.com/v/4llYxnAK?at=24&autoplay=1&loop=1", "video", true, "wp-embed-aspect-16-9"),
            ("wordpress-tv", "https://wordpress.tv/2025/12/03/state-of-the-word-2025/", "video", false, null),
            ("pocket-casts", "https://pca.st/0dy6", "rich", true, null),
            ("tiktok", tiktok, "video", true, portraitAspect),
            ("tiktok", tiktok, "video", false, null),
            ("youtube", youtubeShorts, "video", true, portraitAspect),
            ("youtube", "https://www.youtube.com/live/dQw4w9WgXcQ", "video", true, "wp-embed-aspect-16-9"),
            ("youtube", "https://www.youtube.com/playlist?list=PL_AbCdEf012-34", "video", false, null),
        };
        var native = string.Concat(embeds.Select(embed =>
        {
            var providerSlug = NativeProviderSlug(embed.Provider);
            var attrs = new JsonObject { ["url"] = embed.Url, ["className"] = "author-" + embed.Provider };
            if (embed.Provider is "wordpress-tv" or "youtube")
            {
                attrs["providerNameSlug"] = providerSlug;
                attrs["type"] = embed.Type;
            }
            if (embed.Url == youtubeShorts)
                attrs["className"] = $"author-youtube {embed.Aspect} wp-has-aspect-ratio";
            if (!embed.Responsive)
                attrs["allowResponsive"] = false;
            return $"<!-- wp:embed {attrs.ToJsonString()} -->"
                + $"<figure class=\"wp-block-embed is-type-{embed.Type} is-provider-{providerSlug} wp-block-embed-{providerSlug} np-embed--rich\">"
                + "<div class=\"wp-block-embed__wrapper\"><iframe src=\"https://runtime.invalid/player\"></iframe>"
                + $"<script src=\"https://runtime.invalid/player.js\"></script></div><figcaption>{caption}</figcaption></figure><!-- /wp:embed -->";
        }));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement(wp + "base_site_url", "https://w99-source.example"),
                new XElement("item", new XElement("title", "公开嵌入迁移"), new XElement(wp + "post_id", 990001),
                    new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(native))))));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Empty(report.Problems);
        Assert.Equal(1, report.Contents);
        var imported = await services.GetRequiredService<IContentStore>().FindAsync("post", slug, Ct);
        Assert.NotNull(imported);
        AssertEditable(imported.Body);
        Assert.DoesNotContain("runtime.invalid", imported.Body.ToJson(), StringComparison.Ordinal);

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"), entry => entry.Element(wp + "post_name")?.Value == slug);
        var markup = item.Element(content + "encoded")!.Value;
        Assert.DoesNotContain("<iframe", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("runtime.invalid", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("np-embed", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("playback", markup, StringComparison.Ordinal);
        AssertEditable(converter.Convert(markup));
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        var figures = document.QuerySelectorAll("figure.wp-block-embed");
        Assert.Equal(embeds.Length, figures.Length);
        foreach (var (embed, figure) in embeds.Zip(figures))
        {
            var providerSlug = NativeProviderSlug(embed.Provider);
            Assert.Contains("wp-block-embed-" + providerSlug, figure.ClassList);
            Assert.Contains("is-provider-" + providerSlug, figure.ClassList);
            Assert.Contains("is-type-" + embed.Type, figure.ClassList);
            Assert.Contains("author-" + embed.Provider, figure.ClassList);
            Assert.Equal(embed.Url, figure.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
            Assert.Equal(caption, figure.QuerySelector("figcaption.wp-element-caption")!.InnerHtml);
            Assert.Equal(embed.Aspect is not null, figure.ClassList.Contains("wp-has-aspect-ratio"));
            Assert.Equal(embed.Aspect, figure.ClassList.SingleOrDefault(token => token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal)));
        }

        // 只用公开正文重新导入，验证比例和固定状态不依赖 NetPress 的私有快照。
        exported.Descendants("item").Where(entry => entry != item).Remove();
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        const string roundtripSlug = slug + "-roundtrip";
        item.Element(wp + "post_name")!.Value = roundtripSlug;
        item.Element(wp + "post_id")!.Value = "1040001";
        using var roundtrip = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var roundtripReport = await services.GetRequiredService<IWxrImporter>().ImportAsync(roundtrip, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Empty(roundtripReport.Problems);
        Assert.Equal(1, roundtripReport.Contents);
        var restored = await services.GetRequiredService<IContentStore>().FindAsync("post", roundtripSlug, Ct);
        Assert.NotNull(restored);
        AssertEditable(restored.Body);
        Assert.DoesNotContain("runtime.invalid", restored.Body.ToJson(), StringComparison.Ordinal);
        foreach (var (_, block) in embeds.Zip(restored.Body.Blocks).Where(static pair => pair.First.Aspect == portraitAspect))
        {
            Assert.Contains(portraitAspect, block.GetString("className"), StringComparison.Ordinal);
        }

        foreach (var (url, provider) in new[]
        {
            ("https://videopress.com/embed/4llYxnAK", "videopress"),
            ("https://video.wordpress.com/embed/4llYxnAK", "videopress"),
            ("https://wordpress.tv/2025/12/03/state-of-the-word-2025/", "wordpress-tv"),
            ("https://pca.st/embed/0dy6", "pocket-casts"),
        })
        {
            var inferred = Assert.Single(converter.Convert(url).Blocks);
            Assert.Equal("core/embed", inferred.Type);
            Assert.Equal(provider, inferred.GetString("provider"));
            var exportedAlias = RootAuthoringTransfer.Export(new Block { Type = "core/embed", Attrs = JsonSerializer.SerializeToElement(new { url }) }, "");
            Assert.Contains("wp-block-embed-" + NativeProviderSlug(provider), exportedAlias.Html, StringComparison.Ordinal);
        }
        foreach (var url in new[]
        {
            "https://videopress.com.example/v/4llYxnAK", "https://videopress.com/v/short",
            "https://video.wordpress.com/v/4llYxnAK", "https://wordpress.tv/2025/12/state-of-the-word-2025/",
            "https://wordpress.tv:8443/2025/12/03/state-of-the-word-2025/", "https://pca.st/embed/a-bc",
            "https://pca.st/episode/32f258fe-766d-4e14-aa13-5aece53dff6b", "https://pca.st/abcdefghijklmnopq",
        })
        {
            Assert.Equal("core/paragraph", Assert.Single(converter.Convert(url).Blocks).Type);
        }

        static string NativeProviderSlug(string provider) => provider == "wordpress-tv" ? "wordpress-tv-embed" : provider;

        void AssertEditable(BlockTree tree)
        {
            Assert.Equal(embeds.Length, tree.Blocks.Count);
            foreach (var (embed, block) in embeds.Zip(tree.Blocks))
            {
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(embed.Url, block.GetString("url"));
                Assert.Equal(embed.Provider, block.GetString("provider"));
                Assert.Equal(embed.Responsive, block.GetBoolean("allowResponsive", fallback: true));
                Assert.Equal(caption, block.GetString("caption"));
                var classes = block.GetString("className")!.Split(' ');
                Assert.Contains("author-" + embed.Provider, classes);
                Assert.DoesNotContain("is-provider-" + embed.Provider, classes);
                Assert.DoesNotContain("is-type-" + embed.Type, classes);
            }
        }
    }

    [Fact]
    public async Task Ted语言和Vimeo分享哈希经公开Wxr往返保留()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        const string slug = "w100-public-embeds";
        const string caption = "<strong>播放说明</strong>";
        const string localizedPlayer = "https://embed.ted.com/talks/lang/ZH-hAnS-cn/example_talk?language=fr&autoplay=1#player";
        const string localizedTalk = "https://www.ted.com/talks/example_talk?language=zh-hans-cn";
        const string authoredTalk = "https://ted.com/talks/example_talk/?language=pt-BR&source=author#talk";
        const string vimeoShare = "https://vimeo.com/76979871/a1b2c3d4e5";
        const string vimeoPlayer = "https://player.vimeo.com/video/76979871?h=a1b2c3d4e5&dnt=1";
        const string spotifyShare = "https://open.spotify.com/track/11dFghVXANMlKmJXsNCbNl";
        const string spotifyPlayer = "https://open.spotify.com/embed/track/11dFghVXANMlKmJXsNCbNl";
        var embeds = new (string Provider, string? AuthorUrl, string FrameUrl, string ExpectedUrl, bool Responsive)[]
        {
            ("ted", null, localizedPlayer, localizedTalk, true),
            ("ted", authoredTalk, localizedPlayer, authoredTalk, false),
            ("vimeo", vimeoShare, vimeoPlayer, vimeoShare, true),
            ("vimeo", null, vimeoPlayer, vimeoPlayer, false),
            ("spotify", spotifyShare, spotifyPlayer, spotifyShare, true),
            ("spotify", spotifyShare, spotifyPlayer, spotifyShare, false),
        };
        var native = string.Concat(embeds.Select(embed =>
        {
            var attrs = JsonNode.Parse("""{"className":"author-video","style":{"spacing":{"margin":{"top":"9px"}}}}""")!.AsObject();
            if (embed.AuthorUrl is not null)
                attrs["url"] = embed.AuthorUrl;
            if (embed.Provider == "spotify")
                attrs["providerNameSlug"] = embed.Provider;
            if (!embed.Responsive)
                attrs["allowResponsive"] = false;
            return $"<!-- wp:embed {attrs.ToJsonString()} -->"
                + "<figure class=\"wp-block-embed\"><div class=\"wp-block-embed__wrapper\">"
                + $"<iframe src=\"{WebUtility.HtmlEncode(embed.FrameUrl)}\"></iframe></div><figcaption>{caption}</figcaption></figure><!-- /wp:embed -->";
        }));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement(wp + "base_site_url", "https://w100-source.example"),
                new XElement("item", new XElement("title", "公开嵌入迁移"), new XElement(wp + "post_id", 1000001),
                    new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(native))))));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Empty(report.Problems);
        Assert.Equal(1, report.Contents);
        var imported = await services.GetRequiredService<IContentStore>().FindAsync("post", slug, Ct);
        Assert.NotNull(imported);
        AssertEditable(imported.Body);

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"), entry => entry.Element(wp + "post_name")?.Value == slug);
        var markup = item.Element(content + "encoded")!.Value;
        Assert.DoesNotContain("<iframe", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/talks/lang/", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("playback", markup, StringComparison.Ordinal);
        var converter = new HtmlBlockConverter();
        AssertEditable(converter.Convert(markup));
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        var figures = document.QuerySelectorAll("figure.wp-block-embed");
        Assert.Equal(embeds.Length, figures.Length);
        foreach (var (embed, figure) in embeds.Zip(figures))
        {
            Assert.Contains("wp-block-embed-" + embed.Provider, figure.ClassList);
            Assert.Contains("author-video", figure.ClassList);
            Assert.Equal(embed.Responsive, figure.ClassList.Contains("wp-has-aspect-ratio"));
            if (embed.Provider == "spotify")
            {
                Assert.Contains("is-type-rich", figure.ClassList);
                if (embed.Responsive)
                    Assert.Equal("wp-embed-aspect-21-9", Assert.Single(figure.ClassList, token => token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal)));
                else
                    Assert.DoesNotContain(figure.ClassList, token => token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal));
            }
            Assert.Equal(embed.ExpectedUrl, figure.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
            Assert.Equal(caption, figure.QuerySelector("figcaption.wp-element-caption")!.InnerHtml);
        }

        // 已有区块的播放器地址可能直接写在属性中，导出时也要转换。
        foreach (var host in new[] { "embed.ted.com", "ted.com", "www.ted.com" })
        {
            var url = $"https://{host}/talks/lang/zh-hans-cn/example_talk/";
            var existing = new Block { Type = "core/embed", Attrs = JsonSerializer.SerializeToElement(new { url }) };
            var saved = RootAuthoringTransfer.Export(existing, "");
            Assert.Equal(localizedTalk, JsonNode.Parse(saved.Attributes!)!["url"]!.GetValue<string>());
        }
        var ordinary = Assert.Single(converter.Convert("https://embed.ted.com/talks/example_talk/?source=author#talk").Blocks);
        Assert.Equal("https://www.ted.com/talks/example_talk/?source=author#talk", ordinary.GetString("url"));
        foreach (var invalid in new[]
        {
            "https://embed.ted.com/talks/lang/z/example_talk",
            "https://embed.ted.com/talks/lang/abcd/example_talk",
            "https://embed.ted.com/talks/lang/zh-a/example_talk",
            "https://embed.ted.com/talks/lang/zh-abcdefghi/example_talk",
            "https://embed.ted.com/talks/lang/zh-hans-cn-abc/example_talk",
            "https://embed.ted.com.example/talks/lang/zh/example_talk",
        })
        {
            Assert.Equal("core/paragraph", Assert.Single(converter.Convert(invalid).Blocks).Type);
        }

        void AssertEditable(BlockTree tree)
        {
            Assert.Equal(embeds.Length, tree.Blocks.Count);
            foreach (var (embed, block) in embeds.Zip(tree.Blocks))
            {
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(embed.ExpectedUrl, block.GetString("url"));
                Assert.Equal(embed.Provider, block.GetString("provider"));
                Assert.Equal(embed.Responsive, block.GetBoolean("allowResponsive", fallback: true));
                Assert.Equal(caption, block.GetString("caption"));
                Assert.Contains("author-video", block.GetString("className")!.Split(' '));
                Assert.Equal("9px", block.GetString("customMarginTop"));
            }
        }
    }

    [Fact]
    public async Task Mixcloud及ReverbNation与Dailymotion经公开Wxr往返保留原生嵌入()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var importer = services.GetRequiredService<IWxrImporter>();
        var store = services.GetRequiredService<IContentStore>();
        const string slug = "w101-public-embeds";
        const string caption = "<strong>播放说明</strong>";
        const string show = "https://www.mixcloud.com/sohoradio/the-dispatch-show-60-with-sonia-bernardo-26052025/";
        const string profile = "https://www.mixcloud.com/sohoradio/";
        const string artist = "https://www.reverbnation.com/whohasmusicforus";
        const string song = artist + "/song/11532286";
        const string video = "https://geo.dailymotion.com/player/x8lr5.html?video=x84sh87&startTime=10&mute=true";
        const string playlist = "https://geo.dailymotion.com/player/x8lr5.html?playlist=x5zhzj&mute=false&loop=true";
        var embeds = new (string Provider, string NativeSlug, string? InputSlug, string Url, string InputUrl, bool Resize, string? Aspect)[]
        {
            ("mixcloud", "mixcloud", "mixcloud", show, show, true, "wp-embed-aspect-21-9"),
            ("mixcloud", "mixcloud", "mixcloud", show, show, false, null),
            ("mixcloud", "mixcloud", null, profile, profile, true, null),
            ("mixcloud", "mixcloud", "mixcloud", profile, profile, false, null),
            ("reverbnation", "reverbnation-embed", "reverbnation-embed", artist, artist, true, null),
            ("reverbnation", "reverbnation-embed", "reverbnation", song, "http://legacy.reverbnation.com/whohasmusicforus/song/11532286/?source=author", false, null),
            ("dailymotion", "dailymotion", "dailymotion", video, video, true, "wp-embed-aspect-16-9"),
            ("dailymotion", "dailymotion", "dailymotion", playlist, playlist, false, null),
        };
        var native = string.Concat(embeds.Select(embed =>
        {
            var type = embed.Provider == "dailymotion" ? "video" : "rich";
            var classes = "author-player" + (embed.Provider != "dailymotion" ? " wp-embed-aspect-21-9 wp-has-aspect-ratio" : "");
            var attrs = new JsonObject { ["url"] = embed.InputUrl, ["type"] = type, ["responsive"] = true, ["className"] = classes };
            if (embed.InputSlug is not null)
                attrs["providerNameSlug"] = embed.InputSlug;
            if (!embed.Resize)
                attrs["allowResponsive"] = false;
            var providerSlug = embed.InputSlug ?? embed.NativeSlug;
            return $"<!-- wp:embed {attrs.ToJsonString()} -->"
                + $"<figure class=\"wp-block-embed is-type-{type} is-provider-{providerSlug} wp-block-embed-{providerSlug} {classes}\">"
                + $"<div class=\"wp-block-embed__wrapper\">{WebUtility.HtmlEncode(embed.InputUrl)}</div>"
                + $"<figcaption>{caption}</figcaption></figure><!-- /wp:embed -->";
        }));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement(wp + "base_site_url", "https://w101-source.example"),
                new XElement("item", new XElement("title", "公开嵌入迁移"), new XElement(wp + "post_id", 1010001),
                    new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(native))))));
        var imported = await ImportAsync(source, slug);
        AssertEditable(imported);

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"), entry => entry.Element(wp + "post_name")?.Value == slug);
        var markup = item.Element(content + "encoded")!.Value;
        Assert.DoesNotContain("<iframe", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("playback", markup, StringComparison.Ordinal);
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        var figures = document.QuerySelectorAll("figure.wp-block-embed");
        Assert.Equal(embeds.Length, figures.Length);
        foreach (var (embed, figure) in embeds.Zip(figures))
        {
            Assert.Contains("wp-block-embed-" + embed.NativeSlug, figure.ClassList);
            Assert.Contains("is-provider-" + embed.NativeSlug, figure.ClassList);
            Assert.Contains(embed.Provider == "dailymotion" ? "is-type-video" : "is-type-rich", figure.ClassList);
            Assert.Contains("author-player", figure.ClassList);
            Assert.Equal(embed.Aspect is not null, figure.ClassList.Contains("wp-has-aspect-ratio"));
            Assert.Equal(embed.Aspect, figure.ClassList.SingleOrDefault(token => token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal)));
            Assert.Equal(embed.Url, figure.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
            Assert.Equal(caption, figure.QuerySelector("figcaption.wp-element-caption")!.InnerHtml);
        }
        const string roundtripSlug = slug + "-roundtrip";
        item.Element(wp + "post_name")!.Value = roundtripSlug;
        item.Element(wp + "post_id")!.Value = "1010002";
        AssertEditable(await ImportAsync(exported, roundtripSlug));

        async Task<BlockTree> ImportAsync(XDocument wxr, string postSlug)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wxr.ToString()));
            var report = await importer.ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            return (await store.FindAsync("post", postSlug, Ct))!.Body;
        }

        void AssertEditable(BlockTree tree)
        {
            Assert.Equal(embeds.Length, tree.Blocks.Count);
            foreach (var (embed, block) in embeds.Zip(tree.Blocks))
            {
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(embed.Provider, block.GetString("provider"));
                Assert.Equal(embed.Url, block.GetString("url"));
                Assert.Equal(embed.Resize, block.GetBoolean("allowResponsive", fallback: true));
                Assert.Equal(caption, block.GetString("caption"));
                var classes = block.GetString("className")!.Split(' ');
                Assert.Contains("author-player", classes);
                Assert.DoesNotContain(classes, token => token.StartsWith("is-provider-", StringComparison.Ordinal) || token.StartsWith("is-type-", StringComparison.Ordinal));
                if (embed.Provider != "dailymotion")
                    Assert.Equal("author-player", block.GetString("className"));
            }
        }
    }

    [Fact]
    public async Task SpeakerDeck及Flickr与Cloudup经公开Wxr往返保留原生嵌入()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var importer = services.GetRequiredService<IWxrImporter>();
        var store = services.GetRequiredService<IContentStore>();
        const string slug = "w102-public-embeds";
        const string caption = "<strong>媒体说明</strong>";
        const string deck = "https://speakerdeck.com/jnunemaker/atom";
        const string widescreen = "wp-embed-aspect-16-9";
        var embeds = new (string Provider, string Url, string Type, bool Resize, string? Aspect, int Width, int Height)[]
        {
            ("speaker-deck", deck, "rich", true, widescreen, 0, 0),
            ("speaker-deck", deck + "?slide=3", "rich", true, widescreen, 600, 337),
            ("speaker-deck", deck, "rich", true, "wp-embed-aspect-4-3", 600, 450),
            ("speaker-deck", deck, "rich", true, null, 600, 400),
            ("speaker-deck", deck, "rich", false, null, 600, 337),
            ("flickr", "https://www.flickr.com/photos/nasacommons/9458245263/", "photo", true, null, 0, 0),
            ("flickr", "https://flic.kr/p/fpMYNc", "photo", false, null, 0, 0),
            ("flickr", "https://www.flickr.com/photos/nasacommons/albums/72157634969316957/", "rich", true, null, 0, 0),
            ("flickr", "https://www.flickr.com/photos/nasacommons/sets/72157634969316957/", "rich", false, null, 0, 0),
            ("cloudup", "https://cloudup.com/cI2ukH00HZ8", "photo", false, null, 0, 0),
        };
        var native = string.Concat(embeds.Select((embed, index) =>
        {
            var attrs = new JsonObject { ["className"] = "author-media", ["responsive"] = true };
            if (index != 1)
            {
                attrs["url"] = embed.Url;
                attrs["type"] = embed.Type;
                attrs["providerNameSlug"] = embed.Provider;
            }
            if (embed.Provider == "speaker-deck")
                attrs["className"] = $"author-media {widescreen} wp-has-aspect-ratio";
            if (!embed.Resize)
                attrs["allowResponsive"] = false;
            return $"<!-- wp:embed {attrs.ToJsonString()} -->"
                + $"<figure class=\"wp-block-embed is-type-{embed.Type} is-provider-{embed.Provider} wp-block-embed-{embed.Provider}\">"
                + $"<div class=\"wp-block-embed__wrapper\">{WebUtility.HtmlEncode(embed.Url)}"
                + "<iframe src=\"https://speakerdeck.com/player/31f86a9069ae0132dede22511952b5a3\"></iframe>"
                + "<img src=\"https://live.staticflickr.com/3751/9458245263_f7956bf55a.jpg\"><script src=\"https://embedr.flickr.com/assets/client-code.js\"></script>"
                + $"</div><figcaption>{caption}</figcaption></figure><!-- /wp:embed -->";
        }));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement(wp + "base_site_url", "https://w102-source.example"),
                new XElement("item", new XElement("title", "公开媒体迁移"), new XElement(wp + "post_id", 1020001),
                    new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(native))))));
        var imported = await ImportAsync(source, slug);
        AssertEditable(imported.Body);
        Assert.DoesNotContain("staticflickr.com", imported.Body.ToJson(), StringComparison.Ordinal);
        // 模拟解析器提供绑定到原地址的演示尺寸，公开导出只写生成的比例类。
        var blocks = imported.Body.Blocks.Zip(embeds).Select(pair =>
        {
            var (block, embed) = pair;
            if (embed.Width == 0)
            {
                return block;
            }
            var attrs = JsonNode.Parse(block.Attrs!.Value.GetRawText())!.AsObject();
            attrs["playback"] = JsonSerializer.SerializeToNode(new { url = embed.Url, width = embed.Width, height = embed.Height, kind = "rich" });
            return new Block { Type = block.Type, Attrs = JsonSerializer.SerializeToElement(attrs) };
        }).ToArray();
        var saved = await store.SaveAsync(imported.ToDraft() with
        {
            Body = new BlockTree { Blocks = blocks },
        }, Ct);
        Assert.NotNull(saved.Content);

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"), entry => entry.Element(wp + "post_name")?.Value == slug);
        var markup = item.Element(content + "encoded")!.Value;
        foreach (var runtime in new[] { "<iframe", "<script", "<img", "playback" })
        {
            Assert.DoesNotContain(runtime, markup, StringComparison.OrdinalIgnoreCase);
        }
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        var figures = document.QuerySelectorAll("figure.wp-block-embed");
        Assert.Equal(embeds.Length, figures.Length);
        foreach (var (embed, figure) in embeds.Zip(figures))
        {
            Assert.Contains("is-type-" + embed.Type, figure.ClassList);
            Assert.Contains("is-provider-" + embed.Provider, figure.ClassList);
            Assert.Contains("wp-block-embed-" + embed.Provider, figure.ClassList);
            Assert.Contains("author-media", figure.ClassList);
            Assert.Equal(embed.Aspect is not null, figure.ClassList.Contains("wp-has-aspect-ratio"));
            Assert.Equal(embed.Aspect, figure.ClassList.SingleOrDefault(token => token.StartsWith("wp-embed-aspect-", StringComparison.Ordinal)));
            Assert.Equal(embed.Url, figure.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
            Assert.Equal(caption, figure.QuerySelector("figcaption.wp-element-caption")!.InnerHtml);
        }
        Assert.Equal(embeds.Length, markup.Split("\"responsive\":true", StringSplitOptions.None).Length - 1);
        const string roundtripSlug = slug + "-roundtrip";
        item.Element(wp + "post_name")!.Value = roundtripSlug;
        item.Element(wp + "post_id")!.Value = "1020002";
        AssertEditable((await ImportAsync(exported, roundtripSlug)).Body);

        var converter = new HtmlBlockConverter();
        foreach (var embed in embeds)
        {
            var inferred = Assert.Single(converter.Convert(embed.Url).Blocks);
            Assert.Equal("core/embed", inferred.Type);
            Assert.Equal(embed.Provider, inferred.GetString("provider"));
        }
        foreach (var url in new[]
        {
            "https://speakerdeck.com/player/31f86a9069ae0132dede22511952b5a3", "https://speakerdeck.com:8443/jnunemaker/atom",
            "https://www.flickr.com/photos/nasacommons/sets/72157634969316957/player", "https://flic.kr/s/fpMYNc",
            "https://live.staticflickr.com/3751/9458245263_f7956bf55a.jpg", "https://i.cloudup.com/iikcNfbwc06.gif",
            "https://cloudup.com.example/cI2ukH00HZ8", "https://username@cloudup.com/cI2ukH00HZ8",
        })
        {
            Assert.Equal("core/paragraph", Assert.Single(converter.Convert(url).Blocks).Type);
        }

        async Task<Content> ImportAsync(XDocument wxr, string postSlug)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wxr.ToString()));
            var report = await importer.ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            return (await store.FindAsync("post", postSlug, Ct))!;
        }

        void AssertEditable(BlockTree tree)
        {
            Assert.Equal(embeds.Length, tree.Blocks.Count);
            foreach (var (embed, block) in embeds.Zip(tree.Blocks))
            {
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(embed.Provider, block.GetString("provider"));
                Assert.Equal(embed.Url, block.GetString("url"));
                Assert.Equal(embed.Resize, block.GetBoolean("allowResponsive", fallback: true));
                Assert.Equal(caption, block.GetString("caption"));
                var classes = block.GetString("className")!.Split(' ');
                Assert.Contains("author-media", classes);
                Assert.DoesNotContain(classes, token => token.StartsWith("is-provider-", StringComparison.Ordinal) || token.StartsWith("is-type-", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task 公开社交帖子经Wxr往返保留原版提供者和尺寸偏好()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var importer = services.GetRequiredService<IWxrImporter>();
        var store = services.GetRequiredService<IContentStore>();
        const string slug = "w105-public-embeds";
        const string caption = "<strong>帖子说明</strong>";
        const string reddit = "https://www.reddit.com/r/reddit/comments/135shj5/making_it_easier_to_share_your_favorite_reddit/";
        const string bluesky = "https://bsky.app/profile/bsky.app/post/3mzyk34ho4c27";
        const string tumblr = "https://changes.tumblr.com/post/831928147406635008/october-2026";
        const string tweet = "https://twitter.com/Interior/status/463440424141459456";
        var embeds = new (string Provider, string NativeSlug, string InputUrl, string Url, bool Responsive, bool AllowResponsive)[]
        {
            ("reddit", "reddit", reddit, reddit, true, true),
            ("reddit", "reddit", reddit + "jim2phw/", reddit + "jim2phw/", true, false),
            ("bluesky", "bluesky-social", bluesky, bluesky, false, true),
            ("tumblr", "tumblr", tumblr, tumblr, true, false),
            ("twitter", "x", "https://x.com/Interior/status/463440424141459456?s=20", tweet, true, true),
        };
        var native = string.Concat(embeds.Select(embed =>
        {
            var attrs = new JsonObject { ["url"] = embed.InputUrl, ["type"] = "rich", ["providerNameSlug"] = embed.NativeSlug, ["className"] = "author-post" };
            if (embed.Responsive)
                attrs["responsive"] = true;
            if (!embed.AllowResponsive)
                attrs["allowResponsive"] = false;
            return $"<!-- wp:embed {attrs.ToJsonString()} -->"
                + $"<figure class=\"wp-block-embed is-type-rich is-provider-{embed.NativeSlug} wp-block-embed-{embed.NativeSlug}\">"
                + $"<div class=\"wp-block-embed__wrapper\">{WebUtility.HtmlEncode(embed.InputUrl)}"
                + "<iframe src=\"https://attacker.example/frame\"></iframe><script src=\"https://attacker.example/widget.js\"></script>"
                + $"</div><figcaption>{caption}</figcaption></figure><!-- /wp:embed -->";
        }));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement(wp + "base_site_url", "https://w105-source.example"),
                new XElement("item", new XElement("title", "公开社交帖子迁移"), new XElement(wp + "post_id", 1050001),
                    new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(native))))));
        AssertEditable(await ImportAsync(source, slug));

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"), entry => entry.Element(wp + "post_name")?.Value == slug);
        var markup = item.Element(content + "encoded")!.Value;
        Assert.DoesNotContain("attacker.example", markup, StringComparison.Ordinal);
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        Assert.Empty(document.QuerySelectorAll("iframe, script"));
        var figures = document.QuerySelectorAll("figure.wp-block-embed");
        var comments = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:embed (?<attrs>\{.*?\}) -->");
        Assert.Equal(embeds.Length, figures.Length);
        Assert.Equal(embeds.Length, comments.Count);
        for (var index = 0; index < embeds.Length; index++)
        {
            var embed = embeds[index];
            var figure = figures[index];
            var attrs = JsonNode.Parse(comments[index].Groups["attrs"].Value)!.AsObject();
            Assert.Equal(embed.NativeSlug, attrs["providerNameSlug"]?.GetValue<string>());
            Assert.Equal("rich", attrs["type"]?.GetValue<string>());
            Assert.Equal(embed.Responsive ? true : (bool?)null, attrs["responsive"]?.GetValue<bool>());
            Assert.Equal(embed.AllowResponsive ? (bool?)null : false, attrs["allowResponsive"]?.GetValue<bool>());
            Assert.Equal(embed.Url, attrs["url"]?.GetValue<string>());
            Assert.Contains("is-type-rich", figure.ClassList);
            Assert.Contains("is-provider-" + embed.NativeSlug, figure.ClassList);
            Assert.Contains("wp-block-embed-" + embed.NativeSlug, figure.ClassList);
            Assert.Contains("author-post", figure.ClassList);
            Assert.DoesNotContain("wp-has-aspect-ratio", figure.ClassList);
            Assert.Equal(embed.Url, figure.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
            Assert.Equal(caption, figure.QuerySelector("figcaption.wp-element-caption")!.InnerHtml);
        }

        const string roundtripSlug = slug + "-roundtrip";
        item.Element(wp + "post_name")!.Value = roundtripSlug;
        item.Element(wp + "post_id")!.Value = "1050002";
        AssertEditable(await ImportAsync(exported, roundtripSlug));

        var converter = new HtmlBlockConverter();
        foreach (var embed in embeds)
        {
            var block = Assert.Single(converter.Convert(embed.InputUrl).Blocks);
            Assert.Equal("core/embed", block.Type);
            Assert.Equal(embed.Provider, block.GetString("provider"));
            Assert.Equal(embed.Url, block.GetString("url"));
        }
        foreach (var url in new[] { "https://www.reddit.com/r/reddit/", "https://bsky.app/profile/bsky.app", "https://www.tumblr.com/changes", "https://x.com/Interior/status/invalid" })
            Assert.Equal("core/paragraph", Assert.Single(converter.Convert(url).Blocks).Type);

        async Task<BlockTree> ImportAsync(XDocument wxr, string postSlug)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wxr.ToString()));
            var report = await importer.ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            return (await store.FindAsync("post", postSlug, Ct))!.Body;
        }

        void AssertEditable(BlockTree tree)
        {
            Assert.Equal(embeds.Length, tree.Blocks.Count);
            Assert.DoesNotContain("attacker.example", tree.ToJson(), StringComparison.Ordinal);
            foreach (var (embed, block) in embeds.Zip(tree.Blocks))
            {
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(embed.Provider, block.GetString("provider"));
                Assert.Equal(embed.Url, block.GetString("url"));
                Assert.Equal(embed.AllowResponsive, block.GetBoolean("allowResponsive", fallback: true));
                Assert.Equal(caption, block.GetString("caption"));
                Assert.Equal("author-post", block.GetString("className"));
            }
        }
    }

    [Fact]
    public async Task 公开出版物经Wxr往返保留原生类型和提供者名称()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var author = (await TestUsers.CreateAsync(site, Ct)).Admin.GetUserId();
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var importer = services.GetRequiredService<IWxrImporter>();
        var store = services.GetRequiredService<IContentStore>();
        const string slug = "w106-public-embeds";
        const string caption = "<strong>出版物说明</strong>";
        var embeds = new (string Provider, string NativeSlug, string Url, string Type, bool? Responsive, bool? AllowResponsive)[]
        {
            ("canva", "canva", "https://www.canva.com/design/DAGsGJnJfC4/tF6E4iRftB7cFclbtWVqaA/view", "video", null, null),
            ("amazon-kindle", "amazon", "https://www.amazon.com/dp/B008476HBM", "rich", null, null),
            ("issuu", "issuu", "https://issuu.com/york-university/docs/yorku_unsdg_report_2023", "rich", true, null),
            ("scribd", "scribd", "https://www.scribd.com/document/202897220/The-Constitution-of-the-United-States-With-Amendments", "rich", true, false),
        };
        var native = string.Concat(embeds.Select(embed =>
        {
            var attrs = new JsonObject { ["url"] = embed.Url, ["type"] = embed.Type, ["providerNameSlug"] = embed.NativeSlug };
            if (embed.Responsive is { } responsive)
                attrs["responsive"] = responsive;
            if (embed.AllowResponsive is { } allowResponsive)
                attrs["allowResponsive"] = allowResponsive;
            return $"<!-- wp:embed {attrs.ToJsonString()} -->"
                + $"<figure class=\"wp-block-embed is-type-{embed.Type} is-provider-{embed.NativeSlug} wp-block-embed-{embed.NativeSlug}\">"
                + $"<div class=\"wp-block-embed__wrapper\">{WebUtility.HtmlEncode(embed.Url)}</div>"
                + $"<figcaption>{caption}</figcaption></figure><!-- /wp:embed -->";
        }));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var source = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement(wp + "base_site_url", "https://w106-source.example"),
                new XElement("item", new XElement("title", "公开出版物迁移"), new XElement(wp + "post_id", 1060001),
                    new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(native))))));
        AssertEditable(await ImportAsync(source, slug));

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"), entry => entry.Element(wp + "post_name")?.Value == slug);
        var markup = item.Element(content + "encoded")!.Value;
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        Assert.Empty(document.QuerySelectorAll("iframe, script"));
        var figures = document.QuerySelectorAll("figure.wp-block-embed");
        var comments = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:embed (?<attrs>\{.*?\}) -->");
        Assert.Equal(embeds.Length, figures.Length);
        Assert.Equal(embeds.Length, comments.Count);
        for (var index = 0; index < embeds.Length; index++)
        {
            var embed = embeds[index];
            var figure = figures[index];
            var attrs = JsonNode.Parse(comments[index].Groups["attrs"].Value)!.AsObject();
            Assert.Equal(embed.NativeSlug, attrs["providerNameSlug"]?.GetValue<string>());
            Assert.Equal(embed.Type, attrs["type"]?.GetValue<string>());
            Assert.Equal(embed.Responsive, attrs["responsive"]?.GetValue<bool>());
            Assert.Equal(embed.AllowResponsive, attrs["allowResponsive"]?.GetValue<bool>());
            Assert.DoesNotContain("playback", attrs.Select(attribute => attribute.Key));
            Assert.Contains("is-type-" + embed.Type, figure.ClassList);
            Assert.Contains("is-provider-" + embed.NativeSlug, figure.ClassList);
            Assert.Contains("wp-block-embed-" + embed.NativeSlug, figure.ClassList);
            Assert.Equal(embed.Url, figure.QuerySelector(".wp-block-embed__wrapper")!.TextContent.Trim());
        }

        exported.Descendants("item").Where(entry => entry != item).Remove();
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        const string roundtripSlug = slug + "-roundtrip";
        item.Element(wp + "post_name")!.Value = roundtripSlug;
        item.Element(wp + "post_id")!.Value = "1060002";
        AssertEditable(await ImportAsync(exported, roundtripSlug));

        async Task<BlockTree> ImportAsync(XDocument wxr, string postSlug)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wxr.ToString()));
            var report = await importer.ImportAsync(input, new WxrImportOptions { FallbackAuthorId = author }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            return (await store.FindAsync("post", postSlug, Ct))!.Body;
        }

        void AssertEditable(BlockTree tree)
        {
            Assert.Equal(embeds.Length, tree.Blocks.Count);
            foreach (var (embed, block) in embeds.Zip(tree.Blocks))
            {
                Assert.Equal("core/embed", block.Type);
                Assert.Equal(embed.Provider, block.GetString("provider"));
                Assert.Equal(embed.Url, block.GetString("url"));
                Assert.Equal(embed.AllowResponsive ?? true, block.GetBoolean("allowResponsive", fallback: true));
                Assert.Equal(caption, block.GetString("caption"));
                if (embed.Type == "video")
                    Assert.Equal("video", block.Attrs!.Value.GetProperty("playback").GetProperty("kind").GetString());
            }
        }
    }

    /// <summary>同站聚合验证文章模板布局与局部翻页配置的公私有 WXR，查询结果永不进入保存串。</summary>
    private static async Task VerifyQueryLayoutNavigationTransferAsync(IServiceProvider services, long authorId, long fallbackAuthorId)
    {
        var converter = new HtmlBlockConverter();
        var store = services.GetRequiredService<IContentStore>();
        var variants = new[]
        {
            """{"align":"wide","layout":{"type":"grid","columnCount":5,"future":"保留"},"className":"author-grid"}""",
            """{"align":"full","layout":{"type":"grid"}}""",
            """{"className":"is-grid author-legacy"}""",
            """{"align":"wide","className":"is-grid author-list","layout":{"type":"default"}}""",
            """{}""",
        };
        var loops = variants.Select((attrs, index) => new Block
        {
            Type = "core/query",
            Attrs = JsonSerializer.SerializeToElement(new { enhancedPagination = index % 2 == 0, search = "查询配置不得固化命中", perPage = 2, layout = new { type = "constrained", contentSize = "620px", wideSize = "980px" } }),
            Children = [new Block { Type = "core/post-template", Attrs = JsonSerializer.Deserialize<JsonElement>(attrs), Children = [new Block { Type = "core/post-title" }] }],
        }).ToArray();
        var body = new BlockTree { Blocks = loops };
        var saved = await store.SaveAsync(new ContentDraft("page") { Title = "查询布局翻页迁移", Slug = "query-layout-navigation-export", AuthorId = authorId, Body = body }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var owner = saved.Content!;
        var before = owner.Body.ToJson();
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "page" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(entry => entry != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.DoesNotContain("<ul", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<li", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-query-", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("np-post-template__item", markup, StringComparison.Ordinal);
        var savedTemplates = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:post-template (?<attrs>\{.*?\}) -->")
            .Select(static match => JsonNode.Parse(match.Groups["attrs"].Value)!.AsObject()).ToArray();
        Assert.Equal(variants.Length, savedTemplates.Length);
        Assert.False(savedTemplates[1]["layout"]!.AsObject().ContainsKey("columnCount"));
        Assert.False(savedTemplates[2].ContainsKey("layout"));
        Assert.Equal("is-grid author-list", savedTemplates[3]["className"]!.GetValue<string>());
        Assert.Equal("default", savedTemplates[3]["layout"]!["type"]!.GetValue<string>());
        AssertConfiguration(converter.Convert(markup));
        foreach (var privateBackup in new[] { true, false })
        {
            if (!privateBackup)
                item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            item.Element(wp + "post_id")!.Value = privateBackup ? "9810061" : "9810062";
            var slug = privateBackup ? "query-layout-navigation-private" : "query-layout-navigation-public";
            item.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = fallbackAuthorId }, Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            var restored = (await store.FindAsync("page", slug, Ct))!.Body;
            AssertConfiguration(restored);
            if (privateBackup)
                Assert.Equal(before, restored.ToJson());
        }
        Assert.Equal(before, (await store.GetAsync(owner.Id, Ct))!.Body.ToJson());

        void AssertConfiguration(BlockTree tree)
        {
            Assert.Equal(variants.Length, tree.Blocks.Count);
            for (var index = 0; index < variants.Length; index++)
            {
                var query = tree.Blocks[index];
                Assert.Equal("core/query", query.Type);
                Assert.Equal(index % 2 == 0, query.GetBoolean("enhancedPagination"));
                Assert.Equal("查询配置不得固化命中", query.GetString("search"));
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(loops[index].Attrs!.Value.GetRawText())!["layout"], JsonNode.Parse(query.Attrs!.Value.GetRawText())!["layout"]));
                var template = Assert.Single(query.Children);
                Assert.Equal("core/post-template", template.Type);
                var expected = JsonNode.Parse(variants[index])!.AsObject();
                var actual = template.Attrs is { } templateAttrs ? JsonNode.Parse(templateAttrs.GetRawText())!.AsObject() : new JsonObject();
                foreach (var key in new[] { "align", "layout", "className" })
                    Assert.True(JsonNode.DeepEquals(expected[key], actual[key]), "模板配置未往返：" + index.ToString(CultureInfo.InvariantCulture) + "/" + key);
                Assert.Equal("core/post-title", Assert.Single(template.Children).Type);
                Assert.Empty(template.Children[0].Children);
            }
        }
    }

    /// <summary>同站聚合验证 B1 表格分组、分栏设置和动态媒体的公私有保存，不固化查询结果。</summary>
    private static async Task VerifyB1ContainerTransferAsync(IServiceProvider services, long authorId, long fallbackAuthorId)
    {
        var converter = new HtmlBlockConverter();
        const string tableHtml = "<figure class=\"wp-block-table\"><table><thead><tr><th>表头</th><th>H</th></tr></thead><tbody><tr><td>正文</td><td>B</td></tr></tbody><tfoot><tr><td rowspan=\"2\">页脚合并</td><td>F1</td></tr><tr><td>F2</td></tr></tfoot></table></figure>";
        var multiHeader = tableHtml.Replace("<tr><th>表头</th><th>H</th></tr>",
            "<tr><th rowspan=\"2\">表头</th><th>H</th></tr><tr><th>子标题</th></tr>", StringComparison.Ordinal);
        var native = Assert.Single(converter.Convert("<!-- wp:table -->" + multiHeader + "<!-- /wp:table -->").Blocks);
        var explicitAuto = Assert.Single(converter.Convert("<!-- wp:table {\"hasFixedLayout\":false} -->" + tableHtml + "<!-- /wp:table -->").Blocks);
        Assert.True(native.GetBoolean("hasFixedLayout"));
        Assert.False(explicitAuto.GetBoolean("hasFixedLayout", true));
        // 旧本站缺省仍自动列宽；越界跨度由渲染按头、体、脚分组夹取。
        var legacy = new Block { Type = "core/table", Attrs = JsonSerializer.SerializeToElement(JsonNode.Parse("""
            {"hasHeader":true,"footerRowCount":2,"rows":[{"cells":["表头","H"],"spans":[{"rowspan":4},null]},{"cells":["正文","B"],"spans":[{"rowspan":3},null]},{"cells":["页脚合并","F1"],"spans":[{"rowspan":2},null]},{"cells":["F2"]}]}
            """)) };
        Assert.False(legacy.GetBoolean("hasFixedLayout", false));
        var columns = Assert.Single(converter.Convert("""
            <!-- wp:columns {"isStackedOnMobile":false} --><div class="wp-block-columns is-not-stacked-on-mobile">
            <!-- wp:column {"width":"25vw","verticalAlignment":"stretch"} --><div class="wp-block-column is-vertically-aligned-stretch" style="flex-basis:25vw"><!-- wp:paragraph --><p>视口宽栏</p><!-- /wp:paragraph --></div><!-- /wp:column -->
            <!-- wp:column {"width":"40vh","verticalAlignment":"bottom"} --><div class="wp-block-column is-vertically-aligned-bottom" style="flex-basis:40vh"><!-- wp:paragraph --><p>视口高栏</p><!-- /wp:paragraph --></div><!-- /wp:column -->
            </div><!-- /wp:columns -->
            """).Blocks);
        var featuredAttrs = JsonNode.Parse("""
            {"isLink":true,"linkTarget":"_blank","rel":"nofollow sponsored","aspectRatio":"4/3","width":"240px","height":"180px","scale":"contain","dimRatio":35}
            """)!.AsObject();
        var featured = Assert.Single(converter.Convert("<!-- wp:post-featured-image " + featuredAttrs.ToJsonString() + " /-->").Blocks);
        var dynamicAttrs = JsonNode.Parse("""
            {"dynamicContent":{"source":"core/attached-media","args":{"orderBy":"title","order":"asc"}},"columns":2,"caption":"动态<strong>图库说明</strong>"}
            """)!.AsObject();
        var gallery = new Block { Type = "core/gallery", Attrs = JsonSerializer.SerializeToElement(dynamicAttrs) };
        var body = new BlockTree { Blocks = [legacy, native, explicitAuto, columns, featured, gallery] };
        var store = services.GetRequiredService<IContentStore>();
        var saved = await store.SaveAsync(new ContentDraft("page") { Title = "B1 容器媒体迁移", Slug = "b1-container-export", AuthorId = authorId, Body = body }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "page" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == saved.Content!.Slug);
        var markup = item.Element(content + "encoded")!.Value;
        var tableComments = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:table (.*?) -->");
        Assert.Equal(3, tableComments.Count);
        Assert.Equal(new[] { false, true, false }, tableComments.Select(static match => JsonNode.Parse(match.Groups[1].Value)!["hasFixedLayout"]!.GetValue<bool>()));
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup))
        {
            var tables = document.QuerySelectorAll("table");
            Assert.Equal(3, tables.Length);
            for (var index = 0; index < tables.Length; index++)
            {
                var table = tables[index];
                Assert.Equal(index == 1 ? 2 : 1, table.QuerySelectorAll("thead > tr").Length);
                Assert.Single(table.QuerySelectorAll("tbody > tr"));
                Assert.Equal(2, table.QuerySelectorAll("tfoot > tr").Length);
                Assert.Equal("2", table.QuerySelector("tfoot td")!.GetAttribute("rowspan"));
                Assert.Equal(index == 1 ? "2" : null, table.QuerySelector("thead th")!.GetAttribute("rowspan"));
                Assert.Null(table.QuerySelector("tbody td")!.GetAttribute("rowspan"));
            }
            Assert.False(tables[0].ClassList.Contains("has-fixed-layout"));
            Assert.True(tables[1].ClassList.Contains("has-fixed-layout"));
            Assert.False(tables[2].ClassList.Contains("has-fixed-layout"));
            var columnShell = document.QuerySelector(".wp-block-columns")!;
            Assert.True(columnShell.ClassList.Contains("is-not-stacked-on-mobile"));
            Assert.Equal(2, columnShell.QuerySelectorAll(".wp-block-column").Length);
            Assert.NotNull(columnShell.QuerySelector(".is-vertically-aligned-stretch"));
            Assert.Contains("flex-basis:25vw", columnShell.Children[0].GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("flex-basis:40vh", columnShell.Children[1].GetAttribute("style"), StringComparison.Ordinal);
        }
        var featuredComment = Assert.Single(System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:post-featured-image (.*?) /-->"));
        var publicFeatured = JsonNode.Parse(featuredComment.Groups[1].Value)!.AsObject();
        foreach (var key in new[] { "linkTarget", "rel", "aspectRatio", "width", "height", "scale", "dimRatio" })
            Assert.True(JsonNode.DeepEquals(featuredAttrs[key], publicFeatured[key]), "特色图公开配置：" + key);
        var galleryComment = Assert.Single(System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:gallery (.*?) -->([\s\S]*?)<!-- /wp:gallery -->"));
        var publicGallery = JsonNode.Parse(galleryComment.Groups[1].Value)!.AsObject();
        Assert.True(JsonNode.DeepEquals(dynamicAttrs["dynamicContent"], publicGallery["dynamicContent"]));
        Assert.False(publicGallery.ContainsKey("items"));
        Assert.False(publicGallery.ContainsKey("children"));
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(galleryComment.Groups[2].Value))
        {
            var caption = Assert.Single(document.Body!.Children);
            Assert.Equal("figcaption", caption.LocalName);
            Assert.Equal("动态<strong>图库说明</strong>", caption.InnerHtml);
            Assert.Null(document.QuerySelector("img,figure"));
        }
        var publicTree = converter.Convert(markup);
        AssertContainers(publicTree);
        exported.Descendants("item").Where(entry => entry != item).Remove();
        // 先走原始正文备份，再删去全部私有字段，确保公开路径独立成立。
        foreach (var privateBackup in new[] { true, false })
        {
            if (!privateBackup)
                item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            item.Element(wp + "post_id")!.Value = privateBackup ? "9800091" : "9800092";
            var slug = privateBackup ? "b1-container-private" : "b1-container-public";
            item.Element(wp + "post_name")!.Value = slug;
            using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = fallbackAuthorId }, Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            var restored = (await store.FindAsync("page", slug, Ct))!.Body;
            AssertContainers(restored);
            if (privateBackup)
                Assert.Equal(saved.Content!.Body.ToJson(), restored.ToJson());
        }

        void AssertContainers(BlockTree tree)
        {
            Assert.Equal(6, tree.Blocks.Count);
            for (var index = 0; index < 3; index++)
            {
                var table = tree.Blocks[index];
                Assert.Equal("core/table", table.Type);
                Assert.Equal(2, table.GetInt32("footerRowCount"));
                Assert.Equal(index == 1, table.GetBoolean("hasFixedLayout", false));
                var rows = table.Attrs!.Value.GetProperty("rows");
                var headers = index == 1 ? 2 : 1;
                Assert.Equal(index == 1 ? 2 : 0, table.GetInt32("headerRowCount", 0));
                Assert.Equal(headers + 3, rows.GetArrayLength());
                Assert.Equal(2, rows[headers + 1].GetProperty("spans")[0].GetProperty("rowspan").GetInt32());
            }
            var restoredColumns = tree.Blocks[3];
            Assert.False(restoredColumns.GetBoolean("isStackedOnMobile", true));
            Assert.Equal("stretch", restoredColumns.Children[0].GetString("verticalAlign"));
            Assert.Equal("25vw", restoredColumns.Children[0].GetString("width"));
            Assert.Equal("40vh", restoredColumns.Children[1].GetString("width"));
            var restoredFeatured = JsonNode.Parse(tree.Blocks[4].Attrs!.Value.GetRawText())!.AsObject();
            foreach (var key in new[] { "linkTarget", "rel", "aspectRatio", "width", "height", "scale", "dimRatio" })
                Assert.True(JsonNode.DeepEquals(featuredAttrs[key], restoredFeatured[key]), "特色图重开配置：" + key);
            var restoredGallery = tree.Blocks[5];
            Assert.Equal("core/gallery", restoredGallery.Type);
            Assert.Equal("动态<strong>图库说明</strong>", restoredGallery.GetString("caption"));
            Assert.True(JsonNode.DeepEquals(dynamicAttrs["dynamicContent"], JsonNode.Parse(restoredGallery.Attrs!.Value.GetRawText())!["dynamicContent"]));
            Assert.Empty(restoredGallery.Children);
            Assert.False(restoredGallery.Attrs.Value.TryGetProperty("items", out _));
        }
    }

    /// <summary>动态正文公开出口只保存配置；删去私有备份后依然保留外观与未知字段。</summary>
    private static async Task VerifyPostContentTransferAsync(IServiceProvider services, long authorId, long fallbackAuthorId)
    {
        var attrs = JsonNode.Parse("""
            {"tagName":"ARTICLE","align":"wide","anchor":"body-anchor","className":"body-extra","fontFamily":"serif","fontSize":"large","textColor":"primary","backgroundColor":"secondary","gradient":"sunset","layout":{"type":"grid","columnCount":2},"metadata":{"name":"动态正文","future":{"keep":7}},"future":{"keep":8},"style":{"typography":{"fontSize":"23px","lineHeight":"1.7","fontWeight":"650","fontStyle":"italic","letterSpacing":"2px","textDecoration":"underline","textTransform":"uppercase"},"color":{"text":"#123456","background":"#abcdef","gradient":"linear-gradient(30deg,#112233,#aabbcc)"},"elements":{"link":{"color":{"text":"#aabbcc"}},"heading":{"color":{"text":"#112233"}}},"spacing":{"padding":{"top":"11px","right":"12px","bottom":"13px","left":"14px"},"margin":{"top":"1px","right":"2px","bottom":"3px","left":"4px"},"blockGap":"17px"},"dimensions":{"minHeight":"120px"},"background":{"backgroundImage":{"url":"https://example.test/body.png","id":7},"backgroundSize":"cover","backgroundPosition":"center center","backgroundRepeat":"no-repeat"},"border":{"width":"2px","style":"solid","color":"#123456","radius":"9px","left":{"width":"3px","color":"#abcdef","style":"dashed"}},"future":{"keep":9}}}
            """)!.AsObject();
        var converter = new HtmlBlockConverter();
        var block = Assert.Single(converter.Convert("<!-- wp:post-content " + attrs.ToJsonString() + " /-->").Blocks);
        var defaults = Assert.Single(converter.Convert("<!-- wp:post-content /-->").Blocks);
        Assert.Equal("core/post-content", block.Type);
        Assert.Empty(block.Children);
        Assert.Null(defaults.GetString("linkTarget"));
        var store = services.GetRequiredService<IContentStore>();
        var saved = await store.SaveAsync(new ContentDraft("page") { Title = "动态正文公开出口", Slug = "post-content-export", AuthorId = authorId, Status = ContentStatus.Published, Body = new BlockTree { Blocks = [block, defaults] } }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "page" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == saved.Content!.Slug);
        var markup = item.Element(content + "encoded")!.Value;
        var comments = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:post-content(?: (.*?))? /-->");
        Assert.Equal(2, comments.Count);
        Assert.Equal("", System.Text.RegularExpressions.Regex.Replace(markup, @"<!-- wp:post-content(?: .*?)? /-->", "").Trim());
        Assert.DoesNotContain("np-post-content", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("linkTarget", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("netpressPost", markup, StringComparison.Ordinal);
        var publicAttrs = JsonNode.Parse(comments[0].Groups[1].Value)!.AsObject();
        foreach (var pair in attrs)
            Assert.True(JsonNode.DeepEquals(pair.Value, publicAttrs[pair.Key]), "公开正文配置不一致：" + pair.Key + "；实际：" + publicAttrs.ToJsonString());
        exported.Descendants("item").Where(entry => entry != item).Remove();
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "9800012";
        item.Element(wp + "post_name")!.Value = "post-content-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = fallbackAuthorId }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await store.FindAsync("page", "post-content-public", Ct))!;
        Assert.Equal(2, restored.Body.Blocks.Count);
        var expectedAttrs = JsonNode.Parse(block.Attrs!.Value.GetRawText())!.AsObject();
        // 此出口没有附件条目，外部 URL 保留，源站附件 7 不能冒充目标站的同号附件。
        expectedAttrs["backgroundImage"]!.AsObject().Remove("id");
        Assert.True(JsonNode.DeepEquals(expectedAttrs, JsonNode.Parse(restored.Body.Blocks[0].Attrs!.Value.GetRawText())));
        Assert.Equal(defaults.Attrs?.GetRawText(), restored.Body.Blocks[1].Attrs?.GetRawText());
        Assert.All(restored.Body.Blocks, static leaf => { Assert.Equal("core/post-content", leaf.Type); Assert.Empty(leaf.Children); Assert.Null(leaf.GetString("text")); Assert.Null(leaf.GetString("linkTarget")); });
    }

    /// <summary>独立作者名称只公开动态配置，完整外观和未知原生字段不依赖私有备份。</summary>
    private static async Task VerifyAuthorNameTransferAsync(IServiceProvider services, long authorId, long fallbackAuthorId)
    {
        var converter = new HtmlBlockConverter();
        var attrs = JsonNode.Parse("""
            {"isLink":true,"linkTarget":"_blank","textAlign":"right","anchor":"author-name-anchor","className":"author-name-extra","fontFamily":"serif","fontSize":"large","textColor":"primary","backgroundColor":"secondary","gradient":"sunset","metadata":{"name":"独立作者名称","future":{"keep":7},"bindings":{"futureSlot":{"source":"vendor/name","args":{"key":"opaque"}}}},"future":{"keep":8},"style":{"typography":{"fontSize":"23px","lineHeight":"1.7","fontWeight":"650","fontStyle":"italic","letterSpacing":"2px","textDecoration":"underline","textTransform":"uppercase"},"color":{"text":"#123456","background":"#abcdef","gradient":"linear-gradient(30deg,#112233,#aabbcc)"},"elements":{"link":{"color":{"text":"#aabbcc"}}},"spacing":{"padding":{"top":"11px","right":"12px","bottom":"13px","left":"14px"},"margin":{"top":"1px","right":"2px","bottom":"3px","left":"4px"}},"border":{"width":"2px","style":"solid","color":"#123456","radius":"9px","left":{"width":"3px","color":"#abcdef","style":"dashed"}},"future":{"keep":9}}}
            """)!.AsObject();
        var block = Assert.Single(converter.Convert("<!-- wp:post-author-name " + attrs.ToJsonString() + " /-->").Blocks);
        Assert.Equal("core/post-author-name", block.Type);
        var defaults = Assert.Single(converter.Convert("<!-- wp:post-author-name /-->").Blocks);
        Assert.Equal("_self", defaults.GetString("linkTarget"));
        var store = services.GetRequiredService<IContentStore>();
        var pageResult = await store.SaveAsync(new ContentDraft("page") { Title = "独立作者名称公开出口", Slug = "author-name-export", Status = ContentStatus.Published, AuthorId = authorId, Body = new BlockTree { Blocks = [block, defaults] } }, Ct);
        Assert.False(pageResult.Vetoed, string.Join("；", pageResult.Messages));
        var page = pageResult.Content!;
        var directory = services.GetRequiredService<IUserDirectory>();
        var author = (await directory.GetAsync(authorId, Ct))!;
        var savedAuthor = await directory.SaveAsync(author.ToDraft() with { DisplayName = "动态姓名不得固化进公开正文9800011" }, cancellationToken: Ct);
        Assert.False(savedAuthor.Vetoed, string.Join("；", savedAuthor.Messages));
        author = savedAuthor.User!;
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "page" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == page.Slug);
        var markup = item.Element(content + "encoded")!.Value;
        var comments = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:post-author-name (.*?) /-->");
        Assert.Equal(2, comments.Count);
        Assert.Equal("", System.Text.RegularExpressions.Regex.Replace(markup, @"<!-- wp:post-author-name .*? /-->", "").Trim());
        Assert.DoesNotContain("netpressPost", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("np-post-author-name", markup, StringComparison.Ordinal);
        Assert.DoesNotContain(author.DisplayName, markup, StringComparison.Ordinal);
        var publicAttrs = JsonNode.Parse(comments[0].Groups[1].Value)!.AsObject();
        foreach (var pair in attrs)
            Assert.True(JsonNode.DeepEquals(pair.Value, publicAttrs[pair.Key]), "公开配置不一致：" + pair.Key);
        Assert.Equal("_self", JsonNode.Parse(comments[1].Groups[1].Value)!["linkTarget"]!.GetValue<string>());

        // 删去私有正文备份，在同站以新来源身份走真实 WXR 导入器。
        exported.Descendants("item").Where(entry => entry != item).Remove();
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "9800011";
        item.Element(wp + "post_name")!.Value = "author-name-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = fallbackAuthorId }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await store.FindAsync("page", "author-name-public", Ct))!;
        Assert.Equal(2, restored.Body.Blocks.Count);
        Assert.Equal("core/post-author-name", restored.Body.Blocks[0].Type);
        Assert.Equal("_blank", restored.Body.Blocks[0].GetString("linkTarget"));
        Assert.Equal("_self", restored.Body.Blocks[1].GetString("linkTarget"));
        Assert.Equal(block.Attrs!.Value.GetRawText(), restored.Body.Blocks[0].Attrs!.Value.GetRawText());
        Assert.Equal("author-name-anchor", restored.Body.Blocks[0].GetString("anchor"));
        Assert.Null(restored.Body.Blocks[0].GetString("text"));
        Assert.Null(restored.Body.Blocks[0].GetString("name"));
    }

    /// <summary>沿用本站作者验证三类动态叶子的公开样式、原生默认和旧配置快照失效。</summary>
    private static async Task VerifyPostLeafTransferAsync(IServiceProvider services, long authorId, long fallbackAuthorId)
    {
        var converter = new HtmlBlockConverter();
        var store = services.GetRequiredService<IContentStore>();
        var common = JsonNode.Parse("""
            {"textAlign":"right","className":"leaf-extra","textColor":"primary","fontSize":"large","metadata":{"name":"动态文章叶子","future":{"keep":7},"bindings":{"futureSlot":{"source":"vendor/leaf","args":{"key":"opaque"}}}},"future":{"keep":8},"style":{"typography":{"fontSize":"23px","lineHeight":"1.7"},"color":{"background":"#abcdef"},"spacing":{"padding":{"top":"11px"},"margin":{"bottom":"13px"}},"border":{"width":"2px","style":"solid","color":"#123456","radius":"9px"},"future":{"keep":9}}}
            """)!.AsObject();
        var nativeBlocks = new List<Block>();
        foreach (var name in new[] { "post-title", "post-excerpt", "post-author" })
        {
            var attrs = common.DeepClone().AsObject();
            if (name == "post-title")
            {
                attrs["level"] = 0;
                attrs["isLink"] = true;
                attrs["linkTarget"] = "_blank";
                attrs["rel"] = "author & friend";
                attrs["align"] = "wide";
                attrs["levelOptions"] = new JsonArray(0, 2, 4);
                attrs["placeholder"] = "动态标题占位";
            }
            else if (name == "post-excerpt")
            {
                attrs["excerptLength"] = 0;
                attrs["moreText"] = "<em>继续阅读</em>";
                attrs["showMoreOnNewLine"] = false;
            }
            else
            {
                attrs["showAvatar"] = true;
                attrs["showBio"] = true;
                attrs["avatarSize"] = 72;
                attrs["byline"] = "<strong>撰稿</strong>";
                attrs["isLink"] = true;
                attrs["linkTarget"] = "_blank";
                attrs["style"]!["color"]!["duotone"] = new JsonArray("#123456", "#abcdef");
            }
            nativeBlocks.Add(Assert.Single(converter.Convert("<!-- wp:" + name + " " + attrs.ToJsonString() + " /-->").Blocks));
        }
        var legacyExcerpt = new Block { Type = "core/post-excerpt", Version = 1, Attrs = JsonSerializer.SerializeToElement(new { length = 7, moreText = "旧更多" }) };
        var legacyAuthor = new Block { Type = "core/post-author", Version = 1, Attrs = JsonSerializer.SerializeToElement(new { prefix = "旧署名：" }) };
        var pageResult = await store.SaveAsync(new ContentDraft("page") { Title = "动态叶子公开出口", Slug = "post-leaf-export", Status = ContentStatus.Published, AuthorId = authorId, Body = new BlockTree { Blocks = [.. nativeBlocks, legacyExcerpt, legacyAuthor] } }, Ct);
        Assert.False(pageResult.Vetoed, string.Join("；", pageResult.Messages));
        var page = pageResult.Content!;
        var registry = services.GetRequiredService<IBlockRegistry>();
        var migratedExcerpt = BlockSchema.Migrate(registry.Find("core/post-excerpt")!, page.Body.Blocks[3]);
        var migratedAuthor = BlockSchema.Migrate(registry.Find("core/post-author")!, page.Body.Blocks[4]);
        Assert.Equal(2, migratedExcerpt.Version);
        Assert.Equal(JsonValueKind.Null, migratedExcerpt.Attrs!.Value.GetProperty("excerptLength").ValueKind);
        Assert.Equal(2, migratedAuthor.Version);
        Assert.False(migratedAuthor.Attrs!.Value.GetProperty("showAvatar").GetBoolean());
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "page" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == page.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup))
            Assert.Empty(document.Body!.Children);
        Assert.DoesNotContain("<!-- /wp:", markup, StringComparison.Ordinal);
        var comments = System.Text.RegularExpressions.Regex.Matches(markup, @"<!-- wp:(?<name>post-title|post-excerpt|post-author) (?<attrs>\{.*?\}) /-->")
            .Select(static match => (Name: match.Groups["name"].Value, Attrs: JsonNode.Parse(match.Groups["attrs"].Value)!.AsObject())).ToArray();
        Assert.Equal(5, comments.Length);
        for (var index = 0; index < 3; index++)
        {
            var attrs = comments[index].Attrs;
            Assert.Equal("right", attrs["textAlign"]!.GetValue<string>());
            Assert.Equal("动态文章叶子", attrs["metadata"]!["name"]!.GetValue<string>());
            Assert.Equal(7, attrs["metadata"]!["future"]!["keep"]!.GetValue<int>());
            Assert.Equal("vendor/leaf", attrs["metadata"]!["bindings"]!["futureSlot"]!["source"]!.GetValue<string>());
            Assert.Equal(8, attrs["future"]!["keep"]!.GetValue<int>());
            Assert.Equal(9, attrs["style"]!["future"]!["keep"]!.GetValue<int>());
            Assert.Equal("23px", attrs["style"]!["typography"]!["fontSize"]!.GetValue<string>());
            Assert.Equal("#abcdef", attrs["style"]!["color"]!["background"]!.GetValue<string>());
            Assert.Equal("11px", attrs["style"]!["spacing"]!["padding"]!["top"]!.GetValue<string>());
            Assert.Equal("13px", attrs["style"]!["spacing"]!["margin"]!["bottom"]!.GetValue<string>());
            Assert.Equal("2px", attrs["style"]!["border"]!["width"]!.GetValue<string>());
            Assert.Equal("9px", attrs["style"]!["border"]!["radius"]!.GetValue<string>());
        }
        Assert.Equal("wide", comments[0].Attrs["align"]!.GetValue<string>());
        Assert.Equal(0, comments[0].Attrs["level"]!.GetValue<int>());
        Assert.Equal("author & friend", comments[0].Attrs["rel"]!.GetValue<string>());
        Assert.Equal("_blank", comments[0].Attrs["linkTarget"]!.GetValue<string>());
        Assert.Equal(new[] { 0, 2, 4 }, comments[0].Attrs["levelOptions"]!.AsArray().Select(static value => value!.GetValue<int>()));
        Assert.Equal(0, comments[1].Attrs["excerptLength"]!.GetValue<int>());
        Assert.False(comments[1].Attrs["showMoreOnNewLine"]!.GetValue<bool>());
        Assert.Equal("<em>继续阅读</em>", comments[1].Attrs["moreText"]!.GetValue<string>());
        Assert.Equal(72, comments[2].Attrs["avatarSize"]!.GetValue<int>());
        Assert.True(comments[2].Attrs["showAvatar"]!.GetValue<bool>());
        Assert.True(comments[2].Attrs["showBio"]!.GetValue<bool>());
        Assert.Equal("<strong>撰稿</strong>", comments[2].Attrs["byline"]!.GetValue<string>());
        Assert.Equal("#123456", comments[2].Attrs["style"]!["color"]!["duotone"]![0]!.GetValue<string>());
        Assert.Equal(55, comments[3].Attrs["excerptLength"]!.GetValue<int>());
        Assert.NotNull(comments[3].Attrs["metadata"]!["netpressPost"]);
        Assert.Equal("旧署名：", comments[4].Attrs["byline"]!.GetValue<string>());
        Assert.False(comments[4].Attrs["showAvatar"]!.GetValue<bool>());

        // 仅公开内容导入；旧字符长度与前缀只有原生语义未改时才从桥接恢复。
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "9800001";
        item.Element(wp + "post_name")!.Value = "post-leaf-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = fallbackAuthorId }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await store.FindAsync("page", "post-leaf-public", Ct))!.Body.Blocks;
        Assert.Equal(5, restored.Count);
        Assert.Equal("wide", restored[0].GetString("align"));
        Assert.Equal("23px", restored[0].GetString("customFontSize"));
        Assert.Equal(0, restored[1].Attrs!.Value.GetProperty("excerptLength").GetInt32());
        Assert.Equal(72, restored[2].Attrs!.Value.GetProperty("avatarSize").GetInt32());
        Assert.Equal(7, restored[3].Attrs!.Value.GetProperty("length").GetInt32());
        Assert.Equal(JsonValueKind.Null, restored[3].Attrs!.Value.GetProperty("excerptLength").ValueKind);
        Assert.Equal("旧署名：", restored[4].GetString("prefix"));
        Assert.Null(restored[4].GetString("byline"));
        var changedExcerpt = comments[3].Attrs.DeepClone().AsObject();
        changedExcerpt["excerptLength"] = 3;
        Assert.Equal(3, Import("post-excerpt", changedExcerpt).Attrs!.Value.GetProperty("excerptLength").GetInt32());
        var changedAuthor = comments[4].Attrs.DeepClone().AsObject();
        changedAuthor["byline"] = "原生新署名";
        changedAuthor["showAvatar"] = true;
        var editedAuthor = Import("post-author", changedAuthor);
        Assert.Equal("原生新署名", editedAuthor.GetString("byline"));
        Assert.Null(editedAuthor.GetString("prefix"));
        Assert.True(editedAuthor.Attrs!.Value.GetProperty("showAvatar").GetBoolean());
        Assert.Equal(55, Import("post-excerpt", new JsonObject()).Attrs!.Value.GetProperty("excerptLength").GetInt32());
        var defaultAuthor = Import("post-author", new JsonObject());
        Assert.True(defaultAuthor.Attrs!.Value.GetProperty("showAvatar").GetBoolean());
        Assert.Equal(48, defaultAuthor.Attrs.Value.GetProperty("avatarSize").GetInt32());
        // 用户采用原生设置后又选回默认值，旧桥接不能在下一次公开出口中复活。
        changedExcerpt["excerptLength"] = 55;
        changedExcerpt["metadata"]!["vendor"] = new JsonObject { ["keep"] = true };
        var adoptedPage = (await store.SaveAsync(new ContentDraft("page")
        {
            Title = "已采用原生摘要与署名",
            Slug = "post-leaf-adopted-native",
            Status = ContentStatus.Published,
            AuthorId = authorId,
            Body = new BlockTree { Blocks = [new Block { Type = "core/post-excerpt", Version = 2, Attrs = JsonSerializer.SerializeToElement(changedExcerpt) }, new Block { Type = "core/post-author", Version = 2, Attrs = JsonSerializer.SerializeToElement(changedAuthor) }] },
        }, Ct)).Content!;
        using var adoptedOutput = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(adoptedOutput, new WxrExportOptions { Content = "page" }, Ct);
        var adoptedExport = XDocument.Parse(Encoding.UTF8.GetString(adoptedOutput.ToArray()));
        var adoptedMarkup = adoptedExport.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == adoptedPage.Slug).Element(content + "encoded")!.Value;
        Assert.DoesNotContain("netpressPost", adoptedMarkup, StringComparison.Ordinal);
        var adoptedBlocks = converter.Convert(adoptedMarkup).Blocks;
        Assert.Equal(55, adoptedBlocks[0].Attrs!.Value.GetProperty("excerptLength").GetInt32());
        Assert.True(adoptedBlocks[0].Attrs!.Value.GetProperty("metadata").GetProperty("vendor").GetProperty("keep").GetBoolean());
        Assert.Equal("原生新署名", adoptedBlocks[1].GetString("byline"));
        Assert.Null(adoptedBlocks[1].GetString("prefix"));
        Block Import(string name, JsonObject attrs) => Assert.Single(converter.Convert("<!-- wp:" + name + " " + attrs.ToJsonString() + " /-->").Blocks);
    }

    [Fact]
    public async Task 术语列表保留实时层级去重计数下拉及公开WXR设置()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<ITermStore>();
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var definitionsResponse = await ApiClient.SendAsync(site, "GET", "/api/v1/blocks", user: users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, definitionsResponse.StatusCode);
        var definition = ApiClient.Json(definitionsResponse).GetProperty("items").EnumerateArray().Single(static item => item.GetProperty("name").GetString() == "core/categories");
        Assert.Equal(2, definition.GetProperty("variations").GetArrayLength());
        Assert.True(definition.GetProperty("variations").EnumerateArray().Single(static item => item.GetProperty("name").GetString() == "categories").GetProperty("isDefault").GetBoolean());
        var taxonomyResponse = await ApiClient.SendAsync(site, "GET", "/api/v1/taxonomies/", user: users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, taxonomyResponse.StatusCode);
        Assert.False(string.IsNullOrEmpty(ApiClient.Json(taxonomyResponse).EnumerateArray().Single(static item => item.GetProperty("name").GetString() == "category").GetProperty("itemLabel").GetString()));
        var noTags = new BlockTree { Blocks = [new Block { Type = "core/categories", Attrs = JsonSerializer.SerializeToElement(new { taxonomy = "tag", displayAsDropdown = true }) }] };
        var emptyDropdown = (await renderer.RenderAsync(noTags, cancellationToken: Ct)).Value;
        Assert.Contains("<label", emptyDropdown, StringComparison.Ordinal);
        Assert.DoesNotContain("<select", emptyDropdown, StringComparison.Ordinal);
        var parent = (await store.SaveAsync(new TermDraft("category") { Name = "父级", Slug = "terms-parent" }, Ct)).Term!;
        var child = (await store.SaveAsync(new TermDraft("category") { Name = "子级", Slug = "terms-child", ParentId = parent.Id }, Ct)).Term!;
        var grandchild = (await store.SaveAsync(new TermDraft("category") { Name = "孙级", Slug = "terms-grandchild", ParentId = child.Id }, Ct)).Term!;
        var empty = (await store.SaveAsync(new TermDraft("category") { Name = "空术语", Slug = "terms-empty", ParentId = parent.Id }, Ct)).Term!;
        var tag = (await store.SaveAsync(new TermDraft("tag") { Name = "公开标签", Slug = "terms-tag" }, Ct)).Term!;
        await Save("父子重复关联", ContentStatus.Published, [parent.Id, child.Id]);
        var second = await Save("子孙重复关联", ContentStatus.Published, [child.Id, grandchild.Id]);
        await Save("草稿不统计", ContentStatus.Draft, [grandchild.Id]);
        var counts = await store.PublishedCountsAsync("category", includeDescendants: true, Ct);
        Assert.Equal(2, counts[parent.Id]);
        Assert.Equal(2, counts[child.Id]);
        Assert.Equal(1, counts[grandchild.Id]);
        Assert.Equal(0, counts[empty.Id]);
        Assert.Equal(1, (await store.PublishedCountsAsync("category", cancellationToken: Ct))[parent.Id]);
        var converter = new HtmlBlockConverter();
        var tree = converter.Convert("<!-- wp:categories {\"showHierarchy\":true,\"showPostCounts\":true,\"anchor\":\"live-terms\",\"metadata\":{\"name\":\"实时术语\"},\"style\":{\"spacing\":{\"margin\":{\"left\":\"4px\"}}}} /-->" +
            "<!-- wp:categories {\"taxonomy\":\"post_tag\",\"displayAsDropdown\":true,\"showLabel\":false,\"label\":\"选择<strong>公开</strong>标签\"} /-->");
        Assert.Equal(2, tree.Blocks.Count);
        Assert.All(tree.Blocks, static block => Assert.Equal("core/categories", block.Type));
        Assert.Equal("tag", tree.Blocks[1].GetString("taxonomy"));
        var owner = (await contents.SaveAsync(new ContentDraft("post") { Title = "实时列表", Slug = "live-terms-list", AuthorId = author, Status = ContentStatus.Published, Body = tree }, Ct)).Content!;
        var result = await renderer.RenderDocumentAsync(owner.Body, cancellationToken: Ct);
        using (var document = Parse(result.Html.Value))
        {
            var root = document.QuerySelector("#live-terms")!;
            Assert.Contains("margin-left:4px", root.GetAttribute("style"), StringComparison.Ordinal);
            var parentItem = root.QuerySelector(".cat-item-" + parent.Id.ToString(CultureInfo.InvariantCulture))!;
            Assert.Contains("父级 (2)", parentItem.TextContent, StringComparison.Ordinal);
            Assert.NotNull(parentItem.QuerySelector(".children .cat-item-" + grandchild.Id.ToString(CultureInfo.InvariantCulture)));
            Assert.DoesNotContain("空术语", root.TextContent, StringComparison.Ordinal);
            Assert.Equal(router.TermArchiveFor("category", child.Slug), root.QuerySelector(".cat-item-" + child.Id.ToString(CultureInfo.InvariantCulture) + " > a")!.GetAttribute("href"));
            var label = document.QuerySelector("label")!;
            Assert.Contains("screen-reader-text", label.ClassName, StringComparison.Ordinal);
            Assert.Equal("公开", label.QuerySelector("strong")!.TextContent);
            var select = document.QuerySelector("select")!;
            Assert.Equal(select.Id, label.GetAttribute("for"));
            Assert.Equal(router.TermArchiveFor("tag", tag.Slug), select.QuerySelectorAll("option")[1].GetAttribute("value"));
        }
        Assert.Contains(NetPress.Caching.CacheTags.Terms, result.CacheTags);
        Assert.Contains(NetPress.Caching.CacheTags.Contents, result.CacheTags);
        var topOnly = new BlockTree { Blocks = [new Block { Type = "core/categories", Attrs = JsonSerializer.SerializeToElement(new { showOnlyTopLevel = true, showEmpty = true, showHierarchy = true }) }] };
        using (var document = Parse((await renderer.RenderAsync(topOnly, cancellationToken: Ct)).Value))
        {
            Assert.NotNull(document.QuerySelector(".cat-item-" + parent.Id.ToString(CultureInfo.InvariantCulture)));
            Assert.Null(document.QuerySelector(".cat-item-" + child.Id.ToString(CultureInfo.InvariantCulture)));
        }
        var markupBefore = owner.Body.ToJson();
        var visitor = (await site.SendAsync("/live-terms-list", Ct)).Body;
        Assert.Contains("np-categories-select", visitor, StringComparison.Ordinal);
        Assert.Contains("npCategoriesReady", visitor, StringComparison.Ordinal);
        Assert.Equal(markupBefore, (await contents.GetAsync(owner.Id, Ct))!.Body.ToJson());
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == owner.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(2, markup.Split("<!-- wp:categories", StringSplitOptions.None).Length - 1);
        Assert.Contains("post_tag", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<ul", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<select", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("terms-child", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "live-terms-list-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "live-terms-list-public", Ct))!;
        Assert.Equal(2, restored.Body.Blocks.Count);
        Assert.True(restored.Body.Blocks[0].GetBoolean("showHierarchy"));
        Assert.Equal("4px", restored.Body.Blocks[0].GetString("customMarginLeft"));
        Assert.Equal("实时术语", restored.Body.Blocks[0].Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        Assert.Equal("tag", restored.Body.Blocks[1].GetString("taxonomy"));
        Assert.Equal("选择<strong>公开</strong>标签", restored.Body.Blocks[1].GetString("label"));
        Assert.False(restored.Body.Blocks[1].GetBoolean("showLabel", true));
        await contents.SaveAsync(second.ToDraft() with { Status = ContentStatus.Draft }, Ct);
        Assert.Equal(1, (await store.PublishedCountsAsync("category", includeDescendants: true, Ct))[parent.Id]);

        async Task<Content> Save(string title, string status, IReadOnlyList<long> categoryIds) =>
            (await contents.SaveAsync(new ContentDraft("post") { Title = title, Status = status, AuthorId = author, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = categoryIds, ["tag"] = [tag.Id] } }, Ct)).Content!;
        static AngleSharp.Dom.IDocument Parse(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
    }

    [Fact]
    public async Task 独立阅读更多从当前文章及查询项取链接并经公开WXR保留作者设置()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var converter = new HtmlBlockConverter();
        const string label = " 前<strong>继续</strong><br><em>阅读</em> ";
        var tree = converter.Convert("<!-- wp:read-more {\"content\":\" 前<strong>继续</strong><br><em>阅读</em> \",\"linkTarget\":\"_blank\",\"anchor\":\"read-link\",\"metadata\":{\"name\":\"独立链接\"},\"style\":{\"typography\":{\"fontSize\":\"21px\"},\"spacing\":{\"margin\":{\"top\":\"4px\"}}}} /-->");
        var link = Assert.Single(tree.Blocks);
        Assert.Equal("core/read-more", link.Type);
        Assert.Equal(label, link.GetString("content"));
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "当前 & 文章", Slug = "standalone-read-more", AuthorId = author, Status = ContentStatus.Published, Body = tree }, Ct)).Content!;
        Assert.Equal(label, saved.Body.Blocks[0].GetString("content"));
        var result = await renderer.RenderDocumentAsync(saved.Body, Options(saved), Ct);
        using (var document = Parse(result.Html.Value))
        {
            var anchor = document.QuerySelector("a.np-block-read-more")!;
            Assert.Equal("/standalone-read-more", anchor.GetAttribute("href"));
            Assert.Equal("_blank", anchor.GetAttribute("target"));
            Assert.Equal("read-link", anchor.Id);
            Assert.Equal("继续", anchor.QuerySelector("strong")!.TextContent);
            Assert.Equal("阅读", anchor.QuerySelector("em")!.TextContent);
            Assert.Contains(saved.Title, anchor.QuerySelector(".screen-reader-text")!.TextContent, StringComparison.Ordinal);
            Assert.Contains("font-size:21px", anchor.GetAttribute("style"), StringComparison.Ordinal);
        }
        Assert.Contains("content:" + saved.Id.ToString(CultureInfo.InvariantCulture), result.CacheTags);
        Assert.Equal("", (await renderer.RenderAsync(saved.Body, cancellationToken: Ct)).Value);
        var defaultTree = new BlockTree { Blocks = [new Block { Type = "core/read-more" }] };
        using (var document = Parse((await renderer.RenderAsync(defaultTree, Options(saved with { Title = "", Body = BlockTree.Empty, Excerpt = "" }), Ct)).Value))
        {
            var anchor = document.QuerySelector("a")!;
            Assert.StartsWith(NetPress.Localization.I18n.Source["ContentBoundary.ReadMore"].Value, anchor.TextContent, StringComparison.Ordinal);
            Assert.Contains(saved.Id.ToString(CultureInfo.InvariantCulture), anchor.QuerySelector("span")!.TextContent, StringComparison.Ordinal);
            Assert.Equal("_self", anchor.GetAttribute("target"));
        }
        var first = (await contents.SaveAsync(new ContentDraft("post") { Title = "ReadMoreLoop A", Slug = "read-more-loop-a", AuthorId = author, Status = ContentStatus.Published }, Ct)).Content!;
        var second = (await contents.SaveAsync(new ContentDraft("post") { Title = "ReadMoreLoop B", Slug = "read-more-loop-b", AuthorId = author, Status = ContentStatus.Published }, Ct)).Content!;
        var loop = new BlockTree { Blocks = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = "ReadMoreLoop", perPage = 2, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = defaultTree.Blocks }] }] };
        var loopResult = await renderer.RenderDocumentAsync(loop, Options(saved), Ct);
        using (var document = Parse(loopResult.Html.Value))
        {
            var links = document.QuerySelectorAll("a.np-block-read-more");
            Assert.Equal(2, links.Length);
            Assert.Equal(["/read-more-loop-a", "/read-more-loop-b"], links.Select(static element => element.GetAttribute("href")));
            Assert.Contains(first.Title, links[0].TextContent, StringComparison.Ordinal);
            Assert.Contains(second.Title, links[1].TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain(saved.Title, document.Body!.TextContent, StringComparison.Ordinal);
        }
        Assert.Contains("content:" + first.Id.ToString(CultureInfo.InvariantCulture), loopResult.CacheTags);
        Assert.Contains("content:" + second.Id.ToString(CultureInfo.InvariantCulture), loopResult.CacheTags);
        Assert.Contains("np-block-read-more", (await site.SendAsync("/standalone-read-more", Ct)).Body, StringComparison.Ordinal);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == saved.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:read-more", markup, StringComparison.Ordinal);
        Assert.Contains(" /-->", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("href", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("screen-reader-text", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("standalone-read-more", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "standalone-read-more-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "standalone-read-more-public", Ct))!;
        var restoredLink = Assert.Single(restored.Body.Blocks);
        Assert.Equal("core/read-more", restoredLink.Type);
        Assert.Equal(label, restoredLink.GetString("content"));
        Assert.Equal("_blank", restoredLink.GetString("linkTarget"));
        Assert.Equal("21px", restoredLink.GetString("customFontSize"));
        Assert.Equal("4px", restoredLink.GetString("customMarginTop"));
        Assert.Equal("独立链接", restoredLink.Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        using var restoredDocument = Parse((await renderer.RenderAsync(restored.Body, Options(restored), Ct)).Value);
        Assert.Equal("/standalone-read-more-public", restoredDocument.QuerySelector("a")!.GetAttribute("href"));

        static BlockRenderOptions Options(Content current) => new() { Context = PostData.ContextFor(current) };
        static AngleSharp.Dom.IDocument Parse(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
    }

    [Fact]
    public async Task 预格式与诗经公开WXR保留首行空白富文本及专用身份()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var converter = new HtmlBlockConverter();
        const string pre = "\n  首<strong>粗体</strong>\n\n\t前<code>内码</code>后 &amp; 声  ";
        const string verse = "\n\n  <em>诗行</em>\n\t<a href=\"/poem\">链接</a>  ";
        var tree = converter.Convert("<!-- wp:preformatted {\"anchor\":\"pre-anchor\",\"className\":\"custom-pre\",\"metadata\":{\"name\":\"空白预格式\"},\"style\":{\"typography\":{\"fontSize\":\"21px\"},\"spacing\":{\"margin\":{\"left\":\"4px\"}}}} --><pre class=\"wp-block-preformatted\">\n" + pre + "</pre><!-- /wp:preformatted -->" +
            "<!-- wp:verse {\"style\":{\"typography\":{\"textAlign\":\"right\"},\"dimensions\":{\"minHeight\":\"100px\"}}} --><pre class=\"wp-block-verse\">\n" + verse + "</pre><!-- /wp:verse -->");
        Assert.Equal(["core/preformatted", "core/verse"], tree.Blocks.Select(static block => block.Type));
        Assert.Equal(pre, tree.Blocks[0].GetString("content"));
        Assert.Equal(verse, tree.Blocks[1].GetString("content"));
        Assert.All(tree.Blocks, static block => Assert.Empty(block.Children));
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "空白正文", Slug = "preserved-pre", AuthorId = author, Status = ContentStatus.Published, Body = tree }, Ct)).Content!;
        Assert.Equal(pre, saved.Body.Blocks[0].GetString("content"));
        Assert.Equal(verse, saved.Body.Blocks[1].GetString("content"));
        var rendered = await services.GetRequiredService<IBlockRenderer>().RenderAsync(saved.Body, cancellationToken: Ct);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(rendered.Value))
        {
            var blocks = document.QuerySelectorAll("pre");
            Assert.Equal(2, blocks.Length);
            Assert.Equal("pre-anchor", blocks[0].Id);
            Assert.Contains("np-block-preformatted", blocks[0].ClassName, StringComparison.Ordinal);
            Assert.Equal("\n  首粗体\n\n\t前内码后 & 声  ", blocks[0].TextContent);
            Assert.NotNull(blocks[0].QuerySelector("strong"));
            Assert.Equal("内码", blocks[0].QuerySelector("code")!.TextContent);
            Assert.Contains("font-size:21px", blocks[0].GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal("\n\n  诗行\n\t链接  ", blocks[1].TextContent);
            Assert.Contains("np-block-verse", blocks[1].ClassName, StringComparison.Ordinal);
            Assert.Contains("has-text-align-right", blocks[1].ClassName, StringComparison.Ordinal);
            Assert.Contains("min-height:100px", blocks[1].GetAttribute("style"), StringComparison.Ordinal);
        }
        var before = saved.Body.ToJson();
        Assert.Contains("np-block-verse", (await site.SendAsync("/preserved-pre", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(before, (await contents.GetAsync(saved.Id, Ct))!.Body.ToJson());
        Assert.Contains("首", PostData.Excerpt(saved, 120, NetPress.Localization.I18n.Source), StringComparison.Ordinal);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:preformatted", markup, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:verse", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<!-- wp:code", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "preserved-pre-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "preserved-pre-public", Ct))!;
        Assert.Equal(saved.Body.Blocks.Select(static block => block.Type), restored.Body.Blocks.Select(static block => block.Type));
        Assert.Equal(pre, restored.Body.Blocks[0].GetString("content"));
        Assert.Equal(verse, restored.Body.Blocks[1].GetString("content"));
        Assert.Equal("4px", restored.Body.Blocks[0].GetString("customMarginLeft"));
        Assert.Equal("空白预格式", restored.Body.Blocks[0].Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        var classic = converter.Convert("<pre>前<code>内码</code>后<br>保留</pre><pre class=\"wp-block-verse\"><em>诗</em><br>尾</pre><pre><code>真正代码</code></pre>");
        Assert.Equal(["core/preformatted", "core/verse", "core/code"], classic.Blocks.Select(static block => block.Type));
        Assert.Equal("前<code>内码</code>后\n保留", classic.Blocks[0].GetString("content"));
        var noteIds = new[] { "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222" };
        static string NoteRef(string id) => $"<sup data-fn=\"{id}\" class=\"fn\"><a href=\"#{id}\" id=\"{id}-link\">9</a></sup>";
        var notes = new BlockTree
        {
            Blocks = [
            new Block { Type = "core/pullquote", Attrs = JsonSerializer.SerializeToElement(new { value = "正文" + NoteRef(noteIds[0]), citation = "出处" + NoteRef(noteIds[1]) }) },
            new Block { Type = "core/footnotes", Attrs = JsonSerializer.SerializeToElement(new { notes = noteIds.Select((id, index) => new { id, content = "注释" + index.ToString(CultureInfo.InvariantCulture) }) }) },
        ]
        };
        var withNotes = (await contents.SaveAsync(new ContentDraft("post") { Title = "新富文本脚注", AuthorId = author, Body = notes }, Ct)).Content!;
        Assert.Contains(">2</a>", withNotes.Body.Blocks[0].GetString("citation"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 引文经公开WXR保持专用外壳双富文本及作者外观()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var converter = new HtmlBlockConverter();
        const string native = """
            <!-- wp:pullquote {"align":"wide","anchor":"pull-anchor","className":"author-pull","metadata":{"name":"保留引文"},"style":{"typography":{"fontSize":"21px","lineHeight":"1.8","textAlign":"right"},"spacing":{"margin":{"left":"4px","right":"5px"}},"border":{"color":"#123456","width":"2px","style":"solid"}}} -->
            <figure class="wp-block-pullquote alignwide author-pull" id="pull-anchor"><blockquote><p>引文<strong>正文</strong><br>第二行<a href="https://legacy.example/source">来源</a></p><cite>出处<em>作者</em><br>下一行</cite></blockquote></figure>
            <!-- /wp:pullquote -->
            <!-- wp:pullquote --><figure class="wp-block-pullquote"><blockquote><p></p></blockquote></figure><!-- /wp:pullquote -->
            <!-- wp:quote --><blockquote class="wp-block-quote"><p>普通引用不变</p><cite>字面出处</cite></blockquote><!-- /wp:quote -->
            """;
        var tree = converter.Convert(native, new HtmlConvertOptions { RewriteUrl = url => url.Replace("legacy.example", "current.example", StringComparison.Ordinal) });
        Assert.Equal(["core/pullquote", "core/pullquote", "core/quote"], tree.Blocks.Select(static block => block.Type));
        Assert.All(tree.Blocks.Take(2), static block => Assert.Empty(block.Children));
        Assert.Contains("<strong>正文</strong><br>", tree.Blocks[0].GetString("value"), StringComparison.Ordinal);
        Assert.Contains("current.example", tree.Blocks[0].GetString("value"), StringComparison.Ordinal);
        Assert.Equal("出处<em>作者</em><br>下一行", tree.Blocks[0].GetString("citation"));
        Assert.Equal("保留引文", tree.Blocks[0].Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "专用引文", Slug = "pullquote-source", Status = ContentStatus.Published, AuthorId = author, Body = tree }, Ct)).Content!;
        Assert.Contains("引文", PostData.Excerpt(saved, 120, NetPress.Localization.I18n.Source), StringComparison.Ordinal);
        var rendered = await services.GetRequiredService<IBlockRenderer>().RenderAsync(saved.Body, cancellationToken: Ct);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(rendered.Value))
        {
            var figures = document.QuerySelectorAll("figure.np-block-pullquote");
            Assert.Equal(2, figures.Length);
            var figure = figures[0];
            Assert.Equal("pull-anchor", figure.Id);
            Assert.Contains("alignwide", figure.ClassName, StringComparison.Ordinal);
            Assert.Contains("has-text-align-right", figure.ClassName, StringComparison.Ordinal);
            Assert.Contains("font-size:21px", figure.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("margin-left:4px", figure.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("border-width:2px", figure.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Equal("引文正文第二行来源", figure.QuerySelector("blockquote > p")!.TextContent);
            Assert.Equal(2, figure.QuerySelectorAll("br").Length);
            Assert.NotNull(figure.QuerySelector("cite > em"));
            Assert.Null(figures[1].QuerySelector("cite"));
            Assert.NotNull(document.QuerySelector("blockquote.np-block-quote"));
        }
        var before = saved.Body.ToJson();
        Assert.Contains("np-block-pullquote", (await site.SendAsync("/pullquote-source", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(before, (await contents.GetAsync(saved.Id, Ct))!.Body.ToJson());
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(2, CountOf(markup, "<!-- wp:pullquote"));
        Assert.Contains("wp-block-pullquote", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block-pullquote", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "pullquote-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "pullquote-public", Ct))!;
        Assert.Equal(saved.Body.Blocks.Select(static block => block.Type), restored.Body.Blocks.Select(static block => block.Type));
        Assert.Equal(saved.Body.Blocks[0].GetString("value"), restored.Body.Blocks[0].GetString("value"));
        Assert.Equal(saved.Body.Blocks[0].GetString("citation"), restored.Body.Blocks[0].GetString("citation"));
        Assert.Equal("right", restored.Body.Blocks[0].GetString("textAlign"));
        Assert.Equal("4px", restored.Body.Blocks[0].GetString("customMarginLeft"));
        var classic = converter.Convert("<figure class=\"wp-block-pullquote\"><blockquote><p>经典<strong>正文</strong><img src=\"/inline.png\"></p><cite><em>出处</em></cite></blockquote></figure>");
        Assert.Equal("core/pullquote", classic.Blocks.Single().Type);
        Assert.Contains("<img", classic.Blocks[0].GetString("value"), StringComparison.Ordinal);
        Assert.Equal("<em>出处</em>", classic.Blocks[0].GetString("citation"));
    }

    [Fact]
    public async Task 更多和分页经公开WXR保留边界并驱动归档及完整正文()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var converter = new HtmlBlockConverter();
        const string native = """
            <!-- wp:paragraph --><p>首屏<strong>摘要</strong></p><!-- /wp:paragraph -->
            <!-- wp:more {"customText":"继续阅读 & 后文","noTeaser":true} --><!--more 继续阅读 & 后文--><!--noteaser--><!-- /wp:more -->
            <!-- wp:paragraph --><p>第一页正文</p><!-- /wp:paragraph -->
            <!-- wp:nextpage --><!--nextpage--><!-- /wp:nextpage -->
            <!-- wp:paragraph --><p>第二页独有正文</p><!-- /wp:paragraph -->
            """;
        var tree = converter.Convert(native);
        Assert.Equal(["core/paragraph", "core/more", "core/paragraph", "core/nextpage", "core/paragraph"], tree.Blocks.Select(static block => block.Type));
        Assert.Equal(2, BlockContentPagination.CountPages(tree));
        Assert.Equal("继续阅读 & 后文", tree.Blocks[1].GetString("customText"));
        Assert.True(tree.Blocks[1].GetBoolean("noTeaser"));
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "正文分页", Slug = "content-boundaries", Status = ContentStatus.Published, AuthorId = author, Body = tree }, Ct)).Content!;
        var before = saved.Body.ToJson();
        var first = await site.SendAsync("/content-boundaries", Ct);
        Assert.Equal(200, first.StatusCode);
        Assert.Contains("第一页正文", first.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("首屏<strong>摘要</strong>", first.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第二页独有正文", first.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"more-" + saved.Id.ToString(CultureInfo.InvariantCulture) + "\"", first.Body, StringComparison.Ordinal);
        Assert.Contains("?page=2", first.Body, StringComparison.Ordinal);
        var second = await site.SendAsync("/content-boundaries?page=2", Ct);
        Assert.Equal(200, second.StatusCode);
        Assert.Contains("第二页独有正文", second.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第一页正文", second.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("首屏<strong>摘要</strong>", second.Body, StringComparison.Ordinal);
        Assert.Contains("aria-current=\"page\"", second.Body, StringComparison.Ordinal);
        Assert.Equal(200, (await site.SendAsync("/content-boundaries/page/2", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/content-boundaries?page=3", Ct)).StatusCode);
        Assert.Equal(before, (await contents.GetAsync(saved.Id, Ct))!.Body.ToJson());

        // 同一文章在归档只显示摘要和自定义链接；显式摘要区块不受正文截断机制影响。
        var request = new RequestContext();
        request.SetMain(new RouteValues { Kind = RouteKind.FrontPage, Path = "/", Types = ["post"] }, new ContentPage([saved], 1, 10, 1));
        await using var archiveServices = new ServiceCollection().AddSingleton<IRequestContext>(request)
            .AddSingleton(services.GetRequiredService<IPermalinkRouter>()).BuildServiceProvider();
        var renderer = new CoreBlockRenderer(services.GetRequiredService<IBlockRegistry>(), archiveServices);
        var options = new BlockRenderOptions { HookAnchor = BlockHookAnchors.PostContent, Context = PostData.ContextFor(saved) };
        var archive = (await renderer.RenderAsync(saved.Body, options, Ct)).Value;
        Assert.Contains("首屏<strong>摘要</strong>", archive, StringComparison.Ordinal);
        Assert.Contains("继续阅读 &amp; 后文", archive, StringComparison.Ordinal);
        Assert.Contains("#more-" + saved.Id.ToString(CultureInfo.InvariantCulture), archive, StringComparison.Ordinal);
        Assert.DoesNotContain("第一页正文", archive, StringComparison.Ordinal);
        Assert.DoesNotContain("第二页独有正文", archive, StringComparison.Ordinal);
        var preview = (await renderer.RenderAsync(saved.Body, options with { Preview = true }, Ct)).Value;
        Assert.Contains("第一页正文", preview, StringComparison.Ordinal);
        Assert.Contains("第二页独有正文", preview, StringComparison.Ordinal);
        request.SetMain(new RouteValues { Kind = RouteKind.Singular, Path = "/content-boundaries", Types = ["post"], Page = 3 }, new ContentPage([saved], 1, 1, 1));
        Assert.True(request.Is404);
        Assert.False(request.IsSingular);
        Assert.Null(request.Content);
        Assert.Empty(request.Contents.Items);

        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!--more 继续阅读 & 后文-->", markup, StringComparison.Ordinal);
        Assert.Contains("<!--noteaser-->", markup, StringComparison.Ordinal);
        Assert.Contains("<!--nextpage-->", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "content-boundaries-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "content-boundaries-public", Ct))!;
        Assert.Equal(saved.Body.Blocks.Select(static block => block.Type), restored.Body.Blocks.Select(static block => block.Type));
        Assert.Equal("继续阅读 & 后文", restored.Body.Blocks[1].GetString("customText"));
        Assert.True(restored.Body.Blocks[1].GetBoolean("noTeaser"));
        Assert.Equal(2, BlockContentPagination.CountPages(restored.Body));
        var classic = converter.Convert("<p>经典摘要</p><!--more 经典更多--><!--noteaser--><p>后文</p><!--nextpage--><p>下一页</p>");
        Assert.Equal(tree.Blocks.Select(static block => block.Type), classic.Blocks.Select(static block => block.Type));
        Assert.True(classic.Blocks[1].GetBoolean("noTeaser"));
        var emptyPage = converter.Convert("<!--nextpage--><p>开头</p><!--nextpage--><!--nextpage--><p>结尾</p>");
        Assert.Equal(3, BlockContentPagination.CountPages(emptyPage));
        Assert.Empty(BlockContentPagination.GetPage(emptyPage, 2).Blocks);
        Assert.Equal("结尾", BlockContentPagination.GetPage(emptyPage, 99).Blocks.Single().GetString("text"));
    }

    [Fact]
    public async Task 媒体与文字经公开WXR保留图片视频左右正文及动态特色图()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var author = users.Admin.GetUserId()!.Value;
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var image = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "media-text.png",
            Content = new MemoryStream(ApiClient.Pixel),
            Alt = "当前特色图",
            AuthorId = author,
        }, Ct)).Item!;
        var converter = new HtmlBlockConverter();
        var tree = converter.Convert("""
            <!-- wp:media-text {"mediaId":12,"mediaType":"image","mediaWidth":35,"mediaSizeSlug":"full","style":{"typography":{"fontSize":"21px","fontWeight":"700"},"spacing":{"margin":{"left":"4px","right":"5px"}}}} -->
            <div class="wp-block-media-text is-stacked-on-mobile" style="grid-template-columns:35% auto"><figure class="wp-block-media-text__media"><img src="https://legacy.example/image.png" alt="保留图片" class="wp-image-12 size-full"/></figure><div class="wp-block-media-text__content"><!-- wp:paragraph --><p>左侧<strong>正文</strong></p><!-- /wp:paragraph --></div></div>
            <!-- /wp:media-text -->
            <!-- wp:media-text {"mediaId":12,"mediaType":"image","mediaPosition":"right","mediaWidth":40,"imageFill":true,"focalPoint":{"x":0.25,"y":0.8},"verticalAlignment":"bottom","linkDestination":"custom"} -->
            <div class="wp-block-media-text has-media-on-the-right is-stacked-on-mobile is-image-fill-element is-vertically-aligned-bottom" style="grid-template-columns:auto 40%"><div class="wp-block-media-text__content"><!-- wp:heading --><h2>右侧标题</h2><!-- /wp:heading --><!-- wp:paragraph --><p>右侧<em>正文</em></p><!-- /wp:paragraph --></div><figure class="wp-block-media-text__media"><a href="/target" target="_blank" rel="nofollow noopener"><img src="https://legacy.example/image.png" alt="右图" class="wp-image-12 size-full" style="object-position:25% 80%"/></a></figure></div>
            <!-- /wp:media-text -->
            <!-- wp:media-text {"mediaType":"video","isStackedOnMobile":false,"imageFill":true} -->
            <div class="wp-block-media-text is-image-fill-element"><figure class="wp-block-media-text__media"><video controls src="https://legacy.example/movie.mp4"></video></figure><div class="wp-block-media-text__content"><!-- wp:paragraph --><p>视频正文</p><!-- /wp:paragraph --></div></div>
            <!-- /wp:media-text -->
            <!-- wp:media-text {"mediaType":"image","useFeaturedImage":true} --><div class="wp-block-media-text is-stacked-on-mobile"><figure class="wp-block-media-text__media"></figure><div class="wp-block-media-text__content"><!-- wp:paragraph --><p>特色图正文</p><!-- /wp:paragraph --></div></div><!-- /wp:media-text -->
            """, new HtmlConvertOptions { MapMediaId = id => id == 12 ? image.Id : null, RewriteUrl = url => url == "https://legacy.example/image.png" ? image.Url : url });
        Assert.Equal(4, tree.Blocks.Count);
        Assert.All(tree.Blocks, block => Assert.Equal("core/media-text", block.Type));
        Assert.Equal(image.Id, tree.Blocks[0].GetInt32("mediaId"));
        Assert.Equal(image.Url, tree.Blocks[0].GetString("mediaUrl"));
        Assert.Equal("保留图片", tree.Blocks[0].GetString("mediaAlt"));
        Assert.Equal("左侧<strong>正文</strong>", Assert.Single(tree.Blocks[0].Children).GetString("text"));
        Assert.Equal("right", tree.Blocks[1].GetString("mediaPosition"));
        Assert.Equal(2, tree.Blocks[1].Children.Count);
        Assert.Equal("video", tree.Blocks[2].GetString("mediaType"));
        Assert.True(tree.Blocks[3].GetBoolean("useFeaturedImage"));
        Assert.Null(tree.Blocks[3].GetString("mediaUrl"));
        var contents = services.GetRequiredService<IContentStore>();
        var result = await contents.SaveAsync(new ContentDraft("post") { Title = "媒体文字", Slug = "media-text-source", AuthorId = author, FeaturedMediaId = image.Id, Body = tree }, Ct);
        Assert.False(result.Vetoed);
        var saved = result.Content!;
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var rendered = await renderer.RenderDocumentAsync(saved.Body, new BlockRenderOptions { Context = new Dictionary<string, object?> { ["contentId"] = saved.Id, ["contentType"] = "post" } }, Ct);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(rendered.Html.Value))
        {
            var blocks = document.QuerySelectorAll(".np-media-text");
            Assert.Equal(4, blocks.Length);
            Assert.Equal(image.Url, blocks[0].QuerySelector("figure img")!.GetAttribute("src"));
            Assert.Contains("font-size:21px", blocks[0].GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Equal("np-media-text__content", blocks[1].FirstElementChild!.ClassName);
            Assert.Contains("auto 40%", blocks[1].GetAttribute("style")!, StringComparison.Ordinal);
            Assert.Equal("object-position:25% 80%", blocks[1].QuerySelector("img")!.GetAttribute("style"));
            Assert.Equal("_blank", blocks[1].QuerySelector("figure a")!.GetAttribute("target"));
            Assert.NotNull(blocks[2].QuerySelector("video[controls]"));
            Assert.Contains("is-image-fill-element", blocks[2].ClassName, StringComparison.Ordinal);
            Assert.Equal("当前特色图", blocks[3].QuerySelector("img")!.GetAttribute("alt"));
            Assert.Equal(image.Url, blocks[3].QuerySelector("img")!.GetAttribute("src"));
        }
        Assert.Contains("media:" + image.Id.ToString(CultureInfo.InvariantCulture), rendered.CacheTags);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Equal(4, CountOf(markup, "<!-- wp:media-text"));
        Assert.DoesNotContain("np-media-text", markup, StringComparison.Ordinal);
        Assert.Contains("wp-block-media-text__media", markup, StringComparison.Ordinal);
        var again = converter.Convert(markup);
        for (var index = 0; index < saved.Body.Blocks.Count; index++)
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Body.Blocks[index].Attrs!.Value.GetRawText()), JsonNode.Parse(again.Blocks[index].Attrs!.Value.GetRawText())), $"媒体与文字 {index}: {again.ToJson()}");
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "media-text-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "media-text-public", Ct))!;
        Assert.Equal(4, restored.Body.Blocks.Count);
        Assert.Equal(image.Url, restored.Body.Blocks[0].GetString("mediaUrl"));
        Assert.Equal("右侧<em>正文</em>", restored.Body.Blocks[1].Children[1].GetString("text"));
        Assert.True(restored.Body.Blocks[3].GetBoolean("useFeaturedImage"));
    }

    [Fact]
    public async Task 站点标识经公开WXR保留动态声明并始终渲染当前站点()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        const string target = "frame\" onclick=\"alert(1)<!--x-->&";
        const string markup = """
            <!-- wp:site-title /-->
            <!-- wp:site-tagline /-->
            <!-- wp:site-title {"level":0,"isLink":false,"textAlign":"center","levelOptions":[0,2,4],"align":"wide","anchor":"identity-anchor","className":"author-identity","fontSize":"large","style":{"spacing":{"margin":{"top":"var:preset|spacing|30","bottom":"0"}},"elements":{"link":{"color":{"text":"var:preset|color|accent"}}}},"metadata":{"name":"页眉站点名","categories":["header"],"patternName":"theme/header"}} /-->
            <!-- wp:site-title {"level":4,"linkTarget":"frame\" onclick=\"alert(1)<!--x-->&"} /-->
            <!-- wp:site-tagline {"level":2,"textAlign":"right","anchor":"tagline-anchor"} --><h2 class="wp-block-site-tagline">原站副标题绝不可保存</h2><!-- /wp:site-tagline -->
            <!-- wp:site-title --><h3 class="wp-block-site-title has-text-align-left"><a href="https://source.invalid">原站标题绝不可保存</a></h3><!-- /wp:site-title -->
            <!-- wp:site-tagline --><!-- /wp:site-tagline -->
            <!-- wp:site-title {"level":2,"linkTarget":"_blank","style":{"typography":{"textAlign":"center"}}} /-->
            <!-- wp:site-tagline {"textAlign":"left","style":{"typography":{"textAlign":"right"}}} /-->
            <!-- wp:site-logo /-->
            <!-- wp:site-logo {"width":80,"isLink":false,"align":"center","className":"is-style-rounded brand","shouldSyncIcon":false,"logoId":987,"style":{"color":{"duotone":["#112233","#ffffff"]},"spacing":{"padding":{"top":"var:preset|spacing|50"}}}} /-->
            """;
        XDocument Native(string body) => XDocument.Parse($$"""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/" xmlns:content="http://purl.org/rss/1.0/modules/content/">
            <channel><title>源站设置绝不可导入</title><link>https://source.invalid</link><description>源站描述绝不可导入</description><wp:wxr_version>1.2</wp:wxr_version><item>
            <title>动态站点标识</title><wp:post_id>0</wp:post_id><wp:post_name>identity-native</wp:post_name><wp:post_type>post</wp:post_type><wp:status>draft</wp:status>
            <content:encoded><![CDATA[{{body}}]]></content:encoded></item></channel></rss>
            """);
        async Task<Content> Import(IServiceProvider provider, XDocument document, string slug)
        {
            var item = document.Descendants("item").Single();
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            var report = await provider.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions(), Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            return (await provider.GetRequiredService<IContentStore>().FindAsync("post", slug, Ct))!;
        }
        async Task SetIdentity(IServiceProvider provider, string name, string? description)
        {
            var db = provider.GetRequiredService<NetPressDbContext>();
            var row = await db.Sites.SingleAsync(Ct);
            row.Name = name;
            row.Description = description;
            await db.SaveChangesAsync(Ct);
            provider.GetRequiredService<SiteSnapshotProvider>().Refresh();
        }
        var imported = await Import(services, Native(markup), "identity-native");
        var blocks = imported.Body.Blocks;
        Assert.Equal(11, blocks.Count);
        Assert.Equal(0, blocks[2].GetInt32("level", -1));
        Assert.False(blocks[2].GetBoolean("isLink", true));
        Assert.Equal("center", blocks[2].GetString("textAlign"));
        Assert.Equal("wide", blocks[2].GetString("align"));
        Assert.Equal("30", blocks[2].GetString("marginTop"));
        Assert.Equal("0", blocks[2].GetString("customMarginBottom"));
        Assert.Equal(target, blocks[3].GetString("linkTarget"));
        Assert.Equal(3, blocks[5].GetInt32("level"));
        Assert.Equal("left", blocks[5].GetString("textAlign"));
        // 新版 WP 序列化结果和旧版顶层属性均可读取；并存时以新格式为准。
        Assert.Equal("center", blocks[7].GetString("textAlign"));
        Assert.Equal("right", blocks[8].GetString("textAlign"));
        Assert.All(blocks, static block => Assert.Null(block.GetString("text")));
        await SetIdentity(services, "本站标题 <&\"", "本站副标题 <&\"");
        var renderer = services.GetRequiredService<IBlockRenderer>();
        async Task<AngleSharp.Dom.IDocument> Render(Block block) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await renderer.RenderBlockAsync(block, null, Ct)).Html.Value);
        using (var title = await Render(blocks[0]))
            Assert.Equal("本站标题 <&\"", title.QuerySelector("h1 > a")!.TextContent);
        using (var tagline = await Render(blocks[1]))
            Assert.Equal("本站副标题 <&\"", tagline.QuerySelector("p")!.TextContent);
        using (var plain = await Render(blocks[2]))
        {
            Assert.Null(plain.QuerySelector("a"));
            Assert.Equal("identity-anchor", plain.QuerySelector("p")!.Id);
        }
        using (var escaped = await Render(blocks[3]))
        {
            var link = escaped.QuerySelector("h4 > a")!;
            Assert.Equal(target, link.GetAttribute("target"));
            Assert.False(link.HasAttribute("onclick"));
            Assert.Null(escaped.QuerySelector("script"));
        }
        using (var alignedTitle = await Render(blocks[7]))
            Assert.Contains("has-text-align-center", alignedTitle.QuerySelector("h2")!.ClassList);
        using (var alignedTagline = await Render(blocks[8]))
            Assert.Contains("has-text-align-right", alignedTagline.QuerySelector("p")!.ClassList);
        await SetIdentity(services, "本地标题已更新", "本地副标题已更新");
        using (var changed = await Render(blocks[0]))
            Assert.Equal("本地标题已更新", changed.QuerySelector("a")!.TextContent);
        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var exportedItem = exported.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "identity-native");
        exported.Root!.Element("channel")!.Elements("item").Where(entry => entry != exportedItem).Remove();
        exportedItem.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        var saved = exportedItem.Element(content + "encoded")!.Value;
        Assert.StartsWith("<!-- wp:site-title /-->\n\n<!-- wp:site-tagline /-->", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("本站", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("原站", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("本地标题", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("<h", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--x-->", saved, StringComparison.Ordinal);
        // 检查实际公开正文，而非本站备份；新版对齐写入 style.typography，顶层只保留区块宽度。
        var savedIdentity = System.Text.RegularExpressions.Regex.Matches(saved, @"<!-- wp:site-(?:title|tagline)(?: (\{.*?\}))? /-->")
            .Select(static match => match.Groups[1].Success ? JsonNode.Parse(match.Groups[1].Value)!.AsObject() : new JsonObject()).ToArray();
        Assert.Equal(9, savedIdentity.Length);
        Assert.Contains("<!-- wp:site-logo /-->", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("logoId", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", saved, StringComparison.Ordinal);
        Assert.All(savedIdentity, static attrs => Assert.Null(attrs["textAlign"]));
        Assert.Equal("wide", savedIdentity[2]["align"]!.GetValue<string>());
        Assert.Equal("center", savedIdentity[2]["style"]!["typography"]!["textAlign"]!.GetValue<string>());
        Assert.Equal("center", savedIdentity[7]["style"]!["typography"]!["textAlign"]!.GetValue<string>());
        Assert.Equal("right", savedIdentity[8]["style"]!["typography"]!["textAlign"]!.GetValue<string>());
        var roundtrip = await Import(services, new XDocument(exported), "identity-roundtrip");
        Assert.Equal(blocks.Select(static block => block.Type), roundtrip.Body.Blocks.Select(static block => block.Type));
        var logo = roundtrip.Body.Blocks[10];
        Assert.Equal(80, logo.GetInt32("width"));
        Assert.False(logo.GetBoolean("isLink", true));
        Assert.False(logo.GetBoolean("shouldSyncIcon", true));
        Assert.Equal("center", logo.GetString("align"));
        Assert.Equal("rounded", logo.GetString("style"));
        Assert.Equal("brand", logo.GetString("className"));
        Assert.Equal("50", logo.GetString("paddingTop"));
        Assert.Equal("#112233", logo.Attrs!.Value.GetProperty("duotone")[0].GetString());
        var attrs = JsonNode.Parse(roundtrip.Body.Blocks[2].Attrs!.Value.GetRawText())!;
        Assert.Equal("页眉站点名", attrs["metadata"]!["name"]!.GetValue<string>());
        Assert.Equal("theme/header", attrs["metadata"]!["patternName"]!.GetValue<string>());
        Assert.Equal("var:preset|color|accent", attrs["elements"]!["link"]!["color"]!["text"]!.GetValue<string>());
        Assert.Equal(new[] { 0, 2, 4 }, attrs["levelOptions"]!.AsArray().Select(static value => value!.GetValue<int>()));
        Assert.Equal(target, roundtrip.Body.Blocks[3].GetString("linkTarget"));
        Assert.Equal("center", roundtrip.Body.Blocks[2].GetString("textAlign"));
        Assert.Equal("right", roundtrip.Body.Blocks[4].GetString("textAlign"));
        Assert.Equal("center", roundtrip.Body.Blocks[7].GetString("textAlign"));
        Assert.Equal("right", roundtrip.Body.Blocks[8].GetString("textAlign"));
        await using var targetFactory = new SiteFactory();
        await using var destination = await targetFactory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var destinationScope = destination.CreateScope();
        var targetServices = destinationScope.ServiceProvider;
        await SetIdentity(targetServices, "另一站标题", "另一站副标题");
        var crossSite = await Import(targetServices, exported, "identity-destination");
        Assert.Equal("另一站标题", targetServices.GetRequiredService<ISiteInfo>().Current.Name);
        Assert.Equal("另一站副标题", targetServices.GetRequiredService<ISiteInfo>().Current.Description);
        var html = (await targetServices.GetRequiredService<IBlockRenderer>().RenderAsync(crossSite.Body, null, Ct)).Value;
        Assert.Contains("另一站标题", html, StringComparison.Ordinal);
        Assert.Contains("另一站副标题", html, StringComparison.Ordinal);
        Assert.DoesNotContain("本地标题", html, StringComparison.Ordinal);
        await SetIdentity(targetServices, "", "");
        Assert.Equal("", (await targetServices.GetRequiredService<IBlockRenderer>().RenderAsync(crossSite.Body, null, Ct)).Value);
    }

    [Fact]
    public async Task WordPress绑定经公开正文映射并惰性保留声明且解绑恢复原文()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(NavigationFieldsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        // 原始 WP 文件没有本站区块备份；绑定、普通值和网格样式必须通过公开正文独立恢复。
        const string markup = """
            <!-- wp:paragraph {"style":{"layout":{"columnSpan":2,"rowStart":3}},"metadata":{"bindings":{"content":{"source":"core/post-meta","args":{"key":"headline","custom":{"userId":17,"values":["原文",true,2]}}}}}} -->
            <p>段落 <strong>原文</strong></p><!-- /wp:paragraph -->
            <!-- wp:heading {"level":3,"metadata":{"bindings":{"content":{"source":"core/post-meta","args":{"key":"heading"}},"level":{"source":"core/post-meta","args":{"key":"unsupported-level"}}}}} -->
            <h3 class="wp-block-heading">标题原文</h3><!-- /wp:heading -->
            <!-- wp:image {"metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"image-url"}},"alt":{"source":"core/post-meta","args":{"key":"image-alt"}},"caption":{"source":"core/post-meta","args":{"key":"image-caption"}},"id":{"source":"core/post-meta","args":{"key":"image-id"}},"title":{"source":"core/post-meta","args":{"key":"image-title"}},"href":{"source":"vendor/custom-user-source","args":{"userId":17,"custom":{"key":"_private","items":[1,null]}}}}}} -->
            <figure class="wp-block-image"><img src="https://example.invalid/original.png" alt="替代原文" title="原标题 &quot;&lt;&amp;" width="41" height="43"/><figcaption class="wp-element-caption">图注 <em>原文</em></figcaption></figure><!-- /wp:image -->
            <!-- wp:buttons --><div class="wp-block-buttons">
            <!-- wp:button {"metadata":{"bindings":{"text":{"source":"core/post-meta","args":{"key":"button-text"}},"url":{"source":"core/post-meta","args":{"key":"button-url"}},"linkTarget":{"source":"core/post-meta","args":{"key":"button-target"}},"rel":{"source":"core/post-meta","args":{"key":"button-rel"}},"width":{"source":"missing/unregistered-source","args":{"key":"relation","nested":{"userId":17}}}}}} -->
            <div class="wp-block-button"><a class="wp-block-button__link wp-element-button" href="https://example.invalid/original" target="named-frame" rel="opener external &quot;&lt;&amp;">按钮原文</a></div><!-- /wp:button -->
            </div><!-- /wp:buttons -->
            <!-- wp:paragraph {"metadata":{"bindings":{"content":{"source":"core/post-meta","args":{"key":"empty"}}}}} --><p></p><!-- /wp:paragraph -->
            <!-- wp:paragraph {"metadata":{"bindings":{"content":{"source":"vendor/custom-user-source","args":{"key":"custom","nested":{"source":"core/post-meta","userId":17}}}}}} --><p>未知源原文</p><!-- /wp:paragraph -->
            <!-- wp:paragraph {"metadata":{"bindings":{"content":{"source":"core/post-meta","args":{"key":"_secret","nested":{"key":"public"}}}}}} --><p>私有字段原文</p><!-- /wp:paragraph -->
            <!-- wp:image {"metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"empty-image-url"}},"alt":{"source":"core/post-meta","args":{"key":"empty-image-alt"}},"title":{"source":"core/post-meta","args":{"key":"empty-image-title"}}}}} --><figure class="wp-block-image"><img alt="" title=""/></figure><!-- /wp:image -->
            <!-- wp:buttons --><div class="wp-block-buttons"><!-- wp:button {"metadata":{"bindings":{"text":{"source":"core/post-meta","args":{"key":"empty-button-text"}},"url":{"source":"core/post-meta","args":{"key":"empty-button-url"}},"rel":{"source":"missing/unregistered-source","args":{"key":"opaque-rel"}}}}} --><div class="wp-block-button"><a class="wp-block-button__link wp-element-button"></a></div><!-- /wp:button --></div><!-- /wp:buttons -->
            <!-- wp:list --><ul class="wp-block-list">
            <!-- wp:list-item {"metadata":{"bindings":{"content":{"source":"core/post-meta","args":{"key":"list-parent","nested":{"userId":17}}}}}} -->
            <li>作者 <em>原文</em><!-- wp:list --><ul class="wp-block-list">
            <!-- wp:list-item {"metadata":{"bindings":{"content":{"source":"np-reference/picker","args":{"key":"sample"}}}}} --><li>内层 <strong>子项</strong></li><!-- /wp:list-item -->
            </ul><!-- /wp:list --></li><!-- /wp:list-item -->
            <!-- wp:list-item --><li>邻项 <em>原文</em></li><!-- /wp:list-item -->
            </ul><!-- /wp:list -->
            <!-- wp:post-date /-->
            <!-- wp:post-date {"datetime":"2024-03-11T12:13:14+08:00","format":"Y-n-j H:i:s","isLink":true,"className":"date-author","anchor":"date-anchor"} /-->
            <!-- wp:post-date {"datetime":"","format":"Y-n-j H:i:s"} /-->
            <!-- wp:post-date {"format":"Y-n-j H:i:s","isLink":true,"metadata":{"bindings":{"datetime":{"source":"core/post-data","args":{"field":"date"}}}}} /-->
            <!-- wp:post-date {"format":"Y-n-j H:i:s","isLink":true,"className":"wp-block-post-date__modified-date","metadata":{"bindings":{"datetime":{"source":"core/post-data","args":{"field":"modified"}}}}} /-->
            <!-- wp:post-date {"datetime":"2023-11-12T01:02:03","format":"Y-n-j H:i:s","className":"date-unknown","metadata":{"bindings":{"datetime":{"source":"vendor/custom-date","args":{"value":"","nested":{"userId":17}}}}}} /-->
            <!-- wp:post-date {"displayType":"modified","isLink":true} /-->
            """;
        var document = XDocument.Parse($$"""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/" xmlns:content="http://purl.org/rss/1.0/modules/content/">
            <channel><title>绑定站点</title><link>https://example.invalid</link><wp:wxr_version>1.2</wp:wxr_version><item>
            <title>绑定公开往返</title><wp:post_id>0</wp:post_id><wp:post_name>binding-native</wp:post_name><wp:post_type>post</wp:post_type><wp:status>draft</wp:status>
            <content:encoded><![CDATA[{{markup}}]]></content:encoded></item></channel></rss>
            """);
        async Task<Content> Import(XDocument input, string slug)
        {
            var item = input.Descendants("item").Single();
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            return (await contents.FindAsync("post", slug, Ct))!;
        }
        async Task<(XDocument Document, string Html)> Export(string slug)
        {
            using var buffer = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            var output = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            var item = output.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == slug);
            output.Root!.Element("channel")!.Elements("item").Where(entry => entry != item).Remove();
            // 去掉所有本站私有备份，确保下一次导入只能解析 WP 注释和保存 HTML。
            item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            return (output, item.Element(content + "encoded")!.Value);
        }
        static void Binding(Block block, string name, string key)
        {
            Assert.NotNull(block.Bindings);
            Assert.Equal(BlockBindingSources.Field, block.Bindings[name].Source);
            Assert.Equal(key, block.Bindings[name].Arg("key"));
        }
        static JsonNode? Opaque(Block block) => JsonNode.Parse(block.Attrs!.Value.GetRawText())!["wpBindingDeclarations"];
        var imported = await Import(document, "binding-native");
        Assert.Equal(17, imported.Body.Blocks.Count);
        var blocks = imported.Body.Blocks;
        // 日期为动态自闭合块；PHP 格式单独存放，不能混入旧的 .NET format 属性。
        var dates = blocks.Skip(10).ToArray();
        Assert.All(dates, static block => Assert.Equal("core/post-date", block.Type));
        Assert.Null(dates[0].GetString("datetime"));
        Assert.Null(dates[0].Bindings);
        Assert.Equal("2024-03-11T12:13:14+08:00", dates[1].GetString("datetime"));
        Assert.Equal("Y-n-j H:i:s", dates[1].GetString("wpDateFormat"));
        Assert.Null(dates[1].GetString("format"));
        Assert.True(dates[1].GetBoolean("isLink"));
        Assert.Equal("date-author", dates[1].GetString("className"));
        Assert.Equal("date-anchor", dates[1].GetString("anchor"));
        Assert.Equal("", dates[2].GetString("datetime"));
        foreach (var (index, key) in new[] { (3, "date"), (4, "modified") })
        {
            var binding = Assert.Single(dates[index].Bindings!);
            Assert.Equal("datetime", binding.Key);
            Assert.Equal(BlockBindingSources.Content, binding.Value.Source);
            Assert.Equal(key, binding.Value.Arg("key"));
            Assert.Null(Opaque(dates[index]));
        }
        Assert.Equal("wp-block-post-date__modified-date", dates[4].GetString("className"));
        Assert.Null(dates[4].GetString("displayType"));
        Assert.Null(dates[5].Bindings);
        Assert.Equal("2023-11-12T01:02:03", dates[5].GetString("datetime"));
        Assert.Equal("vendor/custom-date", Opaque(dates[5])!["datetime"]!["source"]!.GetValue<string>());
        Assert.Equal(17, Opaque(dates[5])!["datetime"]!["args"]!["nested"]!["userId"]!.GetValue<int>());
        Assert.Equal("modified", dates[6].GetString("displayType"));

        // 在导入用的同一站点真实渲染 PHP 的 n/j/i：月份、日期不补零，i 表示分钟。
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var renderOptions = new BlockRenderOptions { Context = new Dictionary<string, object?> { ["contentId"] = imported.Id, ["contentType"] = "post" } };
        var dateHtml = (await renderer.RenderBlockAsync(dates[1], renderOptions, Ct)).Html.Value;
        var dateDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(dateHtml);
        var time = Assert.Single(dateDocument.QuerySelectorAll("a > time"));
        Assert.Equal("2024-3-11 12:13:14", time.TextContent);
        Assert.Equal("2024-03-11T12:13:14+08:00", time.GetAttribute("datetime"));
        Assert.Equal("/binding-native", time.ParentElement!.GetAttribute("href"));
        Assert.Equal("date-anchor", dateDocument.QuerySelector(".date-author")!.Id);
        Assert.Equal("", (await renderer.RenderBlockAsync(dates[2], renderOptions, Ct)).Html.Value);
        var unknownHtml = (await renderer.RenderBlockAsync(dates[5], renderOptions, Ct)).Html.Value;
        Assert.Equal("2023-11-12 09:02:03", Assert.Single(new AngleSharp.Html.Parser.HtmlParser().ParseDocument(unknownHtml).QuerySelectorAll("time")).TextContent);
        Binding(blocks[0], "text", "headline");
        Binding(blocks[1], "text", "heading");
        Binding(blocks[2], "src", "image-url");
        Binding(blocks[2], "alt", "image-alt");
        Binding(blocks[2], "caption", "image-caption");
        Binding(blocks[2], "media", "image-id");
        Binding(blocks[2], "title", "image-title");
        var button = Assert.Single(blocks[3].Children);
        Binding(button, "text", "button-text");
        Binding(button, "url", "button-url");
        Binding(button, "target", "button-target");
        Binding(button, "rel", "button-rel");
        Binding(blocks[4], "text", "empty");
        Binding(blocks[7], "src", "empty-image-url");
        Binding(blocks[7], "alt", "empty-image-alt");
        Binding(blocks[7], "title", "empty-image-title");
        Assert.Equal("", blocks[7].GetString("title"));
        var emptyButton = Assert.Single(blocks[8].Children);
        Binding(emptyButton, "text", "empty-button-text");
        Binding(emptyButton, "url", "empty-button-url");
        var parentItem = blocks[9].Children[0];
        Binding(parentItem, "text", "list-parent");
        Assert.Equal("作者 <em>原文</em>", parentItem.GetString("text"));
        Assert.Equal(17, parentItem.Bindings!["text"].Args!.Value.GetProperty("nested").GetProperty("userId").GetInt32());
        var nestedList = Assert.Single(parentItem.Children);
        Assert.Equal("core/list", nestedList.Type);
        var nestedItem = Assert.Single(nestedList.Children);
        Assert.Equal("内层 <strong>子项</strong>", nestedItem.GetString("text"));
        Assert.Null(nestedItem.Bindings);
        Assert.Equal("np-reference/picker", Opaque(nestedItem)!["content"]!["source"]!.GetValue<string>());
        Assert.Equal("邻项 <em>原文</em>", blocks[9].Children[1].GetString("text"));
        Assert.True(string.IsNullOrEmpty(blocks[7].GetString("src")));
        Assert.True(string.IsNullOrEmpty(blocks[7].GetString("alt")));
        Assert.True(string.IsNullOrEmpty(emptyButton.GetString("text")));
        Assert.True(string.IsNullOrEmpty(emptyButton.GetString("url")));
        Assert.Equal("段落 <strong>原文</strong>", blocks[0].GetString("text"));
        Assert.Equal("标题原文", blocks[1].GetString("text"));
        Assert.Equal("https://example.invalid/original.png", blocks[2].GetString("src"));
        Assert.Equal("替代原文", blocks[2].GetString("alt"));
        Assert.Equal("原标题 \"<&", blocks[2].GetString("title"));
        Assert.Equal(41, blocks[2].GetInt32("width"));
        Assert.Equal(43, blocks[2].GetInt32("height"));
        Assert.Equal("图注 <em>原文</em>", blocks[2].GetString("caption"));
        Assert.Equal("按钮原文", button.GetString("text"));
        Assert.Equal("https://example.invalid/original", button.GetString("url"));
        Assert.Equal("named-frame", button.GetString("target"));
        Assert.Equal("opener external \"<&", button.GetString("rel"));
        Assert.True(string.IsNullOrEmpty(blocks[4].GetString("text")));
        Assert.Equal(2, blocks[0].Attrs!.Value.GetProperty("gridSpan").GetProperty("columnSpan").GetInt32());
        Assert.Equal(3, blocks[0].Attrs!.Value.GetProperty("gridPosition").GetProperty("rowStart").GetInt32());
        Assert.Equal(17, blocks[0].Bindings!["text"].Args!.Value.GetProperty("custom").GetProperty("userId").GetInt32());
        Assert.Single(blocks[1].Bindings!);
        Assert.Equal(5, blocks[2].Bindings!.Count);
        Assert.Equal(4, button.Bindings!.Count);
        Assert.Null(blocks[5].Bindings);
        Assert.Null(blocks[6].Bindings);
        Assert.Equal("unsupported-level", Opaque(blocks[1])!["level"]!["args"]!["key"]!.GetValue<string>());
        Assert.Equal(17, Opaque(blocks[2])!["href"]!["args"]!["userId"]!.GetValue<int>());
        Assert.Equal("missing/unregistered-source", Opaque(button)!["width"]!["source"]!.GetValue<string>());
        Assert.Equal("missing/unregistered-source", Opaque(emptyButton)!["rel"]!["source"]!.GetValue<string>());
        Assert.Equal("_secret", Opaque(blocks[6])!["content"]!["args"]!["key"]!.GetValue<string>());

        var exported = await Export(imported.Slug);
        // 公开正文只写 WP format 和原生绑定，自闭合块不固化 time 或私有属性备份。
        Assert.Equal(7, exported.Html.Split("<!-- wp:post-date", StringSplitOptions.None).Length - 1);
        Assert.All(exported.Html.Split('\n').Where(static line => line.StartsWith("<!-- wp:post-date", StringComparison.Ordinal)), static line => Assert.EndsWith(" /-->", line.TrimEnd(), StringComparison.Ordinal));
        Assert.Contains("<!-- wp:post-date /-->", exported.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<!-- /wp:post-date", exported.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<time", exported.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("wpDateFormat", exported.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("wpBindingDeclarations", exported.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("core/content", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"format\":\"Y-n-j H:i:s\"", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"datetime\":\"\"", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"datetime\":{\"source\":\"core/post-data\",\"args\":{\"field\":\"date\"}}", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"datetime\":{\"source\":\"core/post-data\",\"args\":{\"field\":\"modified\"}}", exported.Html, StringComparison.Ordinal);
        Assert.Contains("vendor/custom-date", exported.Html, StringComparison.Ordinal);
        Assert.All(exported.Document.Descendants(wp + "postmeta"), meta => Assert.False(meta.Element(wp + "meta_key")!.Value.StartsWith("_netpress", StringComparison.Ordinal)));
        Assert.Contains("\"content\":{\"source\":\"core/post-meta\"", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"url\":{\"source\":\"core/post-meta\"", exported.Html, StringComparison.Ordinal);
        foreach (var attribute in new[] { "id", "title", "linkTarget", "rel" })
            Assert.Contains($"\"{attribute}\":{{\"source\":\"core/post-meta\"", exported.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("core/field", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"columnSpan\":2", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"rowStart\":3", exported.Html, StringComparison.Ordinal);
        Assert.Contains("<p></p>", exported.Html, StringComparison.Ordinal);
        Assert.Contains("<img alt=\"\"", exported.Html, StringComparison.Ordinal);
        Assert.Contains("<a class=\"wp-block-button__link wp-element-button\"></a>", exported.Html, StringComparison.Ordinal);
        Assert.Contains("段落 <strong>原文</strong>", exported.Html, StringComparison.Ordinal);
        Assert.Contains("作者 <em>原文</em>", exported.Html, StringComparison.Ordinal);
        Assert.Contains("内层 <strong>子项</strong>", exported.Html, StringComparison.Ordinal);
        Assert.Contains("\"key\":\"list-parent\"", exported.Html, StringComparison.Ordinal);
        Assert.Contains("np-reference/picker", exported.Html, StringComparison.Ordinal);
        var restored = await Import(exported.Document, "binding-public");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(imported.Body.ToJson()), JsonNode.Parse(restored.Body.ToJson())), restored.Body.ToJson());
        Assert.Equal(dates.Select(static block => block.GetString("datetime")), restored.Body.Blocks.Skip(10).Select(static block => block.GetString("datetime")));

        // 解绑只移除可执行声明，普通原文及不支持的外来声明仍可恢复。
        foreach (var block in restored.Body.Flatten())
            block.Bindings = null;
        Assert.False((await contents.SaveAsync(restored.ToDraft(), Ct)).Vetoed);
        var unbound = await Export(restored.Slug);
        Assert.DoesNotContain("\"key\":\"headline\"", unbound.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"key\":\"list-parent\"", unbound.Html, StringComparison.Ordinal);
        Assert.Contains("段落 <strong>原文</strong>", unbound.Html, StringComparison.Ordinal);
        Assert.Contains("按钮原文", unbound.Html, StringComparison.Ordinal);
        Assert.Contains("https://example.invalid/original.png", unbound.Html, StringComparison.Ordinal);
        Assert.Contains("vendor/custom-user-source", unbound.Html, StringComparison.Ordinal);
        var unboundAgain = await Import(unbound.Document, "binding-unbound");
        var unboundDates = unboundAgain.Body.Blocks.Where(static block => block.Type == "core/post-date").ToArray();
        Assert.Equal(7, unboundDates.Length);
        Assert.All(unboundDates, static block => Assert.Null(block.Bindings));
        Assert.Equal("2024-03-11T12:13:14+08:00", unboundDates[1].GetString("datetime"));
        Assert.Equal("", unboundDates[2].GetString("datetime"));
        Assert.Equal("Y-n-j H:i:s", unboundDates[1].GetString("wpDateFormat"));
        Assert.Equal("wp-block-post-date__modified-date", unboundDates[4].GetString("className"));
        Assert.True(JsonNode.DeepEquals(Opaque(dates[5]), Opaque(unboundDates[5])));
        Assert.Null(unboundAgain.Body.Blocks[0].Bindings);
        Assert.Equal("段落 <strong>原文</strong>", unboundAgain.Body.Blocks[0].GetString("text"));
        Assert.Equal("原标题 \"<&", unboundAgain.Body.Blocks[2].GetString("title"));
        Assert.Equal("named-frame", Assert.Single(unboundAgain.Body.Blocks[3].Children).GetString("target"));
        Assert.Equal("opener external \"<&", Assert.Single(unboundAgain.Body.Blocks[3].Children).GetString("rel"));
        Assert.True(JsonNode.DeepEquals(Opaque(blocks[1]), Opaque(unboundAgain.Body.Blocks[1])));
        Assert.True(JsonNode.DeepEquals(Opaque(blocks[2]), Opaque(unboundAgain.Body.Blocks[2])));
        Assert.True(JsonNode.DeepEquals(Opaque(button), Opaque(Assert.Single(unboundAgain.Body.Blocks[3].Children))));
        var opaqueButton = unboundAgain.Body.Flatten().Single(block => block.Type == "core/button" &&
            Opaque(block)?["rel"]?["args"]?["key"]?.GetValue<string>() == "opaque-rel");
        Assert.True(JsonNode.DeepEquals(Opaque(emptyButton), Opaque(opaqueButton)));
        var unboundList = unboundAgain.Body.Blocks.Single(block => block.Type == "core/list");
        Assert.Null(unboundList.Children[0].Bindings);
        Assert.Equal("作者 <em>原文</em>", unboundList.Children[0].GetString("text"));
        Assert.Equal("邻项 <em>原文</em>", unboundList.Children[1].GetString("text"));
        var unboundNested = Assert.Single(Assert.Single(unboundList.Children[0].Children).Children);
        Assert.Equal("内层 <strong>子项</strong>", unboundNested.GetString("text"));
        Assert.True(JsonNode.DeepEquals(Opaque(nestedItem), Opaque(unboundNested)));
        Assert.True(JsonNode.DeepEquals(Opaque(blocks[5]), Opaque(unboundAgain.Body.Blocks.Single(block => block.GetString("text") == "未知源原文"))));
        Assert.True(JsonNode.DeepEquals(Opaque(blocks[6]), Opaque(unboundAgain.Body.Blocks.Single(block => block.GetString("text") == "私有字段原文"))));

        // 历史私有树读取时提升后来支持的槽；未知源、受保护字段和不支持的属性仍惰性保留。
        var historical = BlockTree.Parse("""
            {"v":1,"blocks":[
              {"type":"core/image","attrs":{"src":"/old.png","title":"旧标题","wpBindingDeclarations":{
                "id":{"source":"core/post-meta","args":{"key":"image-id","nested":{"userId":17}}},
                "title":{"source":"core/post-meta","args":{"key":"image-title"}},
                "alt":{"source":"vendor/custom","args":{"key":"image-alt"}},
                "caption":{"source":"core/post-meta","args":{"key":"_secret"}},
                "href":{"source":"core/post-meta","args":{"key":"unsupported-href"}}
              }}},
              {"type":"core/button","attrs":{"text":"旧按钮","wpBindingDeclarations":{
                "linkTarget":{"source":"core/post-meta","args":{"key":"outdated-target"}},
                "rel":{"source":"core/post-meta","args":{"key":"button-rel"}}
              }},"bindings":{"target":{"source":"core/field","args":{"key":"explicit-target"}}}},
              {"type":"core/list","children":[
                {"type":"core/list-item","attrs":{"text":"作者 <em>原文</em>","wpBindingDeclarations":{
                  "content":{"source":"core/post-meta","args":{"key":"list-parent"}},
                  "ordered":{"source":"core/post-meta","args":{"key":"unsupported-list-order"}}
                }},"children":[{"type":"core/list","children":[
                  {"type":"core/list-item","attrs":{"text":"内层 <strong>子项</strong>","wpBindingDeclarations":{
                    "content":{"source":"np-reference/picker","args":{"key":"sample"}}
                  }}}
                ]}]},
                {"type":"core/list-item","attrs":{"text":"邻项 <em>原文</em>"}}
              ]}
            ]}
            """);
        var historicalImage = historical.Blocks[0];
        var historicalButton = historical.Blocks[1];
        Binding(historicalImage, "media", "image-id");
        Binding(historicalImage, "title", "image-title");
        Assert.Equal(17, historicalImage.Bindings!["media"].Args!.Value.GetProperty("nested").GetProperty("userId").GetInt32());
        Binding(historicalButton, "target", "explicit-target");
        Binding(historicalButton, "rel", "button-rel");
        var historicalParent = historical.Blocks[2].Children[0];
        Binding(historicalParent, "text", "list-parent");
        Assert.Equal("作者 <em>原文</em>", historicalParent.GetString("text"));
        Assert.Null(Opaque(historicalParent)!["content"]);
        Assert.Equal("unsupported-list-order", Opaque(historicalParent)!["ordered"]!["args"]!["key"]!.GetValue<string>());
        var historicalNested = Assert.Single(Assert.Single(historicalParent.Children).Children);
        Assert.Null(historicalNested.Bindings);
        Assert.Equal("内层 <strong>子项</strong>", historicalNested.GetString("text"));
        Assert.True(JsonNode.DeepEquals(Opaque(nestedItem), Opaque(historicalNested)));
        Assert.Equal("邻项 <em>原文</em>", historical.Blocks[2].Children[1].GetString("text"));
        Assert.Equal(["alt", "caption", "href"], Opaque(historicalImage)!.AsObject().Select(static property => property.Key));
        Assert.Equal("vendor/custom", Opaque(historicalImage)!["alt"]!["source"]!.GetValue<string>());
        Assert.Equal("_secret", Opaque(historicalImage)!["caption"]!["args"]!["key"]!.GetValue<string>());
        Assert.Null(Opaque(historicalButton));
        Assert.Equal(historical.ToJson(), BlockTree.Parse(historical.ToJson()).ToJson());
        foreach (var block in historical.Flatten())
            block.Bindings = null;
        var historicalUnbound = BlockTree.Parse(historical.ToJson());
        Assert.All(historicalUnbound.Flatten(), static block => Assert.Null(block.Bindings));
        Assert.Equal("作者 <em>原文</em>", historicalUnbound.Blocks[2].Children[0].GetString("text"));
        Assert.True(JsonNode.DeepEquals(Opaque(historicalParent), Opaque(historicalUnbound.Blocks[2].Children[0])));
        Assert.True(JsonNode.DeepEquals(Opaque(historicalImage), Opaque(historicalUnbound.Blocks[0])));
        Assert.Null(Opaque(historicalUnbound.Blocks[1]));
        var ambiguous = BlockTree.Parse("""
            {"v":1,"blocks":[{"type":"core/image","attrs":{"wpBindingDeclarations":{
              "id":{"source":"core/post-meta","args":{"key":"one"}},
              "id":{"source":"core/post-meta","args":{"key":"two"}}
            }}}]}
            """);
        Assert.Null(ambiguous.Blocks[0].Bindings);
        Assert.Equal(2, ambiguous.Blocks[0].Attrs!.Value.GetProperty("wpBindingDeclarations").EnumerateObject().Count());

        // WP 的附件号按 64 位保存；尚未分配本站附件时，转换器保留原注释 ID。
        var largeId = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:image {"id":3000000000} --><figure class="wp-block-image"><img src="/old.png" alt=""/></figure><!-- /wp:image -->
            """).Blocks);
        Assert.Equal(3_000_000_000L, largeId.Attrs!.Value.GetProperty("media").GetInt64());
        Assert.Equal(3_000_000_000L, ImageTransfer.Attributes(largeId)["id"]!.GetValue<long>());

        // 同一站点导入前向导航引用：外站高 ID 不能偶然命中本站内容；文章先于菜单，菜单先于目标文章。
        const string navigationMarkup = """
            <!-- wp:navigation-link {"label":"公开目标","kind":"post-type","type":"post","id":8000003,"url":"/nav-target"} /-->
            <!-- wp:navigation-link {"label":"草稿目标不得泄漏","kind":"post-type","type":"post","id":8000004,"url":"/nav-draft"} /-->
            <!-- wp:navigation-link {"label":"丢失目标不得泄漏","kind":"post-type","type":"post","id":8000099,"url":"/missing"} /-->
            <!-- wp:navigation-submenu {"label":"栏目 <em>原文</em>","url":"/author-parent","description":"描述 <strong>原文</strong>","title":"标题 \"<&","rel":"opener external","opensInNewTab":true,"kind":"custom","metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"nav_url"}}}}} -->
            <!-- wp:navigation-link {"label":"非空绑定","url":"/author-bound","kind":"custom","metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"nav_url"}}}}} /-->
            <!-- wp:navigation-link {"label":"空值绑定","url":"/author-empty","kind":"custom","metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"nav_empty"}}}}} /-->
            <!-- wp:navigation-link {"label":"无值绑定","url":"/author-missing","kind":"custom","metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"nav_missing"}}}}} /-->
            <!-- /wp:navigation-submenu -->
            <!-- wp:navigation-link {"label":"相邻项","url":"/neighbor","kind":"custom"} /-->
            """;
        XElement NavigationItem(long id, string type, string slug, string status, string body) => new("item",
            new XElement("title", slug), new XElement(wp + "post_id", id), new XElement(wp + "post_type", type),
            new XElement(wp + "post_name", slug), new XElement(wp + "status", status), new XElement(content + "encoded", new XCData(body)));
        var navigationInput = new XDocument(new XElement("rss", new XAttribute("version", "2.0"),
            new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement("title", "导航迁移"), new XElement("link", "https://example.invalid"), new XElement(wp + "wxr_version", "1.2"),
                NavigationItem(8_000_001, "post", "nav-article", "publish", "<!-- wp:navigation {\"ref\":8000002,\"ariaLabel\":\"共享导航\"} /-->"),
                NavigationItem(8_000_002, "wp_navigation", "nav-shared", "publish", navigationMarkup),
                NavigationItem(8_000_003, "post", "nav-target", "publish", "<!-- wp:paragraph --><p>公开目标正文</p><!-- /wp:paragraph -->"),
                NavigationItem(8_000_004, "post", "nav-draft", "draft", "<!-- wp:paragraph --><p>草稿正文</p><!-- /wp:paragraph -->"))));
        async Task ImportNavigation(XDocument input, int expectedContents = 4)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), Ct);
            Assert.Equal(expectedContents, report.Contents);
            Assert.Empty(report.Problems);
        }
        // 第一份 WXR 缺共享菜单。第二次导入时现有文章按原规则跳过，仅恢复此前未解析的引用。
        var partialNavigation = new XDocument(navigationInput);
        partialNavigation.Descendants("item").Skip(1).Remove();
        await ImportNavigation(partialNavigation, 1);
        var unresolved = (await contents.FindAsync("post", "nav-article", Ct))!;
        Assert.Equal(0, Assert.Single(unresolved.Body.Blocks).GetInt32("ref"));
        await ImportNavigation(navigationInput, 3);
        var navigationArticle = (await contents.FindAsync("post", "nav-article", Ct))!;
        var shared = (await contents.FindAsync("navigation", "nav-shared", Ct))!;
        var navigationTarget = (await contents.FindAsync("post", "nav-target", Ct))!;
        var navigationDraft = (await contents.FindAsync("post", "nav-draft", Ct))!;
        Assert.NotEqual(8_000_002, shared.Id);
        Assert.NotEqual(8_000_003, navigationTarget.Id);
        Assert.Equal(shared.Id, Assert.Single(navigationArticle.Body.Blocks).Attrs!.Value.GetProperty("ref").GetInt64());
        Assert.Equal(navigationTarget.Id, shared.Body.Blocks[0].Attrs!.Value.GetProperty("targetId").GetInt64());
        Assert.Equal(navigationDraft.Id, shared.Body.Blocks[1].Attrs!.Value.GetProperty("targetId").GetInt64());
        Assert.Equal(0, shared.Body.Blocks[2].GetInt32("targetId"));
        Assert.Equal("post", shared.Body.Blocks[0].GetString("entityType"));
        var submenu = shared.Body.Blocks[3];
        Assert.Equal("core/navigation-submenu", submenu.Type);
        Binding(submenu, "url", "nav_url");
        Binding(submenu.Children[0], "url", "nav_url");
        Binding(submenu.Children[1], "url", "nav_empty");
        Binding(submenu.Children[2], "url", "nav_missing");
        var withFields = await contents.SaveAsync(navigationArticle.ToDraft() with
        {
            Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["nav_url"] = JsonSerializer.SerializeToElement("https://example.org/bound?x=1&y=2"),
                ["nav_empty"] = JsonSerializer.SerializeToElement(""),
            },
        }, Ct);
        Assert.False(withFields.Vetoed);
        navigationArticle = withFields.Content!;
        var navigationOptions = new BlockRenderOptions { Context = new Dictionary<string, object?> { ["contentId"] = navigationArticle.Id, ["contentType"] = "post" } };
        var navigationHtml = (await renderer.RenderAsync(navigationArticle.Body, navigationOptions, Ct)).Value;
        var navigationDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(navigationHtml);
        Assert.Equal("共享导航", Assert.Single(navigationDocument.QuerySelectorAll("nav")).GetAttribute("aria-label"));
        var emptySubmenu = new Block { Type = "core/navigation-submenu", Children = [new Block { Type = "core/navigation-link", Attrs = JsonSerializer.SerializeToElement(new { label = "不应泄露子项" }) }] };
        Assert.Equal("", (await renderer.RenderBlockAsync(emptySubmenu, navigationOptions, Ct)).Html.Value);
        var navigationAnchors = navigationDocument.QuerySelectorAll("a.np-navigation-item__content");
        Assert.Equal(["公开目标", "栏目 原文描述 原文", "非空绑定", "空值绑定", "无值绑定", "相邻项"], navigationAnchors.Select(static a => a.TextContent));
        Assert.Equal("https://example.org/bound?x=1&y=2", navigationAnchors[1].GetAttribute("href"));
        Assert.Equal("https://example.org/bound?x=1&y=2", navigationAnchors[2].GetAttribute("href"));
        Assert.Equal("", navigationAnchors[3].GetAttribute("href"));
        Assert.Equal("/author-missing", navigationAnchors[4].GetAttribute("href"));
        Assert.Equal("_blank", navigationAnchors[1].GetAttribute("target"));
        Assert.Equal("标题 \"<&", navigationAnchors[1].GetAttribute("title"));
        Assert.Equal(["external", "noopener", "noreferrer"], navigationAnchors[1].GetAttribute("rel")!.Split(' '));
        Assert.Equal("原文", Assert.Single(navigationDocument.QuerySelectorAll(".np-navigation-item__label em")).TextContent);
        Assert.Equal("原文", Assert.Single(navigationDocument.QuerySelectorAll(".np-navigation-item__description strong")).TextContent);
        var hiddenToggle = Assert.Single(navigationDocument.QuerySelectorAll(".np-navigation__toggle"));
        Assert.True(hiddenToggle.HasAttribute("hidden"));
        Assert.Equal("false", hiddenToggle.GetAttribute("aria-expanded"));
        Assert.Equal(3, hiddenToggle.NextElementSibling!.Children.Length);
        Assert.DoesNotContain("不得泄漏", navigationHtml, StringComparison.Ordinal);

        // 公开导出保留作者值及绑定声明，不固化当前绑定结果；移除私有备份再走公开解析和 ID 回填。
        using var navigationBuffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(navigationBuffer, new WxrExportOptions(), Ct);
        var navigationOutput = XDocument.Parse(Encoding.UTF8.GetString(navigationBuffer.ToArray()));
        var navigationChannel = navigationOutput.Root!.Element("channel")!;
        var selectedItems = new[] { "nav-article", "nav-shared", "nav-target", "nav-draft" }
            .Select(slug => navigationChannel.Elements("item").Single(entry => entry.Element(wp + "post_name")?.Value == slug)).ToArray();
        navigationChannel.Elements("item").Remove();
        navigationChannel.Add(selectedItems);
        Assert.Equal("wp_navigation", selectedItems[1].Element(wp + "post_type")!.Value);
        var publicNavigation = selectedItems[1].Element(content + "encoded")!.Value;
        Assert.DoesNotContain("wpBindingDeclarations", publicNavigation, StringComparison.Ordinal);
        Assert.DoesNotContain("targetId", publicNavigation, StringComparison.Ordinal);
        Assert.DoesNotContain("entityType", publicNavigation, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"post\"", publicNavigation, StringComparison.Ordinal);
        Assert.Contains($"\"id\":{navigationTarget.Id}", publicNavigation, StringComparison.Ordinal);
        Assert.Contains("/author-parent", publicNavigation, StringComparison.Ordinal);
        Assert.Contains("/author-empty", publicNavigation, StringComparison.Ordinal);
        Assert.DoesNotContain("https://example.org/bound", publicNavigation, StringComparison.Ordinal);
        Assert.Contains("\"url\":{\"source\":\"core/post-meta\"", publicNavigation, StringComparison.Ordinal);
        Assert.Equal(7, publicNavigation.Split("<!-- wp:navigation-link", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("<!-- /wp:navigation-link", publicNavigation, StringComparison.Ordinal);
        var publicNavigationTree = new HtmlBlockConverter().Convert(publicNavigation);
        Assert.Equal("core/navigation-submenu", publicNavigationTree.Blocks[3].Type);
        Assert.Equal("相邻项", publicNavigationTree.Blocks[4].GetString("label"));
        Assert.Equal(3, publicNavigationTree.Blocks[3].Children.Count);
        foreach (var item in selectedItems)
        {
            item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            item.Element(wp + "post_name")!.Value += "-public";
            item.Element("title")!.Value += "-public";
        }
        await ImportNavigation(navigationOutput);
        var publicArticle = (await contents.FindAsync("post", "nav-article-public", Ct))!;
        var publicShared = (await contents.FindAsync("navigation", "nav-shared-public", Ct))!;
        var publicTarget = (await contents.FindAsync("post", "nav-target-public", Ct))!;
        Assert.NotEqual(shared.Id, publicShared.Id);
        Assert.Equal(publicShared.Id, Assert.Single(publicArticle.Body.Blocks).Attrs!.Value.GetProperty("ref").GetInt64());
        Assert.Equal(publicTarget.Id, publicShared.Body.Blocks[0].Attrs!.Value.GetProperty("targetId").GetInt64());
        Assert.Equal("post", publicShared.Body.Blocks[0].GetString("entityType"));
        Assert.Equal("/author-parent", publicShared.Body.Blocks[3].GetString("url"));
        Assert.Equal("标题 \"<&", publicShared.Body.Blocks[3].GetString("title"));
        Assert.Equal("opener external", publicShared.Body.Blocks[3].GetString("rel"));
        Assert.True(publicShared.Body.Blocks[3].GetBoolean("opensInNewTab"));
        Assert.Equal("描述 <strong>原文</strong>", publicShared.Body.Blocks[3].GetString("description"));
        Assert.Equal(["非空绑定", "空值绑定", "无值绑定"], publicShared.Body.Blocks[3].Children.Select(static block => block.GetString("label")));
        Binding(publicShared.Body.Blocks[3], "url", "nav_url");
        Binding(publicShared.Body.Blocks[3].Children[1], "url", "nav_empty");

        await VerifyNavigationOverlaysWxrAsync(services, site);

        // 共享菜单状态与递归引用都必须在匿名渲染边界内处理，不能退回内联占位内容泄漏。
        var unpublishedShared = await contents.SaveAsync(shared.ToDraft() with { Status = ContentStatus.Draft }, Ct);
        Assert.False(unpublishedShared.Vetoed);
        shared = unpublishedShared.Content!;
        Assert.Equal("", (await renderer.RenderAsync(navigationArticle.Body, navigationOptions, Ct)).Value);
        var directLoop = BlockTree.Parse($$$"""{"v":1,"blocks":[{"type":"core/navigation","attrs":{"ref":{{{shared.Id}}}}},{"type":"core/navigation-link","attrs":{"label":"循环旁项","url":"/loop-neighbor"}}]}""");
        var directSaved = await contents.SaveAsync(shared.ToDraft() with { Body = directLoop, Status = ContentStatus.Published }, Ct);
        Assert.False(directSaved.Vetoed);
        shared = directSaved.Content!;
        var directHtml = (await renderer.RenderAsync(navigationArticle.Body, navigationOptions, Ct)).Value;
        Assert.Contains("循环旁项", directHtml, StringComparison.Ordinal);
        Assert.Single(new AngleSharp.Html.Parser.HtmlParser().ParseDocument(directHtml).QuerySelectorAll("nav"));
        var indirectLoop = BlockTree.Parse($$$"""{"v":1,"blocks":[{"type":"core/navigation","attrs":{"ref":{{{publicShared.Id}}}}},{"type":"core/navigation-link","attrs":{"label":"间接旁项","url":"/indirect"}}]}""");
        Assert.False((await contents.SaveAsync(shared.ToDraft() with { Body = indirectLoop }, Ct)).Vetoed);
        Assert.False((await contents.SaveAsync(publicShared.ToDraft() with { Body = directLoop }, Ct)).Vetoed);
        var indirectHtml = (await renderer.RenderAsync(navigationArticle.Body, navigationOptions, Ct)).Value;
        Assert.Contains("间接旁项", indirectHtml, StringComparison.Ordinal);
        Assert.Single(new AngleSharp.Html.Parser.HtmlParser().ParseDocument(indirectHtml).QuerySelectorAll("nav"));

        // 对照真实 WP fallback.json：只有无 ref 且没有子项的导航启用三级回退。
        // 沿用迁移站点，把先前的循环菜单退回草稿，使各级候选可以独立验证。
        foreach (var id in new[] { shared.Id, publicShared.Id })
            Assert.False((await contents.SaveAsync((await contents.GetAsync(id, Ct))!.ToDraft() with { Status = ContentStatus.Draft }, Ct)).Vetoed);
        var emptyNavigation = new Block { Type = "core/navigation" };
        static Block Link(string label) => new() { Type = "core/navigation-link", Attrs = JsonSerializer.SerializeToElement(new { label, url = "/fallback-link" }) };
        async Task<AngleSharp.Dom.IDocument> RenderFallback(Block? block = null) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(
            (await renderer.RenderBlockAsync(block ?? emptyNavigation, navigationOptions, Ct)).Html.Value);
        static string[] Labels(AngleSharp.Dom.IDocument html) => [.. html.QuerySelectorAll(".np-navigation-item__label").Select(static item => item.TextContent)];
        async Task<Content> SaveFallbackMenu(string slug, string label, int year, string status = ContentStatus.Published, string? password = null)
        {
            var result = await contents.SaveAsync(new ContentDraft(NavigationContent.Type)
            {
                Title = slug,
                Slug = slug,
                Status = status,
                Password = password,
                PublishedAt = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero),
                Body = new BlockTree { Blocks = [Link(label)] },
            }, Ct);
            Assert.False(result.Vetoed);
            return result.Content!;
        }

        // 一次批量写入跨越查询上限的页面，避免 200 余次完整编辑保存掩盖分页回归。
        var db = services.GetRequiredService<NetPress.Data.NetPressDbContext>();
        var publishedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var fallbackPages = Enumerable.Range(0, ContentQuery.MaxPageSize + 5).Select(index => new NetPress.Data.Entities.ContentRecord
        {
            Uid = Guid.NewGuid(),
            Type = "page",
            Status = ContentStatus.Published,
            Slug = $"fallback-page-{index:D3}",
            Title = $"回退页面 {index:D3}",
            Body = BlockTree.Empty.ToJson(),
            Fields = "{}",
            Locale = "zh-CN",
            SortOrder = 1000 + index,
            PublishedAt = publishedAt,
        }).ToArray();
        db.Contents.AddRange(fallbackPages);
        await db.SaveChangesAsync(Ct);
        // 让后插入的子项排在首个父项之下，同时与相反的标题顺序区分。
        fallbackPages[0].SortOrder = -20;
        fallbackPages[1].SortOrder = -10;
        fallbackPages[^1].ParentId = fallbackPages[0].Id;
        fallbackPages[^1].SortOrder = -30;
        fallbackPages[^2].Status = ContentStatus.Draft;
        fallbackPages[^3].Status = ContentStatus.Private;
        await db.SaveChangesAsync(Ct);

        var menus = services.GetRequiredService<IMenuStore>();
        async Task<Menu> Classic(string name, string slug, IReadOnlyList<MenuItemDraft> items, params string[] locations)
        {
            var result = await menus.SaveAsync(new MenuDraft { Name = name, Slug = slug, Items = items, Locations = locations }, Ct);
            Assert.False(result.Vetoed);
            return result.Menu!;
        }
        MenuItemDraft UrlItem(string label) => new(MenuItemKinds.Url) { Label = label, Url = "/classic-link" };
        var locationMenu = await Classic("按位置", "fallback-location",
        [
            UrlItem("位置首项 <原文> &") with
            {
                Children = [UrlItem("位置子项") with { Children = [UrlItem("位置孙项")] }],
                Description = "描述 <原文>", TitleAttribute = "标题 <原文>", OpenInNewTab = true, Rel = "external", CssClasses = "fallback-class",
            },
            UrlItem("位置末项"),
            new(MenuItemKinds.Content) { TargetId = navigationDraft.Id, Label = "草稿正文不得泄漏" },
        ], "primary");
        var slugMenu = await Classic("按 slug", "primary", [UrlItem("slug 主菜单")]);
        var olderMenu = await Classic("较旧普通菜单", "fallback-older", [UrlItem("较旧普通项")]);
        var newestMenu = await Classic("最新普通菜单", "fallback-newest", [UrlItem("最新普通项")]);
        var oldShared = await SaveFallbackMenu("fallback-shared-old", "较旧共享项", 2020);
        var newestShared = await SaveFallbackMenu("fallback-shared-new", "最新共享项", 2021);
        var draftShared = await SaveFallbackMenu("fallback-shared-draft", "草稿共享正文不得泄漏", 2022, ContentStatus.Draft);
        var privateShared = await SaveFallbackMenu("fallback-shared-private", "私有共享正文不得泄漏", 2023, ContentStatus.Private);
        Assert.Equal(["最新共享项"], Labels(await RenderFallback()));
        Assert.Equal(["内联作者项"], Labels(await RenderFallback(new Block { Type = "core/navigation", Children = [Link("内联作者项")] })));
        foreach (var id in new[] { long.MaxValue, draftShared.Id, privateShared.Id })
        {
            var referenced = new Block { Type = "core/navigation", Attrs = JsonSerializer.SerializeToElement(new { @ref = id }), Children = [Link("内联正文不得泄漏")] };
            Assert.Equal("", (await renderer.RenderBlockAsync(referenced, navigationOptions, Ct)).Html.Value);
        }
        var protectedShared = await SaveFallbackMenu("fallback-shared-password", "密码共享正文不得泄漏", 2019, password: "secret");
        Assert.Equal("", (await renderer.RenderBlockAsync(new Block
        {
            Type = "core/navigation",
            Attrs = JsonSerializer.SerializeToElement(new { @ref = protectedShared.Id }),
            Children = [Link("内联正文不得泄漏")],
        }, navigationOptions, Ct)).Html.Value);
        Assert.Equal(["最新共享项"], Labels(await RenderFallback(new Block { Type = "core/navigation", Attrs = JsonSerializer.SerializeToElement(new { @ref = newestShared.Id }) })));
        Assert.False((await contents.SaveAsync(newestShared.ToDraft() with { Status = ContentStatus.Draft }, Ct)).Vetoed);
        Assert.Equal(["较旧共享项"], Labels(await RenderFallback()));
        Assert.False((await contents.SaveAsync(oldShared.ToDraft() with { Status = ContentStatus.Draft }, Ct)).Vetoed);

        var classicDocument = await RenderFallback();
        Assert.Equal(["位置首项 <原文> &", "位置子项", "位置孙项", "位置末项"], Labels(classicDocument));
        Assert.Single(classicDocument.QuerySelectorAll(".np-navigation__list > li > ul > li > ul > li"));
        var classicAnchor = classicDocument.QuerySelector(".fallback-class > a")!;
        Assert.Equal("标题 <原文>", classicAnchor.GetAttribute("title"));
        Assert.Equal("_blank", classicAnchor.GetAttribute("target"));
        Assert.Contains("noopener", classicAnchor.GetAttribute("rel")!, StringComparison.Ordinal);
        Assert.Equal("描述 <原文>", classicAnchor.QuerySelector(".np-navigation-item__description")!.TextContent);
        await menus.AssignLocationsAsync(new Dictionary<string, long?> { ["primary"] = null }, Ct);
        Assert.Equal(["slug 主菜单"], Labels(await RenderFallback()));
        Assert.True(await menus.DeleteAsync(slugMenu.Id, Ct));
        Assert.Equal(["最新普通项"], Labels(await RenderFallback()));

        // 经典菜单解析目标也要跨 200 条；不仅页面回退要完整。
        var largeMenu = await Classic("跨页内容目标", "fallback-large", fallbackPages.Select(page =>
            new MenuItemDraft(MenuItemKinds.Content) { TargetId = page.Id }).ToArray(), "primary");
        var resolvedLabels = Labels(await RenderFallback());
        Assert.Equal(fallbackPages.Where(static page => page.Status == ContentStatus.Published).Select(static page => page.Title), resolvedLabels);
        foreach (var menu in new[] { locationMenu, olderMenu, newestMenu, largeMenu })
            Assert.True(await menus.DeleteAsync(menu.Id, Ct));

        var pageDocument = await RenderFallback();
        var pageLabels = Labels(pageDocument);
        Assert.Equal(fallbackPages.Length - 2, pageLabels.Count(static label => label.StartsWith("回退页面 ", StringComparison.Ordinal)));
        Assert.Equal([fallbackPages[0].Title, fallbackPages[^1].Title, fallbackPages[1].Title], pageLabels.Take(3));
        Assert.DoesNotContain(fallbackPages[^2].Title, pageLabels);
        Assert.DoesNotContain(fallbackPages[^3].Title, pageLabels);
        Assert.Equal(fallbackPages[^1].Title, pageDocument.QuerySelector(".np-navigation__list > li:first-child > ul .np-navigation-item__label")!.TextContent);

        // 真正的匿名页面请求走主题中的空导航；查询前后所有共享记录一致，访客不会创建或改写菜单。
        var guestPage = await contents.SaveAsync(new ContentDraft("page") { Title = "回退访客请求", Slug = "fallback-guest", Status = ContentStatus.Published, Body = new BlockTree { Blocks = [emptyNavigation] } }, Ct);
        Assert.False(guestPage.Vetoed);
        var beforeGuest = await db.Contents.AsNoTracking().Where(static item => item.Type == NavigationContent.Type).OrderBy(static item => item.Id)
            .Select(static item => new { item.Id, item.Version, item.Body, item.Status }).ToArrayAsync(Ct);
        var guestResponse = await site.SendAsync("/fallback-guest", Ct);
        Assert.Equal(StatusCodes.Status200OK, guestResponse.StatusCode);
        Assert.Contains(fallbackPages[0].Title, guestResponse.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("正文不得泄漏", guestResponse.Body, StringComparison.Ordinal);
        var afterGuest = await db.Contents.AsNoTracking().Where(static item => item.Type == NavigationContent.Type).OrderBy(static item => item.Id)
            .Select(static item => new { item.Id, item.Version, item.Body, item.Status }).ToArrayAsync(Ct);
        Assert.Equal(beforeGuest, afterGuest);
        await VerifyPageListsWxrAsync(services);
    }

    private static async Task VerifyPageListsWxrAsync(IServiceProvider services)
    {
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var local = (await contents.SaveAsync(new ContentDraft("page") { Title = "同号本地页面", Slug = "page-list-local", Status = ContentStatus.Published }, Ct)).Content!;
        var collision = (await contents.SaveAsync(new ContentDraft("page") { Title = "不得错列同号本地子页", Slug = "page-list-local-child", ParentId = local.Id, Status = ContentStatus.Published }, Ct)).Content!;
        Assert.NotNull(collision);
        // 来源 Alpha 已存在于目标，须在跳过保存时照常建立页面映射。
        var existing = (await contents.SaveAsync(new ContentDraft("page") { Title = "Alpha root", Slug = "page-list-alpha", Status = ContentStatus.Published }, Ct)).Content!;
        XElement Item(long id, string type, string slug, string title, string body = "", long parent = 0) => new("item",
            new XElement("title", title), new XElement(wp + "post_id", id), new XElement(wp + "post_type", type),
            new XElement(wp + "post_name", slug), new XElement(wp + "status", "publish"), new XElement(wp + "post_parent", parent), new XElement(content + "encoded", new XCData(body)));
        // page-list-reference/proof.json 的真实自闭合声明，故意把文章放在来源父页面之前。
        var markup = """
            <!-- wp:page-list /-->
            <!-- wp:page-list {"parentPageID":5,"anchor":"page-list-styled","className":"author-pages","metadata":{"name":"页面目录","categories":["navigation"]},"fontSize":"large","textColor":"accent-1","style":{"color":{"background":"#abcdef"},"typography":{"fontFamily":"var:preset|font-family|body","fontWeight":"600","lineHeight":"1.5"},"spacing":{"margin":{"top":"var:preset|spacing|30"},"padding":{"left":"3px"}},"border":{"width":"2px","style":"solid","color":"#123456","radius":"4px"},"elements":{"link":{"color":{"text":"var:preset|color|accent-2"}}}}} /-->
            <!-- wp:page-list {"parentPageID":8} /-->
            <!-- wp:navigation {"overlayMenu":"never"} --><!-- wp:page-list {"parentPageID":5} /--><!-- wp:navigation-submenu {"label":"页面栏目","url":"/pages"} --><!-- wp:page-list {"parentPageID":5} /--><!-- /wp:navigation-submenu --><!-- /wp:navigation -->
            <!-- wp:page-list {"parentPageID":15,"className":"source-post-not-page"} /-->
            <!-- wp:page-list {"parentPageID":5,"className":"author-reset"} /-->
            """ + "<!-- wp:page-list {\"parentPageID\":" + local.Id.ToString(CultureInfo.InvariantCulture) + "} /-->";
        var input = new XDocument(new XElement("rss", new XAttribute("version", "2.0"), new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement("title", "真实页面列表迁移"), new XElement("link", "https://page-list.example.invalid"), new XElement(wp + "wxr_version", "1.2"),
                Item(15, "post", "page-list-proof", "Page list proof", markup),
                Item(5, "page", "page-list-alpha", "Alpha root"), Item(8, "page", "page-list-leaf", "Second child", parent: 5),
                Item(9, "page", "page-list-first", "First child", parent: 5), Item(10, "page", "page-list-grand", "Grandchild", parent: 9))));
        async Task Import(IServiceProvider provider, XDocument document)
        {
            using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            var report = await provider.GetRequiredService<IWxrImporter>().ImportAsync(buffer, new WxrImportOptions(), Ct);
            Assert.Empty(report.Problems);
        }
        // 缺父首先为空，补齐来源后重试现有文章，正向引用才可回填。
        var partial = new XDocument(input);
        partial.Descendants("item").Skip(1).Remove();
        await Import(services, partial);
        var article = (await contents.FindAsync("post", "page-list-proof", Ct))!;
        Assert.Equal(-1, article.Body.Blocks[1].GetInt32("parentPageID"));
        Assert.Equal("", (await renderer.RenderBlockAsync(article.Body.Blocks[1], null, Ct)).Html.Value);
        Assert.Equal(-1, article.Body.Blocks[^1].GetInt32("parentPageID"));
        Assert.Equal("", (await renderer.RenderBlockAsync(article.Body.Blocks[^1], null, Ct)).Html.Value);
        var reset = JsonNode.Parse(article.Body.Blocks[^2].Attrs!.Value.GetRawText())!.AsObject();
        reset["parentPageID"] = 0;
        article.Body.Blocks[^2].Attrs = JsonSerializer.SerializeToElement(reset);
        Assert.False((await contents.SaveAsync(article.ToDraft(), Ct)).Vetoed);
        await Import(services, input);
        article = (await contents.FindAsync("post", "page-list-proof", Ct))!;
        Assert.Equal(0, article.Body.Blocks[^2].GetInt32("parentPageID"));
        Assert.Equal(existing.Id, article.Body.Blocks[1].Attrs!.Value.GetProperty("parentPageID").GetInt64());
        Assert.All(article.Body.Flatten().Where(block => block.Type == "core/page-list"), block => Assert.Empty(block.Children));
        Assert.Equal("", (await renderer.RenderBlockAsync(article.Body.Blocks[2], null, Ct)).Html.Value);
        Assert.Equal(-1, article.Body.Blocks[^1].GetInt32("parentPageID"));
        Assert.Equal("", (await renderer.RenderBlockAsync(article.Body.Blocks[^1], null, Ct)).Html.Value);
        Assert.Equal("页面目录", JsonNode.Parse(article.Body.Blocks[1].Attrs!.Value.GetRawText())!["metadata"]!["name"]!.GetValue<string>());
        Assert.Equal("3px", article.Body.Blocks[1].GetString("customPaddingLeft"));
        Assert.Equal("600", article.Body.Blocks[1].GetString("fontWeight"));
        var selectedHtml = (await renderer.RenderBlockAsync(article.Body.Blocks[1], null, Ct)).Html.Value;
        Assert.Contains("First child", selectedHtml, StringComparison.Ordinal);
        Assert.Contains("Grandchild", selectedHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("同号本地", selectedHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Alpha root", selectedHtml, StringComparison.Ordinal);
        Assert.Equal(-1, article.Body.Blocks[^3].GetInt32("parentPageID"));
        Assert.Equal("", (await renderer.RenderBlockAsync(article.Body.Blocks[^3], null, Ct)).Html.Value);
        var unsafeList = Assert.Single(new HtmlBlockConverter().Convert("""<!-- wp:page-list {"parentPageID":"5","anchor":"bad()","className":"safe bad<","style":{"color":{"text":"expression(x)"},"typography":{"fontSize":"1px;display:none"},"border":{"color":"url(javascript:x)"}}} /-->""").Blocks);
        Assert.Equal(-1, unsafeList.GetInt32("parentPageID"));
        Assert.Equal("safe", unsafeList.GetString("className"));
        foreach (var key in new[] { "anchor", "customTextColor", "customFontSize", "border" })
            Assert.Null(JsonNode.Parse(unsafeList.Attrs!.Value.GetRawText())![key]);
        var before = article.Body.ToJson();
        await contents.SaveAsync(new ContentDraft("page") { Title = "动态新增子页", Slug = "page-list-new", ParentId = existing.Id, Status = ContentStatus.Published }, Ct);
        Assert.Contains("动态新增子页", (await renderer.RenderBlockAsync(article.Body.Blocks[1], null, Ct)).Html.Value, StringComparison.Ordinal);
        Assert.Equal(before, article.Body.ToJson());

        async Task<XDocument> Export(IServiceProvider provider)
        {
            using var buffer = new MemoryStream();
            await provider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            var document = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            document.Descendants("item").Where(item => item.Element(wp + "post_name")?.Value.StartsWith("page-list-", StringComparison.Ordinal) != true ||
                item.Element(wp + "post_name")!.Value.StartsWith("page-list-local", StringComparison.Ordinal)).Remove();
            var post = document.Descendants("item").Single(item => item.Element(wp + "post_name")!.Value == "page-list-proof");
            var html = post.Element(content + "encoded")!.Value;
            Assert.Contains("<!-- wp:page-list /-->", html, StringComparison.Ordinal);
            Assert.Contains("\"parentPageID\":-1", html, StringComparison.Ordinal);
            foreach (var forbidden in new[] { "<ul", "<li", "First child", "动态新增子页", "wpPendingNavigationTarget", "np-page-list", "<a " })
                Assert.DoesNotContain(forbidden, html, StringComparison.Ordinal);
            // 两轮都强制文章先于父页面，不让导出顺序偶然掩盖映射缺口。
            post.Remove();
            document.Root!.Element("channel")!.AddFirst(post);
            return document;
        }
        var exported = await Export(services);
        foreach (var privateBackup in new[] { true, false })
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
            await using var scope = site.CreateScope();
            var target = scope.ServiceProvider;
            var store = target.GetRequiredService<IContentStore>();
            await store.SaveAsync(new ContentDraft("page") { Title = "目标站已有页面", Slug = "target-existing", Status = ContentStatus.Published }, Ct);
            var transfer = new XDocument(exported);
            for (var round = 0; round < 2; round++)
            {
                if (!privateBackup)
                    transfer.Descendants(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                await Import(target, transfer);
                var imported = (await store.FindAsync("post", "page-list-proof", Ct))!;
                var parent = (await store.FindAsync("page", "page-list-alpha", Ct))!;
                Assert.Equal(parent.Id, imported.Body.Blocks[1].Attrs!.Value.GetProperty("parentPageID").GetInt64());
                Assert.Equal(parent.Id, imported.Body.Blocks[3].Children[0].Attrs!.Value.GetProperty("parentPageID").GetInt64());
                Assert.Equal(parent.Id, imported.Body.Blocks[3].Children[1].Children[0].Attrs!.Value.GetProperty("parentPageID").GetInt64());
                Assert.All(imported.Body.Flatten().Where(block => block.Type == "core/page-list"), block => Assert.Empty(block.Children));
                Assert.Equal(-1, imported.Body.Blocks[^1].GetInt32("parentPageID"));
                Assert.False(imported.Body.Blocks[^1].Attrs!.Value.TryGetProperty("wpPendingNavigationTarget", out _));
                Assert.Equal(-1, imported.Body.Blocks[^3].GetInt32("parentPageID"));
                Assert.Equal("", (await target.GetRequiredService<IBlockRenderer>().RenderBlockAsync(imported.Body.Blocks[^1], null, Ct)).Html.Value);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(article.Body.Blocks[1].Attrs!.Value.GetRawText())!["elements"], JsonNode.Parse(imported.Body.Blocks[1].Attrs!.Value.GetRawText())!["elements"]));
                var expectedAppearance = JsonNode.Parse(article.Body.Blocks[1].Attrs!.Value.GetRawText())!.AsObject();
                var actualAppearance = JsonNode.Parse(imported.Body.Blocks[1].Attrs!.Value.GetRawText())!.AsObject();
                expectedAppearance.Remove("parentPageID");
                actualAppearance.Remove("parentPageID");
                Assert.True(JsonNode.DeepEquals(expectedAppearance, actualAppearance), expectedAppearance + " -> " + actualAppearance);
                Assert.Equal(0, imported.Body.Blocks[^2].GetInt32("parentPageID"));
                Assert.Equal("3px", imported.Body.Blocks[1].GetString("customPaddingLeft"));
                Assert.Contains("动态新增子页", (await target.GetRequiredService<IBlockRenderer>().RenderBlockAsync(imported.Body.Blocks[1], null, Ct)).Html.Value, StringComparison.Ordinal);
                if (round == 1)
                    break;
                transfer = await Export(target);
                // 再次导入分配新 ID；已存在的来源记录保留，验证不会误用同号旧页面。
                foreach (var item in transfer.Descendants("item"))
                {
                    item.Element(wp + "post_name")!.Value += "-round2";
                    item.Element("title")!.Value += "-round2";
                }
                if (round == 0)
                {
                    // 第二轮仍用固定的查询名称，移走第一轮记录以形成真实的新映射。
                    foreach (var item in (await store.QueryAsync(new ContentQuery { Types = ["page"], PageSize = ContentQuery.MaxPageSize }, Ct)).Items.Where(item => item.Slug.StartsWith("page-list-", StringComparison.Ordinal)))
                        await store.SaveAsync(item.ToDraft() with { Slug = item.Slug + "-old" }, Ct);
                    var old = (await store.FindAsync("post", "page-list-proof", Ct))!;
                    await store.SaveAsync(old.ToDraft() with { Slug = "page-list-proof-old" }, Ct);
                    foreach (var item in transfer.Descendants("item"))
                        item.Element(wp + "post_name")!.Value = item.Element(wp + "post_name")!.Value.Replace("-round2", "", StringComparison.Ordinal);
                }
            }
        }
    }

    private static async Task VerifyNavigationOverlaysWxrAsync(IServiceProvider services, NetPress.Testing.TestSite site)
    {
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var theme = services.GetRequiredService<NetPress.Shells.ShellDescriptor>().Theme;
        Assert.False(string.IsNullOrEmpty(theme));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        // scratch-wxr.json 的真实模板结构：公开 slug、area 和主题共同标识组件。
        const string plainBody = "<!-- wp:paragraph --><p>覆盖层验收文字</p><!-- /wp:paragraph -->";
        const string customBody = """
            <!-- wp:paragraph --><p>自定义覆盖层正文</p><!-- /wp:paragraph -->
            <!-- wp:image --><figure class="wp-block-image"><img src="https://example.org/overlay.png" alt="覆盖层图片"/></figure><!-- /wp:image -->
            <!-- wp:navigation {"overlayMenu":"always","overlay":"overlay-custom","showSubmenuIcon":false,"submenuVisibility":"always","layout":{"type":"flex","orientation":"vertical"}} -->
            <!-- wp:navigation-submenu {"label":"覆盖层内部导航","url":"/inside"} -->
            <!-- wp:navigation-link {"label":"始终可见子项","url":"/child"} /-->
            <!-- /wp:navigation-submenu -->
            <!-- /wp:navigation -->
            <!-- wp:navigation-overlay-close {"displayMode":"icon","text":"<strong>图标关闭</strong>"} /-->
            <!-- wp:navigation-overlay-close {"displayMode":"text","text":"文字关闭"} /-->
            <!-- wp:navigation-overlay-close {"displayMode":"both","text":"<strong>组合关闭</strong>"} /-->
            """;
        const string postBody = """
            <!-- wp:navigation {"overlayMenu":"always","overlay":"overlay-custom"} -->
            <!-- wp:navigation-link {"label":"桌面作者项","url":"/desktop"} /-->
            <!-- /wp:navigation -->
            """;
        XElement Item(long id, string slug, string body, string? owner, string? area = "navigation-overlay", string status = "publish") => new("item",
            new XElement("title", slug), new XElement(wp + "post_id", id), new XElement(wp + "post_type", "wp_template_part"),
            new XElement(wp + "post_name", slug), new XElement(wp + "status", status), new XElement(content + "encoded", new XCData(body)),
            owner is null ? null : new XElement("category", new XAttribute("domain", "wp_theme"), new XAttribute("nicename", owner), owner),
            area is null ? null : new XElement("category", new XAttribute("domain", "wp_template_part_area"), new XAttribute("nicename", area), area));
        var passwordItem = Item(9_000_006, "overlay-password", "<!-- wp:paragraph --><p>密码正文不得泄漏</p><!-- /wp:paragraph -->", theme);
        passwordItem.Add(new XElement(wp + "post_password", "secret"));
        var input = new XDocument(new XElement("rss", new XAttribute("version", "2.0"),
            new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement("title", "覆盖层迁移"), new XElement("link", "https://overlay.example.invalid"), new XElement(wp + "wxr_version", "1.2"),
                Item(9_000_001, "wp-custom-part", plainBody, theme),
                Item(9_000_002, "wp-custom-part", "<!-- wp:paragraph --><p>其他主题不得泄漏</p><!-- /wp:paragraph -->", "other-theme"),
                Item(9_000_003, "overlay-custom", customBody, theme),
                Item(9_000_004, "overlay-draft", plainBody, theme, status: "draft"),
                Item(9_000_005, "overlay-private", plainBody, theme, status: "private"), passwordItem,
                Item(9_000_007, "overlay-no-theme", plainBody, null),
                Item(9_000_008, "overlay-no-area", plainBody, theme, area: null),
                Item(9_000_009, "overlay-header", plainBody, theme, area: "header"),
                new XElement("item", new XElement("title", "覆盖层文章"), new XElement(wp + "post_id", 9_000_010),
                    new XElement(wp + "post_type", "post"), new XElement(wp + "post_name", "overlay-article"),
                    new XElement(wp + "status", "publish"), new XElement(content + "encoded", new XCData(postBody))))));
        async Task Import(XDocument document)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), Ct);
            Assert.Equal(7, report.Contents);
            Assert.Empty(report.Problems);
        }
        await Import(input);
        async Task<Content> Template(string slug, string? owner = null) =>
            Assert.IsType<Content>(await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug(owner ?? theme!, slug), Ct));
        var plain = await Template("wp-custom-part");
        Assert.NotEqual(plain.Id, (await Template("wp-custom-part", "other-theme")).Id);
        Assert.Equal(theme, plain.Fields[NavigationOverlayTemplate.ThemeField].GetString());
        Assert.Equal("wp-custom-part", plain.Fields[NavigationOverlayTemplate.SlugField].GetString());
        foreach (var slug in new[] { "overlay-no-theme", "overlay-no-area", "overlay-header" })
            Assert.Null(await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug(theme!, slug), Ct));
        async Task<AngleSharp.Dom.IDocument> Render(string reference) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(
            (await renderer.RenderBlockAsync(new Block
            {
                Type = "core/navigation",
                Attrs = JsonSerializer.SerializeToElement(new { overlay = reference, overlayMenu = "always" }),
                Children = [new Block { Type = "core/navigation-link", Attrs = JsonSerializer.SerializeToElement(new { label = "桌面作者项", url = "/desktop" }) }],
            }, cancellationToken: Ct)).Html.Value);
        foreach (var reference in new[] { "wp-custom-part", theme + "//wp-custom-part" })
        {
            var html = await Render(reference);
            Assert.Equal("覆盖层验收文字", html.QuerySelector("dialog p")!.TextContent);
            Assert.Equal("桌面作者项", html.QuerySelector("nav > ul .np-navigation-item__label")!.TextContent);
            Assert.Single(html.QuerySelectorAll("dialog > .np-navigation__close"));
        }
        foreach (var reference in new[] { "other-theme//wp-custom-part", "../wp-custom-part", "missing", "overlay-draft", "overlay-private", "overlay-password" })
        {
            var html = await Render(reference);
            Assert.Empty(html.QuerySelectorAll("dialog .np-navigation__overlay-content"));
            Assert.Single(html.QuerySelectorAll("dialog > .np-navigation__close"));
            Assert.Equal("桌面作者项", html.QuerySelector("nav > ul .np-navigation-item__label")!.TextContent);
        }
        async Task VerifyCustom(string slug)
        {
            var html = await Render(slug);
            Assert.Equal("自定义覆盖层正文", html.QuerySelector("dialog p")!.TextContent);
            Assert.Empty(html.QuerySelectorAll("dialog .np-navigation__close"));
            Assert.Single(html.QuerySelectorAll("dialog"));
            Assert.Equal("never", html.QuerySelector("dialog nav")!.GetAttribute("data-np-overlay"));
            Assert.Equal("覆盖层内部导航", html.QuerySelector("dialog nav .np-navigation-item__label")!.TextContent);
            Assert.NotNull(html.QuerySelector("dialog nav > ul.is-vertical"));
            Assert.Null(html.QuerySelector("dialog nav .np-navigation__toggle"));
            Assert.Equal("始终可见子项", html.QuerySelector("dialog nav .np-navigation__submenu-list a")!.TextContent);
            Assert.Equal("low", html.QuerySelector("dialog img")!.GetAttribute("fetchpriority"));
            var closes = html.QuerySelectorAll("dialog .np-navigation__custom-close");
            Assert.Equal(3, closes.Length);
            Assert.NotNull(closes[0].QuerySelector("svg"));
            Assert.Equal("", closes[0].TextContent);
            Assert.Equal("图标关闭", closes[0].GetAttribute("aria-label"));
            Assert.Null(closes[1].QuerySelector("svg"));
            Assert.Equal("文字关闭", closes[1].TextContent);
            Assert.False(closes[1].HasAttribute("aria-label"));
            Assert.NotNull(closes[2].QuerySelector("svg"));
            Assert.Equal("组合关闭", closes[2].QuerySelector("strong")!.TextContent);
        }
        await VerifyCustom("overlay-custom");

        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var output = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var channel = output.Root!.Element("channel")!;
        channel.Elements("item").Where(item => item.Element(wp + "post_type")?.Value != "wp_template_part" &&
            item.Element(wp + "post_name")?.Value != "overlay-article").Remove();
        var templates = channel.Elements("item").Where(item => item.Element(wp + "post_type")?.Value == "wp_template_part").ToArray();
        Assert.Equal(6, templates.Length);
        Assert.Equal(2, templates.Count(item => item.Element(wp + "post_name")!.Value == "wp-custom-part"));
        Assert.All(templates, item => Assert.Single(item.Elements("category"), category => category.Attribute("domain")?.Value == "wp_template_part_area" && category.Attribute("nicename")?.Value == "navigation-overlay"));
        Assert.Equal(2, templates.SelectMany(item => item.Elements("category")).Where(category => category.Attribute("domain")?.Value == "wp_theme").Select(category => category.Attribute("nicename")!.Value).Distinct().Count());
        var customExport = templates.Single(item => item.Element(wp + "post_name")!.Value == "overlay-custom").Element(content + "encoded")!.Value;
        var restoredCloses = new HtmlBlockConverter().Convert(customExport).Flatten().Where(block => block.Type == "core/navigation-overlay-close").ToArray();
        Assert.Equal(["icon", "text", "both"], restoredCloses.Select(block => block.GetString("displayMode")));
        Assert.Equal(["<strong>图标关闭</strong>", "文字关闭", "<strong>组合关闭</strong>"], restoredCloses.Select(block => block.GetString("text")));
        var article = channel.Elements("item").Single(item => item.Element(wp + "post_name")!.Value == "overlay-article");
        Assert.Contains("\"overlay\":\"overlay-custom\"", article.Element(content + "encoded")!.Value, StringComparison.Ordinal);
        foreach (var item in channel.Elements("item"))
        {
            item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            item.Element(wp + "post_name")!.Value += "-public";
            item.Element("title")!.Value += "-public";
            item.Element(content + "encoded")!.Value = item.Element(content + "encoded")!.Value.Replace("overlay-custom", "overlay-custom-public", StringComparison.Ordinal);
        }
        await Import(output);
        await VerifyCustom("overlay-custom-public");
        var restoredArticle = (await contents.FindAsync("post", "overlay-article-public", Ct))!;
        Assert.Equal("overlay-custom-public", Assert.Single(restoredArticle.Body.Blocks).GetString("overlay"));
        Assert.Equal(theme, (await Template("wp-custom-part-public")).Fields[NavigationOverlayTemplate.ThemeField].GetString());
        Assert.NotEqual((await Template("wp-custom-part-public")).Id, (await Template("wp-custom-part-public", "other-theme")).Id);

        var users = await TestUsers.CreateAsync(site, Ct);
        var custom = await Template("overlay-custom");
        var collection = $"/api/v1/content/{NavigationOverlayTemplate.Type}";
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, collection, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, collection, users.Admin, cancellationToken: Ct)).StatusCode);
        foreach (var user in new[] { users.Editor, users.Author })
        {
            var route = $"/api/v1/admin/themes/{theme}/navigation-overlays/overlay-custom";
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, route, user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", route, new { body = custom.Body, version = custom.Version }, user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, collection, user, cancellationToken: Ct)).StatusCode);
            var contentRoute = $"/api/v1/content/{NavigationOverlayTemplate.Type}/{custom.Id}";
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, contentRoute, user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", contentRoute, new { title = "越权修改", version = custom.Version }, user, cancellationToken: Ct)).StatusCode);
        }
        Assert.Equal(custom.Version, (await contents.GetAsync(custom.Id, Ct))!.Version);
    }

    [Fact]
    public async Task WordPress导航配色经公开正文往返且常开层级无需按钮()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], configure: null, theme: "twentytwentyfive",
            themesPath: SiteFactory.BundledThemesPath, cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        const string markup = """
            <!-- wp:navigation {"ariaLabel":"主题预设","overlayMenu":"mobile","overlayTextColor":"base","overlayBackgroundColor":"accent-4"} -->
            <!-- wp:navigation-submenu {"label":"弹出菜单","url":"/popup"} -->
            <!-- wp:navigation-link {"label":"弹出子项","url":"/popup-child"} /-->
            <!-- /wp:navigation-submenu -->
            <!-- /wp:navigation -->
            <!-- wp:navigation {"ariaLabel":"自定义配色","overlayMenu":"never","submenuVisibility":"always","layout":{"type":"flex","orientation":"vertical"},"customOverlayTextColor":"#203050","customOverlayBackgroundColor":"#503aa8"} -->
            <!-- wp:navigation-submenu {"label":"常开菜单","url":"/parent"} -->
            <!-- wp:navigation-link {"label":"常开子项","url":"/child"} /-->
            <!-- wp:navigation-submenu {"label":"下级菜单","url":"/nested"} -->
            <!-- wp:navigation-link {"label":"深层子项","url":"/deep"} /-->
            <!-- /wp:navigation-submenu -->
            <!-- /wp:navigation-submenu -->
            <!-- /wp:navigation -->
            <!-- wp:navigation {"ariaLabel":"不可用配色","overlayMenu":"never","overlayTextColor":"accent-4);color:hotpink","customOverlayBackgroundColor":"url(https://example.invalid/injected)"} -->
            <!-- wp:navigation-link {"label":"安全链接","url":"/safe"} /-->
            <!-- /wp:navigation -->
            """;
        var input = new XDocument(new XElement("rss", new XAttribute("version", "2.0"),
            new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content),
            new XElement("channel", new XElement("title", "导航配色迁移"), new XElement("link", "https://example.invalid"),
                new XElement(wp + "wxr_version", "1.2"), new XElement("item", new XElement("title", "访客导航"),
                    new XElement(wp + "post_id", 9_100_001), new XElement(wp + "post_type", "page"),
                    new XElement(wp + "post_name", "navigation-colors"), new XElement(wp + "status", "publish"),
                    new XElement(content + "encoded", new XCData(markup))))));

        async Task ImportAndVerify(XDocument document, string slug)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions(), Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            var page = Assert.IsType<Content>(await contents.FindAsync("page", slug, Ct));
            Assert.Equal("base", page.Body.Blocks[0].GetString("overlayTextColor"));
            Assert.Equal("accent-4", page.Body.Blocks[0].GetString("overlayBackgroundColor"));
            Assert.False(page.Body.Blocks[0].NeedsReview);
            Assert.Equal("#203050", page.Body.Blocks[1].GetString("customOverlayTextColor"));
            Assert.Equal("#503aa8", page.Body.Blocks[1].GetString("customOverlayBackgroundColor"));
            Assert.False(page.Body.Blocks[1].NeedsReview);

            var response = await site.SendAsync("/" + slug, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var html = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(response.Body);
            var preset = Assert.Single(html.QuerySelectorAll("nav[aria-label='主题预设']"));
            Assert.Contains("--np-navigation-popup-text:var(--np-color-base);", preset.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("--np-navigation-popup-background:var(--np-color-accent-4);", preset.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Single(preset.QuerySelectorAll("dialog.np-navigation__dialog > button.np-navigation__close"));
            Assert.Single(preset.QuerySelectorAll(".np-navigation__toggle"));

            var always = Assert.Single(html.QuerySelectorAll("nav[aria-label='自定义配色']"));
            Assert.Contains("--np-navigation-popup-text:#203050;", always.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("--np-navigation-popup-background:#503aa8;", always.GetAttribute("style"), StringComparison.Ordinal);
            Assert.NotNull(always.QuerySelector("ul.np-navigation__list.is-vertical"));
            Assert.Empty(always.QuerySelectorAll("button, [hidden], [inert], a[aria-hidden='true']"));
            Assert.Equal(2, always.QuerySelectorAll(".np-navigation__always-indicator[aria-hidden='true']").Length);
            var submenus = always.QuerySelectorAll("li.np-navigation-submenu--always > ul.np-navigation__submenu-list");
            Assert.Equal(2, submenus.Length);
            Assert.Equal("/child", submenus[0].QuerySelector("a")!.GetAttribute("href"));
            var deepLink = Assert.Single(submenus[1].QuerySelectorAll("a"));
            Assert.Equal("/deep", deepLink.GetAttribute("href"));
            Assert.Equal("深层子项", deepLink.TextContent);

            var invalid = Assert.Single(html.QuerySelectorAll("nav[aria-label='不可用配色']"));
            Assert.DoesNotContain("--np-navigation-popup-", invalid.OuterHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("hotpink", invalid.OuterHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("example.invalid", invalid.OuterHtml, StringComparison.Ordinal);
        }

        await ImportAndVerify(input, "navigation-colors");

        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var output = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var items = output.Root!.Element("channel")!.Elements("item");
        var exported = Assert.Single(items, item => item.Element(wp + "post_name")?.Value == "navigation-colors");
        items.Where(item => item != exported).Remove();
        exported.Elements(wp + "postmeta").Remove();
        exported.Element(wp + "post_name")!.Value = "navigation-colors-public";
        Assert.DoesNotContain("np-navigation__", exported.Element(content + "encoded")!.Value, StringComparison.Ordinal);
        await ImportAndVerify(output, "navigation-colors-public");
    }

    /// <summary>为同一迁移站点登记可读取非空、空及缺失值的公开字段。</summary>
    public sealed class NavigationFieldsPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.ContentTypes.Modify("post", type => type.Fields(fields =>
            {
                foreach (var name in new[] { "nav_url", "nav_empty", "nav_missing" })
                    fields.Add(new FieldDefinition { Name = name, Label = name, Type = FieldTypes.Text });
            }));
        }
    }

    [Fact]
    public async Task 导出的WXR导回来一字不差再导一份WordPress文件也能转()
    {
        // —— 步骤：站点 A 准备内容 ——
        await using var sourceFactory = new SiteFactory();
        await using var source = await sourceFactory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var sourceUsers = await TestUsers.CreateAsync(source, Ct);
        var authorId = sourceUsers.Author.GetUserId()!.Value;
        string body;
        string mediaUrl;
        long sourceCoverId;
        long importedCoverId;
        const string description = "封面描述 &amp; & <strong>原样保留</strong>\n第二行 ]]> 结束";
        DateTimeOffset replyAt;
        await using (var scope = source.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var tech = (await terms.SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech", Description = "技术文章" }, Ct)).Term!;
            var dotnet = (await terms.SaveAsync(new TermDraft("category") { Name = "dotnet", Slug = "dotnet", ParentId = tech.Id }, Ct)).Term!;
            var news = (await terms.SaveAsync(new TermDraft("tag") { Name = "新闻", Slug = "news" }, Ct)).Term!;

            var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var cover = (await media.UploadAsync(new MediaUpload { FileName = "cover.png", Content = new MemoryStream(ApiClient.Pixel), Title = "封面", Alt = "封面图", Caption = "一张封面", Description = description, AuthorId = authorId }, Ct)).Item!;
            mediaUrl = source.Shell.Services.GetRequiredService<ISiteInfo>().Current.Absolute(cover.Url);
            sourceCoverId = cover.Id;

            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var tree = BlockTree.Parse($$"""
                { "v": 1, "blocks": [
                  { "id": "p1", "type": "core/paragraph", "attrs": { "text": "第一段 <strong>加粗</strong>" } },
                  { "id": "h1", "type": "core/heading", "attrs": { "text": "二级标题", "level": 2 } },
                  { "id": "i1", "type": "core/image", "attrs": { "media": {{cover.Id}}, "src": "{{mediaUrl}}", "alt": "封面图" } },
                  { "id": "l1", "type": "core/list", "attrs": { "ordered": true }, "children": [ { "type": "core/list-item", "attrs": { "text": "甲" } }, { "type": "core/list-item", "attrs": { "text": "乙" } } ] }
                ] }
                """);
            var post = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "Hello World",
                Slug = "hello-world",
                Status = ContentStatus.Published,
                Excerpt = "摘要",
                Body = tree,
                Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [dotnet.Id], ["tag"] = [news.Id] },
                FeaturedMediaId = cover.Id,
                AuthorId = authorId,
                Sticky = true,
                Password = "open-sesame",
                PublishedAt = new DateTimeOffset(2025, 10, 26, 2, 0, 0, TimeSpan.Zero),
            }, Ct)).Content!;
            body = post.Body.ToJson();
            _ = await media.AttachAsync(cover.Id, post.Id, Ct);

            var parent = (await contents.SaveAsync(new ContentDraft("page") { Title = "关于", Slug = "about", Status = ContentStatus.Published, Body = BlockTree.FromText("关于我们"), AuthorId = authorId }, Ct)).Content!;
            Assert.False((await contents.SaveAsync(new ContentDraft("page") { Title = "团队", Slug = "team", Status = ContentStatus.Draft, ParentId = parent.Id, AuthorId = authorId }, Ct)).Vetoed);

            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var first = (await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "访客甲", AuthorEmail = "a@example.com", AuthorUrl = "https://a.example.com", Body = "沙发", Status = CommentStatus.Approved, IpAddress = "203.0.113.9" }, Ct)).Comment!;
            var reply = (await comments.SaveAsync(new CommentDraft(post.Id) { UserId = authorId, Body = "谢谢", Status = CommentStatus.Approved, ParentId = first.Id }, Ct)).Comment!;
            replyAt = new DateTimeOffset(2025, 10, 27, 8, 30, 0, TimeSpan.Zero);
            Assert.False((await comments.SaveAsync(reply.ToDraft() with { CreatedAt = replyAt }, Ct)).Vetoed);
            Assert.False((await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "访客乙", AuthorEmail = "b@example.com", Body = "待审", Status = CommentStatus.Pending }, Ct)).Vetoed);
            // 评论可以事后改挂到更新的父评论。关闭附件讨论后，这段历史仍属于附件。
            var coverReply = (await comments.SaveAsync(new CommentDraft(cover.Id) { Imported = true, AuthorName = "读者乙", AuthorEmail = "reply@example.com", Body = "封面回复", Status = CommentStatus.Pending }, Ct)).Comment!;
            var coverRoot = (await comments.SaveAsync(new CommentDraft(cover.Id) { Imported = true, AuthorName = "读者甲", AuthorEmail = "reader@example.com", Body = "封面留言", Status = CommentStatus.Approved }, Ct)).Comment!;
            Assert.False((await comments.SaveAsync(coverReply.ToDraft() with { ParentId = coverRoot.Id }, Ct)).Vetoed);
            var coverContent = (await contents.GetAsync(cover.Id, Ct))!;
            Assert.False((await contents.SaveAsync(coverContent.ToDraft() with { CommentsOpen = false }, Ct)).Vetoed);
        }

        // —— 步骤：导出（服务与 REST） ——
        string wxr;
        await using (var scope = source.CreateScope())
        {
            using var buffer = new MemoryStream();
            var count = await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            Assert.Equal(4, count);   // 文章、两个页面、一个附件
            wxr = Encoding.UTF8.GetString(buffer.ToArray());
        }

        Assert.Contains("<wp:wxr_version>1.2</wp:wxr_version>", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:post_type><![CDATA[attachment]]></wp:post_type>", wxr, StringComparison.Ordinal);
        Assert.Contains($"<wp:attachment_url><![CDATA[{mediaUrl}]]></wp:attachment_url>", wxr, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:heading -->", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:meta_key><![CDATA[_netpress_blocks]]></wp:meta_key>", wxr, StringComparison.Ordinal);
        Assert.Contains("<category domain=\"category\" nicename=\"dotnet\"><![CDATA[dotnet]]></category>", wxr, StringComparison.Ordinal);
        Assert.Contains("<category domain=\"post_tag\" nicename=\"news\"><![CDATA[新闻]]></category>", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:category_parent><![CDATA[tech]]></wp:category_parent>", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:post_password><![CDATA[open-sesame]]></wp:post_password>", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:is_sticky>1</wp:is_sticky>", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:comment_author_IP><![CDATA[203.0.113.9]]></wp:comment_author_IP>", wxr, StringComparison.Ordinal);
        Assert.Equal(5, CountOf(wxr, "<wp:comment>"));
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace excerptNamespace = "http://wordpress.org/export/1.2/excerpt/";
        var exportedCover = XDocument.Parse(wxr).Descendants("item").Single(static item => item.Element("title")?.Value == "封面");
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        Assert.Equal("closed", exportedCover.Element(wpNamespace + "comment_status")!.Value);
        Assert.Equal(2, exportedCover.Elements(wpNamespace + "comment").Count());
        Assert.Equal(description, exportedCover.Element(contentNamespace + "encoded")!.Value);
        Assert.Equal("一张封面", exportedCover.Element(excerptNamespace + "encoded")!.Value);

        var download = await ApiClient.GetAsync(source, "/api/v1/admin/export?content=post&post_status=published&cat=dotnet", sourceUsers.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, download.StatusCode);
        Assert.StartsWith("application/xml", download.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains(".WordPress.", download.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, CountOf(download.Body, "<item>"));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(source, "/api/v1/admin/export", sourceUsers.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.GetAsync(source, "/api/v1/admin/export?content=nope", sourceUsers.Admin, cancellationToken: Ct)).StatusCode);

        // —— 步骤：站点 B 导入（附件由假下载器给） ——
        await using var targetFactory = new SiteFactory();
        var fetcher = new FakeFetcher(ApiClient.Pixel);
        await using var target = await targetFactory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], configure: null, theme: null, themesPath: null, install: true, Ct,
            hostServices: services => services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<IAttachmentFetcher>(fetcher))));
        var targetUsers = await TestUsers.CreateAsync(target, Ct);

        WxrImportReport report;
        await using (var scope = target.CreateScope())
        {
            var importer = scope.ServiceProvider.GetRequiredService<IWxrImporter>();
            var inspection = await importer.InspectAsync(new MemoryStream(Encoding.UTF8.GetBytes(wxr)), Ct);
            Assert.Equal(["author"], inspection.Authors.Select(static a => a.Login));
            Assert.Equal((1, 2, 1, 5, 4), (inspection.Posts, inspection.Pages, inspection.Attachments, inspection.Comments, inspection.Terms));   // 术语含站点自带的「未分类」

            report = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(wxr)), new WxrImportOptions { FetchAttachments = true, FallbackAuthorId = targetUsers.Admin.GetUserId() }, Ct);
        }

        Assert.Empty(report.Problems);
        Assert.Equal((3, 1, 5, 3, 0, 0), (report.Contents, report.Media, report.Comments, report.Terms, report.Users, report.Skipped));   // author 在站点 B 已有同名用户，不另建
        Assert.Equal([mediaUrl], fetcher.Requested);

        await using (var scope = target.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var post = await contents.FindAsync("post", "hello-world", Ct);
            Assert.NotNull(post);
            Assert.Equal(("Hello World", "摘要", ContentStatus.Published, true, "open-sesame", new DateTimeOffset(2025, 10, 26, 2, 0, 0, TimeSpan.Zero)), (post.Title, post.Excerpt, post.Status, post.Sticky, post.Password, post.PublishedAt));
            Assert.Equal(targetUsers.Author.GetUserId(), post.AuthorId);

            var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var cover = await media.GetAsync(post.FeaturedMediaId!.Value, Ct);
            Assert.NotNull(cover);
            importedCoverId = cover.Id;
            Assert.False(cover.CommentsOpen);
            var coverComments = await scope.ServiceProvider.GetRequiredService<ICommentStore>().QueryAsync(new CommentQuery { ContentId = cover.Id }, Ct);
            Assert.Equal(2, coverComments.Total);
            var coverRoot = Assert.Single(coverComments.Items, static comment => comment.Body == "封面留言");
            var coverReply = Assert.Single(coverComments.Items, static comment => comment.Body == "封面回复");
            Assert.Equal(CommentStatus.Approved, coverRoot.Status);
            Assert.Equal(CommentStatus.Pending, coverReply.Status);
            Assert.Equal(coverRoot.Id, coverReply.ParentId);
            Assert.Equal(("封面", "封面图", "一张封面", post.Id), (cover.Title, cover.Alt, cover.Caption, cover.AttachedTo));
            Assert.Equal(description, cover.Description);
            Assert.True((await contents.GetAsync(cover.Id, Ct))!.Body.IsEmpty);
            var newUrl = target.Shell.Services.GetRequiredService<ISiteInfo>().Current.Absolute(cover.Url);
            // 区块树一字不差，只有图片地址与媒体 ID 换成了本站的
            Assert.Equal(body.Replace(mediaUrl, newUrl, StringComparison.Ordinal).Replace($"\"media\":{sourceCoverId}", $"\"media\":{cover.Id}", StringComparison.Ordinal), post.Body.ToJson());

            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var attached = await terms.ForContentAsync(post.Id, Ct);
            Assert.Equal(["dotnet"], attached["category"].Select(static t => t.Slug));
            Assert.Equal(["news"], attached["tag"].Select(static t => t.Slug));
            var dotnet = await terms.FindAsync("category", "dotnet", Ct);
            Assert.Equal("tech", (await terms.GetAsync(dotnet!.ParentId!.Value, Ct))!.Slug);

            var team = await contents.FindAsync("page", "team", Ct);
            Assert.Equal((await contents.FindAsync("page", "about", Ct))!.Id, team!.ParentId);
            Assert.Equal(ContentStatus.Draft, team.Status);

            var comments = await scope.ServiceProvider.GetRequiredService<ICommentStore>().QueryAsync(new CommentQuery { ContentId = post.Id, PageSize = 10 }, Ct);
            Assert.Equal(3, comments.Total);
            var first = comments.Items.Single(static c => c.AuthorName == "访客甲");
            var reply = comments.Items.Single(static c => c.ParentId is not null);
            Assert.Equal((CommentStatus.Approved, "https://a.example.com", "203.0.113.9", first.Id), (first.Status, first.AuthorUrl, first.AuthorIp, reply.ParentId));
            Assert.Equal(replyAt, reply.CreatedAt);
            Assert.Equal(targetUsers.Author.GetUserId(), reply.UserId);
            Assert.Equal(CommentStatus.Pending, comments.Items.Single(static c => c.AuthorName == "访客乙").Status);
        }

        var rendered = await target.SendAsync("/hello-world", Ct);
        Assert.Equal(StatusCodes.Status200OK, rendered.StatusCode);
        Assert.Contains("post-password-form", rendered.Body, StringComparison.Ordinal);   // 密码保护也一起过来了

        // —— 步骤：再导一次全部跳过 ——
        await using (var scope = target.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var cover = (await contents.GetAsync(importedCoverId, Ct))!;
            Assert.False((await contents.SaveAsync(cover.ToDraft() with { CommentsOpen = true }, Ct)).Vetoed);
            var again = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(wxr)), new WxrImportOptions { FetchAttachments = true }, Ct);
            Assert.Equal((0, 0, 0, 4), (again.Contents, again.Media, again.Comments, again.Skipped));
            using var output = new MemoryStream();
            await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = MediaContentType.Name }, Ct);
            var attachment = Assert.Single(XDocument.Parse(Encoding.UTF8.GetString(output.ToArray())).Descendants("item"));
            Assert.Equal("open", attachment.Element(wpNamespace + "comment_status")!.Value);
            Assert.Equal(2, attachment.Elements(wpNamespace + "comment").Count());
            Assert.Equal([mediaUrl], fetcher.Requested);   // 没再下载
        }

        // —— 步骤：导一份 WordPress 导出的文件（Gutenberg 注释块 + 经典 HTML + 菜单项 + 同步 / 不同步样板） ——
        await using (var scope = target.CreateScope())
        {
            var importer = scope.ServiceProvider.GetRequiredService<IWxrImporter>();
            Assert.Equal("文件不是 WordPress 导出文件（WXR）：没有 rss/channel。", (await Assert.ThrowsAsync<WxrFormatException>(() => importer.InspectAsync(new MemoryStream("<html/>"u8.ToArray()), Ct))).Message);

            var editorId = targetUsers.Editor.GetUserId()!.Value;
            var result = await importer.ImportAsync(
                new MemoryStream(Encoding.UTF8.GetBytes(WordPressSample)),
                new WxrImportOptions { Authors = new Dictionary<string, WxrAuthorAssignment> { ["wpadmin"] = new() { ExistingUserId = editorId }, ["guest"] = new() { CreateUserName = "guest-writer" } }, FallbackAuthorId = targetUsers.Admin.GetUserId() },
                Ct);
            Assert.Equal((4, 1, 1), (result.Contents, result.Comments, result.Users));
            Assert.Contains("跳过 1 个导航菜单项（菜单不随 WXR 导入，请在「外观 → 菜单」里重建）。", result.Problems);
            Assert.Contains("没有勾选「下载并导入文件附件」，跳过 1 个附件；正文里的图片仍指向原站。", result.Problems);

            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var blocks = await contents.FindAsync("post", "block-post", Ct);
            Assert.NotNull(blocks);
            Assert.Equal(editorId, blocks.AuthorId);
            Assert.Equal(["core/heading", "core/paragraph", "core/list", "core/list-item", "core/list-item", "core/image", "acme/callout", "core/paragraph", "core/paragraph", PatternContent.RefBlock], blocks.Body.Flatten().Select(static b => b.Type));
            var callout = Assert.Single(blocks.Body.Blocks, static block => block.Type == "acme/callout");
            Assert.Equal("warning", callout.GetString("tone"));
            Assert.Equal(["第一条", "第二条"], callout.Children.Select(static child => child.GetString("text")));
            Assert.Equal(["<div class=\"acme-callout\" onclick=\"bad()\"><strong>小心</strong>", "<em>补充</em>", "<span>结束</span></div>"],
                callout.Attrs!.Value.GetProperty("_netpressWpMarkup").EnumerateArray().Select(static part => part.GetString()!.Trim()));

            // wp_block → 样板（文件里排在文章后面，也先导进来）：wp:block 的 ref 换成本站样板的 ID，wp_pattern_sync_status 与样板分类跟着走
            var card = await contents.FindAsync(PatternContent.Type, "contact-card", Ct);
            Assert.NotNull(card);
            Assert.Equal(card.Id, blocks.Body.Blocks[^1].GetInt32("ref"));
            Assert.True(PatternContent.IsSynced(card));
            Assert.Equal(["contact"], (await scope.ServiceProvider.GetRequiredService<ITermStore>().ForContentAsync(card.Id, Ct))[PatternContent.CategoryTaxonomy].Select(static t => t.Slug));
            Assert.False(PatternContent.IsSynced((await contents.FindAsync(PatternContent.Type, "notice", Ct))!));
            Assert.Equal(3, blocks.Body.Blocks[0].GetInt32("level"));
            Assert.Equal("https://old.example.com/wp-content/uploads/2024/01/photo.jpg", blocks.Body.Blocks[3].GetString("src"));
            Assert.Equal("配图", blocks.Body.Blocks[3].GetString("caption"));
            Assert.Equal(new DateTimeOffset(2024, 1, 15, 2, 30, 0, TimeSpan.Zero), blocks.PublishedAt);
            Assert.Equal(["wordpress"], (await scope.ServiceProvider.GetRequiredService<ITermStore>().ForContentAsync(blocks.Id, Ct))["category"].Select(static t => t.Slug));

            var classic = await contents.FindAsync("post", "classic-post", Ct);
            Assert.NotNull(classic);
            Assert.Equal((await scope.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync("guest-writer", Ct))!.Id, classic.AuthorId);
            Assert.Equal(["core/paragraph", "core/paragraph", "core/embed", "core/quote"], classic.Body.Blocks.Select(static b => b.Type));
            Assert.Equal("第二段<br>换行", classic.Body.Blocks[1].GetString("text"));
            Assert.Equal("youtube", classic.Body.Blocks[2].GetString("provider"));
            Assert.Equal("引文", classic.Body.Blocks[3].GetString("text"));

            var comment = Assert.Single((await scope.ServiceProvider.GetRequiredService<ICommentStore>().QueryAsync(new CommentQuery { ContentId = classic.Id }, Ct)).Items);
            Assert.Equal(("老读者", CommentStatus.Approved, new DateTimeOffset(2024, 1, 16, 1, 0, 0, TimeSpan.Zero)), (comment.AuthorName, comment.Status, comment.CreatedAt));

            using var buffer = new MemoryStream();
            await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            var document = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            XNamespace wp = "http://wordpress.org/export/1.2/";
            var item = Assert.Single(document.Descendants("item"), item => item.Element(wp + "post_name")?.Value == "block-post");
            var html = item.Element(contentNamespace + "encoded")!.Value;
            Assert.Contains("<!-- wp:acme/callout {\"tone\":\"warning\"} -->", html, StringComparison.Ordinal);
            Assert.Contains("<!-- /wp:acme/callout -->", html, StringComparison.Ordinal);
            Assert.DoesNotContain("_netpressWpMarkup", html, StringComparison.Ordinal);
            using var parsed = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
            var shell = Assert.Single(parsed.QuerySelectorAll("div.acme-callout"));
            Assert.Null(shell.GetAttribute("onclick"));
            Assert.Equal(["小心", "第一条", "补充", "第二条", "结束"], shell.Children.Select(static child => child.TextContent));
            var publicCallout = Assert.Single(new HtmlBlockConverter().Convert(html).Blocks, static block => block.Type == "acme/callout");
            Assert.Equal([("core/paragraph", "第一条"), ("core/paragraph", "第二条")], publicCallout.Children.Select(static child => (child.Type, child.GetString("text"))));

            await VerifyPostFormatsWxrAsync(scope.ServiceProvider, [blocks.Id, classic.Id], document);
        }

        // 原生 WordPress 的形式术语贯通 Aurora 单篇、归档卡片和分页；标准文章与页面不混入引语归档。
        var quote = await target.SendAsync("/block-post", Ct);
        Assert.Equal(StatusCodes.Status200OK, quote.StatusCode);
        Assert.Contains("<article class=\"entry format-quote\">", quote.Body, StringComparison.Ordinal);
        var standard = await target.SendAsync("/hello-world", Ct);
        Assert.Contains("<article class=\"entry format-standard\">", standard.Body, StringComparison.Ordinal);
        var page = await target.SendAsync("/about", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.DoesNotContain("format-", page.Body, StringComparison.Ordinal);

        var archive = await target.SendAsync("/type/quote/", Ct);
        Assert.Equal(StatusCodes.Status200OK, archive.StatusCode);
        Assert.Contains("taxonomy-post-format term-post-format-quote", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<article class=\"card format-quote\">", archive.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/classic-post\"", archive.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/type/quote/page/2\"", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/hello-world\"", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/about\"", archive.Body, StringComparison.Ordinal);
        var next = await target.SendAsync("/type/quote/page/2", Ct);
        Assert.Equal(StatusCodes.Status200OK, next.StatusCode);
        Assert.Contains("<article class=\"card format-quote\">", next.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/block-post\"", next.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/classic-post\"", next.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status404NotFound, (await target.SendAsync("/type/quote/page/3", Ct)).StatusCode);

        // —— 步骤：WXR 中的附件地址不可信，真实 HTTP 重定向也不能绕过内网检查 ——
        // 同一目标站再勾选下载附件，验证描述、独立图注和重复导入的边界。
        await using (var scope = target.CreateScope())
        {
            await VerifyAttachmentDescriptionAsync(scope.ServiceProvider, fetcher, targetUsers.Admin.GetUserId());
            await VerifyFootnotesWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifyDecorativeImagesWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifyDuotoneImagesWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifyLightboxImagesWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifyGroupsWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifySpacersWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifyGalleriesWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
            await VerifyCoversWxrAsync(scope.ServiceProvider, targetUsers.Admin.GetUserId());
        }

        await 验证附件下载的连接边界与正文超时Async();
    }

    /// <summary>在同一导入站点验证 WordPress 形式声明、重复项去重与再次导入的幂等性。</summary>
    private static async Task VerifyPostFormatsWxrAsync(IServiceProvider services, IReadOnlyList<long> postIds, XDocument document)
    {
        var terms = services.GetRequiredService<ITermStore>();
        var quote = await terms.FindAsync(PostFormats.Taxonomy, "post-format-quote", Ct);
        Assert.NotNull(quote);
        foreach (var id in postIds)
            Assert.Equal(quote.Id, Assert.Single((await terms.ForContentAsync(id, Ct))[PostFormats.Taxonomy]).Id);

        XNamespace wp = "http://wordpress.org/export/1.2/";
        var declaration = Assert.Single(document.Descendants(wp + "term"), term => term.Element(wp + "term_taxonomy")?.Value == "post_format");
        Assert.Equal("post-format-quote", declaration.Element(wp + "term_slug")!.Value);
        foreach (var slug in new[] { "block-post", "classic-post" })
        {
            var item = document.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == slug);
            var format = Assert.Single(item.Elements("category"), term => term.Attribute("domain")?.Value == "post_format");
            Assert.Equal("post-format-quote", format.Attribute("nicename")!.Value);
        }
        Assert.DoesNotContain(document.Descendants("category"), term => term.Attribute("domain")?.Value == PostFormats.Taxonomy);
        var again = await services.GetRequiredService<IWxrImporter>().ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(WordPressSample)), new WxrImportOptions(), Ct);
        Assert.Equal(0, again.Contents);
        Assert.Equal(0, again.Terms);
        foreach (var id in postIds)
            Assert.Equal(quote.Id, Assert.Single((await terms.ForContentAsync(id, Ct))[PostFormats.Taxonomy]).Id);
        var router = services.GetRequiredService<IPermalinkRouter>();
        Assert.Equal("/type/quote", router.TermArchiveFor(PostFormats.Taxonomy, quote.Slug));
        Assert.Equal("/type/quote/page/2", router.TermArchiveFor(PostFormats.Taxonomy, quote.Slug, 2));
        await services.GetRequiredService<ISiteOptions>().SaveReadingAsync(new ReadingSettings { PostsPerPage = 1 }, Ct);
    }

    /// <summary>封面与图片盖字、嵌套文字、遮罩取色来源及视频在去除本站元数据后仍按 WordPress 保存格式往返。</summary>
    private static async Task VerifyCoversWxrAsync(IServiceProvider services, long? authorId)
    {
        var converter = new HtmlBlockConverter();
        var source = """
            <!-- wp:cover {"url":"https://old.example/cover.png","id":15,"alt":"山湖","dimRatio":50,"minHeight":100,"minHeightUnit":"vh","align":"wide","contentPosition":"top left","focalPoint":{"x":0.25,"y":0.8},"style":{"color":{"duotone":["#dddddd","#222222"],"text":"#ffffff"}}} -->
            <div class="wp-block-cover alignwide"><img class="wp-block-cover__image-background wp-image-15" alt="山湖" src="https://old.example/cover.png" data-object-fit="cover"/><span aria-hidden="true" class="wp-block-cover__background has-background-dim"></span><div class="wp-block-cover__inner-container"><!-- wp:paragraph {"style":{"typography":{"textAlign":"center"}},"fontSize":"large"} --><p class="has-text-align-center has-large-font-size">图注<strong>富文字</strong><a href="https://example.org">链接</a></p><!-- /wp:paragraph --><!-- wp:group {"tagName":"section"} --><section class="wp-block-group"><!-- wp:heading --><h2 class="wp-block-heading">嵌套标题</h2><!-- /wp:heading --></section><!-- /wp:group --></div></div>
            <!-- /wp:cover -->
            <!-- wp:cover --><div class="wp-block-cover"><span aria-hidden="true" class="wp-block-cover__background has-background-dim-100 has-background-dim"></span><div class="wp-block-cover__inner-container"></div></div><!-- /wp:cover -->
            <!-- wp:cover {"customOverlayColor":"#123456","isUserOverlayColor":true,"customGradient":"linear-gradient(120deg,#113355 0%,#eeaabb 100%)","dimRatio":70,"isDark":false,"tagName":"header"} --><header class="wp-block-cover is-light"><span aria-hidden="true" class="wp-block-cover__background has-background-dim-70 has-background-dim has-background-gradient" style="background-color:#123456;background:linear-gradient(120deg,#113355 0%,#eeaabb 100%)"></span><div class="wp-block-cover__inner-container"><!-- wp:paragraph --><p>渐变封面</p><!-- /wp:paragraph --></div></header><!-- /wp:cover -->
            <!-- wp:cover {"url":"https://example.org/video.mp4","backgroundType":"video","dimRatio":0,"focalPoint":{"x":0.3,"y":0.6}} --><div class="wp-block-cover"><video class="wp-block-cover__video-background intrinsic-ignore" autoplay muted loop playsinline src="https://example.org/video.mp4" poster="https://old.example/poster.png?x=1&amp;y=2" data-object-fit="cover"></video><div class="wp-block-cover__inner-container"><!-- wp:paragraph --><p>视频盖字</p><!-- /wp:paragraph --></div></div><!-- /wp:cover -->
            <!-- wp:cover {"url":"https://example.org/repeat.png","alt":"纹理","hasParallax":true,"isRepeated":true,"overlayColor":"accent","gradient":"vivid-cyan-blue-to-vivid-purple","dimRatio":30} --><div class="wp-block-cover has-parallax is-repeated"><div class="wp-block-cover__image-background has-parallax is-repeated" style="background-image:url(https://example.org/repeat.png)"></div><div class="wp-block-cover__inner-container"></div></div><!-- /wp:cover -->
            <!-- wp:cover {"useFeaturedImage":true,"customOverlayColor":"#eadfc9","isUserOverlayColor":false,"isDark":false,"dimRatio":50} --><div class="wp-block-cover is-light"><span aria-hidden="true" class="wp-block-cover__background has-background-dim" style="background-color:#eadfc9"></span><div class="wp-block-cover__inner-container"></div></div><!-- /wp:cover -->
            <!-- wp:cover {"url":"https://www.youtube.com/watch?v=abcdefghijk","dimRatio":50,"backgroundType":"embed-video","contentPosition":"bottom right"} --><div class="wp-block-cover has-custom-content-position is-position-bottom-right"><figure class="wp-block-cover__video-background wp-block-cover__embed-background wp-block-embed"><div class="wp-block-embed__wrapper">https://www.youtube.com/watch?v=abcdefghijk</div></figure><span aria-hidden="true" class="wp-block-cover__background has-background-dim"></span><div class="wp-block-cover__inner-container"><!-- wp:paragraph --><p>YouTube 盖字</p><!-- /wp:paragraph --></div></div><!-- /wp:cover -->
            <!-- wp:cover {"url":"https://vimeo.com/123456789","dimRatio":50,"backgroundType":"embed-video"} --><div class="wp-block-cover"><figure class="wp-block-cover__video-background wp-block-cover__embed-background wp-block-embed"><div class="wp-block-embed__wrapper">https://vimeo.com/123456789</div></figure><span aria-hidden="true" class="wp-block-cover__background has-background-dim"></span><div class="wp-block-cover__inner-container"><!-- wp:paragraph --><p>Vimeo 盖字</p><!-- /wp:paragraph --></div></div><!-- /wp:cover -->
            <!-- wp:cover {"url":"https://unknown.example/watch/123?x=1&y=2","backgroundType":"embed-video","dimRatio":30} --><div class="wp-block-cover"><figure class="wp-block-cover__video-background wp-block-cover__embed-background wp-block-embed"><div class="wp-block-embed__wrapper">https://unknown.example/watch/123?x=1&amp;y=2</div></figure><div class="wp-block-cover__inner-container"><!-- wp:paragraph --><p>未知提供方盖字</p><!-- /wp:paragraph --></div></div><!-- /wp:cover -->
            """;
        var emptyCaption = converter.Convert("""<!-- wp:cover {"url":"https://example.org/empty.png","dimRatio":50} --><div class="wp-block-cover"><div class="wp-block-cover__inner-container"><!-- wp:paragraph {"fontSize":"large"} --><p class="has-large-font-size"></p><!-- /wp:paragraph --></div></div><!-- /wp:cover -->""");
        Assert.Equal("core/paragraph", Assert.Single(Assert.Single(emptyCaption.Blocks).Children).Type);
        Assert.Equal("", emptyCaption.Blocks[0].Children[0].GetString("text"));
        var mapped = converter.Convert(source, new HtmlConvertOptions { MapMediaId = id => id == 15 ? 150 : null, RewriteUrl = url => url.Replace("old.example", "new.example", StringComparison.Ordinal) });
        Assert.Equal(150, mapped.Blocks[0].GetInt32("media"));
        Assert.Equal("https://new.example/cover.png", mapped.Blocks[0].GetString("src"));
        Assert.Equal("100vh", mapped.Blocks[0].GetString("minHeight"));
        Assert.True(mapped.Blocks[2].Attrs!.Value.GetProperty("isUserOverlayColor").GetBoolean());
        Assert.Equal("linear-gradient(120deg,#113355 0%,#eeaabb 100%)", mapped.Blocks[2].GetString("customOverlayGradient"));
        Assert.Equal("https://new.example/poster.png?x=1&y=2", mapped.Blocks[3].GetString("poster"));
        Assert.Equal("vivid-cyan-blue-to-vivid-purple", mapped.Blocks[4].GetString("overlayGradient"));
        Assert.Null(mapped.Blocks[4].GetString("gradient"));
        Assert.True(mapped.Blocks[5].GetBoolean("useFeaturedImage"));
        Assert.False(mapped.Blocks[5].Attrs!.Value.GetProperty("isUserOverlayColor").GetBoolean());
        Assert.Equal("#eadfc9", mapped.Blocks[5].GetString("customOverlayColor"));
        Assert.False(mapped.Blocks[5].GetBoolean("isDark", true));
        Assert.Equal(2, mapped.Blocks[0].Children.Count);
        Assert.Equal("core/group", mapped.Blocks[0].Children[1].Type);
        Assert.Equal("core/heading", Assert.Single(mapped.Blocks[0].Children[1].Children).Type);
        foreach (var cover in mapped.Blocks.Skip(6))
        {
            Assert.Equal("embed-video", cover.GetString("backgroundType"));
            Assert.False(cover.Attrs!.Value.TryGetProperty("media", out _));
            Assert.Single(cover.Children);
        }
        var inferred = Assert.Single(converter.Convert("""<!-- wp:cover --><div class="wp-block-cover"><figure class="wp-block-cover__video-background wp-block-cover__embed-background wp-block-embed"><div class="wp-block-embed__wrapper">https://vimeo.com/123456789</div></figure><div class="wp-block-cover__inner-container"></div></div><!-- /wp:cover -->""").Blocks);
        Assert.Equal("embed-video", inferred.GetString("backgroundType"));
        Assert.Equal("https://vimeo.com/123456789", inferred.GetString("src"));
        // 海报来自原生视频元素，块注释不能替代缺失的 HTML 属性。
        var posterless = """<!-- wp:cover {"url":"https://example.org/video.mp4","backgroundType":"video","poster":"https://example.org/stale.png"} --><div class="wp-block-cover"><video class="wp-block-cover__video-background" src="https://example.org/video.mp4"></video><div class="wp-block-cover__inner-container"></div></div><!-- /wp:cover -->""";
        Assert.Null(Assert.Single(converter.Convert(posterless).Blocks).GetString("poster"));
        foreach (var backgroundType in new[] { "image", "embed-video" })
        {
            var unrelated = posterless.Replace("\"backgroundType\":\"video\"", "\"backgroundType\":\"" + backgroundType + "\"", StringComparison.Ordinal)
                .Replace("<video ", "<img ", StringComparison.Ordinal).Replace("</video>", "", StringComparison.Ordinal)
                .Replace("src=\"https://example.org/video.mp4\"", "src=\"https://example.org/image.png\" poster=\"https://example.org/ignored.png\"", StringComparison.Ordinal);
            Assert.Null(Assert.Single(converter.Convert(unrelated).Blocks).GetString("poster"));
        }
        foreach (var unsafePoster in new[] { "javascript:alert(1)", "data:image/png,test", "//example.org/poster.png", "https://user@example.org/poster.png", "/uploads/\\poster.png", " https://example.org/poster.png" })
        {
            var unsafeSource = source.Replace("https://old.example/poster.png?x=1&amp;y=2", WebUtility.HtmlEncode(unsafePoster), StringComparison.Ordinal);
            Assert.Null(converter.Convert(unsafeSource).Blocks[3].GetString("poster"));
        }
        Assert.Null(converter.Convert(source, new HtmlConvertOptions { RewriteUrl = url => url.Contains("poster.png", StringComparison.Ordinal) ? "javascript:alert(1)" : url }).Blocks[3].GetString("poster"));
        foreach (var unsafeUrl in new[] { "javascript:alert(1)", "data:text/html,test", "//youtube.com/watch?v=abcdefghijk", "https://user@youtube.com/watch?v=abcdefghijk" })
        {
            var unsafeCover = Assert.Single(converter.Convert("<!-- wp:cover " + JsonSerializer.Serialize(new { url = unsafeUrl, id = 15, backgroundType = "embed-video" }) + " --><div class=\"wp-block-cover\"><div class=\"wp-block-cover__inner-container\"></div></div><!-- /wp:cover -->", new HtmlConvertOptions { MapMediaId = _ => 150 }).Blocks);
            Assert.Null(unsafeCover.GetString("src"));
            Assert.False(unsafeCover.Attrs!.Value.TryGetProperty("media", out _));
            Assert.Equal("embed-video", unsafeCover.GetString("backgroundType"));
        }
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "封面公开格式", Slug = "cover-original", AuthorId = authorId, Body = converter.Convert(source) }, Ct)).Content!;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        async Task<XDocument> Export(string slug)
        {
            using var buffer = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            var document = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            var selected = document.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == slug);
            document.Root!.Element("channel")!.Elements("item").Where(entry => entry != selected).Remove();
            selected.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            return document;
        }
        var exported = await Export(saved.Slug);
        var html = exported.Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.Equal(9, CountOf(html, "<!-- wp:cover"));
        Assert.Equal(9, CountOf(html, "wp-block-cover__inner-container"));
        Assert.Equal(3, CountOf(html, "<figure class=\"wp-block-cover__video-background wp-block-cover__embed-background wp-block-embed\">"));
        Assert.Contains("poster=\"https://old.example/poster.png?x=1&amp;y=2\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"poster\":", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-embed__wrapper\">https://www.youtube.com/watch?v=abcdefghijk</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-embed__wrapper\">https://vimeo.com/123456789</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-embed__wrapper\">https://unknown.example/watch/123?x=1&amp;y=2</div>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<iframe", html, StringComparison.Ordinal);
        Assert.DoesNotContain("autoplay=", html, StringComparison.Ordinal);
        Assert.DoesNotContain("src=\"https://www.youtube.com", html, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(html, "<!-- wp:group"));
        Assert.Contains("\"minHeight\":100,\"minHeightUnit\":\"vh\"", html, StringComparison.Ordinal);
        Assert.Contains("min-height:100vh;aspect-ratio:unset", html, StringComparison.Ordinal);
        Assert.Contains("has-custom-content-position is-position-top-left", html, StringComparison.Ordinal);
        Assert.Contains("data-object-position=\"25% 80%\"/>", html, StringComparison.Ordinal);
        Assert.Contains("has-background-dim-0 has-background-dim", html, StringComparison.Ordinal);
        Assert.Contains("<header class=\"wp-block-cover is-light\"", html, StringComparison.Ordinal);
        Assert.Contains("wp-block-cover__gradient-background has-background-gradient has-vivid-cyan-blue-to-vivid-purple-gradient-background", html, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(html, "wp-block-cover__gradient-background"));
        Assert.Contains("style=\"background-color:#123456;background:linear-gradient(120deg,#113355 0%,#eeaabb 100%)\"", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(html, "\"isUserOverlayColor\":"));
        Assert.Contains("\"isUserOverlayColor\":true", html, StringComparison.Ordinal);
        Assert.Contains("\"isUserOverlayColor\":false", html, StringComparison.Ordinal);
        using (var savedMarkup = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html))
        {
            var featured = savedMarkup.QuerySelectorAll(".wp-block-cover")[5];
            Assert.True(featured.ClassList.Contains("is-light"));
            Assert.Equal("background-color:#eadfc9", featured.QuerySelector(".wp-block-cover__background")!.GetAttribute("style"));
            Assert.Empty(featured.QuerySelectorAll("img"));
        }
        Assert.Contains("background-position:50% 50%;background-image:url(https://example.org/repeat.png)", html, StringComparison.Ordinal);
        Assert.Contains("<strong>富文字</strong>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-cover", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<svg", html, StringComparison.Ordinal);
        Assert.DoesNotContain("filter:url", html, StringComparison.Ordinal);
        var item = exported.Descendants("item").Single();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "cover-public";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "cover-public", Ct))!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Body.ToJson()), JsonNode.Parse(restored.Body.ToJson())), restored.Body.ToJson());
        Assert.Equal(html, (await Export(restored.Slug)).Descendants("item").Single().Element(content + "encoded")!.Value);

        // 清除后重存、再次导出与导入，不能复活旧海报。
        var clearedBody = JsonNode.Parse(restored.Body.ToJson())!;
        clearedBody["blocks"]![3]!["attrs"]!.AsObject().Remove("poster");
        var cleared = (await contents.SaveAsync(new ContentDraft("post") { Id = restored.Id, Version = restored.Version, Title = restored.Title, Slug = restored.Slug, AuthorId = authorId, Body = BlockTree.Parse(clearedBody.ToJsonString()) }, Ct)).Content!;
        var clearedHtml = (await Export(cleared.Slug)).Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.DoesNotContain("poster=", clearedHtml, StringComparison.Ordinal);
        Assert.Null(converter.Convert(clearedHtml).Blocks[3].GetString("poster"));

        // 非视频和恶意原生属性导出时也不得泄漏到海报属性或块注释。
        var invalidPosterBody = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/cover","attrs":{"src":"https://example.org/image.png","poster":"https://example.org/ignored.png"}},{"type":"core/cover","attrs":{"src":"https://vimeo.com/123456789","backgroundType":"embed-video","poster":"https://example.org/ignored.png"}},{"type":"core/cover","attrs":{"src":"https://example.org/video.mp4","backgroundType":"video","poster":"javascript:alert(1)"}}]}""");
        var invalidPoster = (await contents.SaveAsync(new ContentDraft("post") { Title = "无效封面海报", Slug = "cover-invalid-poster", AuthorId = authorId, Body = invalidPosterBody }, Ct)).Content!;
        var invalidPosterHtml = (await Export(invalidPoster.Slug)).Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.DoesNotContain("poster", invalidPosterHtml, StringComparison.Ordinal);

        // 仅媒体 ID 的视差背景仍解析媒体库地址，特色图片封面则保持动态来源。
        var media = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload { FileName = "cover-id-only.png", Content = new MemoryStream(ApiClient.Pixel), Title = "仅 ID 封面", AuthorId = authorId }, Ct)).Item!;
        var mediaOnly = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "媒体 ID 封面",
            Slug = "cover-id-only",
            AuthorId = authorId,
            Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/cover","attrs":{"media":{{ID}},"hasParallax":true,"align":"left"}},{"type":"core/cover","attrs":{"useFeaturedImage":true,"src":"https://example.org/stale-featured.png"}}]}""".Replace("{{ID}}", media.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)),
        }, Ct)).Content!;
        var mediaHtml = (await Export(mediaOnly.Slug)).Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.Contains("\"url\":", mediaHtml, StringComparison.Ordinal);
        Assert.Contains("\"id\":" + media.Id.ToString(CultureInfo.InvariantCulture), mediaHtml, StringComparison.Ordinal);
        Assert.Contains("wp-block-cover alignleft has-parallax", mediaHtml, StringComparison.Ordinal);
        Assert.Contains("background-image:url(" + media.Url + ")", mediaHtml, StringComparison.Ordinal);
        Assert.Contains("\"useFeaturedImage\":true", mediaHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("stale-featured.png", mediaHtml, StringComparison.Ordinal);
    }

    private static async Task VerifySpacersWxrAsync(IServiceProvider services, long? authorId)
    {
        const string native = """
            <!-- wp:spacer --><div style="height:100px" aria-hidden="true" class="wp-block-spacer"></div><!-- /wp:spacer -->
            <!-- wp:spacer {"height":"var:preset|spacing|50","anchor":"spacer-anchor","className":"custom-spacer","metadata":{"name":"留白"},"style":{"spacing":{"margin":{"top":"2rem","bottom":"var:preset|spacing|30"}},"color":{"background":"#123456"},"layout":{"columnSpan":2,"rowStart":3}}} --><div class="wp-block-spacer"></div><!-- /wp:spacer -->
            <!-- wp:spacer {"height":142,"width":"25%","style":{"layout":{"selfStretch":"fixedNoShrink","flexSize":"var:preset|spacing|40"}}} --><div class="wp-block-spacer"></div><!-- /wp:spacer -->
            <!-- wp:spacer {"width":"0px","style":{"layout":{"selfStretch":"fill","flexSize":null}}} --><div style="width:0px" class="wp-block-spacer"></div><!-- /wp:spacer -->
            <!-- wp:spacer {"width":"3rem","style":{"layout":{"selfStretch":"fit"}}} --><div style="width:3rem" class="wp-block-spacer"></div><!-- /wp:spacer -->
            <!-- wp:paragraph {"style":{"layout":{"columnSpan":2,"selfStretch":"fixed","flexSize":"150px"}}} --><p>通用伸缩子项</p><!-- /wp:paragraph -->
            <!-- wp:more --><!--more--><!-- /wp:more --><!-- wp:nextpage --><!--nextpage--><!-- /wp:nextpage -->
            """;
        var converter = new HtmlBlockConverter();
        var tree = converter.Convert(native);
        Assert.Equal(8, tree.Blocks.Count);
        Assert.Equal("core/more", tree.Blocks[6].Type);
        Assert.Equal("core/nextpage", tree.Blocks[7].Type);
        Assert.Equal("100px", tree.Blocks[0].GetString("height"));
        Assert.Equal("142px", tree.Blocks[2].GetString("height"));
        Assert.Equal("fixed", tree.Blocks[5].Attrs!.Value.GetProperty("flexItem").GetProperty("selfStretch").GetString());
        Assert.Equal(2, tree.Blocks[5].Attrs!.Value.GetProperty("gridSpan").GetProperty("columnSpan").GetInt32());
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var rendered = (await renderer.RenderBlockAsync(tree.Blocks[2], null, Ct)).Html.Value;
        Assert.Contains("height:142px", rendered, StringComparison.Ordinal);
        Assert.Contains("width:25%", rendered, StringComparison.Ordinal);
        Assert.Contains("flex-basis:var(--np-spacing-40)", rendered, StringComparison.Ordinal);
        Assert.Contains("flex-shrink:0", rendered, StringComparison.Ordinal);
        var paragraph = (await renderer.RenderBlockAsync(tree.Blocks[5], null, Ct)).Html.Value;
        Assert.Contains("flex-basis:150px", paragraph, StringComparison.Ordinal);
        var margins = (await renderer.RenderBlockAsync(tree.Blocks[1], null, Ct)).Html.Value;
        Assert.Contains("margin-top:2rem", margins, StringComparison.Ordinal);
        Assert.Contains("has-margin-bottom-30", margins, StringComparison.Ordinal);
        var fill = (await renderer.RenderBlockAsync(tree.Blocks[3], null, Ct)).Html.Value;
        Assert.Contains("flex-grow:1", fill, StringComparison.Ordinal);
        Assert.DoesNotContain("height:", fill, StringComparison.Ordinal);
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post") { Title = "间隔公开格式往返", Slug = "spacer-original", AuthorId = authorId, Body = tree }, Ct)).Content!;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        for (var round = 0; round < 2; round++)
        {
            using var buffer = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            var document = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            var selected = document.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == saved.Slug);
            document.Root!.Element("channel")!.Elements("item").Where(entry => entry != selected).Remove();
            selected.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            var html = selected.Element(content + "encoded")!.Value;
            Assert.Equal(5, CountOf(html, "<!-- wp:spacer"));
            Assert.Contains("<div style=\"height:100px\" aria-hidden=\"true\" class=\"wp-block-spacer\"></div>", html, StringComparison.Ordinal);
            Assert.Contains("height:var(--wp--preset--spacing--50)", html, StringComparison.Ordinal);
            Assert.Contains("style=\"width:0px\" aria-hidden=\"true\"", html, StringComparison.Ordinal);
            Assert.Contains("style=\"width:3rem\" aria-hidden=\"true\"", html, StringComparison.Ordinal);
            Assert.Contains("\"selfStretch\":\"fixed\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("flexItem", html, StringComparison.Ordinal);
            selected.Element(wp + "post_id")!.Value = "0";
            selected.Element(wp + "post_name")!.Value = "spacer-public-" + round;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId }, Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            saved = (await contents.FindAsync("post", "spacer-public-" + round, Ct))!;
            Assert.Equal("var:preset|spacing|50", saved.Body.Blocks[1].GetString("height"));
            Assert.Equal("spacer-anchor", saved.Body.Blocks[1].GetString("anchor"));
            Assert.Equal("留白", saved.Body.Blocks[1].Attrs!.Value.GetProperty("metadata").GetProperty("name").GetString());
            Assert.Equal(3, saved.Body.Blocks[1].Attrs!.Value.GetProperty("gridPosition").GetProperty("rowStart").GetInt32());
            Assert.Equal(JsonValueKind.Null, saved.Body.Blocks[3].Attrs!.Value.GetProperty("flexItem").GetProperty("flexSize").ValueKind);
        }
        var unsafeTree = converter.Convert("""<!-- wp:spacer {"height":"1px;position:fixed","width":"url(javascript:x)","style":{"layout":{"selfStretch":"fixedNoShrink","flexSize":"1px;position:fixed"}}} --><div class="wp-block-spacer"></div><!-- /wp:spacer -->""");
        var safe = (await renderer.RenderBlockAsync(unsafeTree.Blocks[0], null, Ct)).Html.Value;
        Assert.Contains("height:100px", safe, StringComparison.Ordinal);
        Assert.DoesNotContain("position:", safe, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", safe, StringComparison.Ordinal);
    }

    private static async Task VerifyGroupsWxrAsync(IServiceProvider services, long? authorId)
    {
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "分组公开格式往返",
            Slug = "group-original",
            AuthorId = authorId,
            Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/group","attrs":{"tagName":"article","align":"wide","anchor":"group-anchor","position":"sticky","className":"group-custom","lineHeight":"0.8","elements":{"link":{"color":{"text":"#334455"}}},"textColor":"accent","customBackgroundColor":"#123456","paddingTop":"40","customMarginBottom":"2rem","minHeight":"20vh","minWidth":"10rem","blockGap":"30","layout":{"type":"constrained","contentSize":"640px","wideSize":"960px","justifyContent":"left"}},"children":[{"type":"core/paragraph","attrs":{"text":"分组里的文字"}},{"type":"core/group","attrs":{"tagName":"section"},"children":[{"type":"core/paragraph","attrs":{"text":"嵌套内容"}}]}]},{"type":"core/group","attrs":{"tagName":"main"}}]}"""),
        }, Ct)).Content!;
        var navigation = new HtmlBlockConverter().Convert("""
            <!-- wp:group {"tagName":"nav","ariaLabel":"Previous & next"} -->
            <nav class="wp-block-group" aria-label="Previous &amp; next"></nav><!-- /wp:group -->
            """);
        saved = (await contents.SaveAsync(saved.ToDraft() with
        {
            Body = new BlockTree { Blocks = [.. saved.Body.Blocks, Assert.Single(navigation.Blocks)] },
        }, Ct)).Content!;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        async Task<XDocument> Export(string slug)
        {
            using var buffer = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
            var document = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            var selected = document.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == slug);
            document.Root!.Element("channel")!.Elements("item").Where(entry => entry != selected).Remove();
            selected.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            return document;
        }
        async Task<Content> Import(XDocument document, string slug)
        {
            var item = document.Descendants("item").Single();
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId }, Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            return (await contents.FindAsync("post", slug, Ct))!;
        }
        var exported = await Export(saved.Slug);
        var html = exported.Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.Equal(4, CountOf(html, "<!-- wp:group"));
        Assert.Contains("line-height:0.8", html, StringComparison.Ordinal);
        Assert.Contains("has-link-color", html, StringComparison.Ordinal);
        Assert.Contains("<article", html, StringComparison.Ordinal);
        Assert.Contains("wp-block-group", html, StringComparison.Ordinal);
        Assert.Contains("<main class=\"wp-block-group\"></main>", html, StringComparison.Ordinal);
        Assert.Contains("<nav class=\"wp-block-group\" aria-label=\"Previous &amp; next\"></nav>", html, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:paragraph -->", html, StringComparison.Ordinal);
        Assert.Contains("\"position\":{\"type\":\"sticky\",\"top\":\"0px\"}", html, StringComparison.Ordinal);
        Assert.DoesNotContain("is-position-", html, StringComparison.Ordinal);
        Assert.DoesNotContain("wp-container-", html, StringComparison.Ordinal);
        Assert.DoesNotContain("position:sticky", html, StringComparison.Ordinal);
        var restored = await Import(exported, "group-public");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Body.ToJson()), JsonNode.Parse(restored.Body.ToJson())), restored.Body.ToJson());
        var second = await Export(restored.Slug);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(restored.Body.ToJson()), JsonNode.Parse((await Import(second, "group-public-again")).Body.ToJson())));
        var invalid = new HtmlBlockConverter().Convert("""<!-- wp:group {"tagName":"script"} --><div class="wp-block-group"><!-- wp:paragraph --><p>安全文字</p><!-- /wp:paragraph --></div><!-- /wp:group -->""");
        Assert.Null(invalid.Blocks[0].GetString("tagName"));
        Assert.Equal("安全文字", Assert.Single(invalid.Blocks[0].Children).GetString("text"));
        exported.Descendants("item").Single().Element(content + "encoded")!.Value = html.Replace("\"tagName\":\"article\"", "\"tagName\":\"script\"", StringComparison.Ordinal);
        var downgraded = await Import(exported, "group-invalid-tag");
        Assert.Null(downgraded.Body.Blocks[0].GetString("tagName"));
        var safeHtml = (await Export(downgraded.Slug)).Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.DoesNotContain("<script", safeHtml, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-group", safeHtml, StringComparison.Ordinal);
        Assert.Contains("alignwide", safeHtml, StringComparison.Ordinal);

        // 旧内部属性与原生 WordPress 属性都能识别；默认和不支持的类型不启用定位。
        var legacy = new HtmlBlockConverter().Convert("""<!-- wp:group {"position":"sticky"} --><div class="wp-block-group"></div><!-- /wp:group -->""");
        Assert.Equal("sticky", legacy.Blocks[0].GetString("position"));
        foreach (var position in new[] { "{\"type\":\"\"}", "{\"type\":\"fixed\"}", "{\"type\":7}", "{\"type\":\"sticky;position:fixed\"}", "\"sticky\"" })
        {
            var converted = new HtmlBlockConverter().Convert("<!-- wp:group {\"style\":{\"position\":" + position + "}} --><div class=\"wp-block-group\" style=\"position:sticky;top:99px\"></div><!-- /wp:group -->");
            Assert.Null(converted.Blocks[0].GetString("position"));
        }
        // 不信任外来的 CSS 偏移；保留 sticky 身份，重导时恢复固定安全的零偏移。
        exported.Descendants("item").Single().Element(content + "encoded")!.Value = html.Replace("\"top\":\"0px\"", "\"top\":\"0px;position:fixed\"", StringComparison.Ordinal);
        var offset = await Import(exported, "group-untrusted-offset");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(restored.Body.ToJson()), JsonNode.Parse(offset.Body.ToJson())));
        var offsetHtml = (await Export(offset.Slug)).Descendants("item").Single().Element(content + "encoded")!.Value;
        Assert.Contains("\"position\":{\"type\":\"sticky\",\"top\":\"0px\"}", offsetHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("position:fixed", offsetHtml, StringComparison.Ordinal);

        async Task<(IReadOnlyList<Block> Groups, string Html)> RoundTripSamples(string slug, IEnumerable<string> samples)
        {
            exported.Descendants("item").Single().Element(content + "encoded")!.Value = string.Join("\n\n", samples);
            var imported = await Import(exported, slug);
            var reexported = await Export(imported.Slug);
            var resultHtml = reexported.Descendants("item").Single().Element(content + "encoded")!.Value;
            var reimported = await Import(reexported, slug + "-again");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(imported.Body.ToJson()), JsonNode.Parse(reimported.Body.ToJson())), reimported.Body.ToJson());
            return (imported.Body.Blocks, resultHtml);
        }

        // WP 7.1.4 的真实 save 样本：群组、行列、堆叠及方向/对齐转换，省略的默认值不能凭空补回。
        // 来源：artifacts/admin-wp-remaining/group-layout-reference/{steps,flex-steps}.json。
        string[] nativeLayouts =
        [
            """{"type":"constrained"}""",
            """{"type":"flex","flexWrap":"nowrap"}""",
            """{"type":"flex","orientation":"vertical"}""",
            """{"type":"flex","flexWrap":"nowrap","justifyContent":"center"}""",
            """{"type":"flex","flexWrap":"nowrap","justifyContent":"right"}""",
            """{"type":"flex","flexWrap":"nowrap","justifyContent":"space-between"}""",
            """{"type":"flex","flexWrap":"nowrap","justifyContent":"left","orientation":"vertical"}""",
            """{"type":"flex","orientation":"vertical","justifyContent":"center"}""",
            """{"type":"flex","orientation":"vertical","justifyContent":"right"}""",
            """{"type":"flex","orientation":"vertical","justifyContent":"stretch"}""",
            """{"type":"flex","orientation":"horizontal","justifyContent":"left"}""",
            """{"type":"flex","orientation":"vertical","justifyContent":"left"}""",
        ];
        // 网格仅选父布局的去重原生样本；子跨度/单元格放置不属于本轮契约。
        // 来源：artifacts/admin-wp-remaining/group-grid-reference/steps.json。
        string[] nativeGridLayouts =
        [
            """{"type":"grid"}""",
            """{"type":"grid","columnCount":4}""",
            """{"type":"grid","columnCount":4,"minimumColumnWidth":"180px"}""",
            """{"type":"grid","columnCount":4,"minimumColumnWidth":"11.25em"}""",
            """{"type":"grid","columnCount":4,"minimumColumnWidth":"12rem"}""",
            """{"type":"grid","columnCount":4,"minimumColumnWidth":"12rem","autoFit":true}""",
            """{"type":"grid","minimumColumnWidth":"12rem","autoFit":true}""",
            """{"type":"grid","autoFit":true}""",
        ];
        // 补齐受支持字段和旧文档；它们不是上述 UI 采集到的样本。
        (string Layout, string Tag)[] supportedLayouts =
        [
            ("""{"type":"flex"}""", "section"),
            ("""{"type":"flex","orientation":"horizontal","flexWrap":"wrap","verticalAlignment":"top"}""", "div"),
            ("""{"type":"flex","verticalAlignment":"center"}""", "div"),
            ("""{"type":"flex","verticalAlignment":"bottom"}""", "div"),
            ("""{"type":"flex","verticalAlignment":"stretch"}""", "div"),
            ("""{"type":"flex","orientation":"vertical","verticalAlignment":"space-between"}""", "div"),
            ("""{"type":"default","contentSize":"640px","wideSize":"960px","justifyContent":"right"}""", "div"),
            ("""{"contentSize":"640px"}""", "div"),
            ("""{"type":"grid","columnCount":3,"rowCount":2,"minimumColumnWidth":"12rem","autoFit":false,"isManualPlacement":true}""", "section"),
            ("""{"type":"grid","rowCount":2,"autoFit":true,"isManualPlacement":false}""", "div"),
            ("""{"type":"grid","minimumColumnWidth":"0"}""", "div"),
            ("""{"type":"grid","minimumColumnWidth":"25%"}""", "div"),
        ];
        var layouts = nativeLayouts.Concat(nativeGridLayouts).Select(layout => (Layout: layout, Tag: "div")).Concat(supportedLayouts).ToArray();
        var layoutSamples = layouts.Select(sample =>
        {
            var (layout, tag) = sample;
            var wpAttrs = "{" + (tag == "div" ? "" : "\"tagName\":\"section\",") + "\"layout\":" + layout + "}";
            return $$"""
                <!-- wp:group {{wpAttrs}} -->
                <{{tag}} class="wp-block-group"><!-- wp:paragraph -->
                <p>第一段</p>
                <!-- /wp:paragraph -->

                <!-- wp:paragraph -->
                <p>第二段</p>
                <!-- /wp:paragraph --></{{tag}}>
                <!-- /wp:group -->
                """;
        }).ToArray();
        var (layoutGroups, layoutHtml) = await RoundTripSamples("group-layout-samples", layoutSamples);
        var comments = System.Text.RegularExpressions.Regex.Matches(layoutHtml, @"<!-- wp:group (?<attrs>.*?) -->");
        Assert.Equal(layouts.Length, layoutGroups.Count);
        Assert.Equal(layouts.Length, comments.Count);
        for (var index = 0; index < layouts.Length; index++)
        {
            var (layout, tag) = layouts[index];
            var group = layoutGroups[index];
            Assert.Equal("core/group", group.Type);
            Assert.Equal(tag == "div" ? null : tag, group.GetString("tagName"));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(layout), JsonNode.Parse(group.Attrs!.Value.GetProperty("layout").GetRawText())), layout);
            Assert.Equal(2, group.Children.Count);
            Assert.All(group.Children, child => Assert.Equal("core/paragraph", child.Type));
            Assert.Equal("第一段", group.Children[0].GetString("text"));
            Assert.Equal("第二段", group.Children[1].GetString("text"));
            var expectedAttrs = new JsonObject { ["layout"] = JsonNode.Parse(layout) };
            if (tag != "div")
                expectedAttrs["tagName"] = tag;
            Assert.True(JsonNode.DeepEquals(expectedAttrs, JsonNode.Parse(comments[index].Groups["attrs"].Value)), layout);
            if (nativeGridLayouts.Contains(layout, StringComparer.Ordinal))
                Assert.Contains(layoutSamples[index], layoutHtml, StringComparison.Ordinal);
        }
        Assert.Equal(layouts.Length * 2, CountOf(layoutHtml, "<!-- wp:paragraph"));
        Assert.DoesNotContain("style=", layoutHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("np-layout-", layoutHtml, StringComparison.Ordinal);

        // steps 21–25：父网格保持原样，子跨度只进 style.layout；已有样式、变体和嵌套容器各自保留。
        (string Source, string? Expected)[] spans =
        [
            ("""{"columnSpan":2}""", """{"columnSpan":2}"""),
            ("""{"columnSpan":2,"rowSpan":2}""", """{"columnSpan":2,"rowSpan":2}"""),
            ("{}", null),
            ("""{"columnSpan":-1,"rowSpan":2,"columnStart":4,"rowStart":1}""", """{"rowSpan":2}"""),
            ("""{"columnSpan":0,"rowSpan":-1}""", null),
            ("""{"columnSpan":"2","rowSpan":1.5}""", null),
            ("""{"columnSpan":2147483648,"rowSpan":"2;position:fixed"}""", null),
            ("""{"columnSpan":{},"rowSpan":[]}""", null),
        ];
        var spanSamples = spans.Select(sample => """
                <!-- wp:group {"layout":{"type":"grid","columnCount":3,"minimumColumnWidth":"15rem"}} -->
                <div class="wp-block-group"><!-- wp:paragraph {"className":"is-style-custom","style":{"color":{"text":"#123456"},"spacing":{"padding":{"top":"2rem"}},"layout":SPAN}} -->
                <p class="is-style-custom has-text-color" style="color:#123456;padding-top:2rem">第一段<strong>粗体</strong></p>
                <!-- /wp:paragraph -->
                <!-- wp:heading {"level":3,"style":{"typography":{"fontWeight":"700"},"layout":{"rowSpan":3}}} -->
                <h3 class="wp-block-heading" style="font-weight:700">标题</h3>
                <!-- /wp:heading -->
                <!-- wp:group {"tagName":"section","layout":{"type":"constrained"},"style":{"layout":{"columnSpan":2}}} -->
                <section class="wp-block-group"><!-- wp:paragraph -->
                <p>独立的内层文字</p>
                <!-- /wp:paragraph --></section>
                <!-- /wp:group -->
                <!-- wp:separator {"style":{"layout":{"columnSpan":3}}} -->
                <hr class="wp-block-separator has-alpha-channel-opacity"/>
                <!-- /wp:separator --></div>
                <!-- /wp:group -->
                """.Replace("SPAN", sample.Source, StringComparison.Ordinal));
        var (spanGroups, spanHtml) = await RoundTripSamples("group-grid-span-samples", spanSamples);
        Assert.Equal(spans.Length, spanGroups.Count);
        for (var index = 0; index < spans.Length; index++)
        {
            var expectedSpan = spans[index].Expected;
            var group = spanGroups[index];
            Assert.Equal(4, group.Children.Count);
            var paragraph = group.Children[0];
            Assert.Equal("custom", paragraph.GetString("style"));
            Assert.Equal("#123456", paragraph.GetString("customTextColor"));
            Assert.Equal("2rem", paragraph.GetString("customPaddingTop"));
            Assert.Equal("第一段<strong>粗体</strong>", paragraph.GetString("text"));
            if (expectedSpan is null)
                Assert.False(paragraph.Attrs!.Value.TryGetProperty("gridSpan", out _));
            else
                Assert.Equal(expectedSpan, paragraph.Attrs!.Value.GetProperty("gridSpan").GetRawText());
            Assert.Equal("700", group.Children[1].GetString("fontWeight"));
            Assert.Equal("{\"rowSpan\":3}", group.Children[1].Attrs!.Value.GetProperty("gridSpan").GetRawText());
            Assert.Equal("section", group.Children[2].GetString("tagName"));
            Assert.Equal("{\"columnSpan\":2}", group.Children[2].Attrs!.Value.GetProperty("gridSpan").GetRawText());
            Assert.Equal("独立的内层文字", Assert.Single(group.Children[2].Children).GetString("text"));
            Assert.Equal("{\"columnSpan\":3}", group.Children[3].Attrs!.Value.GetProperty("gridSpan").GetRawText());
        }
        Assert.Contains("\"layout\":{\"type\":\"grid\",\"columnCount\":3,\"minimumColumnWidth\":\"15rem\"}", spanHtml, StringComparison.Ordinal);
        Assert.Contains("\"layout\":{\"rowSpan\":3}", spanHtml, StringComparison.Ordinal);
        Assert.Contains("\"layout\":{\"columnSpan\":3}", spanHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("gridSpan", spanHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("np-grid-span-", spanHtml, StringComparison.Ordinal);
        Assert.Contains("\"layout\":{\"rowSpan\":2,\"columnStart\":4,\"rowStart\":1}", spanHtml, StringComparison.Ordinal);
        var placed = Assert.Single(spanGroups.Select(group => group.Children[0]), block => block.Attrs!.Value.TryGetProperty("gridPosition", out _));
        Assert.Equal("""{"columnStart":4,"rowStart":1}""", placed.Attrs!.Value.GetProperty("gridPosition").GetRawText());
        Assert.DoesNotContain("gridPosition", spanHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("position:fixed", spanHtml, StringComparison.Ordinal);

        // 不支持的类型不退化为 flex；错误类型与 CSS 注入字段逐项丢弃，子块与语义标签仍保留。
        (string Source, string? Expected)[] invalidLayouts =
        [
            ("""{"type":"flex","orientation":"vertical;position:fixed","flexWrap":"nowrap;background:red","justifyContent":"url(javascript:alert(1))","verticalAlignment":"top;display:none","contentSize":"640px","unknown":"position:fixed"}""", """{"type":"flex"}"""),
            ("""{"type":"flex","orientation":7,"flexWrap":false,"justifyContent":{},"verticalAlignment":[]}""", """{"type":"flex"}"""),
            ("""{"type":"grid","columnCount":0,"rowCount":-1,"minimumColumnWidth":"12rem;position:fixed","autoFit":"true","isManualPlacement":1,"orientation":"vertical","contentSize":"640px","unknown":"position:fixed"}""", """{"type":"grid"}"""),
            ("""{"type":"grid","columnCount":1.5,"rowCount":2147483648,"minimumColumnWidth":"calc(100% - 1px)","autoFit":1,"isManualPlacement":"false"}""", """{"type":"grid"}"""),
            ("""{"type":"grid","columnCount":"4","rowCount":false,"minimumColumnWidth":"-1rem","autoFit":{},"isManualPlacement":[]}""", """{"type":"grid"}"""),
            ("""{"type":"grid","columnCount":{},"rowCount":[],"minimumColumnWidth":7,"autoFit":null,"isManualPlacement":null}""", """{"type":"grid"}"""),
            ("""{"type":"future-grid"}""", null),
            ("""{"type":"flex;display:none"}""", null),
            ("""{"type":7}""", null),
            ("\"flex\"", null),
        ];
        var invalidSamples = invalidLayouts.Select(sample => $$"""
            <!-- wp:group {"tagName":"section","layout":{{sample.Source}}} -->
            <section class="wp-block-group is-layout-flex wp-container-unsafe" style="display:flex;position:fixed"><!-- wp:paragraph -->
            <p>安全子块</p>
            <!-- /wp:paragraph --></section>
            <!-- /wp:group -->
            """);
        var (safeGroups, invalidHtml) = await RoundTripSamples("group-layout-invalid-samples", invalidSamples);
        Assert.Equal(invalidLayouts.Length, safeGroups.Count);
        for (var index = 0; index < invalidLayouts.Length; index++)
        {
            var group = safeGroups[index];
            Assert.Equal("section", group.GetString("tagName"));
            Assert.Equal("安全子块", Assert.Single(group.Children).GetString("text"));
            if (invalidLayouts[index].Expected is { } expected)
                Assert.Equal(expected, group.Attrs!.Value.GetProperty("layout").GetRawText());
            else
                Assert.False(group.Attrs!.Value.TryGetProperty("layout", out _));
        }
        Assert.Equal(invalidLayouts.Length, CountOf(invalidHtml, "<section class=\"wp-block-group\">"));
        Assert.DoesNotContain("style=", invalidHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("position:fixed", invalidHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("is-layout-", invalidHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("wp-container-", invalidHtml, StringComparison.Ordinal);
    }

    /// <summary>同一导入站点中，自定义双色、未知主题引用与清除状态经标准 WordPress 正文往返。</summary>
    private static async Task VerifyDuotoneImagesWxrAsync(IServiceProvider services, long? authorId)
    {
        var asset = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "duotone.png",
            Content = new MemoryStream(ApiClient.Pixel),
            AuthorId = authorId,
        }, Ct)).Item!;
        var converter = new HtmlBlockConverter();
        var source = $$$$$$"""
            <!-- wp:image {"id":{{{{{{asset.Id}}}}}},"sizeSlug":"full","align":"center","style":{"color":{"duotone":["#FFEE58","#503AA8"]}}} -->
            <figure class="wp-block-image aligncenter size-full"><a href="/original"><img src="/original.png" alt="山湖" width="120" height="80" class="wp-image-{{{{{{asset.Id}}}}}}"/></a><figcaption class="wp-element-caption">示例<strong>说明</strong></figcaption></figure><!-- /wp:image -->
            <!-- wp:image {"style":{"color":{"duotone":"var:preset|duotone|unknown-theme-preset"}}} --><figure class="wp-block-image"><img src="/preset.png" alt="主题"/></figure><!-- /wp:image -->
            <!-- wp:image {"style":{"color":{"duotone":"unset"}},"lightbox":{"enabled":false}} --><figure class="wp-block-image"><img src="/cleared.png" alt="清除"/></figure><!-- /wp:image -->
            <!-- wp:image {"width":"123px","height":"77px","aspectRatio":"123/77","scale":"contain","focalPoint":{"x":0.2,"y":0.8},"metadata":{"bindings":{"url":{"source":"core/post-meta","args":{"key":"dimension-image"}}}}} --><figure class="wp-block-image"><a href="/dimensions-link"><img src="/dimensions.png" alt="尺寸图"/></a><figcaption class="wp-element-caption">尺寸<strong>说明</strong></figcaption></figure><!-- /wp:image -->
            <!-- wp:image {"width":"auto","height":"77.5px","aspectRatio":"1.618","scale":"cover","focalPoint":{"x":0,"y":1}} --><figure class="wp-block-image"><img src="/decimal.png" alt="小数图"/></figure><!-- /wp:image -->
            """;
        // 同一篇正文混合非像素单位与长度表达式，普通图和绑定图一起走公开 WXR。
        var unitWidths = new[]
        {
            "50%", "2em", "3rem", "4ex", "5vw", "6vh", "7vmin", "8vmax", "9ch",
            "-1px", "-2px", "-20px", "-1%", "-20%", "-1rem", "0", "-0", "0px", "20PX", "+20px", "2e2px", "calc(10px - 30px)",
            "calc(100% - 2rem)", "min(50%, 20rem)", "max(10vh, 2em)",
            "clamp(1rem, 50vw, 80rem)", "var(--ImageWidth, 20ch)", "calc(var(--ImageWidth) - 2rem)",
        }.SelectMany(static width => new[] { width, width }).ToArray();
        for (var index = 0; index < unitWidths.Length; index++)
        {
            var attributes = new JsonObject
            {
                ["width"] = unitWidths[index],
                ["height"] = "120px",
                ["aspectRatio"] = "4/3",
                ["scale"] = "contain",
            };
            if (index % 2 == 1)
                attributes["metadata"] = JsonNode.Parse("""{"bindings":{"url":{"source":"core/post-meta","args":{"key":"unit-image"}}}}""");
            source += "<!-- wp:image " + attributes.ToJsonString() + " --><figure class=\"wp-block-image\"><a href=\"/unit-link-" + index + "\"><img src=\"/unit-" + index + ".png\" alt=\"单位图\"/></a><figcaption class=\"wp-element-caption\">单位<strong>说明</strong></figcaption></figure><!-- /wp:image -->";
        }
        source += """
            <!-- wp:post-featured-image {"sizeSlug":"full","style":{"color":{"duotone":"unset"}}} /-->
            <!-- wp:post-featured-image {"style":{"color":{"duotone":["#123","#456"]}}} /-->
            """;
        var tree = converter.Convert(source, new HtmlConvertOptions { MapMediaId = static id => id });
        Assert.Equal(7 + unitWidths.Length, tree.Blocks.Count);
        Assert.Equal("unset", tree.Blocks[2].GetString("duotonePreset"));
        Assert.Equal("unset", tree.Blocks[^2].GetString("duotonePreset"));
        // 沿用整数 px 的入站数值规范化；其它有符号与指数写法保持原文。
        for (var index = 0; index < unitWidths.Length; index++)
        {
            var imported = tree.Blocks[index + 5];
            if (unitWidths[index] is "20PX" or "0px")
                Assert.Equal(unitWidths[index] == "20PX" ? 20 : 0, imported.GetInt32("width"));
            else
                Assert.Equal(unitWidths[index], imported.GetString("width"));
        }
        Assert.Equal(123, tree.Blocks[3].GetInt32("width"));
        Assert.Equal(77, tree.Blocks[3].GetInt32("height"));
        Assert.Equal("auto", tree.Blocks[4].GetString("width"));
        Assert.Equal("77.5px", tree.Blocks[4].GetString("height"));
        Assert.Equal("#FFEE58", tree.Blocks[0].Attrs!.Value.GetProperty("duotone")[0].GetString());
        Assert.Equal("unknown-theme-preset", tree.Blocks[1].GetString("duotonePreset"));
        Assert.False(tree.Blocks[1].Attrs!.Value.TryGetProperty("duotone", out _));
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "图片双色往返",
            Slug = "duotone-original",
            AuthorId = authorId,
            Body = tree,
        }, Ct)).Content!;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "duotone-original");
        export.Root!.Element("channel")!.Elements("item").Where(entry => entry != item && entry.Element(wp + "post_id")?.Value != asset.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)).Remove();
        var html = item.Element(content + "encoded")!.Value;
        Assert.Contains("\"style\":{\"color\":{\"duotone\":[\"#FFEE58\",\"#503AA8\"]}}", html, StringComparison.Ordinal);
        Assert.Contains("var:preset|duotone|unknown-theme-preset", html, StringComparison.Ordinal);
        Assert.Contains("\"duotone\":\"unset\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("var:preset|duotone|unset", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<svg", html, StringComparison.Ordinal);
        Assert.DoesNotContain("filter:", html, StringComparison.Ordinal);
        Assert.Contains("\"width\":\"120px\",\"height\":\"80px\"", html, StringComparison.Ordinal);
        Assert.Contains("style=\"width:120px;height:80px\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(" width=\"120\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-duotone-", html, StringComparison.Ordinal);
        Assert.Contains("class=\"wp-block-image aligncenter size-full is-resized\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"wp-image-" + asset.Id + "\"", html, StringComparison.Ordinal);
        Assert.Contains("style=\"aspect-ratio:123/77;width:123px;height:77px;object-fit:contain;object-position:20% 80%\"", html, StringComparison.Ordinal);
        Assert.Contains("style=\"aspect-ratio:1.618;width:auto;height:77.5px;object-fit:cover;object-position:0% 100%\"", html, StringComparison.Ordinal);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html))
        {
            var images = document.QuerySelectorAll("img");
            Assert.Equal(5 + unitWidths.Length, images.Length);
            for (var index = 0; index < unitWidths.Length; index++)
            {
                var unitImage = images[index + 5];
                var expectedWidth = unitWidths[index] switch { "20PX" => "20px", _ => unitWidths[index] };
                Assert.Equal("aspect-ratio:4/3;width:" + expectedWidth + ";height:120px;object-fit:contain", unitImage.GetAttribute("style"));
                Assert.Null(unitImage.GetAttribute("width"));
                Assert.Null(unitImage.GetAttribute("height"));
            }
        }
        // 标准 HTML 正文已包含所有作者属性和绑定，不依赖 WXR 私有备份。
        var publicHtml = converter.Convert(html, new HtmlConvertOptions { MapMediaId = static id => id });
        for (var index = 5; index < tree.Blocks.Count; index++)
        {
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(tree.Blocks[index].Attrs!.Value.GetRawText()), JsonNode.Parse(publicHtml.Blocks[index].Attrs!.Value.GetRawText())), "公开 HTML 图片属性 " + index);
            Assert.Equal(tree.Blocks[index].Bindings?.ContainsKey("src") == true, publicHtml.Blocks[index].Bindings?.ContainsKey("src") == true);
        }
        async Task<Content> Import(string slug)
        {
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            Assert.Equal(1, (await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId, FetchAttachments = true }, Ct)).Contents);
            return (await contents.FindAsync("post", slug, Ct))!;
        }
        Assert.Equal(saved.Body.ToJson(), (await Import("duotone-private")).Body.ToJson());
        item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        var restored = await Import("duotone-public");
        var image = restored.Body.Blocks[0];
        Assert.Equal("#503AA8", image.Attrs!.Value.GetProperty("duotone")[1].GetString());
        Assert.Equal(asset.Id, image.GetInt32("media"));
        Assert.Equal("/original.png", image.GetString("src"));
        Assert.Equal("/original", image.GetString("link"));
        Assert.Equal("示例<strong>说明</strong>", image.GetString("caption"));
        Assert.Equal("center", image.GetString("align"));
        Assert.Equal("full", image.GetString("size"));
        Assert.Equal(120, image.GetInt32("width"));
        Assert.Equal(80, image.GetInt32("height"));
        Assert.Equal("unknown-theme-preset", restored.Body.Blocks[1].GetString("duotonePreset"));
        Assert.False(restored.Body.Blocks[2].Attrs!.Value.TryGetProperty("duotone", out _));
        Assert.Equal("unset", restored.Body.Blocks[2].GetString("duotonePreset"));
        Assert.False(restored.Body.Blocks[2].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        Assert.Equal("core/post-featured-image", restored.Body.Blocks[^2].Type);
        Assert.Equal("unset", restored.Body.Blocks[^2].GetString("duotonePreset"));
        Assert.Equal("full", restored.Body.Blocks[^2].GetString("size"));
        Assert.Equal("#456", restored.Body.Blocks[^1].Attrs!.Value.GetProperty("duotone")[1].GetString());
        var dimensions = restored.Body.Blocks[3];
        Assert.Equal(123, dimensions.GetInt32("width"));
        Assert.Equal(77, dimensions.GetInt32("height"));
        Assert.Equal("123/77", dimensions.GetString("aspectRatio"));
        Assert.Equal("contain", dimensions.GetString("scale"));
        Assert.Equal(0.2, dimensions.Attrs!.Value.GetProperty("focalPoint").GetProperty("x").GetDouble());
        Assert.Equal("/dimensions.png", dimensions.GetString("src"));
        Assert.Equal("/dimensions-link", dimensions.GetString("link"));
        Assert.Equal("尺寸<strong>说明</strong>", dimensions.GetString("caption"));
        Assert.Equal("core/field", dimensions.Bindings!["src"].Source);
        Assert.Equal("dimension-image", dimensions.Bindings["src"].Args!.Value.GetProperty("key").GetString());
        Assert.Equal("auto", restored.Body.Blocks[4].GetString("width"));
        Assert.Equal("77.5px", restored.Body.Blocks[4].GetString("height"));
        Assert.Equal("1.618", restored.Body.Blocks[4].GetString("aspectRatio"));
        Assert.Equal("cover", restored.Body.Blocks[4].GetString("scale"));

        // 公共导入后的整篇正文再序列化重开，每张图片的作者属性和绑定声明逐项对账。
        var reopenedUnits = BlockTree.Parse(restored.Body.ToJson());
        Assert.Equal(tree.Blocks.Count, reopenedUnits.Blocks.Count);
        for (var index = 0; index < unitWidths.Length; index++)
        {
            var original = tree.Blocks[index + 5];
            var unitImage = reopenedUnits.Blocks[index + 5];
            if (unitWidths[index] is "20PX" or "0px")
                Assert.Equal(unitWidths[index] == "20PX" ? 20 : 0, unitImage.GetInt32("width"));
            else
                Assert.Equal(unitWidths[index], unitImage.GetString("width"));
            Assert.Equal(120, unitImage.GetInt32("height"));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original.Attrs!.Value.GetRawText()), JsonNode.Parse(unitImage.Attrs!.Value.GetRawText())), "非像素图片属性 " + index);
            if (index % 2 == 1)
                Assert.Equal(original.Bindings!["src"].Args!.Value.GetRawText(), unitImage.Bindings!["src"].Args!.Value.GetRawText());
            else
                Assert.Null(unitImage.Bindings);
            // 单靠普通 HTML 的 style 也能恢复单位，不从 900/600 的自然像素误读显示框。
            var plain = Assert.Single(converter.Convert("<figure><img src=\"/plain.png\" width=\"900\" height=\"600\" style=\"width:" + unitWidths[index] + ";height:auto\"></figure>").Blocks);
            if (unitWidths[index] is "20PX" or "0px")
                Assert.Equal(unitWidths[index] == "20PX" ? 20 : 0, plain.GetInt32("width"));
            else
                Assert.Equal(unitWidths[index], plain.GetString("width"));
            Assert.Equal("auto", plain.GetString("height"));
        }

        // 无本站私有数据的普通 HTML 也只读取允许的显示样式，非法输入不混入 CSS。
        var styled = Assert.Single(converter.Convert("<figure><img src=\"/styled.png\" width=\"900\" height=\"600\" style=\"width:123px;height:auto;aspect-ratio:123/77;object-fit:contain;object-position:20% 80%\"></figure>").Blocks);
        Assert.Equal(123, styled.GetInt32("width"));
        Assert.Equal("auto", styled.GetString("height"));
        Assert.Equal("123/77", styled.GetString("aspectRatio"));
        foreach (var invalid in new[]
        {
            """{"width":-1,"height":-2,"aspectRatio":"0/1","scale":"fill","focalPoint":{"x":-1,"y":0}}""",
            """{"width":"10px;color:red","height":"calc(50% + 2)","aspectRatio":"1/0","scale":"url(/bad)","focalPoint":{"x":0,"y":2}}""",
        })
        {
            var rejected = Assert.Single(converter.Convert("<!-- wp:image " + invalid + " --><figure><img src=\"/safe.png\"></figure><!-- /wp:image -->").Blocks);
            foreach (var name in new[] { "width", "height", "aspectRatio", "scale", "focalPoint" })
                Assert.False(rejected.Attrs!.Value.TryGetProperty(name, out _));
            Assert.Equal("/safe.png", rejected.GetString("src"));
        }

        foreach (var value in new[]
        {
            "12", "NaNpx", "1e999px", "calc(2)", "calc(1px + 2)", "calc(1px * 2px)",
            "calc(1px / 0)", "calc(100%- 2rem)", "calc(100% -2rem)", "clamp(1px, 2px)",
            "min(10px, 2)", "var(width)", "url(/bad)", "expression(alert(1))", "12px;color:red",
            "calc(1px/**/ + 2px)", @"var(--image\width)",
            "var(--" + new string('x', 506) + ")",
        })
        {
            var attributes = JsonSerializer.Serialize(new { width = value, height = value });
            var rejected = Assert.Single(converter.Convert("<!-- wp:image " + attributes + " --><figure><img src=\"/safe.png\" alt=\"保留\"></figure><!-- /wp:image -->").Blocks);
            Assert.False(rejected.Attrs!.Value.TryGetProperty("width", out _));
            Assert.False(rejected.Attrs!.Value.TryGetProperty("height", out _));
            Assert.Equal("/safe.png", rejected.GetString("src"));
            Assert.Equal("保留", rejected.GetString("alt"));
        }

        // 不从任意滤镜 URL 或 SVG 推导双色；畸形属性只忽略双色，图片本身仍可导入。
        foreach (var value in new[] { "null", "42", "[]", "[42,\"#fff\"]", "[null,\"#fff\"]", "[\"rgb(999,0,0)\",\"#fff\"]", "[\"#000\"]", "[\"#000\",\"#fff\",\"red\"]", "[\"url(https://bad.test/filter)\",\"#fff\"]", "[\"<svg/onload=alert(1)>\",\"#fff\"]", "\"var:preset|duotone|bad/slug\"", "{}" })
        {
            var malformed = Assert.Single(converter.Convert("<!-- wp:image {\"style\":{\"color\":{\"duotone\":" + value + "}}} --><figure><img src=\"/safe.png\" alt=\"保留\"></figure><!-- /wp:image -->").Blocks);
            Assert.Equal("core/image", malformed.Type);
            Assert.False(malformed.Attrs!.Value.TryGetProperty("duotone", out _));
            Assert.Null(malformed.GetString("duotonePreset"));
        }
        var fallback = Assert.Single(converter.Convert("<figure><img src=\"/safe.png\" style=\"filter:url(https://bad.test/filter)\"></figure>").Blocks);
        Assert.False(fallback.Attrs!.Value.TryGetProperty("duotone", out _));
        var conflict = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/image","attrs":{"duotonePreset":"unknown-theme-preset","duotone":["#000","#fff"]}}]}""").Blocks[0];
        Assert.Equal("var:preset|duotone|unknown-theme-preset", ImageTransfer.Attributes(conflict)["style"]!["color"]!["duotone"]!.GetValue<string>());
    }

    /// <summary>同一站点中，图库设置与新旧图片顺序经标准 WordPress 注释往返，运行时控件不进入保存 HTML。</summary>
    private static async Task VerifyGalleriesWxrAsync(IServiceProvider services, long? authorId)
    {
        var asset = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "gallery.png",
            Content = new MemoryStream(ApiClient.Pixel),
            AuthorId = authorId,
            Alt = "媒体替代文本",
        }, Ct)).Item!;
        var secondAsset = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "gallery-second.png",
            Content = new MemoryStream(ApiClient.Pixel),
            AuthorId = authorId,
            Alt = "第二个附件",
        }, Ct)).Item!;
        var converter = new HtmlBlockConverter();
        var source = $$$$"""
            <!-- wp:gallery {"columns":2,"linkTo":"lightbox","linkTarget":"_blank","navigationButtonType":"both","imageCrop":false,"randomOrder":true,"fixedHeight":false,"sizeSlug":"medium","aspectRatio":"4/3","align":"wide"} -->
            <figure class="wp-block-gallery alignwide has-nested-images columns-2">
            <!-- wp:image {"id":71,"sizeSlug":"medium","aspectRatio":"4/3","linkDestination":"none","lightbox":{"enabled":true}} --><figure class="wp-block-image size-medium"><img src="https://old.example/one-medium.png" alt="第一张" class="wp-image-71"/><figcaption class="wp-element-caption">子图<strong>一</strong></figcaption></figure><!-- /wp:image -->
            <!-- wp:image {"id":71,"sizeSlug":"large","linkDestination":"custom","lightbox":{"enabled":false}} --><figure class="wp-block-image size-large"><a href="https://old.example/destination" rel="nofollow  noreferrer sponsored custom-token" class="image-destination"><img src="https://old.example/two.png" alt="重复附件" class="wp-image-71"/></a><figcaption class="wp-element-caption">子图二</figcaption></figure><!-- /wp:image -->
            <!-- wp:image {"linkDestination":"media"} --><figure class="wp-block-image"><a href="https://old.example/external-full.png" target="_blank"><img src="https://old.example/external.png" alt="外部图片"/></a></figure><!-- /wp:image -->
            <figcaption class="blocks-gallery-caption wp-element-caption">图库<strong>总说明</strong></figcaption></figure><!-- /wp:gallery -->
            """;
        var mappedIds = new List<long>();
        var tree = converter.Convert(source, new HtmlConvertOptions
        {
            MapMediaId = id => { mappedIds.Add(id); return id == 71 ? asset.Id : null; },
            RewriteUrl = static url => url.Replace("https://old.example", "https://new.example", StringComparison.Ordinal),
        });
        Assert.Equal(new long[] { 71, 71 }, mappedIds);
        var gallery = Assert.Single(tree.Blocks);
        Assert.Equal("core/gallery", gallery.Type);
        Assert.Equal(3, gallery.Children.Count);
        Assert.Equal(2, gallery.Attrs!.Value.GetProperty("items").GetArrayLength());
        Assert.Equal("_blank", gallery.GetString("linkTarget"));
        Assert.Null(gallery.Children[0].GetString("linkTarget"));
        Assert.Null(gallery.Children[1].GetString("linkTarget"));
        Assert.Equal("_blank", gallery.Children[2].GetString("linkTarget"));
        Assert.Equal("图库<strong>总说明</strong>", gallery.GetString("caption"));
        Assert.Equal("子图<strong>一</strong>", gallery.Children[0].GetString("caption"));
        Assert.Equal("https://new.example/destination", gallery.Children[1].GetString("link"));
        Assert.Equal("https://new.example/external.png", gallery.Children[2].GetString("src"));
        Assert.True(gallery.Children[0].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        Assert.False(gallery.Children[1].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "原生嵌套图库",
            Slug = "gallery-original",
            AuthorId = authorId,
            Body = tree,
        }, Ct)).Content!;
        var legacy = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "旧图库",
            Slug = "gallery-legacy",
            AuthorId = authorId,
            Body = BlockTree.Parse($$$"""{"v":1,"blocks":[{"type":"core/gallery","attrs":{"items":[{{{secondAsset.Id}}},{{{asset.Id}}},{{{secondAsset.Id}}}],"randomOrder":true,"linkTo":"media","linkTarget":"_blank","sizeSlug":"thumbnail","aspectRatio":"16/9","caption":"旧图库总说明"}},{"type":"core/gallery"}]}"""),
        }, Ct)).Content!;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "gallery-original");
        var html = item.Element(content + "encoded")!.Value;
        var legacyHtml = export.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == legacy.Slug).Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:gallery", html, StringComparison.Ordinal);
        Assert.Contains("has-nested-images columns-2", html, StringComparison.Ordinal);
        Assert.DoesNotContain("is-cropped", html, StringComparison.Ordinal);
        foreach (var runtime in new[] { "<button", "<svg", "np-gallery", "np-image__enlarge", "data-np-", "data-full-src", "data-wp-" })
            Assert.DoesNotContain(runtime, html, StringComparison.Ordinal);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html))
        {
            Assert.Equal(3, document.QuerySelectorAll("figure.wp-block-image").Length);
            var links = document.QuerySelectorAll("a");
            Assert.Equal(2, links.Length);
            Assert.Null(links[0].GetAttribute("target"));
            Assert.Equal("nofollow  noreferrer sponsored custom-token", links[0].GetAttribute("rel"));
            Assert.Equal("image-destination", links[0].GetAttribute("class"));
            Assert.Equal("_blank", links[1].GetAttribute("target"));
            Assert.False(links[1].HasAttribute("rel"));
            Assert.Equal("图库<strong>总说明</strong>", Assert.Single(document.QuerySelectorAll("figcaption.blocks-gallery-caption")).InnerHtml);
        }
        var restoredGalleries = converter.Convert(legacyHtml).Blocks;
        Assert.Equal(2, restoredGalleries.Count);
        Assert.Equal("core/gallery", restoredGalleries[1].Type);
        Assert.Empty(restoredGalleries[1].Children);
        var legacyGallery = restoredGalleries[0];
        Assert.Equal(new[] { secondAsset.Id, asset.Id, secondAsset.Id }, legacyGallery.Children.Select(child => (long)child.GetInt32("media")));
        Assert.True(legacyGallery.GetBoolean("randomOrder"));
        Assert.All(legacyGallery.Children, child =>
        {
            Assert.Equal("thumbnail", child.GetString("size"));
            Assert.Equal("16/9", child.GetString("aspectRatio"));
            Assert.Equal("media", child.GetString("linkDestination"));
            Assert.Equal("_blank", child.GetString("linkTarget"));
            Assert.Null(child.GetString("rel"));
        });
        Assert.Equal(services.GetRequiredService<IMediaLibrary>().UrlFor(secondAsset, "thumbnail"), legacyGallery.Children[0].GetString("src"));
        Assert.Equal(services.GetRequiredService<IMediaLibrary>().UrlFor(asset, "thumbnail"), legacyGallery.Children[1].GetString("src"));
        Assert.Equal(secondAsset.Url, legacyGallery.Children[0].GetString("link"));
        Assert.Equal("_blank", legacyGallery.GetString("linkTarget"));
        Assert.Equal("旧图库总说明", legacyGallery.GetString("caption"));
        export.Root!.Element("channel")!.Elements("item").Where(entry => entry != item && entry.Element(wp + "post_id")?.Value != asset.Id.ToString(CultureInfo.InvariantCulture)).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "gallery-private";
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString())))
        {
            Assert.Equal(1, (await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId, FetchAttachments = true }, Ct)).Contents);
        }
        Assert.Equal(saved.Body.ToJson(), (await contents.FindAsync("post", "gallery-private", Ct))!.Body.ToJson());
        item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        item.Element(wp + "post_name")!.Value = "gallery-public";
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString())))
        {
            Assert.Equal(1, (await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId, FetchAttachments = true }, Ct)).Contents);
        }
        var restored = Assert.Single((await contents.FindAsync("post", "gallery-public", Ct))!.Body.Blocks);
        Assert.Equal(3, restored.Children.Count);
        Assert.Equal("both", restored.GetString("navigationButtonType"));
        Assert.Equal("lightbox", restored.GetString("linkTo"));
        Assert.Equal("_blank", restored.GetString("linkTarget"));
        Assert.Null(restored.Children[0].GetString("link"));
        Assert.Null(restored.Children[1].GetString("linkTarget"));
        Assert.Equal("nofollow  noreferrer sponsored custom-token", restored.Children[1].GetString("rel"));
        Assert.Equal("image-destination", restored.Children[1].GetString("linkClass"));
        Assert.Equal("_blank", restored.Children[2].GetString("linkTarget"));
        Assert.Null(restored.Children[2].GetString("rel"));
        Assert.True(restored.GetBoolean("randomOrder"));
        Assert.False(restored.GetBoolean("imageCrop"));
        Assert.False(restored.GetBoolean("fixedHeight"));
        Assert.Equal("4/3", restored.GetString("aspectRatio"));
        Assert.Equal("medium", restored.GetString("sizeSlug"));
        Assert.Equal("wide", restored.GetString("align"));
        Assert.Equal("图库<strong>总说明</strong>", restored.GetString("caption"));
        Assert.Equal("子图<strong>一</strong>", restored.Children[0].GetString("caption"));
        Assert.Equal("4/3", restored.Children[0].GetString("aspectRatio"));
        Assert.Equal("medium", restored.Children[0].GetString("size"));
        Assert.Equal("https://new.example/one-medium.png", restored.Children[0].GetString("src"));
        Assert.Null(restored.Children[1].GetString("aspectRatio"));
        Assert.Equal("custom", restored.Children[1].GetString("linkDestination"));
        Assert.Equal("media", restored.Children[2].GetString("linkDestination"));
        Assert.Equal("https://new.example/external.png", restored.Children[2].GetString("src"));
        Assert.Equal("https://new.example/external-full.png", restored.Children[2].GetString("link"));
        Assert.Equal(asset.Id, restored.Children[0].GetInt32("media"));
        Assert.Equal(asset.Id, restored.Children[1].GetInt32("media"));
        // 七种预设同时保留显式尺寸；不受恶意 CSS 声明或父级比例污染。
        foreach (var ratio in new[] { "1", "4/3", "3/4", "3/2", "2/3", "16/9", "9/16" })
        {
            var image = Assert.Single(converter.Convert("<!-- wp:image {\"aspectRatio\":\"" + ratio + "\",\"width\":\"320px\",\"height\":\"180px\"} --><figure><img src=\"/ratio.png\" style=\"aspect-ratio:" + ratio + ";filter:url(https://bad.test);width:expression(alert(1))\"></figure><!-- /wp:image -->").Blocks);
            Assert.Equal(ratio, image.GetString("aspectRatio"));
            using var imageDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument("<figure><img src=\"/ratio.png\" style=\"filter:url(https://bad.test);aspect-ratio:1\"></figure>");
            var encoded = ImageTransfer.Export(image, imageDocument.Body!.FirstElementChild)!.Value;
            Assert.Contains("style=\"aspect-ratio:" + ratio + ";width:320px;height:180px\"", encoded.Html, StringComparison.Ordinal);
            Assert.DoesNotContain("bad.test", encoded.Html, StringComparison.Ordinal);
            Assert.Equal(ratio, Assert.Single(converter.Convert("<!-- wp:image " + encoded.Attributes + " -->" + encoded.Html + "<!-- /wp:image -->").Blocks).GetString("aspectRatio"));
        }
        foreach (var ratio in new[] { "auto", "16/9;filter:url(x)", "expression(alert(1))", "url(https://bad.test)", "1/0" })
        {
            var invalid = Assert.Single(converter.Convert("<!-- wp:image {\"aspectRatio\":\"" + ratio + "\"} --><figure><img src=\"/safe.png\" style=\"aspect-ratio:4/3\"></figure><!-- /wp:image -->").Blocks);
            Assert.Null(invalid.GetString("aspectRatio"));
        }
        Assert.Equal("16/9", Assert.Single(converter.Convert("<figure class=\"wp-block-image\"><img src=\"/plain.png\" style=\"color:red;aspect-ratio:16/9;filter:url(https://bad.test)\"></figure>").Blocks).GetString("aspectRatio"));
        var automatic = Assert.Single(converter.Convert("<!-- wp:gallery {\"aspectRatio\":\"auto\",\"randomOrder\":false} --><figure class=\"wp-block-gallery has-nested-images columns-default is-cropped\"><!-- wp:image {\"sizeSlug\":\"full\"} --><figure class=\"wp-block-image size-full\"><img src=\"/original.png\"/></figure><!-- /wp:image --></figure><!-- /wp:gallery -->").Blocks);
        Assert.False(automatic.Attrs!.Value.TryGetProperty("columns", out _));
        Assert.Equal("auto", automatic.GetString("aspectRatio"));
        Assert.False(automatic.GetBoolean("randomOrder"));
        Assert.Null(automatic.Children[0].GetString("aspectRatio"));
        Assert.Equal("full", automatic.Children[0].GetString("size"));
        var oldMarkup = Assert.Single(converter.Convert("<ul class=\"wp-block-gallery columns-2 is-cropped\"><li class=\"blocks-gallery-item\"><figure><img src=\"/old.png\" data-id=\"71\"/><figcaption>子图旧说明</figcaption></figure></li><li class=\"blocks-gallery-item\"><figure><img src=\"/external.png\"/></figure></li></ul>").Blocks);
        Assert.Equal(2, oldMarkup.Children.Count);
        Assert.Null(oldMarkup.GetString("caption"));
        Assert.Equal("子图旧说明", oldMarkup.Children[0].GetString("caption"));
        Assert.Equal(71, oldMarkup.Children[0].GetInt32("media"));
        var shortcode = Assert.Single(converter.Convert("[gallery ids=\"71,71\" columns=\"2\"]").Blocks);
        Assert.Equal(2, shortcode.Attrs!.Value.GetProperty("items").GetArrayLength());
        Assert.Equal(2, Assert.Single(converter.Convert("<!-- wp:gallery {\"ids\":[71,71]} /-->").Blocks).Attrs!.Value.GetProperty("items").GetArrayLength());
    }

    private static async Task VerifyLightboxImagesWxrAsync(IServiceProvider services, long? authorId)
    {
        var asset = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "lightbox.png",
            Content = new MemoryStream(ApiClient.Pixel),
            AuthorId = authorId,
        }, Ct)).Item!;
        var converter = new HtmlBlockConverter();
        var source = $$$$"""
            <!-- wp:image {"id":{{{{asset.Id}}}},"sizeSlug":"large","lightbox":{"enabled":true},"style":{"color":{"duotone":["#123456","#abcdef"]}}} --><figure class="wp-block-image size-large"><img src="https://old.example/lightbox.png" alt="山湖" class="wp-image-{{{{asset.Id}}}}"/><figcaption class="wp-element-caption">灯箱<strong>说明</strong></figcaption></figure><!-- /wp:image -->
            <!-- wp:image {"lightbox":{"enabled":false}} --><figure class="wp-block-image"><img src="/disabled.png" alt="关闭"/></figure><!-- /wp:image -->
            <!-- wp:image --><figure class="wp-block-image"><img src="/default.png" alt="沿用主题"/></figure><!-- /wp:image -->
            <!-- wp:image {"lightbox":{"enabled":true},"linkDestination":"custom"} --><figure class="wp-block-image"><a href="https://old.example/link" target="_blank" rel="nofollow opener custom-token" class="linked-image"><img src="/linked.png" alt="普通链接"/></a></figure><!-- /wp:image -->
            <!-- wp:image {"lightbox":{"enabled":true},"isDecorative":true} --><figure class="wp-block-image"><img src="/decorative.png" alt="" role="none"/></figure><!-- /wp:image -->
            """;
        var tree = converter.Convert(source, new HtmlConvertOptions
        {
            MapMediaId = static id => id,
            RewriteUrl = static url => url.Replace("https://old.example", "https://new.example", StringComparison.Ordinal),
        });
        Assert.Equal(5, tree.Blocks.Count);
        Assert.True(tree.Blocks[0].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        Assert.False(tree.Blocks[1].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        Assert.False(tree.Blocks[2].Attrs!.Value.TryGetProperty("lightbox", out _));
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "图片灯箱往返",
            Slug = "lightbox-original",
            AuthorId = authorId,
            Body = tree,
        }, Ct)).Content!;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "lightbox-original");
        export.Root!.Element("channel")!.Elements("item").Where(entry => entry != item && entry.Element(wp + "post_id")?.Value != asset.Id.ToString(CultureInfo.InvariantCulture)).Remove();
        var html = item.Element(content + "encoded")!.Value;
        Assert.Contains("\"lightbox\":{\"enabled\":true}", html, StringComparison.Ordinal);
        Assert.Contains("\"lightbox\":{\"enabled\":false}", html, StringComparison.Ordinal);
        foreach (var runtime in new[] { "<button", "<svg", "np-image__enlarge", "data-full-src", "data-dialog-label", "wp-lightbox-overlay", "data-wp-", "nonce", "filter:" })
            Assert.DoesNotContain(runtime, html, StringComparison.Ordinal);
        using (var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html))
        {
            Assert.Equal(5, document.QuerySelectorAll("figure.wp-block-image").Length);
            Assert.Equal("https://new.example/link", Assert.Single(document.QuerySelectorAll("a")).GetAttribute("href"));
            Assert.Equal("灯箱<strong>说明</strong>", Assert.Single(document.QuerySelectorAll("figcaption.wp-element-caption")).InnerHtml);
        }
        async Task<Content> Import(string slug)
        {
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            Assert.Equal(1, (await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId, FetchAttachments = true }, Ct)).Contents);
            return (await contents.FindAsync("post", slug, Ct))!;
        }
        Assert.Equal(saved.Body.ToJson(), (await Import("lightbox-private")).Body.ToJson());
        item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        var restored = (await Import("lightbox-public")).Body;
        Assert.True(restored.Blocks[0].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        Assert.False(restored.Blocks[1].Attrs!.Value.GetProperty("lightbox").GetProperty("enabled").GetBoolean());
        Assert.False(restored.Blocks[2].Attrs!.Value.TryGetProperty("lightbox", out _));
        Assert.Equal(asset.Id, restored.Blocks[0].GetInt32("media"));
        Assert.Equal("https://new.example/lightbox.png", restored.Blocks[0].GetString("src"));
        Assert.Equal("#123456", restored.Blocks[0].Attrs!.Value.GetProperty("duotone")[0].GetString());
        Assert.Equal("https://new.example/link", restored.Blocks[3].GetString("link"));
        Assert.Equal("_blank", restored.Blocks[3].GetString("linkTarget"));
        Assert.Equal("nofollow custom-token", restored.Blocks[3].GetString("rel"));
        Assert.Equal("linked-image", restored.Blocks[3].GetString("linkClass"));
        Assert.Contains("href=\"https://new.example/link\" target=\"_blank\" rel=\"nofollow custom-token\" class=\"linked-image\"", html, StringComparison.Ordinal);
        Assert.True(restored.Blocks[4].GetBoolean("isDecorative"));
        foreach (var value in new[] { "null", "true", "[]", "{}", "{\"enabled\":\"true\"}", "{\"enabled\":1}" })
        {
            var malformed = Assert.Single(converter.Convert("<!-- wp:image {\"lightbox\":" + value + "} --><figure><img src=\"/safe.png\"/></figure><!-- /wp:image -->").Blocks);
            Assert.Equal("core/image", malformed.Type);
            Assert.False(malformed.Attrs!.Value.TryGetProperty("lightbox", out _));
            Assert.Null(ImageTransfer.Attributes(BlockTree.Parse("{\"v\":1,\"blocks\":[{\"type\":\"core/image\",\"attrs\":{\"lightbox\":" + value + "}}]}").Blocks[0])["lightbox"]);
        }
    }

    private static async Task VerifyDecorativeImagesWxrAsync(IServiceProvider services, long? authorId)
    {
        var media = services.GetRequiredService<IMediaLibrary>();
        var asset = (await media.UploadAsync(new MediaUpload { FileName = "decorative.png", Content = new MemoryStream(ApiClient.Pixel), Alt = "媒体库描述", Caption = "媒体库说明", AuthorId = authorId }, Ct)).Item!;
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "装饰图片往返",
            Slug = "decorative-original",
            AuthorId = authorId,
            Body = BlockTree.Parse($$$"""{"v":1,"blocks":[{"type":"core/image","attrs":{"media":{{{asset.Id}}},"isDecorative":true,"alt":"作者旧描述","caption":"作者旧说明","link":"/old"}},{"type":"core/image","attrs":{"media":{{{asset.Id}}},"alt":"","caption":"常规说明","link":"/normal"}},{"type":"core/image","attrs":{"src":"/old-empty.png","alt":""}}]}"""),
        }, Ct)).Content!;
        var decorative = saved.Body.Blocks[0];
        Assert.Equal("", decorative.GetString("alt"));
        Assert.Null(decorative.GetString("link"));
        Assert.Null(decorative.GetString("caption"));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "decorative-original");
        export.Root!.Element("channel")!.Elements("item").Where(entry => entry != item).Remove();
        var html = item.Element(content + "encoded")!.Value;
        Assert.Contains("\"isDecorative\":true", html, StringComparison.Ordinal);
        using (var doc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html))
        {
            var images = doc.QuerySelectorAll("img");
            Assert.Equal("", images[0].GetAttribute("alt"));
            Assert.Equal("none", images[0].GetAttribute("role"));
            Assert.Null(images[0].Closest("a"));
            Assert.Null(images[0].Closest("figure")!.QuerySelector("figcaption"));
            Assert.Equal("", images[1].GetAttribute("alt"));
            Assert.Null(images[1].GetAttribute("role"));
            Assert.Null(images[2].GetAttribute("role"));
        }
        async Task<Content> Import(string slug)
        {
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            Assert.Equal(1, (await services.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { FallbackAuthorId = authorId }, Ct)).Contents);
            return (await contents.FindAsync("post", slug, Ct))!;
        }
        Assert.Equal(saved.Body.ToJson(), (await Import("decorative-local")).Body.ToJson());
        item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        // WordPress 注释可独立承载身份；无 role 的空替代文本仍是普通图片。
        item.Element(content + "encoded")!.Value = html.Replace(" role=\"none\"", "", StringComparison.Ordinal);
        var restored = await Import("decorative-public");
        Assert.True(restored.Body.Blocks[0].GetBoolean("isDecorative"));
        Assert.Equal("", restored.Body.Blocks[0].GetString("alt"));
        Assert.Null(restored.Body.Blocks[0].GetString("link"));
        Assert.Null(restored.Body.Blocks[0].GetString("caption"));
        Assert.False(restored.Body.Blocks[1].GetBoolean("isDecorative"));
        Assert.Equal("/normal", restored.Body.Blocks[1].GetString("link"));
        Assert.Equal("常规说明", restored.Body.Blocks[1].GetString("caption"));
        Assert.False(restored.Body.Blocks[2].GetBoolean("isDecorative"));
        var classic = new HtmlBlockConverter().Convert("""<figure><a href="/old"><img src="/dec.png" alt="旧描述" role="presentation"></a><figcaption>旧说明</figcaption></figure><figure><img src="/none.png" role="none" alt=""></figure><figure><img src="/empty.png" alt=""></figure>""");
        Assert.True(classic.Blocks[0].GetBoolean("isDecorative"));
        Assert.True(classic.Blocks[1].GetBoolean("isDecorative"));
        Assert.Null(classic.Blocks[0].GetString("link"));
        Assert.Null(classic.Blocks[0].GetString("caption"));
        Assert.Equal("", classic.Blocks[0].GetString("alt"));
        Assert.False(classic.Blocks[2].GetBoolean("isDecorative"));
    }

    private static async Task VerifyFootnotesWxrAsync(IServiceProvider services, long? authorId)
    {
        const string firstId = "64b20c53-147a-47fe-a972-a2606b5b2786";
        const string secondId = "a87db6d0-ffff-43a3-8b69-9fed7af7c9f6";
        const string thirdId = "71437eb6-e9de-418b-ab7d-c8012d495100";
        const string imageUrl = "https://old.example.com/wp-content/uploads/2024/01/footnote.png";
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var notes = new JsonArray
        {
            new JsonObject { ["id"] = firstId, ["content"] = $"<strong>注 &lt;甲&gt; &amp;</strong><a href=\"{imageUrl}\">附件</a><img class=\"wp-image-99001\" src=\"{imageUrl}\" alt=\"注图\" style=\"width: 12px;\">" },
            new JsonObject { ["id"] = secondId, ["content"] = "" },
            new JsonObject { ["id"] = thirdId, ["content"] = "<script>bad()</script><a href=\"javascript:bad()\">安全文字</a>" },
            new JsonObject { ["id"] = firstId, ["content"] = "重复不会覆盖第一项" },
            new JsonObject { ["id"] = "bad", ["content"] = "非法 ID" },
            12,
        };
        var html = "<!-- wp:paragraph --><p>正文<sup data-fn=\"" + firstId.ToUpperInvariant() + "\" class=\"fn\" onclick=\"bad()\"><a href=\"javascript:bad()\">01</a></sup></p><!-- /wp:paragraph -->" +
            "<!-- wp:quote --><blockquote><p>引用正文</p><cite>作者" + BlockFootnotes.Reference(secondId, 2) + "</cite></blockquote><!-- /wp:quote -->" +
            "<!-- wp:code --><pre class=\"wp-block-code\"><code>源码" + BlockFootnotes.Reference(thirdId, 3) + "</code></pre><!-- /wp:code -->\n<!-- wp:footnotes /-->";
        XElement Meta(string key, string value) => new(wp + "postmeta", new XElement(wp + "meta_key", key), new XElement(wp + "meta_value", new XCData(value)));
        XElement Post(long id, string slug, string body, string metadata) => new("item", new XElement("title", slug), new XElement(wp + "post_id", id), new XElement(wp + "post_name", slug), new XElement(wp + "post_type", "post"), new XElement(wp + "status", "draft"), new XElement(content + "encoded", new XCData(body)), Meta("footnotes", metadata));
        var channel = new XElement("channel", new XElement(wp + "wxr_version", "1.2"), new XElement(wp + "base_site_url", "https://old.example.com"),
            new XElement("item", new XElement("title", "脚注图片"), new XElement(wp + "post_id", 99001), new XElement(wp + "post_type", "attachment"), new XElement(wp + "attachment_url", imageUrl)),
            Post(99002, "wp-footnotes", html, notes.ToJsonString()));
        var feed = new XDocument(new XElement("rss", new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "content", content), channel));
        var importer = services.GetRequiredService<IWxrImporter>();
        async Task Import(XDocument xml, bool fetch = false)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml.ToString()));
            var result = await importer.ImportAsync(stream, new WxrImportOptions { FetchAttachments = fetch, FallbackAuthorId = authorId }, Ct);
            Assert.Equal(1, result.Contents);
        }
        await Import(feed, fetch: true);
        var contents = services.GetRequiredService<IContentStore>();
        var saved = (await contents.FindAsync("post", "wp-footnotes", Ct))!;
        var list = saved.Body.Blocks.Single(static block => block.Type == "core/footnotes");
        var values = list.Attrs!.Value.GetProperty("notes");
        Assert.Equal(3, values.GetArrayLength());
        Assert.Equal("", values[1].GetProperty("content").GetString());
        Assert.Contains("&lt;甲&gt; &amp;", values[0].GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.DoesNotContain(imageUrl, values[0].GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.Contains("<img", values[0].GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", values[2].GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", values[2].GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.Contains(BlockFootnotes.Reference(firstId, 1)!, saved.Body.Blocks[0].GetString("text")!, StringComparison.Ordinal);
        Assert.Contains(BlockFootnotes.Reference(secondId, 2)!, saved.Body.Blocks[1].GetString("citation")!, StringComparison.Ordinal);
        Assert.Contains(BlockFootnotes.Reference(thirdId, 3)!, saved.Body.Blocks[2].GetString("formattedText")!, StringComparison.Ordinal);
        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "wp-footnotes");
        Assert.Contains("<!-- wp:footnotes /-->", item.Element(content + "encoded")!.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("wp-block-footnotes", item.Element(content + "encoded")!.Value, StringComparison.Ordinal);
        var meta = item.Elements(wp + "postmeta").Single(entry => entry.Element(wp + "meta_key")?.Value == "footnotes");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(values.GetRawText()), JsonNode.Parse(meta.Element(wp + "meta_value")!.Value)));
        export.Root!.Element("channel")!.Elements("item").Where(entry => entry != item).Remove();
        item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        item.Element(wp + "post_id")!.Value = "99003";
        item.Element(wp + "post_name")!.Value = "wp-footnotes-public";
        await Import(export);
        var restored = (await contents.FindAsync("post", "wp-footnotes-public", Ct))!;
        Assert.Equal(new BlockTree { Blocks = saved.Body.Blocks.Take(3).ToArray() }.ToJson(), new BlockTree { Blocks = restored.Body.Blocks.Take(3).ToArray() }.ToJson());
        var restoredNotes = restored.Body.Blocks.Single(static block => block.Type == "core/footnotes").Attrs!.Value.GetProperty("notes");
        Assert.Equal(values.EnumerateArray().Select(static note => note.GetProperty("id").GetString()), restoredNotes.EnumerateArray().Select(static note => note.GetProperty("id").GetString()));
        for (var index = 1; index < values.GetArrayLength(); index++)
            Assert.Equal(values[index].GetProperty("content").GetString(), restoredNotes[index].GetProperty("content").GetString());
        using (var expectedNote = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(values[0].GetProperty("content").GetString()!))
        using (var actualNote = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(restoredNotes[0].GetProperty("content").GetString()!))
        {
            Assert.Equal(expectedNote.Body!.TextContent, actualNote.Body!.TextContent);
            Assert.Equal(expectedNote.QuerySelector("a")!.GetAttribute("href"), actualNote.QuerySelector("a")!.GetAttribute("href"));
            foreach (var attribute in new[] { "src", "alt", "style" })
                Assert.Equal(expectedNote.QuerySelector("img")!.GetAttribute(attribute), actualNote.QuerySelector("img")!.GetAttribute(attribute));
        }
        // 私有树优先；坏的公开元数据不能覆盖已有的合法块树。
        item.Add(Meta("_netpress_blocks", saved.Body.ToJson()));
        meta.Element(wp + "meta_value")!.Value = "not-json";
        item.Element(wp + "post_id")!.Value = "99004";
        item.Element(wp + "post_name")!.Value = "wp-footnotes-private";
        await Import(export);
        Assert.Equal(saved.Body.ToJson(), (await contents.FindAsync("post", "wp-footnotes-private", Ct))!.Body.ToJson());
        item.Elements(wp + "postmeta").Where(entry => entry.Element(wp + "meta_key")?.Value == "_netpress_blocks").Remove();
        var variant = 0;
        foreach (var invalid in new[] { "not-json", "{}", "12", "[]" })
        {
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = "wp-footnotes-empty-" + variant++;
            item.Element(content + "encoded")!.Value = "<!-- wp:paragraph --><p>普通正文 &lt;保留&gt;</p><!-- /wp:paragraph --><!-- wp:footnotes /-->";
            meta.Element(wp + "meta_value")!.Value = invalid;
            await Import(export);
            var empty = (await contents.FindAsync("post", item.Element(wp + "post_name")!.Value, Ct))!;
            Assert.Contains("普通正文", empty.Body.Blocks[0].GetString("text")!, StringComparison.Ordinal);
            Assert.Equal(0, empty.Body.Blocks.Single(static block => block.Type == "core/footnotes").Attrs!.Value.GetProperty("notes").GetArrayLength());
        }
        using var emptyBuffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(emptyBuffer, new WxrExportOptions(), Ct);
        var emptyItem = XDocument.Parse(Encoding.UTF8.GetString(emptyBuffer.ToArray())).Descendants("item").Single(entry => entry.Element(wp + "post_name")?.Value == "wp-footnotes-empty-3");
        Assert.Equal("[]", emptyItem.Elements(wp + "postmeta").Single(entry => entry.Element(wp + "meta_key")?.Value == "footnotes").Element(wp + "meta_value")!.Value);
        Assert.Contains("<!-- wp:footnotes /-->", emptyItem.Element(content + "encoded")!.Value, StringComparison.Ordinal);
    }

    /// <summary>同一迁移链验证公开音频资料、封面映射及原文件标签与本地编辑相互独立。</summary>
    private static async Task VerifyAudioAttachmentTransferAsync(IServiceProvider services, long authorId)
    {
        static Task<byte[]> Fixture(string name) => File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio", name), Ct);
        XNamespace wp = "http://wordpress.org/export/1.2/";
        var library = services.GetRequiredService<IMediaLibrary>();
        var contents = services.GetRequiredService<IContentStore>();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var sourceIds = new HashSet<long>();
        async Task<MediaItem> Upload(string name, byte[] bytes)
        {
            using var input = new MemoryStream(bytes);
            var item = (await library.UploadAsync(new MediaUpload { FileName = name, Content = input, Title = name, AuthorId = authorId, ExtractEmbeddedArtwork = false }, Ct)).Item!;
            Assert.NotNull(item);
            Assert.Null(item.Artwork);
            sourceIds.Add(item.Id);
            files[Path.GetFileName(new Uri("https://example.invalid" + item.Url).AbsolutePath)] = bytes;
            return item;
        }
        var embedded = await Upload("audio-transfer-embedded.png", await Fixture("cover.png"));
        var custom = await Upload("audio-transfer-custom.png", ApiClient.Pixel);
        var originals = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var name in new[] { "chosen", "removed", "automatic", "shared" })
        {
            var item = await Upload("audio-transfer-" + name + ".mp3", await Fixture("metadata.mp3"));
            var content = (await contents.GetAsync(item.Id, Ct))!;
            var fields = content.Fields.ToDictionary(StringComparer.Ordinal);
            fields[MediaContentType.ArtistField] = JsonSerializer.SerializeToElement("导出后艺术家");
            fields[MediaContentType.AlbumField] = JsonSerializer.SerializeToElement("导出后专辑");
            fields[MediaContentType.YearField] = JsonSerializer.SerializeToElement(2031);
            fields[MediaContentType.TrackNumberField] = JsonSerializer.SerializeToElement("9/20");
            fields[MediaContentType.GenreField] = JsonSerializer.SerializeToElement("手动流派");
            if (name == "removed")
            {
                foreach (var key in new[] { MediaContentType.ArtistField, MediaContentType.AlbumField, MediaContentType.YearField, MediaContentType.TrackNumberField, MediaContentType.GenreField })
                    fields.Remove(key);
            }
            var draft = MediaContentType.WithDescription(content.ToDraft() with { Fields = fields, FeaturedMediaId = name == "chosen" ? custom.Id : null }, "迁移描述");
            Assert.False((await contents.SaveAsync(draft, Ct)).Vetoed);
            originals[name] = (await library.GetAsync(item.Id, Ct))!;
        }
        using var exported = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(exported, new WxrExportOptions(), Ct);
        var document = XDocument.Parse(Encoding.UTF8.GetString(exported.ToArray()));
        var channel = document.Root!.Element("channel")!;
        channel.Elements("item").Where(item => !sourceIds.Contains(long.Parse(item.Element(wp + "post_id")!.Value, CultureInfo.InvariantCulture))).Remove();
        Assert.Equal(6, channel.Elements("item").Count());
        string? Meta(XElement item, string key) => item.Elements(wp + "postmeta").SingleOrDefault(meta => meta.Element(wp + "meta_key")?.Value == key)?.Element(wp + "meta_value")?.Value;
        foreach (var (name, original) in originals)
        {
            var item = channel.Elements("item").Single(item => item.Element(wp + "post_id")!.Value == original.Id.ToString(CultureInfo.InvariantCulture));
            Assert.NotNull(Meta(item, "_netpress_fields"));
            Assert.NotNull(Meta(item, "_wp_attachment_metadata"));
            Assert.Equal(name == "chosen" ? custom.Id.ToString(CultureInfo.InvariantCulture) : "0", Meta(item, "_thumbnail_id"));
            if (name != "removed")
            {
                Assert.Equal("导出后艺术家", Meta(item, MediaContentType.ArtistField));
                Assert.Equal("2031", Meta(item, MediaContentType.YearField));
                Assert.Equal("9/20", Meta(item, MediaContentType.TrackNumberField));
                Assert.Equal("手动流派", Meta(item, MediaContentType.GenreField));
            }
            else
            {
                Assert.Contains("s:6:\"artist\";s:0:\"\";", Meta(item, "_wp_attachment_metadata")!, StringComparison.Ordinal);
                Assert.Contains("s:4:\"year\";s:0:\"\";", Meta(item, "_wp_attachment_metadata")!, StringComparison.Ordinal);
            }
        }

        var failures = new List<string>();
        async Task VerifyCase(string mode, bool audioFirst)
        {
            var transfer = new XDocument(document);
            var transferChannel = transfer.Root!.Element("channel")!;
            foreach (var item in transferChannel.Elements("item"))
            {
                if (mode != "private")
                    item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                if (mode == "native")
                    item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("media_", StringComparison.Ordinal) == true).Remove();
                if (item.Element("title")!.Value is "audio-transfer-automatic.mp3" or "audio-transfer-shared.mp3")
                    item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value == "_thumbnail_id").Remove();
            }
            var ordered = transferChannel.Elements("item").OrderBy(item => item.Element("title")!.Value.EndsWith(".mp3", StringComparison.Ordinal) == audioFirst ? 0 : 1).ToArray();
            ordered.Remove();
            transferChannel.Add(ordered);
            await using var factory = new SiteFactory();
            var fetcher = new AudioTransferFetcher(files);
            await using var target = await factory.CreateAsync([typeof(PostsPlugin)], configure: null, theme: null, themesPath: null, install: true, cancellationToken: Ct,
                hostServices: host => host.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<IAttachmentFetcher>(fetcher))));
            await using var targetScope = target.CreateScope();
            var targetServices = targetScope.ServiceProvider;
            var targetLibrary = targetServices.GetRequiredService<IMediaLibrary>();
            var targetContents = targetServices.GetRequiredService<IContentStore>();
            var importer = targetServices.GetRequiredService<IWxrImporter>();
            var options = new WxrImportOptions { FetchAttachments = true };
            async Task<WxrImportReport> Import()
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(transfer.ToString()));
                return await importer.ImportAsync(input, options, Ct);
            }
            var report = await Import();
            Assert.Empty(report.Problems);
            Assert.Equal(6, report.Media);
            Assert.Equal(6, fetcher.Requested.Count);
            var all = (await targetLibrary.QueryAsync(new MediaQuery { PageSize = 100 }, Ct)).Items;
            Assert.Equal(6, all.Count);
            Assert.Equal(2, all.Count(item => item.IsImage));
            var targetCustom = all.Single(item => item.Title == custom.Title);
            var targetEmbedded = all.Single(item => item.Title == embedded.Title);
            var restored = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
            foreach (var (name, source) in originals)
            {
                var item = all.Single(item => item.Title == source.Title);
                restored[name] = item;
                Assert.Equal(source.Description, item.Description);
                Assert.Equal(source.Artist, item.Artist);
                Assert.Equal(source.Album, item.Album);
                Assert.Equal(source.Year, item.Year);
                Assert.Equal(source.TrackNumber, item.TrackNumber);
                Assert.Equal(source.Genre, item.Genre);
                Assert.Equal(source.DurationSeconds, item.DurationSeconds);
                Assert.Equal(name switch { "chosen" => (long?)targetCustom.Id, "removed" => null, _ => targetEmbedded.Id }, item.Artwork?.Id);
                using var bytes = await targetServices.GetRequiredService<IFileStore>().OpenReadAsync(item.Path, Ct);
                Assert.NotNull(bytes);
                using var copy = new MemoryStream();
                await bytes.CopyToAsync(copy, Ct);
                Assert.Equal(await Fixture("metadata.mp3"), copy.ToArray());
            }
            Assert.Equal(restored["automatic"].Artwork, restored["shared"].Artwork);
            var local = (await targetContents.GetAsync(restored["automatic"].Id, Ct))!;
            var localFields = local.Fields.ToDictionary(StringComparer.Ordinal);
            localFields[MediaContentType.ArtistField] = JsonSerializer.SerializeToElement("导入后本地艺术家");
            localFields.Remove(MediaContentType.YearField);
            Assert.False((await targetContents.SaveAsync(MediaContentType.WithDescription(local.ToDraft() with { Fields = localFields, FeaturedMediaId = targetCustom.Id }, "导入后本地描述"), Ct)).Vetoed);
            var edited = (await targetLibrary.GetAsync(local.Id, Ct))!;
            var again = await Import();
            Assert.Empty(again.Problems);
            Assert.Equal((0, 6), (again.Media, again.Skipped));
            Assert.Equal(6, fetcher.Requested.Count);
            Assert.Equal(6, (await targetLibrary.QueryAsync(new MediaQuery { PageSize = 100 }, Ct)).Total);
            Assert.Equal(edited, await targetLibrary.GetAsync(local.Id, Ct));
            foreach (var (name, item) in restored.Where(pair => pair.Key != "automatic"))
                Assert.Equal(item, await targetLibrary.GetAsync(item.Id, Ct));
        }
        foreach (var mode in new[] { "private", "public", "native" })
        {
            foreach (var audioFirst in new[] { true, false })
            {
                try
                {
                    await VerifyCase(mode, audioFirst);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    failures.Add($"{mode} / audioFirst={audioFirst}: {error}");
                }
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        // 解析边界直接核验纯解析器，避免恶意资料靠附件标签回退掩盖错误。
        var mapReader = typeof(HtmlBlockConverter).Assembly.GetType("NetPress.Transfer.Wxr.WxrMetaValues", throwOnError: true)!
            .GetMethod("ReadMap", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        IReadOnlyDictionary<string, string>? ReadMap(string value) => (IReadOnlyDictionary<string, string>?)mapReader.Invoke(null, [value]);
        var nested = ReadMap("a:3:{s:6:\"artist\";s:6:\"艺术\";s:5:\"sizes\";a:1:{s:5:\"thumb\";a:1:{s:5:\"width\";i:16;}}s:4:\"year\";i:2024;}");
        Assert.NotNull(nested);
        Assert.Equal("艺术", nested["artist"]);
        Assert.Equal("2024", nested["year"]);
        Assert.False(nested.ContainsKey("sizes"));
        foreach (var bad in new[] {
            "a:1:{s:6:\"artist\";O:8:\"stdClass\":0:{}}",
            "a:1:{s:6:\"artist\";R:1;}",
            "a:1:{s:6:\"artist\";r:1;}",
            "a:1:{s:6:\"artist\";s:999:\"短\";}",
            "a:4097:{}",
            "a:1:{s:6:\"artist\";d:INF;}",
            "a:1:{s:6:\"artist\";a:4096:{" + string.Concat(Enumerable.Repeat("i:0;i:1;", 4096)) + "}}",
            "a:1:{s:6:\"artist\";" + string.Concat(Enumerable.Repeat("a:1:{i:0;", 18)) + "i:1;" + new string('}', 19),
            new string('a', 1024 * 1024 + 1),
            "a:1:{s:6:\"artist\";s:2:\"ok\";}", // 再去掉末尾括号验证截断。
        })
        {
            var value = bad.EndsWith("s:2:\"ok\";}", StringComparison.Ordinal) ? bad[..^1] : bad;
            Assert.Null(ReadMap(value));
        }
    }

    /// <summary>按附件原件地址提供固定字节，不访问播放列表里的任何远端地址。</summary>
    private sealed class AudioTransferFetcher(IReadOnlyDictionary<string, byte[]> files) : IAttachmentFetcher
    {
        public List<string> Requested { get; } = [];
        public Task<FetchedAttachment?> FetchAsync(Uri url, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requested.Add(url.ToString());
            var name = Path.GetFileName(url.AbsolutePath);
            return Task.FromResult(files.TryGetValue(name, out var bytes)
                ? new FetchedAttachment(new MemoryStream(bytes), name, "application/octet-stream") : null);
        }
    }

    private static async Task VerifyAttachmentDescriptionAsync(IServiceProvider services, FakeFetcher fetcher, long? authorId)
    {
        var importer = services.GetRequiredService<IWxrImporter>();
        var options = new WxrImportOptions { FetchAttachments = true, FallbackAuthorId = authorId };
        var report = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(WordPressSample)), options, Ct);
        Assert.Equal(1, report.Media);

        var contents = services.GetRequiredService<IContentStore>();
        var media = services.GetRequiredService<IMediaLibrary>();
        var content = await contents.FindAsync(MediaContentType.Name, "photo", Ct);
        Assert.NotNull(content);
        var photo = await media.GetAsync(content.Id, Ct);
        Assert.NotNull(photo);
        Assert.Equal(("照片替代文本", "附件图片说明", "<p>附件描述 &amp; 原文</p>\n第二行 ]]> 边界"), (photo.Alt, photo.Caption, photo.Description));
        Assert.True(content.Body.IsEmpty);

        using var buffer = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var attachment = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray())).Descendants("item").Single(static item => item.Element("title")?.Value == "photo");
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace excerptNamespace = "http://wordpress.org/export/1.2/excerpt/";
        Assert.Equal(photo.Description, attachment.Element(contentNamespace + "encoded")!.Value);
        Assert.Equal(photo.Caption, attachment.Element(excerptNamespace + "encoded")!.Value);

        const string editedDescription = "用户改过的描述";
        var draft = MediaContentType.WithDescription(content.ToDraft(), editedDescription);
        Assert.False((await contents.SaveAsync(draft, Ct)).Vetoed);
        var again = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(WordPressSample)), options, Ct);
        Assert.Equal(0, again.Media);
        Assert.Single(fetcher.Requested, static url => url.EndsWith("/photo.jpg", StringComparison.Ordinal));
        Assert.Equal(editedDescription, (await media.GetAsync(photo.Id, Ct))!.Description);
    }

    private static async Task 验证附件下载的连接边界与正文超时Async()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(static options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        var privateRequests = 0;
        var originRequests = 0;
        var headersSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Run(async context =>
        {
            if (context.Request.Path == "/private.png")
            {
                Interlocked.Increment(ref privateRequests);
            }
            else
            {
                Interlocked.Increment(ref originRequests);
            }

            if (context.Request.Path.StartsWithSegments("/redirect"))
            {
                var host = context.Request.Path == "/redirect/ip" ? "127.0.0.1" : "localhost";
                context.Response.Redirect($"http://{host}:{context.Connection.LocalPort}/private.png");
                return;
            }

            context.Response.ContentType = "image/png";
            if (context.Request.Path == "/stalled.png")
            {
                context.Response.ContentLength = ApiClient.Pixel.Length;
                await context.Response.StartAsync(context.RequestAborted);
                headersSent.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // 下载器必须取消正文读取并关闭连接，测试服务器随之结束响应。
                }

                return;
            }

            await context.Response.Body.WriteAsync(ApiClient.Pixel, context.RequestAborted);
        });
        await app.StartAsync(Ct);
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        var checkedHosts = new ConcurrentQueue<string>();
        var options = new TransferOptions();

        SocketsHttpHandler CreatePublicHandler(TransferOptions settings)
        {
            var handler = HttpAttachmentFetcher.CreateHandler(settings);
            Assert.False(handler.UseProxy);
            var productionConnect = handler.ConnectCallback;
            Assert.NotNull(productionConnect);
            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                if (context.DnsEndPoint.Host != "public-origin.invalid")
                {
                    checkedHosts.Enqueue(context.DnsEndPoint.Host);
                    return await productionConnect(context, cancellationToken);
                }

                // 仅把模拟的公开源站接到本机；每一次重定向仍走生产连接检查，不依赖公网或 DNS。
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, address.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
            return handler;
        }

        using var fetcher = new HttpAttachmentFetcher(options, NullLogger<HttpAttachmentFetcher>.Instance, CreatePublicHandler(options));
        var origin = new Uri($"http://public-origin.invalid:{address.Port}");
        using (var fetched = await fetcher.FetchAsync(new Uri(origin, "/normal.png"), Ct))
        {
            Assert.NotNull(fetched);
            Assert.Equal(("normal.png", "image/png"), (fetched.FileName, fetched.ContentType));
            using var buffer = new MemoryStream();
            await fetched.Content.CopyToAsync(buffer, Ct);
            Assert.Equal(ApiClient.Pixel, buffer.ToArray());
        }

        Assert.Null(await fetcher.FetchAsync(new Uri(origin, "/redirect/ip"), Ct));
        Assert.Null(await fetcher.FetchAsync(new Uri(origin, "/redirect/localhost"), Ct));
        Assert.Contains("127.0.0.1", checkedHosts);
        Assert.Contains("localhost", checkedHosts);
        Assert.Equal(3, Volatile.Read(ref originRequests));
        Assert.Equal(0, Volatile.Read(ref privateRequests));

        using (var defaults = new HttpAttachmentFetcher(options, NullLogger<HttpAttachmentFetcher>.Instance))
        {
            Assert.Null(await defaults.FetchAsync(new Uri(address, "/private.png"), Ct));
            Assert.Null(await defaults.FetchAsync(new Uri($"http://localhost:{address.Port}/private.png"), Ct));
        }

        Assert.Equal(0, Volatile.Read(ref privateRequests));
        var privateOptions = new TransferOptions { AllowPrivateAddresses = true };
        using (var privateHandler = HttpAttachmentFetcher.CreateHandler(privateOptions))
        {
            Assert.Null(privateHandler.ConnectCallback);
            // 显式内网迁移的验证固定直连，避免测试机代理设置改变本机服务器的可达性。
            privateHandler.UseProxy = false;
            using var allowed = new HttpAttachmentFetcher(privateOptions, NullLogger<HttpAttachmentFetcher>.Instance, privateHandler);
            using var fetched = await allowed.FetchAsync(new Uri(address, "/private.png"), Ct);
            Assert.NotNull(fetched);
            Assert.Equal(ApiClient.Pixel.Length, fetched.Content.Length);
        }

        Assert.Equal(1, Volatile.Read(ref privateRequests));

        // 响应头已返回但正文停滞，仍须受单个附件的超时限制。
        var timeoutOptions = new TransferOptions { AttachmentTimeout = TimeSpan.FromSeconds(1) };
        using var timeoutFetcher = new HttpAttachmentFetcher(timeoutOptions, NullLogger<HttpAttachmentFetcher>.Instance, CreatePublicHandler(timeoutOptions));
        var stalled = timeoutFetcher.FetchAsync(new Uri(origin, "/stalled.png"), Ct);
        await headersSent.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Null(await stalled.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Theory]
    [InlineData("<p>甲</p>\n<h2 class=\"has-text-align-center\">乙</h2>\n<hr>", "core/paragraph,core/heading,core/separator")]
    [InlineData("第一段\n\n第二段\n续行", "core/paragraph,core/paragraph")]
    [InlineData("<ul><li>a<ul><li>b</li></ul></li><li>c</li></ul>", "core/list,core/list-item,core/list,core/list-item,core/list-item")]
    [InlineData("<figure class=\"wp-block-table\"><table><thead><tr><th>A</th></tr></thead><tbody><tr><td>1</td></tr></tbody></table></figure>", "core/table")]
    [InlineData("[caption id=\"attachment_7\" align=\"alignleft\" width=\"300\"]<img class=\"wp-image-7\" src=\"http://a/x.jpg\" alt=\"x\" /> 说明文字[/caption]", "core/image")]
    [InlineData("https://www.youtube.com/watch?v=abc", "core/embed")]
    [InlineData("<pre><code class=\"language-csharp\">\n  &lt;tag&gt; &amp;amp;\n\n</code></pre><blockquote><p>话</p><cite>人</cite></blockquote>", "core/code,core/quote", "\n  <tag> &amp;\n\n")]
    [InlineData("<!-- wp:code --><pre><code class=\"language-csharp\">\n  &lt;tag&gt; &amp;amp;\n\n</code></pre><!-- /wp:code -->", "core/code", "\n  <tag> &amp;\n\n")]
    [InlineData("<!-- wp:acme/thing {\"a\":1} --><div>x</div><!-- /wp:acme/thing --><!-- wp:separator /-->", "acme/thing,core/separator")]
    [InlineData("<!-- wp:quote --><blockquote class=\"wp-block-quote\"><!-- wp:paragraph --><p>甲</p><!-- /wp:paragraph --><!-- wp:paragraph --><p>乙</p><!-- /wp:paragraph --><cite>人</cite></blockquote><!-- /wp:quote -->", "core/quote,core/paragraph")]
    [InlineData("<!-- wp:columns --><div class=\"wp-block-columns\"><!-- wp:column --><div class=\"wp-block-column\"><!-- wp:paragraph --><p>栏</p><!-- /wp:paragraph --></div><!-- /wp:column --></div><!-- /wp:columns -->", "core/columns,core/column,core/paragraph")]
    public void 经典HTML与注释块转成区块树(string html, string expected, string? expectedCode = null)
    {
        var tree = new HtmlBlockConverter().Convert(html);
        Assert.Equal(expected, string.Join(',', tree.Flatten().Select(static b => b.Type)));
        if (expectedCode is not null)
        {
            var code = Assert.Single(tree.Flatten(), static block => block.Type == "core/code");
            Assert.Equal(expectedCode, code.GetString("text"));
            Assert.Equal("csharp", code.GetString("language"));
        }
    }

    [Fact]
    public async Task 分隔符经WXR保留语义装饰样式与颜色且经典块仍输出原文()
    {
        var converter = new HtmlBlockConverter();
        var imported = converter.Convert("""
            <hr>
            <!-- wp:separator {"className":"custom is-style-dots","anchor":"part","align":"wide","style":{"color":{"background":"#12345678"},"spacing":{"margin":{"top":"var:preset|spacing|50","bottom":"-2px"}}}} -->
            <hr class="wp-block-separator alignwide has-text-color has-alpha-channel-opacity has-background custom is-style-dots" id="part" style="background-color:#12345678;margin-top:var(--wp--preset--spacing--50);margin-bottom:-2px;color:#12345678"/>
            <!-- /wp:separator -->
            <!-- wp:separator {"tagName":"div","opacity":"css","align":"full","backgroundColor":"base"} -->
            <div class="wp-block-separator alignfull has-text-color has-base-color has-css-opacity has-base-background-color has-background"></div>
            <!-- /wp:separator -->
            <div class="wp-block-separator has-css-opacity is-style-wide other" id="decoration" style="background-color:#abc;margin-top:4rem"></div>
            <!-- wp:separator {"tagName":"script","opacity":"bad","className":"safe bad&lt; is-style-evil","anchor":"bad quote","align":"bad","backgroundColor":"url(x)","style":{"color":{"background":"url(javascript:x)"},"spacing":{"margin":{"top":"expression(x)"}}}} --><hr><!-- /wp:separator -->
            <!-- wp:separator {"gradient":"sunset","style":{"color":{"background":"#abc","gradient":"linear-gradient(135deg,#0693e3 0%,#9b51e0 100%)"},"spacing":{"margin":{"top":"4px"}}}} --><hr class="wp-block-separator has-alpha-channel-opacity has-sunset-gradient-background has-background"/><!-- /wp:separator -->
            <!-- wp:separator {"style":{"color":{"gradient":"radial-gradient(#123 0%,#fed 100%)"}}} --><hr class="wp-block-separator has-alpha-channel-opacity has-background"/><!-- /wp:separator -->
            <hr class="wp-block-separator has-alpha-channel-opacity has-ocean-gradient-background has-background"/>
            <!-- wp:separator {"gradient":"bad;css","customGradient":"linear-gradient(0deg,#fff 0%,#000 100%);position:fixed","style":{"color":{"gradient":"url(javascript:x)"}}} --><hr/><!-- /wp:separator -->
            <hr class="wp-block-separator has-alpha-channel-opacity has-background" style="background:linear-gradient(0deg,#fff 0%,#000 100%)"/>
            <hr class="wp-block-separator has-alpha-channel-opacity has-gradient-background has-background-color"/>
            <hr class="wp-block-separator has-alpha-channel-opacity has-background" style="background-image:radial-gradient(#123 0%,#fed 100%)"/>
            <hr class="wp-block-separator has-alpha-channel-opacity has-background" style="background-image:url(javascript:x)"/>
            <!-- wp:separator {"backgroundColor":"base","gradient":"midnight","className":"plugin is-style-dots","style":{"css":"  border-bottom-style: dashed;\n color: red; "}} --><hr class="wp-block-separator has-text-color has-base-color has-alpha-channel-opacity has-midnight-gradient-background has-background plugin is-style-dots has-custom-css"/><!-- /wp:separator -->
            <!-- wp:separator {"style":{"css":"background:url(javascript:x)"}} --><hr class="wp-block-separator has-alpha-channel-opacity has-custom-css"/><!-- /wp:separator -->
            <hr class="wp-block-separator has-alpha-channel-opacity has-custom-css"/>
            <!-- wp:separator {"customCss":"opacity: .7;"} --><hr/><!-- /wp:separator -->
            """);
        Assert.Equal(17, imported.Blocks.Count);
        Assert.Equal("hr", imported.Blocks[0].GetString("tagName"));
        Assert.Equal("dots", imported.Blocks[1].GetString("style"));
        Assert.Equal("custom", imported.Blocks[1].GetString("className"));
        Assert.Equal("#12345678", imported.Blocks[1].GetString("customBackgroundColor"));
        Assert.Equal("50", imported.Blocks[1].GetString("marginTop"));
        Assert.Equal("-2px", imported.Blocks[1].GetString("customMarginBottom"));
        Assert.Equal("div", imported.Blocks[2].GetString("tagName"));
        Assert.Equal("css", imported.Blocks[2].GetString("opacity"));
        Assert.Equal("wide", imported.Blocks[3].GetString("style"));
        Assert.Equal("4rem", imported.Blocks[3].GetString("customMarginTop"));
        var rejected = imported.Blocks[4];
        Assert.Equal("hr", rejected.GetString("tagName"));
        Assert.Equal("alpha-channel", rejected.GetString("opacity"));
        Assert.Equal("safe", rejected.GetString("className"));
        Assert.Null(rejected.GetString("backgroundColor"));
        Assert.Null(rejected.GetString("customBackgroundColor"));
        Assert.Null(rejected.GetString("customMarginTop"));
        Assert.Equal("sunset", imported.Blocks[5].GetString("gradient"));
        Assert.Equal("linear-gradient(135deg,#0693e3 0%,#9b51e0 100%)", imported.Blocks[5].GetString("customGradient"));
        Assert.Equal("#abc", imported.Blocks[5].GetString("customBackgroundColor"));
        Assert.Equal("4px", imported.Blocks[5].GetString("customMarginTop"));
        Assert.Equal("radial-gradient(#123 0%,#fed 100%)", imported.Blocks[6].GetString("customGradient"));
        Assert.Equal("ocean", imported.Blocks[7].GetString("gradient"));
        Assert.Null(imported.Blocks[7].GetString("className"));
        Assert.Null(imported.Blocks[8].GetString("gradient"));
        Assert.Null(imported.Blocks[8].GetString("customGradient"));
        Assert.Equal("linear-gradient(0deg,#fff 0%,#000 100%)", imported.Blocks[9].GetString("customGradient"));
        Assert.Null(imported.Blocks[10].GetString("gradient"));
        Assert.Null(imported.Blocks[10].GetString("backgroundColor"));
        Assert.Equal("radial-gradient(#123 0%,#fed 100%)", imported.Blocks[11].GetString("customGradient"));
        Assert.Null(imported.Blocks[12].GetString("customGradient"));
        const string rawCss = "  border-bottom-style: dashed;\n color: red; ";
        Assert.Equal(rawCss, imported.Blocks[13].GetString("customCss"));
        Assert.Equal("base", imported.Blocks[13].GetString("backgroundColor"));
        Assert.Equal("plugin", imported.Blocks[13].GetString("className"));
        Assert.Null(imported.Blocks[14].GetString("customCss"));
        Assert.Null(imported.Blocks[14].GetString("className"));
        Assert.Null(imported.Blocks[15].GetString("customCss"));
        Assert.Null(imported.Blocks[15].GetString("className"));
        Assert.Equal("opacity: .7;", imported.Blocks[16].GetString("customCss"));
        var classic = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/freeform","attrs":{"html":"<p>经典 <strong>原文</strong></p>"}}]}""").Blocks.Single();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "分隔符传输", AllowUnfilteredHtml = true, Body = new BlockTree { Blocks = [.. imported.Blocks, classic] } }, Ct);
        Assert.False(saved.Vetoed);
        using var buffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single();
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        var html = item.Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("<!-- wp:separator -->\n<hr class=\"wp-block-separator has-alpha-channel-opacity\"/>\n<!-- /wp:separator -->", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-separator alignfull has-text-color has-base-color has-css-opacity has-base-background-color has-background\"></div>", html, StringComparison.Ordinal);
        Assert.Contains("background-color:#12345678;margin-top:var(--wp--preset--spacing--50);margin-bottom:-2px;color:#12345678", html, StringComparison.Ordinal);
        Assert.Contains("has-sunset-gradient-background has-background", html, StringComparison.Ordinal);
        Assert.Contains("<hr class=\"wp-block-separator has-alpha-channel-opacity has-background\"/>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("background:linear-gradient", html, StringComparison.Ordinal);
        Assert.DoesNotContain("position:fixed", html, StringComparison.Ordinal);
        Assert.Contains("has-midnight-gradient-background has-background plugin is-style-dots has-custom-css", html, StringComparison.Ordinal);
        Assert.DoesNotContain("style=\"border-bottom-style", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        var exportedCss = converter.Convert(html).Blocks[13].GetString("customCss");
        Assert.Equal(rawCss, exportedCss);
        Assert.EndsWith("<p>经典 <strong>原文</strong></p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("wp:freeform", html, StringComparison.Ordinal);
        var metadata = item.Elements(wpNamespace + "postmeta").Single(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Element(wpNamespace + "meta_value")!.Value;
        Assert.Equal(saved.Content!.Body.ToJson(), metadata);
        var again = converter.Convert(html);
        for (var index = 0; index < imported.Blocks.Count; index++)
        {
            foreach (var name in new[] { "tagName", "opacity", "style", "className", "anchor", "align", "backgroundColor", "customBackgroundColor", "gradient", "customGradient", "customCss", "marginTop", "customMarginTop", "marginBottom", "customMarginBottom" })
            {
                Assert.Equal(imported.Blocks[index].GetString(name), again.Blocks[index].GetString(name));
            }
        }
        // 走真实 WordPress 文件导入管道，源码没有 NetPress 私有元数据；授权 CSS 不会放行原始 HTML。
        item.Elements(wpNamespace + "postmeta").Where(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Remove();
        item.Element(contentNamespace + "encoded")!.Value = html + "\n<!-- wp:html --><p onclick=\"bad()\">附加内容</p><!-- /wp:html -->";
        foreach (var allowCss in new[] { true, false })
        {
            var slug = allowCss ? "with-separator-css" : "without-separator-css";
            item.Element("title")!.Value = slug;
            SetVariant(item, wpNamespace, slug, allowCss);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { AllowCustomCss = allowCss }, Ct);
            Assert.Equal(1, report.Contents);
            var restored = await contents.FindAsync("post", slug, Ct);
            Assert.NotNull(restored);
            Assert.Equal(allowCss ? rawCss : null, restored.Body.Blocks[13].GetString("customCss"));
            Assert.DoesNotContain("onclick", restored.Body.ToJson(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task 列表经WXR保留编号状态样式与旧新混合项目()
    {
        var converter = new HtmlBlockConverter();
        var imported = converter.Convert("""
            <!-- wp:list {"ordered":true,"type":"upper-roman","start":7,"reversed":true} --><ol reversed start="7" style="list-style-type:upper-roman" class="wp-block-list"><!-- wp:list-item --><li>示例正文</li><!-- /wp:list-item --><!-- wp:list-item --><li></li><!-- /wp:list-item --></ol><!-- /wp:list -->
            <!-- wp:list {"type":"upper-roman","start":7,"reversed":true} --><ul reversed start="7" class="wp-block-list"><!-- wp:list-item --><li>无序保留设置</li><!-- /wp:list-item --></ul><!-- /wp:list -->
            <!-- wp:list {"ordered":true,"type":"decimal","start":1,"reversed":true} --><ol reversed start="1" class="wp-block-list"><li>显式一</li></ol><!-- /wp:list -->
            <!-- wp:list {"ordered":true,"type":"decimal","reversed":true} --><ol reversed class="wp-block-list"><li>清空起点</li></ol><!-- /wp:list -->
            <!-- wp:list {"ordered":true,"start":-3,"type":"decimal"} --><ol start="-3" class="wp-block-list"><li>负起点</li></ol><!-- /wp:list -->
            <ol type="A" start="0" reversed id="classic-list" class="np-block-list custom alignwide has-text-align-right" style="color:#abc;background-image:linear-gradient(90deg,#123,#fed);border-width:2px;border-style:dashed;padding-left:3px;margin-right:-2px;font-size:21px;line-height:1.6"><li>字面 &lt;标签&gt; &amp;amp;<ol type="i" start="-7"><li>嵌套</li></ol></li></ol>
            <!-- wp:list {"anchor":"styled-list","className":"plugin is-style-checkmark-list","fontSize":"large","textColor":"base","gradient":"sunset","style":{"css":"opacity:.7;","border":{"left":{"color":"var:preset|color|accent-1","width":"1px","style":"solid"},"radius":"4px"},"spacing":{"padding":{"top":"var:preset|spacing|40","bottom":"2em"},"margin":{"left":"3%","right":"-2px"}},"typography":{"fontFamily":"var:preset|font-family|body","fontWeight":"700"}}} --><ul class="wp-block-list"><li>样式列表</li></ul><!-- /wp:list -->
            <!-- wp:list {"ordered":true,"type":"bad;position:fixed","start":2147483648,"anchor":"bad quote","className":"safe bad&lt; np-block-list","customGradient":"url(javascript:x)","customCss":"background:url(javascript:x)","border":{"width":"-2px","color":"url(x)"},"blockWidth":"full","textAlign":"right","dropCap":true} --><ol class="wp-block-list"><li>过滤未知值</li></ol><!-- /wp:list -->
            """);
        Assert.Equal(8, imported.Blocks.Count);
        Assert.Equal(2, imported.Blocks[0].Children.Count);
        Assert.Equal("", imported.Blocks[0].Children[1].GetString("text"));
        Assert.Equal("upper-roman", imported.Blocks[1].GetString("type"));
        Assert.False(imported.Blocks[1].GetBoolean("ordered"));
        Assert.True(imported.Blocks[1].GetBoolean("reversed"));
        Assert.Equal(7, imported.Blocks[1].GetInt32("start"));
        Assert.Equal(1, imported.Blocks[2].GetInt32("start"));
        Assert.False(imported.Blocks[3].Attrs!.Value.TryGetProperty("start", out _));
        Assert.Equal(-3, imported.Blocks[4].GetInt32("start"));
        Assert.Equal(0, imported.Blocks[5].GetInt32("start"));
        Assert.Equal("upper-alpha", imported.Blocks[5].GetString("type"));
        Assert.Equal("classic-list", imported.Blocks[5].GetString("anchor"));
        Assert.Equal("custom", imported.Blocks[5].GetString("className"));
        Assert.Equal("字面 &lt;标签&gt; &amp;amp;", imported.Blocks[5].Children[0].GetString("text"));
        Assert.Equal(-7, imported.Blocks[5].Children[0].Children[0].GetInt32("start"));
        Assert.Equal("opacity:.7;", imported.Blocks[6].GetString("customCss"));
        Assert.Equal("safe", imported.Blocks[7].GetString("className"));
        foreach (var key in new[] { "start", "type", "anchor", "customCss", "customGradient", "border" })
            Assert.False(imported.Blocks[7].Attrs!.Value.TryGetProperty(key, out _));
        foreach (var block in imported.Blocks)
        {
            foreach (var key in new[] { "text", "align", "textAlign", "blockWidth", "dropCap" })
                Assert.False(block.Attrs!.Value.TryGetProperty(key, out _));
        }
        var extra = new List<Block>();
        foreach (var (htmlType, type) in new[] { ("a", "lower-alpha"), ("I", "upper-roman"), ("i", "lower-roman"), ("1", "decimal") })
        {
            var block = Assert.Single(converter.Convert($"<ol type=\"{htmlType}\"><li>经典编号</li></ol>").Blocks);
            Assert.Equal(type, block.GetString("type"));
            extra.Add(block);
        }
        foreach (var start in new[] { int.MinValue, int.MaxValue })
        {
            var block = Assert.Single(converter.Convert($"<ul start=\"{start}\" reversed style=\"list-style-type:lower-alpha\"><li>边界起点</li></ul>").Blocks);
            Assert.Equal(start, block.GetInt32("start"));
            extra.Add(block);
        }
        var mixed = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/list","attrs":{"ordered":true,"start":1,"type":"decimal","items":["旧一","","旧 &amp;amp; 二"]},"children":[{"type":"core/list-item","attrs":{"text":"新项目"},"children":[{"type":"core/list","attrs":{"start":0,"reversed":true,"type":"lower-roman"},"children":[{"type":"core/list-item","attrs":{"text":"旧新嵌套"}}]}]}]}]}""").Blocks.Single();
        imported = new BlockTree { Blocks = [.. imported.Blocks, .. extra, mixed] };
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "列表传输", AllowCustomCss = true, Body = imported }, Ct);
        Assert.False(saved.Vetoed);
        Assert.Equal(new[] { "旧一", "", "旧 &amp;amp; 二", "新项目" }, saved.Content!.Body.Blocks[^1].Children.Select(static child => child.GetString("text")));
        using var buffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single();
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        var html = item.Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("<ol reversed start=\"7\" style=\"list-style-type:upper-roman\" class=\"wp-block-list\">", html, StringComparison.Ordinal);
        Assert.Contains("<ul reversed start=\"7\" class=\"wp-block-list\">", html, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:list {\"type\":\"upper-roman\",\"start\":7,\"reversed\":true} -->", html, StringComparison.Ordinal);
        Assert.Contains("<ol reversed start=\"1\" class=\"wp-block-list\">", html, StringComparison.Ordinal);
        Assert.Contains("<ol reversed class=\"wp-block-list\">", html, StringComparison.Ordinal);
        Assert.Contains("has-custom-css", html, StringComparison.Ordinal);
        Assert.Contains("border-left-width:1px", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        Assert.DoesNotContain("position:fixed", html, StringComparison.Ordinal);
        AssertLists(saved.Content.Body, converter.Convert(html), allowCss: true);
        item.Elements(wpNamespace + "postmeta").Where(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Remove();
        foreach (var allowCss in new[] { true, false })
        {
            var slug = allowCss ? "list-with-css" : "list-without-css";
            item.Element("title")!.Value = slug;
            SetVariant(item, wpNamespace, slug, allowCss);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { AllowCustomCss = allowCss }, Ct);
            Assert.Equal(1, report.Contents);
            var restored = await contents.FindAsync("post", slug, Ct);
            Assert.NotNull(restored);
            AssertLists(saved.Content.Body, restored.Body, allowCss);
        }

        static void AssertLists(BlockTree expected, BlockTree actual, bool allowCss)
        {
            var left = expected.Flatten().ToArray();
            var right = actual.Flatten().ToArray();
            Assert.Equal(left.Length, right.Length);
            for (var index = 0; index < left.Length; index++)
            {
                Assert.Equal(left[index].Type, right[index].Type);
                var attrs = left[index].Attrs is { } expectedAttrs ? JsonNode.Parse(expectedAttrs.GetRawText())!.AsObject() : new JsonObject();
                if (!allowCss)
                    attrs.Remove("customCss");
                var restoredAttrs = right[index].Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
                Assert.True(JsonNode.DeepEquals(attrs, restoredAttrs), $"列表子块 {index}");
            }
        }
    }

    [Fact]
    public void 引用导入保留首段排版与出处换行()
    {
        var imported = new HtmlBlockConverter().Convert("""
            <!-- wp:quote --><blockquote class="wp-block-quote">
            <!-- wp:paragraph {"style":{"typography":{"lineHeight":"1.1"}}} --><p style="line-height:1.1">客户评价</p><!-- /wp:paragraph -->
            <cite>作者 <br /><sub>城市</sub></cite></blockquote><!-- /wp:quote -->
            """);
        var quote = Assert.Single(imported.Blocks);
        Assert.Equal("", quote.GetString("text"));
        var lead = Assert.Single(quote.Children);
        Assert.Equal("core/paragraph", lead.Type);
        Assert.Equal("1.1", lead.GetString("lineHeight"));
        Assert.Equal("作者 <br><sub>城市</sub>", quote.GetString("citation"));
    }

    [Fact]
    public async Task 引用经WXR保留嵌套子块顺序与字面出处()
    {
        var converter = new HtmlBlockConverter();
        var images = converter.Convert("""
            <!-- wp:paragraph --><p>前<a href="/link"><img src="https://old.test/a.png" class="wp-image-7" style="width: 150px;" alt="山景"></a>后</p><!-- /wp:paragraph -->
            <!-- wp:code --><pre class="wp-block-code"><code>前<img src="https://old.test/a.png" class="wp-image-7" style="width: 150px;" alt="山景">后</code></pre><!-- /wp:code -->
            <!-- wp:quote --><blockquote class="wp-block-quote"><cite><img src="https://old.test/a.png" class="wp-image-7" style="width: 150px;" alt="山景"></cite></blockquote><!-- /wp:quote -->
            """, new HtmlConvertOptions { MapMediaId = id => id == 7 ? 15 : null, RewriteUrl = url => url.Replace("https://old.test", "https://new.test", StringComparison.Ordinal) });
        const string mappedImage = """<img class="wp-image-15" style="width: 150px;" src="https://new.test/a.png" alt="山景">""";
        Assert.Equal("前<a href=\"/link\">" + mappedImage + "</a>后", images.Blocks[0].GetString("text"));
        Assert.Equal("前后", images.Blocks[1].GetString("text"));
        Assert.Equal("前" + mappedImage + "后", images.Blocks[1].GetString("formattedText"));
        Assert.Equal(mappedImage, images.Blocks[2].GetString("citation"));
        const string formula = """<math data-latex="x^2"><semantics><msup><mi>x</mi><mn>2</mn></msup><annotation encoding="application/x-tex">x^2</annotation></semantics></math>""";
        var mathBlocks = converter.Convert($"<!-- wp:code --><pre><code>前{formula}后</code></pre><!-- /wp:code --><!-- wp:quote --><blockquote><cite>{formula}</cite></blockquote><!-- /wp:quote -->");
        Assert.Equal("前x^2后", mathBlocks.Blocks[0].GetString("text"));
        Assert.Equal("前" + formula + "后", mathBlocks.Blocks[0].GetString("formattedText"));
        Assert.Equal(formula, mathBlocks.Blocks[1].GetString("citation"));
        var imported = converter.Convert("""
            <!-- wp:quote {"textAlign":"right","align":"wide","anchor":"quote-anchor","className":"custom"} -->
            <blockquote id="quote-anchor" class="wp-block-quote has-text-align-right alignwide custom"><!-- wp:paragraph -->
            <p>首段<strong>引用</strong> &lt;标签&gt; &amp;amp;</p>
            <!-- /wp:paragraph --><!-- wp:list {"ordered":true,"start":3} -->
            <ol class="wp-block-list" start="3"><!-- wp:list-item -->
            <li>第一项 &lt;x&gt; &amp;amp;<!-- wp:list {"ordered":true,"start":7} --><ol class="wp-block-list" start="7"><!-- wp:list-item --><li>嵌套项目</li><!-- /wp:list-item --></ol><!-- /wp:list --></li>
            <!-- /wp:list-item --><!-- wp:list-item --><li>第二项</li><!-- /wp:list-item --></ol>
            <!-- /wp:list --><!-- wp:paragraph {"className":"tail","style":{"typography":{"fontSize":"21px"}}} --><p class="tail" style="font-size:21px">末段<em>引用</em></p><!-- /wp:paragraph --><cite>&lt;作者&gt; &amp;amp; <em>名</em></cite></blockquote>
            <!-- /wp:quote -->
            <blockquote id="classic-quote" class="np-block-quote legacy alignleft has-text-align-center"><p>经典首段</p><ul><li>无序一</li><li>无序二<ol start="5"><li>经典嵌套</li></ol></li></ul><h3>经典已有标题</h3><pre><code>  &lt;经典&gt; &amp;amp; </code></pre><custom-plugin>经典未知插件内容</custom-plugin><p>经典尾段</p><footer>&lt;来源&gt; &amp; 原文</footer></blockquote>
            <!-- wp:quote {"text":"旧属性<strong>引用</strong>","citation":"<strong>旧作者</strong> &amp;","align":"center","className":"old"} --><blockquote></blockquote><!-- /wp:quote -->
            <!-- wp:quote --><blockquote class="wp-block-quote"><!-- wp:paragraph --><p>无出处</p><!-- /wp:paragraph --><cite></cite></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"anchor":"bad quote","align":"bad","textAlign":"bad","className":"safe bad<","blockGap":"bad;css","customBlockGap":"-2px"} --><blockquote><p>清理引用</p><cite>&lt;script&gt;bad()&lt;/script&gt;</cite></blockquote><!-- /wp:quote -->
            <!-- wp:quote --><blockquote class="wp-block-quote"><p>混排首段</p><!-- wp:list --><ul class="wp-block-list"><!-- wp:list-item --><li>混排列表</li><!-- /wp:list-item --></ul><!-- /wp:list --><p>混排尾段</p><cite>混排出处</cite></blockquote><!-- /wp:quote -->
            <!-- wp:quote --><blockquote class="wp-block-quote"><!-- wp:paragraph --><p>示例正文</p><!-- /wp:paragraph --><cite><strong>示例作者</strong></cite></blockquote><!-- /wp:quote -->
            <blockquote><p>经典格式引文</p><cite> <b>作者</b><i>斜体</i><a href="https://legacy.example/author?a=1&amp;b=2" title="作者 &quot;">链接</a><a href="https://legacy.example/extra?a=1&amp;b=2" target="_blank" rel="nofollow opener">新窗口</a>	结尾 </cite></blockquote>
            <blockquote><p>危险出处降级</p><cite><strong>名字</strong><script>alert(1)</script><a href="javascript:bad()">链接</a></cite></blockquote>
            <!-- wp:quote {"className":"quote-author is-style-plain is-style-plain-12345678-1234-1234-1234-123456789abc","anchor":"appearance-quote","align":"full","textAlign":"center","fontFamily":"body","style":{"color":{"text":"#123456","background":"#fedcba","gradient":"linear-gradient(90deg,#123,#fed)"},"typography":{"fontSize":"21px","lineHeight":"1.6","fontWeight":"700","fontStyle":"italic","letterSpacing":"1px","textTransform":"uppercase","textDecoration":"underline"},"spacing":{"blockGap":"var:preset|spacing|40","padding":{"top":"2px","right":"3px","bottom":"4px","left":"5px"},"margin":{"top":"-1px","right":"2em","bottom":"3px","left":"4%"}},"border":{"width":"2px","style":"dashed","color":"#abc","radius":{"topLeft":"4px"},"left":{"color":"var:preset|color|accent-1"}},"dimensions":{"minHeight":"12rem"},"css":"opacity:.7;"}} --><blockquote class="wp-block-quote is-style-plain"><!-- wp:paragraph --><p>父块<strong>外观</strong></p><!-- /wp:paragraph --><cite><strong>格式作者</strong></cite></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"style":"default","className":"np-author","align":"left","textAlign":"right","minHeight":"50%","customBlockGap":"18px","customCss":"opacity:.8; & strong { color:#abc; } @media (min-width:600px) { & { padding-top:2px; } }","border":{"width":"1px","style":"solid","color":"#abc"}} --><blockquote><p>本站显式默认变体</p></blockquote><!-- /wp:quote -->
            <blockquote id="classic-appearance" class="wp-block-quote classic-author is-style-default has-ocean-gradient-background has-large-font-size" style="min-height:120px;color:#abc;padding-right:2em;margin-left:-3px;border-bottom-width:1px;border-bottom-style:dotted;border-top-right-radius:4px"><p>经典引用父块外观</p></blockquote>
            <!-- wp:quote {"allowedBlocks":[]} --><blockquote class="wp-block-quote"><!-- wp:paragraph --><p>禁止新增仍保留内容</p><!-- /wp:paragraph --><!-- wp:heading {"level":3} --><h3>已有标题</h3><!-- /wp:heading --><!-- wp:code --><pre><code>  &lt;x&gt; &amp;amp; </code></pre><!-- /wp:code --><!-- wp:list --><ul><li>已有列表<ol start="2"><li>已有孙级项目</li></ol></li></ul><!-- /wp:list --><!-- wp:vendor/widget {"pluginOption":"old"} --><div class="vendor-widget"><strong>未知插件可见内容</strong><script>bad()</script></div><!-- /wp:vendor/widget --><cite><strong>允许列表出处</strong></cite></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"allowedBlocks":["core/paragraph","vendor/unknown-block",12,null,{},["core/list"],"Bad/type","no-slash","core/paragraph","core/../x"," core/list","core/list<script>","a/b/c"]} --><blockquote><p>只过滤许可名称</p><h2>不会删除已有标题</h2></blockquote><!-- /wp:quote -->
            """, new HtmlConvertOptions { RewriteUrl = url => url.Replace("https://legacy.example/", "https://new.example/", StringComparison.Ordinal) });
        Assert.Equal(14, imported.Blocks.Count);
        // 背景图只写 WordPress 注释，根节点仍只保存颜色/渐变；媒体标题中的实体不重复编码。
        var backgrounds = converter.Convert("""
            <!-- wp:quote {"style":{"color":{"gradient":"linear-gradient(120deg,#123456,#abcdef)"},"css":"opacity:.7; & strong { color:red; }","background":{"backgroundImage":{"url":"https://legacy.example/lake.png?a=1&b=2","id":15,"source":"file","title":"湖 <景> & 云","unsupported":"remove"},"backgroundSize":"180px","backgroundAttachment":"fixed","backgroundPosition":"20% 30%","backgroundRepeat":"no-repeat"}}} --><blockquote class="wp-block-quote has-background" style="background:linear-gradient(120deg,#123456,#abcdef)"><p>背景<strong>组合</strong></p></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"backgroundImage":{"url":"/uploads/local.png","id":16,"source":"file","title":"本机"},"backgroundSize":"cover","backgroundPosition":"center top","backgroundRepeat":"repeat","backgroundAttachment":"scroll"} --><blockquote><p>原生背景</p></blockquote><!-- /wp:quote -->
            <blockquote style="background-image:url('https://legacy.example/classic.png');background-size:contain;background-position:50% 0%;background-repeat:no-repeat;background-attachment:fixed"><p>经典背景</p></blockquote>
            <!-- wp:quote {"style":{"background":{}}} --><blockquote><p>移除背景</p></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"style":{"background":{"backgroundImage":{"url":"javascript:bad()","id":15},"backgroundSize":"1px;position:fixed","backgroundPosition":"101% 0%","backgroundRepeat":"round","backgroundAttachment":"local"}}} --><blockquote><p>危险背景</p></blockquote><!-- /wp:quote -->
            """, new HtmlConvertOptions { RewriteUrl = url => url.Replace("https://legacy.example/", "https://new.example/", StringComparison.Ordinal) });
        Assert.Equal("https://new.example/lake.png?a=1&b=2", backgrounds.Blocks[0].Attrs!.Value.GetProperty("backgroundImage").GetProperty("url").GetString());
        Assert.Equal("湖 <景> & 云", backgrounds.Blocks[0].Attrs!.Value.GetProperty("backgroundImage").GetProperty("title").GetString());
        Assert.False(backgrounds.Blocks[0].Attrs!.Value.GetProperty("backgroundImage").TryGetProperty("unsupported", out _));
        Assert.Equal("https://new.example/classic.png", backgrounds.Blocks[2].Attrs!.Value.GetProperty("backgroundImage").GetProperty("url").GetString());
        Assert.Equal("contain", backgrounds.Blocks[2].GetString("backgroundSize"));
        Assert.All(backgrounds.Blocks.Skip(3), static block => Assert.False(block.Attrs!.Value.TryGetProperty("backgroundImage", out _)));
        foreach (var key in new[] { "backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment" })
            Assert.Null(backgrounds.Blocks[4].GetString(key));
        var filteredMedia = Assert.Single(converter.Convert("""<!-- wp:quote {"style":{"background":{"backgroundImage":{"url":"/uploads/safe.png","id":-1,"source":"bad source","title":"安全标题"}}}} --><blockquote><p>媒体元数据过滤</p></blockquote><!-- /wp:quote -->""").Blocks).Attrs!.Value.GetProperty("backgroundImage");
        Assert.False(filteredMedia.TryGetProperty("id", out _));
        Assert.False(filteredMedia.TryGetProperty("source", out _));
        Assert.Equal("安全标题", filteredMedia.GetProperty("title").GetString());
        foreach (var url in new[] { "//evil.invalid/x", "data:image/png;base64,AA", "https://user:pass@example.com/x", "https://example.com/\\x", "https://example.com/a\"b", "https://example.com/\nx" })
        {
            var attrs = new JsonObject { ["style"] = new JsonObject { ["background"] = new JsonObject { ["backgroundImage"] = new JsonObject { ["url"] = url } } } };
            var invalid = Assert.Single(converter.Convert("<!-- wp:quote " + attrs.ToJsonString() + " --><blockquote><p>危险 URL</p></blockquote><!-- /wp:quote -->").Blocks);
            Assert.False(invalid.Attrs!.Value.TryGetProperty("backgroundImage", out _));
        }
        var unsafeRewrite = Assert.Single(converter.Convert("<blockquote style=\"background-image:url('/uploads/image.png')\"><p>重写也验证</p></blockquote>", new HtmlConvertOptions { RewriteUrl = _ => "javascript:bad()" }).Blocks);
        Assert.False(unsafeRewrite.Attrs!.Value.TryGetProperty("backgroundImage", out _));
        var escapedUrl = Assert.Single(converter.Convert("""<blockquote style="background-image:url('/uploads/a\62.png')"><p>CSS转义不推测</p></blockquote>""").Blocks);
        Assert.False(escapedUrl.Attrs!.Value.TryGetProperty("backgroundImage", out _));
        imported = new BlockTree { Blocks = [.. imported.Blocks, .. backgrounds.Blocks] };
        // 元素颜色从公开注释恢复；伪造标记类、未知元素/状态和危险颜色不扩大支持范围。
        var elementQuotes = converter.Convert("""
            <!-- wp:quote {"style":{"elements":{"link":{"color":{"text":"#33669940"},":hover":{"color":{"text":"#12345680"}}},"heading":{"color":{"text":"var:preset|color|accent-3","background":"#abc8","gradient":"linear-gradient(45deg,rgba(6,147,227,1) 0%,rgb(155,81,224) 100%)"}},"h2":{"color":{"text":"#aabbcc87","gradient":"var:preset|gradient|sunset"}}},"css":"opacity:.7; & strong { color:red; }","background":{"backgroundImage":{"url":"/uploads/elements.png","id":18,"source":"file"}}}} --><blockquote class="wp-block-quote has-link-color"><p>元素<strong>组合</strong><a href="https://example.com">链接</a></p><h2>子标题</h2><cite><strong>出处</strong></cite></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"style":{"elements":{"link":{":hover":{"color":{"text":"var:preset|color|accent-2"}}}}}} --><blockquote class="wp-block-quote has-link-color author-hover"><p>仅悬停</p></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"elements":{"heading":{"color":{"text":"var(--wp--preset--color--accent-3)"}},"h1":{"color":{"background":"var(--np-color-base)"}},"h2":{"color":{"gradient":"var(--wp--preset--gradient--sunset)"}},"h3":{"color":{"text":"#123"}},"h4":{"color":{"text":"#1234"}},"h5":{"color":{"text":"#123456"}},"h6":{"color":{"text":"#12345678"}}}} --><blockquote class="has-link-color"><p>仅标题元素</p></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"style":{"elements":{"link":{"color":{"text":"url(javascript:x)","background":"#fff"},":hover":{"color":{"text":"#12345680","background":"#fff"}},":active":{"color":{"text":"#fff"}}},"h2":{"color":{"text":"red;position:fixed","background":"url(https://evil.invalid/x)","gradient":"linear-gradient(#123,#fed);position:fixed"}},"body":{"color":{"text":"#fff"}},"h3":3}}} --><blockquote class="has-link-color"><p>危险元素过滤</p></blockquote><!-- /wp:quote -->
            <!-- wp:quote {"style":{"elements":{"link":{},"h2":{"color":{}},"body":{"color":{"text":"#fff"}}}}} --><blockquote class="has-link-color"><p>移除元素</p></blockquote><!-- /wp:quote -->
            """);
        Assert.Equal(5, elementQuotes.Blocks.Count);
        var mixedElements = elementQuotes.Blocks[0].Attrs!.Value.GetProperty("elements");
        Assert.Equal("#33669940", mixedElements.GetProperty("link").GetProperty("color").GetProperty("text").GetString());
        Assert.Equal("#12345680", mixedElements.GetProperty("link").GetProperty(":hover").GetProperty("color").GetProperty("text").GetString());
        Assert.Equal("var:preset|gradient|sunset", mixedElements.GetProperty("h2").GetProperty("color").GetProperty("gradient").GetString());
        Assert.Equal("author-hover", elementQuotes.Blocks[1].GetString("className"));
        var filteredElements = elementQuotes.Blocks[3].Attrs!.Value.GetProperty("elements");
        Assert.Equal("""{"link":{":hover":{"color":{"text":"#12345680"}}}}""", filteredElements.GetRawText());
        Assert.False(elementQuotes.Blocks[4].Attrs!.Value.TryGetProperty("elements", out _));
        imported = new BlockTree { Blocks = [.. imported.Blocks, .. elementQuotes.Blocks] };
        var first = imported.Blocks[0];
        Assert.Equal("right", first.GetString("textAlign"));
        Assert.Equal("wide", first.GetString("align"));
        Assert.Equal("quote-anchor", first.GetString("anchor"));
        Assert.Equal("custom", first.GetString("className"));
        Assert.Equal("&lt;作者&gt; &amp;amp; <em>名</em>", first.GetString("citation"));
        Assert.Equal("html", first.GetString("citationFormat"));
        Assert.Equal("core/list,core/paragraph", string.Join(',', first.Children.Select(static child => child.Type)));
        Assert.Equal(3, first.Children[0].GetInt32("start"));
        Assert.Equal(2, first.Children[0].Children.Count);
        Assert.Equal("第一项 &lt;x&gt; &amp;amp;", first.Children[0].Children[0].GetString("text"));
        Assert.Equal(7, first.Children[0].Children[0].Children[0].GetInt32("start"));
        Assert.Equal("tail", first.Children[1].GetString("className"));
        Assert.Equal("core/list,core/heading,core/code,core/html,core/paragraph", string.Join(',', imported.Blocks[1].Children.Select(static child => child.Type)));
        Assert.Equal(5, imported.Blocks[1].Children[0].Children[1].Children[0].GetInt32("start"));
        Assert.Equal("center", imported.Blocks[1].GetString("textAlign"));
        Assert.Equal("left", imported.Blocks[1].GetString("align"));
        Assert.Equal("旧属性<strong>引用</strong>", imported.Blocks[2].GetString("text"));
        Assert.Equal("<strong>旧作者</strong> &amp;", imported.Blocks[2].GetString("citation"));
        Assert.Null(imported.Blocks[2].GetString("citationFormat"));
        Assert.Null(imported.Blocks[3].GetString("citation"));
        Assert.Null(imported.Blocks[3].GetString("citationFormat"));
        Assert.Equal("safe", imported.Blocks[4].GetString("className"));
        Assert.Null(imported.Blocks[4].GetString("anchor"));
        Assert.Null(imported.Blocks[4].GetString("align"));
        Assert.Null(imported.Blocks[4].GetString("textAlign"));
        Assert.Null(imported.Blocks[4].GetString("blockGap"));
        Assert.Null(imported.Blocks[4].GetString("customBlockGap"));
        Assert.Equal("混排首段", imported.Blocks[5].GetString("text"));
        Assert.Equal("core/list,core/paragraph", string.Join(',', imported.Blocks[5].Children.Select(static child => child.Type)));
        Assert.Equal("<strong>示例作者</strong>", imported.Blocks[6].GetString("citation"));
        Assert.Equal("html", imported.Blocks[6].GetString("citationFormat"));
        const string newWindowLink = "<a href=\"https://new.example/extra?a=1&amp;b=2\" target=\"_blank\" rel=\"nofollow noopener\">新窗口</a>";
        const string savedNewWindowLink = "<a href=\"https://new.example/extra?a=1&amp;b=2\" target=\"_blank\" rel=\"nofollow noopener noreferrer\">新窗口</a>";
        Assert.Equal(" <strong>作者</strong><em>斜体</em><a href=\"https://new.example/author?a=1&amp;b=2\" title=\"作者 &quot;\">链接</a>" + newWindowLink + "\t结尾 ", imported.Blocks[7].GetString("citation"));
        Assert.Equal("名字alert(1)链接", imported.Blocks[8].GetString("citation"));
        Assert.Null(first.GetString("style"));
        Assert.Equal("plain", imported.Blocks[9].GetString("style"));
        Assert.Equal("quote-author", imported.Blocks[9].GetString("className"));
        Assert.Equal("full", imported.Blocks[9].GetString("align"));
        Assert.Equal("center", imported.Blocks[9].GetString("textAlign"));
        Assert.Equal("12rem", imported.Blocks[9].GetString("minHeight"));
        Assert.Equal("40", imported.Blocks[9].GetString("blockGap"));
        Assert.Equal("2px", imported.Blocks[9].GetString("customPaddingTop"));
        Assert.Equal("-1px", imported.Blocks[9].GetString("customMarginTop"));
        Assert.Equal("default", imported.Blocks[10].GetString("style"));
        Assert.Equal("50%", imported.Blocks[10].GetString("minHeight"));
        Assert.Equal("18px", imported.Blocks[10].GetString("customBlockGap"));
        Assert.Equal("default", imported.Blocks[11].GetString("style"));
        Assert.Equal("120px", imported.Blocks[11].GetString("minHeight"));
        Assert.False(first.Attrs!.Value.TryGetProperty("allowedBlocks", out _));
        Assert.Empty(imported.Blocks[12].Attrs!.Value.GetProperty("allowedBlocks").EnumerateArray());
        Assert.Equal("core/heading,core/code,core/list,vendor/widget", string.Join(',', imported.Blocks[12].Children.Select(static child => child.Type)));
        Assert.Equal("  <x> &amp; ", imported.Blocks[12].Children[1].GetString("text"));
        Assert.Equal("已有孙级项目", imported.Blocks[12].Children[2].Children[0].Children[0].Children[0].GetString("text"));
        Assert.Equal(new[] { "core/paragraph", "vendor/unknown-block" }, imported.Blocks[13].Attrs!.Value.GetProperty("allowedBlocks").EnumerateArray().Select(static name => name.GetString()));
        Assert.Equal("core/heading", Assert.Single(imported.Blocks[13].Children).Type);
        foreach (var value in new JsonNode?[] { null, JsonValue.Create("core/paragraph"), new JsonObject() })
        {
            var attrs = new JsonObject { ["allowedBlocks"] = value?.DeepClone() };
            var invalidAllowed = Assert.Single(converter.Convert("<!-- wp:quote " + attrs.ToJsonString() + " --><blockquote><p>非数组许可</p></blockquote><!-- /wp:quote -->").Blocks);
            Assert.False(invalidAllowed.Attrs!.Value.TryGetProperty("allowedBlocks", out _));
        }
        foreach (var gap in new[] { "-1px", "url(x)", "1px;position:fixed", "١px" })
        {
            var invalidGap = Assert.Single(converter.Convert("<!-- wp:quote " + new JsonObject { ["style"] = new JsonObject { ["spacing"] = new JsonObject { ["blockGap"] = gap } } }.ToJsonString() + " --><blockquote><p>非法间距</p></blockquote><!-- /wp:quote -->").Blocks);
            Assert.Null(invalidGap.GetString("blockGap"));
            Assert.Null(invalidGap.GetString("customBlockGap"));
        }
        var old = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/quote","attrs":{"text":"保留未知属性","citation":"<strong onclick=\"bad()\">旧来源</strong> &amp;<script>bad()</script><a href=\"javascript:bad()\">旧链接</a>","align":"center","pluginData":{"keep":true}}}]}""").Blocks.Single();
        imported = new BlockTree { Blocks = [.. imported.Blocks, old] };

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "引用传输", AllowCustomCss = true, Body = imported }, Ct);
        Assert.False(saved.Vetoed);
        Assert.Equal("<strong>旧作者</strong> &amp;", saved.Content!.Body.Blocks[2].GetString("citation"));
        Assert.Null(saved.Content.Body.Blocks[2].GetString("citationFormat"));
        Assert.Contains(savedNewWindowLink, saved.Content.Body.Blocks[7].GetString("citation")!, StringComparison.Ordinal);
        Assert.Null(saved.Content.Body.Blocks[^1].GetString("citationFormat"));
        Assert.DoesNotContain("onclick", saved.Content.Body.Blocks[^1].GetString("citation")!, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", saved.Content.Body.Blocks[^1].GetString("citation")!, StringComparison.Ordinal);
        using var buffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single();
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        var html = item.Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("<blockquote id=\"quote-anchor\" class=\"wp-block-quote has-text-align-right alignwide custom\"><!-- wp:paragraph -->", html, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:list {\"ordered\":true,\"start\":3} -->", html, StringComparison.Ordinal);
        Assert.Contains("<ol start=\"3\" class=\"wp-block-list\"><!-- wp:list-item -->", html, StringComparison.Ordinal);
        Assert.Contains("<cite>&lt;作者&gt; &amp;amp; <em>名</em></cite></blockquote>", html, StringComparison.Ordinal);
        Assert.Contains("<cite>&lt;script&gt;bad()&lt;/script&gt;</cite>", html, StringComparison.Ordinal);
        Assert.Contains("<cite><strong>示例作者</strong></cite>", html, StringComparison.Ordinal);
        Assert.Contains("<cite>&lt;strong&gt;旧作者&lt;/strong&gt; &amp;amp;</cite>", html, StringComparison.Ordinal);
        Assert.Contains("<cite>名字alert(1)链接</cite>", html, StringComparison.Ordinal);
        Assert.Contains(savedNewWindowLink, html, StringComparison.Ordinal);
        Assert.Contains("quote-author is-style-plain has-border-color has-custom-css", html, StringComparison.Ordinal);
        Assert.Contains("np-author is-style-default has-border-color has-custom-css", html, StringComparison.Ordinal);
        Assert.Contains("min-height:12rem", html, StringComparison.Ordinal);
        Assert.Contains("\"blockGap\":\"var:preset|spacing|40\"", html, StringComparison.Ordinal);
        Assert.Contains("\"blockGap\":\"18px\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("--np-child-block-gap", html, StringComparison.Ordinal);
        Assert.Contains("\"background\":{\"backgroundImage\":{\"url\":\"https://new.example/lake.png?a=1", html, StringComparison.Ordinal);
        Assert.Contains("\"backgroundSize\":\"180px\"", html, StringComparison.Ordinal);
        Assert.Contains("\"backgroundPosition\":\"20% 30%\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("background-image:", html, StringComparison.Ordinal);
        Assert.DoesNotContain("background-size:", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"background\":{}", html, StringComparison.Ordinal);
        var quoteRoots = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html).QuerySelectorAll("blockquote");
        Assert.Equal("background:linear-gradient(120deg,#123456,#abcdef)", quoteRoots[14].GetAttribute("style"));
        Assert.Contains("has-background", quoteRoots[14].ClassList);
        Assert.False(quoteRoots[15].ClassList.Contains("has-background"));
        Assert.Null(quoteRoots[15].GetAttribute("style"));
        Assert.Contains("has-link-color", quoteRoots[19].ClassList);
        Assert.All(quoteRoots.Skip(20).Take(4), static root => Assert.False(root.ClassList.Contains("has-link-color")));
        Assert.Null(quoteRoots[19].GetAttribute("style"));
        Assert.Contains("\"elements\":{\"link\":{\"color\":{\"text\":\"#33669940\"}", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"elements\":{}", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-custom-css-", html, StringComparison.Ordinal);
        Assert.DoesNotContain("is-style-plain-12345678", html, StringComparison.Ordinal);
        Assert.Contains("\"allowedBlocks\":[]", html, StringComparison.Ordinal);
        Assert.Contains("\"allowedBlocks\":[\"core/paragraph\",\"vendor/unknown-block\"]", html, StringComparison.Ordinal);
        Assert.Contains("未知插件可见内容", html, StringComparison.Ordinal);
        Assert.Contains("经典未知插件内容", html, StringComparison.Ordinal);
        Assert.Null(converter.Convert(html).Blocks[0].GetString("style"));
        Assert.DoesNotContain("rel=\"nofollow opener", html, StringComparison.Ordinal);
        Assert.DoesNotContain("citationFormat", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block", html, StringComparison.Ordinal);
        Assert.DoesNotContain("pluginData", html, StringComparison.Ordinal);
        AssertPublicQuoteTree(saved.Content.Body, converter.Convert(html));
        var metadata = item.Elements(wpNamespace + "postmeta").Single(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Element(wpNamespace + "meta_value")!.Value;
        Assert.Equal(saved.Content!.Body.ToJson(), metadata);
        Assert.Contains("pluginData", metadata, StringComparison.Ordinal);

        // 移除私有元数据，验证公开 WordPress 保存 HTML 已足以恢复引用及列表子项。
        item.Elements(wpNamespace + "postmeta").Where(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Remove();
        item.Element("title")!.Value = "引用公开导入";
        item.Element(wpNamespace + "post_name")!.Value = "public-quotes";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
        var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { AllowCustomCss = true }, Ct);
        Assert.Equal(1, report.Contents);
        var restored = await contents.FindAsync("post", "public-quotes", Ct);
        Assert.NotNull(restored);
        AssertPublicQuoteTree(saved.Content.Body, restored.Body, withoutAttachments: true);
        Assert.Contains(savedNewWindowLink, restored.Body.Blocks[7].GetString("citation")!, StringComparison.Ordinal);

        // 同一站点再次公开导出并移除私有元数据后导入，安全链接关系应保持稳定。
        using var secondBuffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(secondBuffer, new WxrExportOptions(), Ct);
        var secondExport = XDocument.Parse(Encoding.UTF8.GetString(secondBuffer.ToArray()));
        var secondHtml = secondExport.Descendants("item").Single(entry => entry.Element(wpNamespace + "post_name")?.Value == "public-quotes").Element(contentNamespace + "encoded")!.Value;
        Assert.Contains(savedNewWindowLink, secondHtml, StringComparison.Ordinal);
        AssertPublicQuoteTree(restored.Body, converter.Convert(secondHtml));
        item.Element(contentNamespace + "encoded")!.Value = secondHtml;
        item.Element(wpNamespace + "post_id")!.Value = restored.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        item.Element("title")!.Value = "引用公开再次导入";
        item.Element(wpNamespace + "post_name")!.Value = "public-quotes-again";
        using var secondStream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
        var secondReport = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(secondStream, new WxrImportOptions { AllowCustomCss = true }, Ct);
        Assert.Equal(1, secondReport.Contents);
        var secondRestored = await contents.FindAsync("post", "public-quotes-again", Ct);
        Assert.NotNull(secondRestored);
        AssertPublicQuoteTree(restored.Body, secondRestored.Body, withoutAttachments: true);
        Assert.Contains(savedNewWindowLink, secondRestored.Body.Blocks[7].GetString("citation")!, StringComparison.Ordinal);
        item.Element("title")!.Value = "引用外观无CSS权限";
        item.Element(wpNamespace + "post_id")!.Value = "9100003";
        item.Element(wpNamespace + "post_name")!.Value = "public-quotes-without-css";
        using var noCssStream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
        var noCssReport = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(noCssStream, new WxrImportOptions(), Ct);
        Assert.Equal(1, noCssReport.Contents);
        var withoutCss = await contents.FindAsync("post", "public-quotes-without-css", Ct);
        Assert.NotNull(withoutCss);
        Assert.All(withoutCss.Body.Flatten(), static block => Assert.Null(block.GetString("customCss")));
        Assert.Equal("plain", withoutCss.Body.Blocks[9].GetString("style"));
        Assert.Equal("12rem", withoutCss.Body.Blocks[9].GetString("minHeight"));
        Assert.Equal("40", withoutCss.Body.Blocks[9].GetString("blockGap"));
        Assert.Equal("18px", withoutCss.Body.Blocks[10].GetString("customBlockGap"));
        Assert.Equal("<strong>格式作者</strong>", withoutCss.Body.Blocks[9].GetString("citation"));
        Assert.Equal("180px", withoutCss.Body.Blocks[14].GetString("backgroundSize"));
        Assert.Equal("https://new.example/lake.png?a=1&b=2", withoutCss.Body.Blocks[14].Attrs!.Value.GetProperty("backgroundImage").GetProperty("url").GetString());
        Assert.True(System.Text.Json.JsonElement.DeepEquals(saved.Content.Body.Blocks[19].Attrs!.Value.GetProperty("elements"), withoutCss.Body.Blocks[19].Attrs!.Value.GetProperty("elements")));

        static void AssertPublicQuoteTree(BlockTree expected, BlockTree actual, bool withoutAttachments = false)
        {
            var left = expected.Flatten().ToArray();
            var right = actual.Flatten().ToArray();
            Assert.Equal(left.Length, right.Length);
            for (var index = 0; index < left.Length; index++)
            {
                Assert.Equal(left[index].Type, right[index].Type);
                var attrs = left[index].Attrs is { } expectedAttrs ? JsonNode.Parse(expectedAttrs.GetRawText())!.AsObject() : new JsonObject();
                attrs.Remove("pluginData");
                // 当前 WXR 只有正文，没有这些原站背景附件；不恢复失效的数字引用。
                if (withoutAttachments && attrs["backgroundImage"] is JsonObject background)
                    background.Remove("id");
                // 历史出处先按字面导出，公开 HTML 再导入后才带显式的 HTML 标记。
                if (left[index].Type == "core/quote" && left[index].GetString("citationFormat") != "html" && left[index].GetString("citation") is { Length: > 0 } citation)
                {
                    attrs["citation"] = WebUtility.HtmlEncode(citation);
                    attrs["citationFormat"] = "html";
                }
                var actualAttrs = right[index].Attrs is { } restoredAttrs ? JsonNode.Parse(restoredAttrs.GetRawText())!.AsObject() : new JsonObject();
                if (left[index].Type == "vendor/widget")
                {
                    var part = Assert.Single(Assert.IsType<JsonArray>(actualAttrs["_netpressWpMarkup"]));
                    Assert.Equal("<div class=\"vendor-widget\"><strong>未知插件可见内容</strong></div>", part!.GetValue<string>().Trim());
                    attrs.Remove("_netpressWpMarkup");
                    actualAttrs.Remove("_netpressWpMarkup");
                }
                Assert.True(JsonNode.DeepEquals(attrs, actualAttrs), $"引用子块 {index}：期望 {attrs}；实际 {actualAttrs}");
            }
        }
    }

    [Fact]
    public async Task 代码经WXR保留WordPress外壳样式与字面正文()
    {
        const string literalLines = "\n\t[gallery]\n  https://example.test/code\n  URL https://example.test/inline";
        const string encodedLines = "\n\t&#91;gallery]\n  https:&#47;&#47;example.test/code\n  URL https://example.test/inline";
        var converter = new HtmlBlockConverter();
        var imported = converter.Convert("""
            <!-- wp:code {"style":{"css":"opacity:.7;","typography":{"fontSize":"21px","lineHeight":"1.6"},"spacing":{"margin":{"top":"12px"}},"border":{"width":"2px","style":"dashed"}},"anchor":"code-anchor"} -->
            <pre id="code-anchor" class="wp-block-code has-custom-css" style="border-style:dashed;border-width:2px;margin-top:12px;font-size:21px;line-height:1.6"><code>  &lt;tag>

             &amp;	文字
            &#9;&#91;gallery]
              https:&#47;&#47;example.test/code
              URL https://example.test/inline</code></pre>
            <!-- /wp:code -->
            <pre class="np-block-code legacy alignwide has-ocean-gradient-background has-background has-body-font-family has-large-font-size has-accent-1-border-color has-border-color" id="classic-code" style="border-width:1px;border-top-left-radius:3px;padding-right:5px;margin-bottom:-2px;margin-left:8px;font-weight:700"><code class="language-csharp">
              &lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt; &amp;amp;

            </code></pre>
            <!-- wp:code {"align":"wide","textColor":"base","backgroundColor":"contrast","gradient":"sunset","fontFamily":"body","style":{"color":{"gradient":"linear-gradient(120deg,#778899,#ffffff)","text":"#abc"},"spacing":{"padding":{"top":"var:preset|spacing|40","right":"2em","bottom":"0","left":"3%"},"margin":{"top":"-1px","right":"4px","bottom":"var:preset|spacing|30","left":"5px"}},"border":{"left":{"width":"2px","style":"solid","color":"var:preset|color|accent-2"},"radius":{"bottomRight":"4px"}},"typography":{"fontStyle":"italic","letterSpacing":"1px","textDecoration":"underline","textTransform":"uppercase"}}} --><pre class="wp-block-code"><code>组合 &amp; &lt;b&gt;原文&lt;/b&gt;</code></pre><!-- /wp:code -->
            <pre class="wp-block-code has-background" style="background-image:radial-gradient(#123,#fed);color:#1234;line-height:2"><code class="language-c++">  &amp;lt; &lt; &gt; &#9;
            </code></pre>
            <!-- wp:code {"align":"full","dropCap":true,"textAlign":"center","language":"bad\" onclick=\"bad()","className":"safe bad&lt; has-drop-cap has-text-align-center alignfull","anchor":"bad quote","customCss":"background:url(javascript:x)","customGradient":"url(javascript:x)","border":{"width":"-1px","color":"url(javascript:x)"},"style":{"spacing":{"margin":{"left":"2px","right":"3px"}},"typography":{"textAlign":"right","fontSize":"expression(x)"}}} --><pre><code>清理</code></pre><!-- /wp:code -->
            <pre><code class="language-bad&quot;onclick">无效语言</code></pre>
            <pre><code></code></pre>
            <pre><code class="language-python">旧普通代码</code></pre>
            <pre><code class="language-c#">井号语言</code></pre>
            <!-- wp:code {"language":"vb.net"} --><pre class="wp-block-code"><code>点号语言</code></pre><!-- /wp:code -->
            <!-- wp:code {"style":{"css":"opacity:.7;","typography":{"fontSize":"21px","lineHeight":"1.6"},"spacing":{"margin":{"top":"12px"}},"border":{"width":"2px","style":"dashed"}},"anchor":"formatted-code"} -->
            <pre id="formatted-code" class="wp-block-code has-custom-css"><code><strong>  &lt;t</strong>ag>

             &amp;	文字
            &#9;&#91;gallery]
              https:&#47;&#47;example.test/code
              URL https://example.test/inline</code></pre>
            <!-- /wp:code -->
            <pre class="wp-block-code alignwide" style="padding-left:3px;border-width:1px"><code class="language-c#"> <b>粗</b><i>斜</i><u>下划线</u><del>删除</del><sub>下标</sub><sup>上标</sup><mark>标记</mark><code>行内</code><bdo lang="fr" dir="rtl" onmouseover="evil()"><kbd>entrée</kbd></bdo><a href="https://legacy.example/path?a=1&amp;b=2" title="引号 &quot;">链接</a> &amp;amp;	结尾
            </code></pre>
            <pre><code><strong>脚本</strong><script>alert(1)</script></code></pre>
            <pre><code><a href="javascript:alert(1)">危险链接</a></code></pre>
            <pre><code><strong>图片</strong><img src="x"></code></pre>
            <pre><code><em>换行</em><br><wbr></code></pre>
            <!-- wp:code {"formattedText":"<strong>过期格式</strong>"} --><pre><code>当前字面值</code></pre><!-- /wp:code -->
            <pre><span><code><strong>缺少直接外壳</strong></code></span></pre>
            <!-- wp:preformatted --><pre class="wp-block-preformatted">首行<br>次<strong>粗体</strong><br>末行</pre><!-- /wp:preformatted -->
            <!-- wp:verse --><pre class="wp-block-verse"><em>诗行</em><br><br>尾 &amp; 声</pre><!-- /wp:verse -->
            <!-- wp:preformatted --><pre class="wp-block-preformatted">前<code>内码</code>后<br>保留</pre><!-- /wp:preformatted -->
            <!-- wp:verse --><pre class="wp-block-verse">无格式<br>换行</pre><!-- /wp:verse -->
            """, new HtmlConvertOptions { RewriteUrl = url => url.Replace("https://legacy.example/", "https://new.example/", StringComparison.Ordinal) });
        Assert.Equal(22, imported.Blocks.Count);
        Assert.Equal("  <tag>\n\n &\t文字" + literalLines, imported.Blocks[0].GetString("text"));
        Assert.Null(imported.Blocks[0].GetString("formattedText"));
        Assert.Equal("opacity:.7;", imported.Blocks[0].GetString("customCss"));
        Assert.Equal("21px", imported.Blocks[0].GetString("customFontSize"));
        Assert.Equal("12px", imported.Blocks[0].GetString("customMarginTop"));
        Assert.Equal("csharp", imported.Blocks[1].GetString("language"));
        Assert.Equal("legacy", imported.Blocks[1].GetString("className"));
        Assert.Equal("wide", imported.Blocks[1].GetString("blockWidth"));
        Assert.Equal("ocean", imported.Blocks[1].GetString("gradient"));
        Assert.Equal("5px", imported.Blocks[1].GetString("customPaddingRight"));
        Assert.Equal("40", imported.Blocks[2].GetString("paddingTop"));
        Assert.Equal("30", imported.Blocks[2].GetString("marginBottom"));
        Assert.Equal("c++", imported.Blocks[3].GetString("language"));
        Assert.Equal("radial-gradient(#123,#fed)", imported.Blocks[3].GetString("customGradient"));
        Assert.Equal("safe", imported.Blocks[4].GetString("className"));
        foreach (var key in new[] { "blockWidth", "language", "anchor", "customCss", "customGradient", "border", "customFontSize" })
            Assert.False(imported.Blocks[4].Attrs!.Value.TryGetProperty(key, out _));
        Assert.Null(imported.Blocks[5].GetString("language"));
        Assert.Equal("", imported.Blocks[6].GetString("text"));
        Assert.Equal("python", imported.Blocks[7].GetString("language"));
        Assert.Equal("c#", imported.Blocks[8].GetString("language"));
        Assert.Equal("vb.net", imported.Blocks[9].GetString("language"));
        Assert.Equal(imported.Blocks[0].GetString("text"), imported.Blocks[10].GetString("text"));
        Assert.Equal("<strong>  &lt;t</strong>ag&gt;\n\n &amp;\t文字" + literalLines, imported.Blocks[10].GetString("formattedText"));
        Assert.Contains("<strong>粗</strong><em>斜</em><u>下划线</u><s>删除</s><sub>下标</sub><sup>上标</sup><mark>标记</mark><code>行内</code>", imported.Blocks[11].GetString("formattedText")!, StringComparison.Ordinal);
        Assert.Contains("""<bdo lang="fr" dir="rtl"><kbd>entrée</kbd></bdo>""", System.Net.WebUtility.HtmlDecode(imported.Blocks[11].GetString("formattedText"))!, StringComparison.Ordinal);
        Assert.Contains("href=\"https://new.example/path?a=1&amp;b=2\"", imported.Blocks[11].GetString("formattedText")!, StringComparison.Ordinal);
        foreach (var block in imported.Blocks.Skip(12).Take(6))
            Assert.Null(block.GetString("formattedText"));
        Assert.Equal("core/preformatted", imported.Blocks[18].Type);
        Assert.Equal("首行\n次<strong>粗体</strong>\n末行", imported.Blocks[18].GetString("content"));
        Assert.Equal("core/verse", imported.Blocks[19].Type);
        Assert.Equal("<em>诗行</em>\n\n尾 &amp; 声", imported.Blocks[19].GetString("content"));
        Assert.Equal("前<code>内码</code>后\n保留", imported.Blocks[20].GetString("content"));
        Assert.Equal("无格式\n换行", imported.Blocks[21].GetString("content"));
        foreach (var block in imported.Blocks)
        {
            foreach (var key in new[] { "align", "dropCap", "marginLeft", "marginRight", "customMarginLeft", "customMarginRight" })
                Assert.False(block.Attrs!.Value.TryGetProperty(key, out _));
        }

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "代码传输", AllowCustomCss = true, Body = imported }, Ct);
        Assert.False(saved.Vetoed);
        using var buffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single();
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        var html = item.Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("<pre id=\"code-anchor\" class=\"wp-block-code has-custom-css\" style=\"border-style:dashed;border-width:2px;margin-top:12px;font-size:21px;line-height:1.6\"><code>  &lt;tag&gt;\n\n &amp;\t文字" + encodedLines + "</code></pre>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"language-csharp\">\n  &lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt; &amp;amp;\n\n</code>", html, StringComparison.Ordinal);
        Assert.Contains("<pre class=\"wp-block-code\"><code></code></pre>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", html, StringComparison.Ordinal);
        Assert.DoesNotContain("margin-left", html, StringComparison.Ordinal);
        Assert.DoesNotContain("has-text-align", html, StringComparison.Ordinal);
        Assert.Contains("<pre id=\"formatted-code\" class=\"wp-block-code has-custom-css\" style=\"border-style:dashed;border-width:2px;margin-top:12px;font-size:21px;line-height:1.6\"><code><strong>  &lt;t</strong>ag&gt;\n\n &amp;\t文字" + encodedLines + "</code></pre>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"language-c#\"> <strong>粗</strong><em>斜</em>", html, StringComparison.Ordinal);
        Assert.Contains("<code>脚本alert(1)</code>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        Assert.DoesNotContain("formattedText", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"language\":", html, StringComparison.Ordinal);
        var again = converter.Convert(html);
        Assert.Equal(imported.Blocks.Count, again.Blocks.Count);
        for (var index = 0; index < imported.Blocks.Count; index++)
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(imported.Blocks[index].Attrs!.Value.GetRawText()), JsonNode.Parse(again.Blocks[index].Attrs!.Value.GetRawText())), $"代码区块 {index}");

        // 移除本站元数据，验证真实 WXR 导入及自定义 CSS 的授权边界。
        var privateBody = item.Elements(wpNamespace + "postmeta").Single(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks");
        Assert.Equal(saved.Content!.Body.ToJson(), privateBody.Element(wpNamespace + "meta_value")!.Value);
        privateBody.Remove();
        foreach (var allowCss in new[] { true, false })
        {
            var slug = allowCss ? "code-with-css" : "code-without-css";
            item.Element("title")!.Value = slug;
            SetVariant(item, wpNamespace, slug, allowCss);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { AllowCustomCss = allowCss }, Ct);
            Assert.Equal(1, report.Contents);
            var restored = await contents.FindAsync("post", slug, Ct);
            Assert.NotNull(restored);
            Assert.Equal(allowCss ? "opacity:.7;" : null, restored.Body.Blocks[0].GetString("customCss"));
            for (var index = 0; index < imported.Blocks.Count; index++)
            {
                var expected = JsonNode.Parse(imported.Blocks[index].Attrs!.Value.GetRawText())!.AsObject();
                if (!allowCss)
                    expected.Remove("customCss");
                Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(restored.Body.Blocks[index].Attrs!.Value.GetRawText())), $"WXR 代码区块 {index}");
            }
            using var secondBuffer = new MemoryStream();
            await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(secondBuffer, new WxrExportOptions(), Ct);
            var secondExport = XDocument.Parse(Encoding.UTF8.GetString(secondBuffer.ToArray()));
            var secondHtml = secondExport.Descendants("item").Single(entry => entry.Element("title")?.Value == slug).Element(contentNamespace + "encoded")!.Value;
            var publicBlocks = converter.Convert(secondHtml).Blocks;
            Assert.Equal(restored.Body.Blocks.Count, publicBlocks.Count);
            for (var index = 0; index < publicBlocks.Count; index++)
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(restored.Body.Blocks[index].Attrs!.Value.GetRawText()), JsonNode.Parse(publicBlocks[index].Attrs!.Value.GetRawText())), $"公开 HTML 再出口代码区块 {index}");
        }
    }

    [Fact]
    public async Task 标题经公开WXR往返保留有效级别选项()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var importer = services.GetRequiredService<IWxrImporter>();
        var contents = services.GetRequiredService<IContentStore>();
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        const string slug = "heading-options";
        const string richText = "参考<strong>标题</strong>与<em>说明</em>";
        var source = XDocument.Parse($$"""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/" xmlns:content="http://purl.org/rss/1.0/modules/content/">
            <channel><title>标题迁移</title><link>https://source.invalid</link><wp:wxr_version>1.2</wp:wxr_version><item>
            <title>标题级别选项</title><wp:post_id>1080001</wp:post_id><wp:post_name>{{slug}}</wp:post_name><wp:post_type>post</wp:post_type><wp:status>draft</wp:status>
            <content:encoded><![CDATA[<!-- wp:heading {"level":3,"levelOptions":[6,0,3,"4",7,false,2.5,null,1]} -->
            <h3 id="heading-options-anchor" class="wp-block-heading">{{richText}}</h3><!-- /wp:heading -->]]></content:encoded></item></channel></rss>
            """);
        await ImportAndVerifyHeadingAsync(source, slug);

        using var output = new MemoryStream();
        Assert.Equal(1, await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct));
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"));
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("\"levelOptions\":[6,3,1]", markup, StringComparison.Ordinal);
        using var html = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        Assert.Equal(richText, html.QuerySelector("h3#heading-options-anchor.wp-block-heading")?.InnerHtml);

        item.Elements(wp + "postmeta").Remove();
        const string roundtripSlug = slug + "-roundtrip";
        SetVariant(item, wp, roundtripSlug, first: false);
        await ImportAndVerifyHeadingAsync(exported, roundtripSlug);

        async Task ImportAndVerifyHeadingAsync(XDocument wxr, string postSlug)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wxr.ToString()));
            var report = await importer.ImportAsync(input, new WxrImportOptions(), Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            var imported = await contents.FindAsync("post", postSlug, Ct);
            Assert.NotNull(imported);
            var heading = Assert.Single(imported.Body.Blocks);
            Assert.Equal("core/heading", heading.Type);
            Assert.Equal(3, heading.GetInt32("level"));
            Assert.Equal("heading-options-anchor", heading.GetString("anchor"));
            Assert.Equal(richText, heading.GetString("text"));
            Assert.Equal(new[] { 6, 3, 1 }, heading.Attrs!.Value.GetProperty("levelOptions").EnumerateArray().Select(static option => option.GetInt32()));
        }
    }

    [Fact]
    public async Task 文本区块经WXR保留WordPress保存结构与授权CSS()
    {
        const string rawCss = "  text-decoration: underline;\n opacity: .7; ";
        var converter = new HtmlBlockConverter();
        var imported = converter.Convert("""
            <!-- wp:paragraph {"align":"wide","dropCap":true,"className":"custom is-style-caption","style":{"color":{"text":"#234567","background":"#ffcc00"},"typography":{"fontSize":"21px","lineHeight":"1.6","textAlign":"center"},"spacing":{"margin":{"top":"12px","right":"-2em","bottom":"0","left":"var:preset|spacing|50"}},"css":"  text-decoration: underline;\n opacity: .7; "}} -->
            <p id="paragraph-anchor" class="has-text-align-center has-drop-cap alignwide custom is-style-caption has-custom-css has-text-color has-link-color has-background">参考<strong>段落</strong></p>
            <!-- /wp:paragraph -->
            <!-- wp:heading {"level":3,"textAlign":"right","className":"heading-custom","anchor":"heading-anchor","style":{"color":{"text":"#234567","background":"#ffcc00"},"typography":{"fontSize":"21px","lineHeight":"1.6"},"spacing":{"margin":{"top":"12px"}},"css":"  text-decoration: underline;\n opacity: .7; "}} -->
            <h3>参考<em>标题</em></h3>
            <!-- /wp:heading -->
            <!-- wp:paragraph {"textColor":"base","backgroundColor":"contrast","fontSize":"large","fontFamily":"body","style":{"spacing":{"margin":{"right":"var:preset|spacing|40"},"padding":{"bottom":"var:preset|spacing|30"}}}} --><p>预设</p><!-- /wp:paragraph -->
            <!-- wp:heading {"level":4} --><h4 id="legacy" class="np-block-heading has-text-align-center extra has-accent-color has-base-background-color has-margin-bottom-30" style="font-size:var(--np-font-size-small);line-height:2;margin-top:var(--np-spacing-20);margin-left:-3px">旧导出</h4><!-- /wp:heading -->
            <!-- wp:paragraph {"anchor":"bad quote","className":"safe bad&lt; has-custom-css","customTextColor":"url(x)","customFontSize":"-1px","lineHeight":"expression(x)","customMarginTop":"1px;position:fixed","style":{"css":"background:url(javascript:x)"}} --><p>清理</p><!-- /wp:paragraph -->
            <!-- wp:heading {"customCss":"opacity: .7;","customBackgroundColor":"#abc","customFontSize":"2rem","marginTop":"30","paddingTop":"40","customPaddingLeft":"5px","fontWeight":"700","fontStyle":"italic","letterSpacing":"1.2px","textDecoration":"underline","textTransform":"uppercase"} --><h2>旧扁平属性</h2><!-- /wp:heading -->
            <p id="classic-anchor" class="has-drop-cap has-text-align-left classic" style="color:#abc;background-color:#def;font-size:3vh;line-height:1.5;margin-right:5%">经典文本</p>
            """);
        Assert.Equal(7, imported.Blocks.Count);
        Assert.Equal(rawCss, imported.Blocks[0].GetString("customCss"));
        Assert.Equal("paragraph-anchor", imported.Blocks[0].GetString("anchor"));
        Assert.Equal("wide", imported.Blocks[0].GetString("blockWidth"));
        Assert.Equal("center", imported.Blocks[0].GetString("align"));
        Assert.Equal("caption", imported.Blocks[0].GetString("style"));
        Assert.Equal("custom", imported.Blocks[0].GetString("className"));
        Assert.Equal("#234567", imported.Blocks[0].GetString("customTextColor"));
        Assert.Null(imported.Blocks[0].GetString("textColor"));
        Assert.Equal("50", imported.Blocks[0].GetString("marginLeft"));
        Assert.Equal("-2em", imported.Blocks[0].GetString("customMarginRight"));
        Assert.Equal("#234567", imported.Blocks[1].GetString("customTextColor"));
        Assert.Equal("21px", imported.Blocks[1].GetString("customFontSize"));
        Assert.Equal("1.6", imported.Blocks[1].GetString("lineHeight"));
        Assert.Equal("base", imported.Blocks[2].GetString("textColor"));
        Assert.Equal("large", imported.Blocks[2].GetString("fontSize"));
        Assert.Equal("extra", imported.Blocks[3].GetString("className"));
        Assert.Equal("small", imported.Blocks[3].GetString("fontSize"));
        Assert.Equal("20", imported.Blocks[3].GetString("marginTop"));
        Assert.Equal("30", imported.Blocks[3].GetString("marginBottom"));
        Assert.Equal("safe", imported.Blocks[4].GetString("className"));
        foreach (var key in new[] { "anchor", "customCss", "customTextColor", "customFontSize", "lineHeight", "customMarginTop" })
            Assert.Null(imported.Blocks[4].GetString(key));
        Assert.Equal("opacity: .7;", imported.Blocks[5].GetString("customCss"));
        Assert.True(imported.Blocks[6].GetBoolean("dropCap"));
        Assert.Equal("5%", imported.Blocks[6].GetString("customMarginRight"));

        // 真实 WordPress 的纯色／渐变四组合，分别覆盖带和不带自定义 CSS 的保存结构。
        var gradientBlocks = new List<Block>();
        var gradientHtml = new List<string>();
        var combinations = new[]
        {
            (Attributes: """{"style":{"color":{"text":"#234567"}},"backgroundColor":"base","gradient":"sunset"}""", Classes: "has-sunset-gradient-background has-base-background-color has-text-color has-background", Style: "color:#234567"),
            (Attributes: """{"style":{"color":{"gradient":"linear-gradient(120deg,#778899,#ffffff)"}},"backgroundColor":"base"}""", Classes: "has-background", Style: "background:linear-gradient(120deg,#778899,#ffffff)"),
            (Attributes: """{"style":{"color":{"background":"#ffcc00"}},"gradient":"sunset"}""", Classes: "has-sunset-gradient-background has-background", Style: "background-color:#ffcc00"),
            (Attributes: """{"style":{"color":{"background":"#ffcc00","gradient":"radial-gradient(#778899,#ffffff)"}}}""", Classes: "has-background", Style: "background:radial-gradient(#778899,#ffffff);background-color:#ffcc00"),
        };
        foreach (var heading in new[] { false, true })
        {
            foreach (var withCss in new[] { false, true })
            {
                foreach (var combination in combinations)
                {
                    var attrs = JsonNode.Parse(combination.Attributes)!.AsObject();
                    var name = heading ? "heading" : "paragraph";
                    var tag = heading ? "h2" : "p";
                    var classes = (heading ? "wp-block-heading " : "") + (withCss ? "plugin has-custom-css " : "") + combination.Classes;
                    if (withCss)
                    {
                        attrs["className"] = "plugin";
                        attrs["anchor"] = "chapter";
                        attrs["style"]!["css"] = "opacity:.7;";
                    }
                    var element = "<" + tag + (heading && withCss ? " id=\"chapter\"" : "") + " class=\"" + classes + "\"" + (!heading && withCss ? " id=\"chapter\"" : "") + " style=\"" + combination.Style + "\">参考文字</" + tag + ">";
                    var block = Assert.Single(converter.Convert("<!-- wp:" + name + " " + attrs.ToJsonString() + " -->" + element + "<!-- /wp:" + name + " -->").Blocks);
                    Assert.Equal(attrs["gradient"]?.GetValue<string>(), block.GetString("gradient"));
                    Assert.Equal((attrs["style"]?["color"] as JsonObject)?["gradient"]?.GetValue<string>(), block.GetString("customGradient"));
                    Assert.Equal(attrs["backgroundColor"]?.GetValue<string>(), block.GetString("backgroundColor"));
                    gradientBlocks.Add(block);
                    gradientHtml.Add(element);
                }
            }
        }
        var legacyGradients = converter.Convert("""
            <p class="np-block-paragraph has-ocean-gradient-background has-background legacy-gradient">经典预设</p>
            <h4 class="np-block-heading has-background" style="background-image:linear-gradient(90deg,rgb(1,2,3),rgba(4,5,6,.7))">经典自定义</h4>
            <!-- wp:paragraph {"gradient":"sunset","customGradient":"linear-gradient(0deg,#123,#fed)","backgroundColor":"base","className":"legacy-priority"} --><p>预设优先</p><!-- /wp:paragraph -->
            <!-- wp:heading {"customGradient":"radial-gradient(#123,#fed)","customBackgroundColor":"#abc"} --><h2>旧扁平渐变</h2><!-- /wp:heading -->
            <p class="has-background" style="background:var(--np-gradient-ocean)">旧变量预设</p>
            <!-- wp:heading {"gradient":"bad;css","customGradient":"linear-gradient(#123,#fed);position:fixed","style":{"color":{"gradient":"url(javascript:x)"}}} --><h2 class="has-gradient-background has-custom-css">无效渐变</h2><!-- /wp:heading -->
            <p class="has-background" style="background-image:url(javascript:x)">无效背景</p>
            """);
        Assert.Equal("ocean", legacyGradients.Blocks[0].GetString("gradient"));
        Assert.Equal("legacy-gradient", legacyGradients.Blocks[0].GetString("className"));
        Assert.Equal("linear-gradient(90deg,rgb(1,2,3),rgba(4,5,6,.7))", legacyGradients.Blocks[1].GetString("customGradient"));
        Assert.Equal("sunset", legacyGradients.Blocks[2].GetString("gradient"));
        Assert.Equal("linear-gradient(0deg,#123,#fed)", legacyGradients.Blocks[2].GetString("customGradient"));
        Assert.Equal("radial-gradient(#123,#fed)", legacyGradients.Blocks[3].GetString("customGradient"));
        Assert.Equal("ocean", legacyGradients.Blocks[4].GetString("gradient"));
        foreach (var invalid in legacyGradients.Blocks.Skip(5))
        {
            Assert.Null(invalid.GetString("gradient"));
            Assert.Null(invalid.GetString("customGradient"));
            Assert.Null(invalid.GetString("className"));
        }
        imported = new BlockTree { Blocks = [.. imported.Blocks, .. gradientBlocks, .. legacyGradients.Blocks] };

        // 边框复用同一站点，覆盖统一／分边、预设、独立圆角及与渐变排版共存。
        var borderStart = imported.Blocks.Count;
        var borderBlocks = new List<Block>();
        var borderHtml = new List<string>();
        var borderCombinations = new[]
        {
            (Attributes: """{"borderColor":"accent-1","style":{"border":{"width":"2px","style":"dashed","radius":"4px"}}}""", Marker: "has-border-color has-accent-1-border-color ", Css: "border-style:dashed;border-width:2px;border-radius:4px"),
            (Attributes: """{"style":{"border":{"color":"#778899","width":"2px","style":"dotted","radius":{"topLeft":"5px","topRight":"7px","bottomRight":"3px","bottomLeft":"0"}}}}""", Marker: "has-border-color ", Css: "border-color:#778899;border-style:dotted;border-width:2px;border-top-left-radius:5px;border-top-right-radius:7px;border-bottom-left-radius:0;border-bottom-right-radius:3px"),
            (Attributes: """{"style":{"border":{"width":"2px"}}}""", Marker: "", Css: "border-width:2px"),
            (Attributes: """{"style":{"border":{"top":{"width":"1px","style":"solid","color":"#778899"},"left":{"color":"var:preset|color|accent-1"}}}}""", Marker: "", Css: "border-top-color:#778899;border-top-style:solid;border-top-width:1px;border-left-color:var(--wp--preset--color--accent-1)"),
            (Attributes: """{"style":{"border":{"top":{"color":"var:preset|color|accent-1","style":"dashed","width":"1px"},"right":{"width":"3px"},"radius":{"topLeft":"4px","bottomRight":"8px"}}}}""", Marker: "", Css: "border-top-left-radius:4px;border-bottom-right-radius:8px;border-top-color:var(--wp--preset--color--accent-1);border-top-style:dashed;border-top-width:1px;border-right-width:3px"),
        };
        foreach (var heading in new[] { false, true })
        {
            foreach (var combination in borderCombinations)
            {
                var attrs = JsonNode.Parse(combination.Attributes)!.AsObject();
                attrs["className"] = "plugin";
                attrs["anchor"] = "border-chapter";
                attrs["style"]!["css"] = "opacity:.7;";
                var tag = heading ? "h2" : "p";
                var name = heading ? "heading" : "paragraph";
                var element = "<" + tag + (heading ? " id=\"border-chapter\"" : "") + " class=\"" + (heading ? "wp-block-heading " : "") + "plugin " + combination.Marker + "has-custom-css\"" + (!heading ? " id=\"border-chapter\"" : "") + " style=\"" + combination.Css + "\">边框文字</" + tag + ">";
                var block = Assert.Single(converter.Convert("<!-- wp:" + name + " " + attrs.ToJsonString() + " -->" + element + "<!-- /wp:" + name + " -->").Blocks);
                Assert.Null(block.GetString("textColor"));
                borderBlocks.Add(block);
                borderHtml.Add(element);
            }
        }
        var legacyBorders = converter.Convert("""
            <p class="np-block-paragraph has-border-color has-accent-1-border-color" style="border-style:dashed;border-width:2px;border-radius:4px">经典预设边框</p>
            <h3 class="np-block-heading has-border-color" style="border-color:#abc;border-width:1px;border-top-left-radius:2px;border-bottom-right-radius:3px;border-right-color:var(--wp--preset--color--accent-2);border-left-color:var(--np-color-accent-3)">经典独立边框</h3>
            <!-- wp:paragraph {"border":{"width":"1px","style":"solid","color":"#778899"},"borderTop":{"width":"2px","color":"var:preset|color|accent-1"},"borderRadius":{"topLeft":"5px","topRight":"7px","bottomLeft":"5px","bottomRight":"5px"},"customCss":"opacity:.7;","customGradient":"linear-gradient(120deg,#778899,#ffffff)","customBackgroundColor":"#ffcc00","customTextColor":"#234567","customFontSize":"21px","lineHeight":"1.6"} --><p>组合边框</p><!-- /wp:paragraph -->
            <!-- wp:heading {"borderWidth":"2px","borderStyle":"dotted","borderColor":"accent-2","borderRadius":"6%","borderLeftColor":"#1234"} --><h2>旧扁平边框</h2><!-- /wp:heading -->
            <!-- wp:paragraph {"border":{"width":"-1px","style":"double","color":"url(javascript:x)"},"borderTop":{"width":"expression(x)","color":"var:preset|color|bad;css"},"borderBottom":{"color":"red"},"borderRadius":{"all":"1px;position:fixed","topLeft":"-2px"},"style":{"border":{"radius":{"topRight":"url(x)"}}}} --><p>非法记录</p><!-- /wp:paragraph -->
            <h2 style="border-color:url(javascript:x);border-width:-2px;border-style:expression(x);border-radius:1px evil;border-left-color:var(--wp--preset--color--bad;css)">非法样式</h2>
            """);
        Assert.Equal("var:preset|color|accent-1", JsonNode.Parse(legacyBorders.Blocks[0].Attrs!.Value.GetRawText())!["border"]!["color"]!.GetValue<string>());
        Assert.Equal("var:preset|color|accent-2", JsonNode.Parse(legacyBorders.Blocks[1].Attrs!.Value.GetRawText())!["borderRight"]!["color"]!.GetValue<string>());
        Assert.Equal("6%", JsonNode.Parse(legacyBorders.Blocks[3].Attrs!.Value.GetRawText())!["borderRadius"]!["all"]!.GetValue<string>());
        foreach (var invalid in legacyBorders.Blocks.Skip(4))
        {
            foreach (var key in new[] { "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius" })
                Assert.False(invalid.Attrs!.Value.TryGetProperty(key, out _));
        }
        imported = new BlockTree { Blocks = [.. imported.Blocks, .. borderBlocks, .. legacyBorders.Blocks] };

        // 真实 WordPress 局部 CSS：保留作者原文，仅支持该能力的区块可公开往返。
        const string scopedCss = "letter-spacing:2.5px; & strong { color: rgb(18, 52, 86); } &:hover { letter-spacing:4.5px; } @media (min-width: 600px) { & { word-spacing: 6px; } }";
        const string runtimeClasses = "np-custom-css-0123456789abcdef wp-custom-css-0";
        var scopedStart = imported.Blocks.Count;
        var scopedBlocks = new List<Block>();
        foreach (var (name, elementHtml) in new[]
        {
            ("paragraph", "<p>实验<strong>样例</strong></p>"),
            ("heading", "<h2>局部<strong>标题</strong></h2>"),
            ("code", "<pre><code><strong>字面</strong>代码</code></pre>"),
            ("list", "<ul><li>局部列表</li></ul>"),
            ("separator", "<hr/>"),
            ("quote", "<blockquote><p>局部CSS引用</p></blockquote>"),
        })
        {
            var attrs = new JsonObject { ["className"] = "author " + runtimeClasses, ["style"] = new JsonObject { ["css"] = scopedCss } };
            var block = Assert.Single(converter.Convert("<!-- wp:" + name + " " + attrs.ToJsonString() + " -->" + elementHtml + "<!-- /wp:" + name + " -->").Blocks);
            Assert.Equal(scopedCss, block.GetString("customCss"));
            Assert.Equal("author", block.GetString("className"));
            scopedBlocks.Add(block);
        }
        var scopedClassic = converter.Convert("<p class=\"has-custom-css classic " + runtimeClasses + "\">经典生成类</p><hr class=\"has-custom-css classic " + runtimeClasses + "\"/><blockquote class=\"has-custom-css classic " + runtimeClasses + "\"><p>经典引用生成类</p></blockquote>");
        foreach (var block in scopedClassic.Blocks)
        {
            Assert.Equal("classic", block.GetString("className"));
            Assert.Null(block.GetString("customCss"));
        }
        scopedBlocks.AddRange(scopedClassic.Blocks);
        foreach (var css in new[] { "opacity:.7; & + body { color:red; }", "opacity:.7; & strong { background:url(https://evil.invalid/x); }" })
        {
            foreach (var (name, element) in new[] { ("paragraph", "<p>拒绝越界CSS</p>"), ("separator", "<hr/>"), ("list", "<ul><li>拒绝列表CSS</li></ul>") })
            {
                var attrs = new JsonObject { ["className"] = "has-custom-css " + runtimeClasses, ["style"] = new JsonObject { ["css"] = css } };
                var block = Assert.Single(converter.Convert("<!-- wp:" + name + " " + attrs.ToJsonString() + " -->" + element + "<!-- /wp:" + name + " -->").Blocks);
                Assert.Null(block.GetString("customCss"));
                Assert.Null(block.GetString("className"));
                scopedBlocks.Add(block);
            }
        }
        imported = new BlockTree { Blocks = [.. imported.Blocks, .. scopedBlocks] };

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "文本传输", AllowCustomCss = true, Body = imported }, Ct);
        Assert.False(saved.Vetoed);
        using var buffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single();
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        var html = item.Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("class=\"has-text-align-center has-drop-cap alignwide custom is-style-caption has-custom-css has-text-color has-background\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"wp-block-heading has-text-align-right heading-custom has-custom-css has-text-color has-background\"", html, StringComparison.Ordinal);
        Assert.Contains("style=\"color:#234567;background-color:#ffcc00;margin-top:12px;font-size:21px;line-height:1.6\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"has-base-color has-contrast-background-color has-text-color has-background has-body-font-family has-large-font-size\"", html, StringComparison.Ordinal);
        Assert.Contains("padding-top:var(--wp--preset--spacing--40);padding-left:5px;font-size:2rem;font-style:italic;font-weight:700;letter-spacing:1.2px;text-decoration:underline;text-transform:uppercase", html, StringComparison.Ordinal);
        Assert.DoesNotContain("style=\"text-decoration", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-block", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        foreach (var expected in gradientHtml)
            Assert.Contains(expected, html, StringComparison.Ordinal);
        foreach (var expected in borderHtml)
            Assert.Contains(expected, html, StringComparison.Ordinal);
        Assert.Contains("has-border-color has-custom-css has-text-color has-background\" style=\"border-color:#778899;border-style:solid;border-width:1px;border-top-left-radius:5px;border-top-right-radius:7px;border-bottom-left-radius:5px;border-bottom-right-radius:5px;border-top-color:var(--wp--preset--color--accent-1);border-top-width:2px;color:#234567;background:linear-gradient(120deg,#778899,#ffffff);background-color:#ffcc00;font-size:21px;line-height:1.6", html, StringComparison.Ordinal);
        Assert.Contains("class=\"legacy-priority has-sunset-gradient-background has-base-background-color has-background\">预设优先", html, StringComparison.Ordinal);
        Assert.DoesNotContain("background:linear-gradient(0deg,#123,#fed)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("position:fixed", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-custom-css-", html, StringComparison.Ordinal);
        Assert.DoesNotContain("wp-custom-css-", html, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.invalid", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"author has-custom-css\">实验<strong>样例</strong></p>", html, StringComparison.Ordinal);
        Assert.Contains("<blockquote class=\"wp-block-quote author has-custom-css\">", html, StringComparison.Ordinal);
        var metadata = item.Elements(wpNamespace + "postmeta").Single(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Element(wpNamespace + "meta_value")!.Value;
        Assert.Equal(saved.Content!.Body.ToJson(), metadata);
        var metadataBody = BlockTree.Parse(metadata);
        for (var index = scopedStart; index < scopedStart + 6; index++)
            Assert.Equal(scopedCss, metadataBody.Blocks[index].GetString("customCss"));
        var again = converter.Convert(html);
        Assert.Equal("<strong>字面</strong>代码", again.Blocks[scopedStart + 2].GetString("formattedText"));
        for (var index = 0; index < imported.Blocks.Count; index++)
        {
            foreach (var key in new[] { "text", "style", "anchor", "className", "align", "customCss", "textColor", "customTextColor", "backgroundColor", "customBackgroundColor", "gradient", "customGradient", "fontSize", "customFontSize", "lineHeight", "marginTop", "marginRight", "marginBottom", "marginLeft", "customMarginTop", "customMarginRight", "customMarginBottom", "customMarginLeft", "fontFamily", "fontWeight", "fontStyle", "letterSpacing", "textDecoration", "textTransform", "paddingTop", "paddingBottom", "customPaddingLeft" })
                Assert.Equal(imported.Blocks[index].GetString(key), again.Blocks[index].GetString(key));
            Assert.Equal(imported.Blocks[index].GetBoolean("dropCap"), again.Blocks[index].GetBoolean("dropCap"));
            foreach (var key in new[] { "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius" })
            {
                var expected = JsonNode.Parse(imported.Blocks[index].Attrs!.Value.GetRawText())?[key];
                var actual = JsonNode.Parse(again.Blocks[index].Attrs!.Value.GetRawText())?[key];
                Assert.True(JsonNode.DeepEquals(expected, actual), key);
            }
        }
        // 移除私有元数据后走 WordPress 导入，授权 CSS 与 HTML 清洗分别生效。
        item.Elements(wpNamespace + "postmeta").Where(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Remove();
        item.Element(contentNamespace + "encoded")!.Value = html + "\n<!-- wp:html --><p onclick=\"bad()\">附加内容</p><!-- /wp:html -->";
        foreach (var allowCss in new[] { true, false })
        {
            var slug = allowCss ? "with-text-css" : "without-text-css";
            item.Element("title")!.Value = slug;
            SetVariant(item, wpNamespace, slug, allowCss);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { AllowCustomCss = allowCss }, Ct);
            Assert.Equal(1, report.Contents);
            var restored = await contents.FindAsync("post", slug, Ct);
            Assert.NotNull(restored);
            Assert.Equal(allowCss ? rawCss : null, restored.Body.Blocks[0].GetString("customCss"));
            Assert.Equal(allowCss ? rawCss : null, restored.Body.Blocks[1].GetString("customCss"));
            Assert.Equal("heading-anchor", restored.Body.Blocks[1].GetString("anchor"));
            Assert.Equal("<strong>字面</strong>代码", restored.Body.Blocks[scopedStart + 2].GetString("formattedText"));
            for (var index = 7; index < imported.Blocks.Count; index++)
            {
                foreach (var key in new[] { "gradient", "customGradient", "backgroundColor", "customBackgroundColor" })
                    Assert.Equal(imported.Blocks[index].GetString(key), restored.Body.Blocks[index].GetString(key));
                Assert.Equal(allowCss ? imported.Blocks[index].GetString("customCss") : null, restored.Body.Blocks[index].GetString("customCss"));
            }
            for (var index = borderStart; index < imported.Blocks.Count; index++)
            {
                foreach (var key in new[] { "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius" })
                {
                    var expected = JsonNode.Parse(imported.Blocks[index].Attrs!.Value.GetRawText())?[key];
                    var actual = JsonNode.Parse(restored.Body.Blocks[index].Attrs!.Value.GetRawText())?[key];
                    Assert.True(JsonNode.DeepEquals(expected, actual), key);
                }
            }
            Assert.DoesNotContain("onclick", restored.Body.ToJson(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task GIF替代视频经公开WXR保留尺寸海报和播放属性()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var importer = services.GetRequiredService<IWxrImporter>();
        var contents = services.GetRequiredService<IContentStore>();
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        const string slug = "gif-video-public";
        const string src = "https://media.example.test/animation.mp4";
        const string poster = "https://media.example.test/animation.png";
        var source = XDocument.Parse($$"""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/" xmlns:content="http://purl.org/rss/1.0/modules/content/">
            <channel><title>视频迁移</title><link>https://source.invalid</link><wp:wxr_version>1.2</wp:wxr_version><item>
            <title>GIF 替代视频</title><wp:post_id>1120001</wp:post_id><wp:post_name>{{slug}}</wp:post_name><wp:post_type>post</wp:post_type><wp:status>draft</wp:status>
            <content:encoded><![CDATA[<!-- wp:video {"width":321,"height":179} -->
            <figure class="wp-block-video"><video src="{{src}}" poster="{{poster}}" width="321" height="179" style="aspect-ratio:321 / 179" autoplay loop muted playsinline></video><figcaption class="wp-element-caption"><strong>动画说明</strong></figcaption></figure>
            <!-- /wp:video -->]]></content:encoded></item></channel></rss>
            """);
        await ImportAndVerifyVideoAsync(source, slug);

        using var output = new MemoryStream();
        Assert.Equal(1, await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct));
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var item = Assert.Single(exported.Descendants("item"));
        var markup = item.Element(content + "encoded")!.Value;
        Assert.Contains("<!-- wp:video", markup, StringComparison.Ordinal);
        Assert.Contains("\"width\":321,\"height\":179", markup, StringComparison.Ordinal);
        using var html = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
        var video = Assert.Single(html.QuerySelectorAll("figure.wp-block-video > video"));
        Assert.Equal(src, video.GetAttribute("src"));
        Assert.Equal(poster, video.GetAttribute("poster"));
        Assert.Equal("321", video.GetAttribute("width"));
        Assert.Equal("179", video.GetAttribute("height"));
        Assert.Equal("aspect-ratio:321 / 179", video.GetAttribute("style"));
        foreach (var flag in new[] { "autoplay", "loop", "muted", "playsinline" })
            Assert.True(video.HasAttribute(flag), flag);
        Assert.False(video.HasAttribute("controls"));
        Assert.Equal("<strong>动画说明</strong>", Assert.Single(html.QuerySelectorAll("figcaption.wp-element-caption")).InnerHtml);

        // 去掉本站保存的私有区块树，再由公开正文恢复区块。
        item.Elements(wp + "postmeta").Remove();
        const string roundtripSlug = slug + "-roundtrip";
        SetVariant(item, wp, roundtripSlug, first: false);
        await ImportAndVerifyVideoAsync(exported, roundtripSlug);

        async Task ImportAndVerifyVideoAsync(XDocument wxr, string postSlug)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wxr.ToString()));
            var report = await importer.ImportAsync(input, new WxrImportOptions(), Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            var imported = await contents.FindAsync("post", postSlug, Ct);
            Assert.NotNull(imported);
            var block = Assert.Single(imported.Body.Blocks);
            Assert.Equal("core/video", block.Type);
            Assert.Equal(src, block.GetString("src"));
            Assert.Equal(poster, block.GetString("poster"));
            Assert.Equal("<strong>动画说明</strong>", block.GetString("caption"));
            Assert.Equal(321, block.GetInt32("width"));
            Assert.Equal(179, block.GetInt32("height"));
            foreach (var flag in new[] { "autoplay", "loop", "muted", "playsInline" })
                Assert.True(block.GetBoolean(flag), flag);
            Assert.False(block.GetBoolean("controls", fallback: true));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 导入视频保留说明和安全音轨(bool gutenberg)
    {
        const string figure = """<figure><video src="/v.mp4" preload="metadata" playsinline><track src="/a.vtt" kind="captions" srclang="zh" label="中文字幕" default><track src="javascript:x"></video><figcaption><em>说明</em></figcaption></figure>""";
        var html = gutenberg ? $"<!-- wp:video -->{figure}<!-- /wp:video -->" : figure;
        var block = Assert.Single(new HtmlBlockConverter().Convert(html).Blocks);
        Assert.Equal("<em>说明</em>", block.GetString("caption"));
        Assert.Equal("metadata", block.GetString("preload"));
        Assert.True(block.GetBoolean("playsInline"));
        var track = Assert.Single(block.Attrs!.Value.GetProperty("tracks").EnumerateArray());
        Assert.Equal("/a.vtt", track.GetProperty("src").GetString());
        Assert.Equal("zh", track.GetProperty("srcLang").GetString());
        Assert.True(track.GetProperty("default").GetBoolean());
    }

    [Fact]
    public async Task 按钮文字对齐从链接恢复且不改变组或邻块()
    {
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:buttons {"align":"wide","layout":{"type":"flex","justifyContent":"right","orientation":"vertical","flexWrap":"nowrap"},"style":{"spacing":{"blockGap":{"top":"var:preset|spacing|30","left":"var:preset|spacing|50"}}}} --><div class="wp-block-buttons alignwide">
            <!-- wp:button {"className":"button-author is-style-outline","style":{"color":{"text":"#123456","background":"#abcdef","gradient":"linear-gradient(90deg,#123456,#abcdef)"},"typography":{"fontSize":"21px","lineHeight":"1.6","fontWeight":"700","fontStyle":"italic","letterSpacing":"1px","textTransform":"uppercase","textDecoration":"underline"},"spacing":{"padding":{"top":"12px","right":"20px","bottom":"12px","left":"20px"},"margin":{"top":"99px"}},"border":{"width":"2px","style":"dashed","color":"#334455","radius":"7px"},"css":"opacity:.7;"}} --><div class="wp-block-button button-author is-style-outline has-custom-css"><a class="wp-block-button__link has-text-align-left wp-element-button" href="/go" target="_blank">链接<strong>文字</strong></a></div><!-- /wp:button -->
            <!-- wp:button --><div class="wp-block-button"><a class="wp-block-button__link wp-element-button">邻块</a></div><!-- /wp:button -->
            </div><!-- /wp:buttons -->
            """);
        var group = Assert.Single(tree.Blocks);
        Assert.Equal("core/buttons", group.Type);
        Assert.Null(group.GetString("textAlign"));
        Assert.Equal("left", group.Children![0].GetString("textAlign"));
        Assert.Null(group.Children[1].GetString("textAlign"));
        Assert.Equal("outline", group.Children[0].GetString("style"));
        Assert.Equal("button-author", group.Children[0].GetString("className"));
        Assert.Equal("#123456", group.Children[0].GetString("customTextColor"));
        Assert.Equal("#abcdef", group.Children[0].GetString("customBackgroundColor"));
        Assert.Equal("linear-gradient(90deg,#123456,#abcdef)", group.Children[0].GetString("customGradient"));
        Assert.Equal("21px", group.Children[0].GetString("customFontSize"));
        Assert.Equal("1.6", group.Children[0].GetString("lineHeight"));
        Assert.Equal("12px", group.Children[0].GetString("customPaddingTop"));
        Assert.Equal("7px", group.Children[0].Attrs!.Value.GetProperty("borderRadius").GetProperty("all").GetString());
        Assert.Null(group.Children[0].GetString("customMarginTop"));
        AssertGap(group, "var:preset|spacing|30", "var:preset|spacing|50");
        var blocks = new List<Block> { group };
        foreach (var gap in new[] { "\"12px\"", "{\"top\":\"0\",\"left\":\".5rem\"}", "{\"top\":\"2em\"}", "{\"top\":\"-1px\",\"left\":\"3vw\"}", "{\"top\":\"1px;display:none\",\"left\":\"var:preset|spacing|bad()\"}", "{\"top\":12,\"left\":{}}", "false", "\"var(--unsafe)\"", "{\"left\":\"4%\"}" })
            blocks.Add(Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:buttons {\"style\":{\"spacing\":{\"blockGap\":" + gap + "}}} --><div class=\"wp-block-buttons\"><!-- wp:button --><div class=\"wp-block-button\"><a>甲</a></div><!-- /wp:button --></div><!-- /wp:buttons -->").Blocks));
        AssertGap(blocks[1], "12px", "12px");
        AssertGap(blocks[2], "0", ".5rem");
        AssertGap(blocks[3], "2em", null);
        AssertGap(blocks[4], null, "3vw");
        for (var index = 5; index <= 8; index++)
            Assert.False(blocks[index].Attrs?.TryGetProperty("buttonGap", out _) ?? false);
        AssertGap(blocks[9], null, "4%");
        // 缺省间距和旧版布局继续独立保留。
        blocks.Add(Assert.Single(new HtmlBlockConverter().Convert("""<!-- wp:buttons {"layout":{"justifyContent":"center"}} --><div class="wp-block-buttons"><!-- wp:button --><a>旧布局</a><!-- /wp:button --></div><!-- /wp:buttons -->""").Blocks));
        var plain = Assert.Single(new HtmlBlockConverter().Convert("""
            <div class="wp-block-buttons"><div class="wp-block-button plain-author is-style-fill"><a class="wp-block-button__link wp-element-button has-accent-1-color has-base-background-color has-large-font-size has-body-font-family" href="mailto:someone@example.com" style="padding-left:3px;border-width:1px;border-style:solid;border-color:#abc;border-top-left-radius:4px;font-weight:600;line-height:2">普通<strong>按钮</strong></a></div></div>
            """).Blocks);
        Assert.Equal("core/buttons", plain.Type);
        Assert.Equal("fill", plain.Children[0].GetString("style"));
        Assert.Equal("accent-1", plain.Children[0].GetString("textColor"));
        Assert.Equal("base", plain.Children[0].GetString("backgroundColor"));
        Assert.Equal("large", plain.Children[0].GetString("fontSize"));
        Assert.Equal("body", plain.Children[0].GetString("fontFamily"));
        Assert.Equal("3px", plain.Children[0].GetString("customPaddingLeft"));
        Assert.Equal("600", plain.Children[0].GetString("fontWeight"));
        blocks.Add(plain);
        var unsafeButton = Assert.Single(new HtmlBlockConverter().Convert("""
            <!-- wp:button {"anchor":"bad()","className":"safe bad< is-style-bad()","customCss":"background:url(javascript:x)","customGradient":"url(javascript:x)","style":{"color":{"text":"expression(x)"},"typography":{"fontSize":"bad;css"},"spacing":{"padding":{"top":"-3px"}},"border":{"width":"-2px","color":"url(javascript:x)"}}} --><div class="wp-block-button"><a class="wp-block-button__link" href="javascript:alert(1)" onclick="bad()">清理</a></div><!-- /wp:button -->
            """).Blocks);
        foreach (var name in new[] { "url", "style", "anchor", "customCss", "customGradient", "customTextColor", "customFontSize", "customPaddingTop", "border" })
            Assert.Null(JsonNode.Parse(unsafeButton.Attrs!.Value.GetRawText())?[name]);
        Assert.Equal("safe", unsafeButton.GetString("className"));
        blocks.Add(unsafeButton);
        var boundWidthIndex = blocks.Count;
        var widthValues = new[] { "var:preset|dimension|25", "var:preset|dimension|50", "var:preset|dimension|75", "var:preset|dimension|100", "var:preset|dimension|theme-wide", "var:preset|dimension|unknown-safe", "37.5%", "180px", "0", ".5rem", "-1px", "180px;display:none", "var(--np-dimension-25)", "var:preset|dimension|bad()", "var:preset|dimension|-bad", "calc(100% - 1px)", "url(javascript:x)" };
        for (var index = 0; index < widthValues.Length; index++)
        {
            var source = new JsonObject { ["className"] = "width-author is-style-outline", ["style"] = new JsonObject { ["dimensions"] = new JsonObject { ["width"] = widthValues[index] }, ["spacing"] = new JsonObject { ["padding"] = new JsonObject { ["top"] = "2px" } } } };
            var button = Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:button " + source.ToJsonString() + " --><div class=\"wp-block-button width-author is-style-outline\"><a class=\"wp-block-button__link wp-element-button\" href=\"/width\">宽度</a></div><!-- /wp:button -->").Blocks);
            Assert.Equal(index < 10 ? widthValues[index] : null, button.GetString("buttonWidth"));
            Assert.Equal("outline", button.GetString("style"));
            Assert.Equal("/width", button.GetString("url"));
            if (index == 0)
            {
                using var args = System.Text.Json.JsonDocument.Parse("""{"key":"button-url"}""");
                button.Bindings = new Dictionary<string, BlockBinding> { ["url"] = new() { Source = "core/field", Args = args.RootElement.Clone() } };
            }
            blocks.Add(button);
        }
        foreach (var nonString in new JsonNode?[] { JsonValue.Create(25), new JsonObject(), JsonValue.Create(false), null })
        {
            var source = new JsonObject { ["style"] = new JsonObject { ["dimensions"] = new JsonObject { ["width"] = nonString } } };
            var button = Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:button " + source.ToJsonString() + " --><div class=\"wp-block-button\"><a>非字符串宽度</a></div><!-- /wp:button -->").Blocks);
            Assert.Null(button.GetString("buttonWidth"));
            blocks.Add(button);
        }
        foreach (var (value, expected) in new[] { ("25", "25%"), ("50.5", "50.5%"), ("0", (string?)null), ("-25", null), ("\"25\"", null) })
        {
            var legacy = Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:button {\"width\":" + value + "} --><div class=\"wp-block-button legacy-author\"><a href=\"/legacy\">旧宽比</a></div><!-- /wp:button -->").Blocks);
            Assert.Equal(expected, legacy.GetString("buttonWidth"));
            blocks.Add(legacy);
        }
        foreach (var (classes, expectedWidth, expectedClasses) in new[]
        {
            ("has-custom-width wp-block-button__width-25", "25%", (string?)null),
            ("has-custom-width wp-block-button__width-100", "100%", null),
            ("wp-block-button__width-25", null, "wp-block-button__width-25"),
            ("has-custom-width wp-block-button__width-theme", null, "has-custom-width wp-block-button__width-theme"),
        })
        {
            var legacy = Assert.Single(new HtmlBlockConverter().Convert("<div class=\"wp-block-button " + classes + "\"><a>宽比类</a></div>").Blocks);
            Assert.Equal(expectedWidth, legacy.GetString("buttonWidth"));
            Assert.Equal(expectedClasses, legacy.GetString("className"));
            blocks.Add(legacy);
        }

        // 原生结构取自 button-element-reference 的真实 WordPress 保存结果，并混入经典 HTML。
        var elementIndex = blocks.Count;
        var elements = new HtmlBlockConverter().Convert("""
            <!-- wp:button {"tagName":"button","metadata":{"bindings":{"text":{"source":"core/post-meta","args":{"key":"native-text"}},"url":{"source":"core/post-meta","args":{"key":"native-url"}},"linkTarget":{"source":"core/post-meta","args":{"key":"native-target"}},"rel":{"source":"core/post-meta","args":{"key":"native-rel"}}}}} -->
            <div class="wp-block-button"><button type="button" class="wp-block-button__link wp-element-button" title="Preserved title" href="/discard" target="_blank" rel="nofollow" onclick="alert(1)">Element <strong>probe</strong><script>alert(1)</script></button></div><!-- /wp:button -->
            <!-- wp:button {"tagName":"button","type":"submit","className":"native-submit","anchor":"native-anchor"} --><div id="wrapper-fallback" class="wp-block-button native-submit"><button id="inner-discard" type="submit" class="wp-block-button__link wp-element-button" title="Type submit">submit probe</button></div><!-- /wp:button -->
            <!-- wp:button {"tagName":"button","type":"reset"} --><div class="wp-block-button"><button type="reset" class="wp-block-button__link wp-element-button" title="Type reset">reset probe</button></div><!-- /wp:button -->
            <!-- wp:button {"tagName":"button","anchor":"empty-anchor"} --><div id="empty-anchor" class="wp-block-button"><button type="button" class="wp-block-button__link wp-element-button"></button></div><!-- /wp:button -->
            <div id="classic-native-anchor" class="wp-block-button"><button id="inner-classic-discard" type="reset" title="&quot;&lt;&amp;" href="javascript:bad" target="discard" rel="discard"><em>经典</em></button></div>
            <div id="bad id" class="wp-block-button"><button id="inner-only" type="bad" title=""></button></div>
            <!-- wp:button {"type":"submit","className":"dormant-submit","anchor":"dormant-anchor"} --><div id="wrapper-dormant-fallback" class="wp-block-button dormant-submit"><a id="inner-link-discard" href="/dormant" type="reset">休眠类型</a></div><!-- /wp:button -->
            <div id="classic-link-anchor" class="wp-block-button"><a href="/mime" type="text/html">MIME 提示</a></div>
            <div class="wp-block-button"><a href="/anchor-type" type="submit">普通链接类型</a></div>
            <div class="wp-block-button"><a href="/search?a=1&amp;b=&quot;&lt;" title="&quot;&lt;&amp;" target="named-frame" rel="external">链接</a></div>
            """);
        blocks.AddRange(elements.Blocks);
        Assert.Equal(10, elements.Blocks.Count);
        Assert.Equal("button", elements.Blocks[0].GetString("tagName"));
        Assert.Equal("Element <strong>probe</strong><script>alert(1)</script>", elements.Blocks[0].GetString("text"));
        Assert.Equal("submit", elements.Blocks[1].GetString("type"));
        Assert.Equal("reset", elements.Blocks[2].GetString("type"));
        Assert.Equal("reset", elements.Blocks[4].GetString("type"));
        Assert.Null(elements.Blocks[5].GetString("type"));
        Assert.Equal("submit", elements.Blocks[6].GetString("type"));
        Assert.Null(elements.Blocks[6].GetString("tagName"));
        Assert.Null(elements.Blocks[7].GetString("type"));
        Assert.Null(elements.Blocks[8].GetString("type"));
        Assert.Equal("native-anchor", elements.Blocks[1].GetString("anchor"));
        Assert.Equal("empty-anchor", elements.Blocks[3].GetString("anchor"));
        Assert.Equal("classic-native-anchor", elements.Blocks[4].GetString("anchor"));
        Assert.Null(elements.Blocks[5].GetString("anchor"));
        Assert.Equal("dormant-anchor", elements.Blocks[6].GetString("anchor"));
        Assert.Equal("classic-link-anchor", elements.Blocks[7].GetString("anchor"));
        foreach (var native in elements.Blocks.Take(6))
        {
            foreach (var key in new[] { "url", "target", "rel" })
                Assert.Null(native.GetString(key));
        }

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "按钮组间距", Slug = "buttons-gap", AllowUnfilteredHtml = true, Body = new BlockTree { Blocks = blocks } }, Ct);
        Assert.False(saved.Vetoed);
        using var buffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(buffer, new WxrExportOptions(), Ct);
        var export = XDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        var item = export.Descendants("item").Single();
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        XNamespace wpNamespace = "http://wordpress.org/export/1.2/";
        var html = item.Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("\"blockGap\":{\"top\":\"var:preset|spacing|30\",\"left\":\"var:preset|spacing|50\"}", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-buttons alignwide\">", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"wp-block-button\">", html, StringComparison.Ordinal);
        foreach (var runtime in new[] { "np-buttons", "np-button", "row-gap", "column-gap", "<style", "--np-", "is-vertical", "is-nowrap" })
            Assert.DoesNotContain(runtime, html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        var buttonWrapper = document.QuerySelector(".button-author")!;
        Assert.Equal("div", buttonWrapper.LocalName);
        Assert.Contains("is-style-outline", buttonWrapper.ClassList);
        Assert.Contains("has-custom-css", buttonWrapper.ClassList);
        Assert.False(buttonWrapper.HasAttribute("style"));
        var buttonLink = buttonWrapper.QuerySelector("a")!;
        Assert.DoesNotContain("is-style-outline", buttonLink.ClassList);
        Assert.Contains("has-text-color", buttonLink.ClassList);
        Assert.Contains("border-width:2px", buttonLink.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("padding-top:12px", buttonLink.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("font-size:21px", buttonLink.GetAttribute("style"), StringComparison.Ordinal);
        Assert.DoesNotContain("opacity", buttonLink.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("\"dimensions\":{\"width\":\"var:preset|dimension|theme-wide\"}", html, StringComparison.Ordinal);
        Assert.Contains("\"dimensions\":{\"width\":\"0\"}", html, StringComparison.Ordinal);
        foreach (var widthButton in document.QuerySelectorAll(".width-author"))
        {
            Assert.Equal("wp-block-button width-author is-style-outline", widthButton.ClassName);
            Assert.False(widthButton.HasAttribute("style"));
            Assert.Equal("padding-top:2px", widthButton.QuerySelector("a")!.GetAttribute("style"));
        }
        Assert.Contains("<button type=\"button\" class=\"wp-block-button__link wp-element-button\" title=\"Preserved title\">Element <strong>probe</strong></button>", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"button\" class=\"wp-block-button__link wp-element-button\"></button>", html, StringComparison.Ordinal);
        Assert.Contains("\"tagName\":\"button\",\"type\":\"submit\"", html, StringComparison.Ordinal);
        Assert.Contains("\"tagName\":\"button\",\"type\":\"reset\"", html, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:button {\"tagName\":\"button\",\"type\":\"submit\",\"className\":\"native-submit\",\"anchor\":\"native-anchor\"} -->", html, StringComparison.Ordinal);
        Assert.Contains("<!-- wp:button {\"type\":\"submit\",\"className\":\"dormant-submit\",\"anchor\":\"dormant-anchor\"} -->", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"native-anchor\" class=\"wp-block-button native-submit\">", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"dormant-anchor\" class=\"wp-block-button dormant-submit\">", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"empty-anchor\" class=\"wp-block-button\"><button", html, StringComparison.Ordinal);
        Assert.All(document.QuerySelectorAll(".wp-block-button > a,.wp-block-button > button"), element => Assert.False(element.HasAttribute("id")));
        Assert.DoesNotContain("inner-discard", html, StringComparison.Ordinal);
        Assert.DoesNotContain("bad id", html, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", html, StringComparison.Ordinal);
        Assert.Contains("title=\"&quot;&lt;&amp;\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/search?a=1&amp;b=&quot;&lt;\"", html, StringComparison.Ordinal);
        var nativeElements = document.QuerySelectorAll(".wp-block-button > button");
        Assert.Equal(6, nativeElements.Length);
        foreach (var native in nativeElements)
        {
            foreach (var key in new[] { "href", "target", "rel" })
                Assert.False(native.HasAttribute(key));
        }
        Assert.Equal("\"<&", nativeElements[4].GetAttribute("title"));
        var anchors = document.QuerySelectorAll(".wp-block-button > a");
        Assert.All(anchors, anchor => Assert.False(anchor.HasAttribute("type")));
        var escapedLink = anchors[^1];
        Assert.Equal("/search?a=1&b=\"<", escapedLink.GetAttribute("href"));
        Assert.Equal("\"<&", escapedLink.GetAttribute("title"));
        Assert.Equal(new[] { "class", "href", "title", "target", "rel" }, escapedLink.Attributes.Select(attribute => attribute.Name));
        var again = new HtmlBlockConverter().Convert(html);
        Assert.Equal(blocks.Count, again.Blocks.Count);
        for (var index = 0; index < blocks.Count; index++)
        {
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Content!.Body.Blocks[index].Attrs?.GetRawText() ?? "null"), JsonNode.Parse(again.Blocks[index].Attrs?.GetRawText() ?? "null")));
            for (var child = 0; child < blocks[index].Children.Count; child++)
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Content.Body.Blocks[index].Children[child].Attrs?.GetRawText() ?? "null"), JsonNode.Parse(again.Blocks[index].Children[child].Attrs?.GetRawText() ?? "null")), saved.Content.Body.Blocks[index].Children[child].Attrs?.GetRawText() + " -> " + again.Blocks[index].Children[child].Attrs?.GetRawText());
        }
        Assert.Equal("/go", again.Blocks[0].Children[0].GetString("url"));
        Assert.Equal("_blank", again.Blocks[0].Children[0].GetString("target"));
        Assert.Equal("链接<strong>文字</strong>", again.Blocks[0].Children[0].GetString("text"));
        Assert.Equal("left", again.Blocks[0].Children[0].GetString("textAlign"));
        Assert.Null(again.Blocks[0].Children[1].GetString("textAlign"));
        foreach (var localMetadata in new[] { true, false })
        {
            var slug = localMetadata ? "buttons-local" : "buttons-wordpress";
            if (!localMetadata)
                item.Elements(wpNamespace + "postmeta").Where(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Remove();
            SetVariant(item, wpNamespace, slug, localMetadata);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
            var report = await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(stream, new WxrImportOptions { AllowCustomCss = true }, Ct);
            Assert.Equal(1, report.Contents);
            var restored = await contents.FindAsync("post", slug, Ct);
            Assert.NotNull(restored);
            Assert.Equal(blocks.Count, restored.Body.Blocks.Count);
            for (var index = 0; index < blocks.Count; index++)
            {
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Content!.Body.Blocks[index].Attrs?.GetRawText() ?? "null"), JsonNode.Parse(restored.Body.Blocks[index].Attrs?.GetRawText() ?? "null")));
                for (var child = 0; child < blocks[index].Children.Count; child++)
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Content.Body.Blocks[index].Children[child].Attrs?.GetRawText() ?? "null"), JsonNode.Parse(restored.Body.Blocks[index].Children[child].Attrs?.GetRawText() ?? "null")));
            }
            Assert.Equal("left", restored.Body.Blocks[0].Children[0].GetString("textAlign"));
            if (localMetadata)
                Assert.Equal("button-url", restored.Body.Blocks[boundWidthIndex].Bindings!["url"].Arg("key"));
            foreach (var (key, field) in new[] { ("text", "native-text"), ("url", "native-url"), ("target", "native-target"), ("rel", "native-rel") })
                Assert.Equal(field, restored.Body.Blocks[elementIndex].Bindings![key].Arg("key"));
        }

        // 第二轮也只依赖公开注释和原生 HTML，不允许私有备份掩盖损失。
        using var secondBuffer = new MemoryStream();
        await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(secondBuffer, new WxrExportOptions(), Ct);
        var secondExport = XDocument.Parse(Encoding.UTF8.GetString(secondBuffer.ToArray()));
        secondExport.Descendants("item").Where(candidate => candidate.Element(wpNamespace + "post_name")?.Value != "buttons-wordpress").Remove();
        var secondItem = secondExport.Descendants("item").Single();
        secondItem.Elements(wpNamespace + "postmeta").Where(meta => meta.Element(wpNamespace + "meta_key")?.Value == "_netpress_blocks").Remove();
        secondItem.Element(wpNamespace + "post_name")!.Value = "buttons-public-twice";
        using var secondStream = new MemoryStream(Encoding.UTF8.GetBytes(secondExport.ToString()));
        Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(secondStream, new WxrImportOptions { AllowCustomCss = true }, Ct)).Contents);
        var twice = await contents.FindAsync("post", "buttons-public-twice", Ct);
        Assert.NotNull(twice);
        Assert.Equal(blocks.Count, twice.Body.Blocks.Count);
        for (var index = elementIndex; index < blocks.Count; index++)
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved.Content!.Body.Blocks[index].Attrs!.Value.GetRawText()), JsonNode.Parse(twice.Body.Blocks[index].Attrs!.Value.GetRawText())));
        Assert.Equal("native-url", twice.Body.Blocks[elementIndex].Bindings!["url"].Arg("key"));
        Assert.Equal("submit", twice.Body.Blocks[elementIndex + 6].GetString("type"));
        Assert.Null(twice.Body.Blocks[elementIndex + 7].GetString("type"));
        Assert.Null(twice.Body.Blocks[elementIndex + 8].GetString("type"));

        item.Element(wpNamespace + "post_id")!.Value = "9100003";
        item.Element(wpNamespace + "post_name")!.Value = "buttons-without-css";
        using var withoutCssStream = new MemoryStream(Encoding.UTF8.GetBytes(export.ToString()));
        await scope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(withoutCssStream, new WxrImportOptions(), Ct);
        var withoutCss = await contents.FindAsync("post", "buttons-without-css", Ct);
        Assert.NotNull(withoutCss);
        Assert.Null(withoutCss.Body.Blocks[0].Children[0].GetString("customCss"));
        Assert.Equal("outline", withoutCss.Body.Blocks[0].Children[0].GetString("style"));

        static void AssertGap(Block block, string? top, string? left)
        {
            var gap = JsonNode.Parse(block.Attrs!.Value.GetRawText())!["buttonGap"]!;
            Assert.Equal(top, gap["top"]?.GetValue<string>());
            Assert.Equal(left, gap["left"]?.GetValue<string>());
        }
    }

    [Fact]
    public void 导入表格只保留显式有效的单元格对齐()
    {
        const string html = """
            <!-- wp:table --><figure><table><thead><tr><th class="has-text-align-left">标题</th></tr></thead>
            <tbody><tr><td>原样</td><td style="text-align:center"><strong>中</strong></td><td align="RIGHT">右</td></tr>
            <tr><td align="other">缺省</td></tr></tbody></table></figure><!-- /wp:table -->
            """;
        var block = Assert.Single(new HtmlBlockConverter().Convert(html).Blocks);
        var rows = block.Attrs!.Value.GetProperty("rows");
        Assert.Equal("left", rows[0].GetProperty("alignments")[0].GetString());
        Assert.Null(rows[1].GetProperty("alignments")[0].GetString());
        Assert.Equal("center", rows[1].GetProperty("alignments")[1].GetString());
        Assert.Equal("<strong>中</strong>", rows[1].GetProperty("cells")[1].GetString());
        Assert.Equal("right", rows[1].GetProperty("alignments")[2].GetString());
        Assert.False(rows[2].TryGetProperty("alignments", out _));

        // rowspan=0 延伸到当前 tbody 的末尾，必须保留被完全覆盖的空行；表头不能跨入 tbody。
        var merged = new HtmlBlockConverter().Convert("""
            <table><thead><tr><th colspan="2" rowspan="9">表头</th></tr></thead>
            <tbody><tr><td rowspan="0" colspan="2"><b>正文</b></td></tr><tr></tr></tbody>
            <tbody><tr><td>左</td><td>右</td></tr></tbody></table>
            """).Blocks.Single().Attrs!.Value.GetProperty("rows");
        Assert.Equal(4, merged.GetArrayLength());
        Assert.Equal(2, merged[0].GetProperty("spans")[0].GetProperty("colspan").GetInt32());
        Assert.False(merged[0].GetProperty("spans")[0].TryGetProperty("rowspan", out _));
        var span = merged[1].GetProperty("spans")[0];
        Assert.Equal(2, span.GetProperty("rowspan").GetInt32());
        Assert.Equal(2, span.GetProperty("colspan").GetInt32());
        Assert.Empty(merged[2].GetProperty("cells").EnumerateArray());
        Assert.False(merged[3].TryGetProperty("spans", out _));
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var index = text.IndexOf(needle, StringComparison.Ordinal); index >= 0; index = text.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>一份 WordPress 6.x 导出的样子（删到最小）：两位作者、一个分类、一篇注释块文章（引用一个同步样板）、一篇经典文章带评论、一个附件、两个样板、一个菜单项。</summary>
    private const string WordPressSample = """
        <?xml version="1.0" encoding="UTF-8" ?>
        <rss version="2.0" xmlns:excerpt="http://wordpress.org/export/1.2/excerpt/" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:wfw="http://wellformedweb.org/CommentAPI/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:wp="http://wordpress.org/export/1.2/">
        <channel>
          <title>旧站</title>
          <link>https://old.example.com</link>
          <wp:wxr_version>1.2</wp:wxr_version>
          <wp:base_site_url>https://old.example.com</wp:base_site_url>
          <wp:author><wp:author_id>1</wp:author_id><wp:author_login><![CDATA[wpadmin]]></wp:author_login><wp:author_email><![CDATA[wp@example.com]]></wp:author_email><wp:author_display_name><![CDATA[站长]]></wp:author_display_name></wp:author>
          <wp:author><wp:author_id>2</wp:author_id><wp:author_login><![CDATA[guest]]></wp:author_login><wp:author_email><![CDATA[guest@example.com]]></wp:author_email><wp:author_display_name><![CDATA[客座]]></wp:author_display_name></wp:author>
          <wp:category><wp:term_id>3</wp:term_id><wp:category_nicename><![CDATA[wordpress]]></wp:category_nicename><wp:category_parent><![CDATA[]]></wp:category_parent><wp:cat_name><![CDATA[WordPress]]></wp:cat_name></wp:category>
          <wp:term><wp:term_id>4</wp:term_id><wp:term_taxonomy><![CDATA[post_format]]></wp:term_taxonomy><wp:term_slug><![CDATA[post-format-quote]]></wp:term_slug><wp:term_name><![CDATA[引语]]></wp:term_name></wp:term>
          <item>
            <title>区块文章</title>
            <dc:creator><![CDATA[wpadmin]]></dc:creator>
            <content:encoded><![CDATA[<!-- wp:heading {"level":3} -->
        <h3 class="wp-block-heading">标题三</h3>
        <!-- /wp:heading -->

        <!-- wp:paragraph -->
        <p>正文<em>强调</em>。</p>
        <!-- /wp:paragraph -->

        <!-- wp:list -->
        <ul><!-- wp:list-item -->
        <li>甲</li>
        <!-- /wp:list-item -->

        <!-- wp:list-item -->
        <li>乙</li>
        <!-- /wp:list-item --></ul>
        <!-- /wp:list -->

        <!-- wp:image {"id":9,"sizeSlug":"large"} -->
        <figure class="wp-block-image size-large"><img src="https://old.example.com/wp-content/uploads/2024/01/photo.jpg" alt="照片" class="wp-image-9"/><figcaption class="wp-element-caption">配图</figcaption></figure>
        <!-- /wp:image -->

        <!-- wp:acme/callout {"tone":"warning"} -->
        <div class="acme-callout" onclick="bad()"><strong>小心</strong>
        <!-- wp:paragraph --><p>第一条</p><!-- /wp:paragraph -->
        <em>补充</em>
        <!-- wp:paragraph --><p>第二条</p><!-- /wp:paragraph -->
        <span>结束</span></div>
        <!-- /wp:acme/callout -->

        <!-- wp:block {"ref":30} /-->]]></content:encoded>
            <excerpt:encoded><![CDATA[]]></excerpt:encoded>
            <wp:post_id>10</wp:post_id>
            <wp:post_date><![CDATA[2024-01-15 10:30:00]]></wp:post_date>
            <wp:post_date_gmt><![CDATA[2024-01-15 02:30:00]]></wp:post_date_gmt>
            <wp:comment_status><![CDATA[open]]></wp:comment_status>
            <wp:post_name><![CDATA[block-post]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_parent>0</wp:post_parent>
            <wp:menu_order>0</wp:menu_order>
            <wp:post_type><![CDATA[post]]></wp:post_type>
            <wp:is_sticky>0</wp:is_sticky>
            <category domain="category" nicename="wordpress"><![CDATA[WordPress]]></category>
            <category domain="post_format" nicename="post-format-quote"><![CDATA[引语]]></category>
            <category domain="post_format" nicename="post-format-quote"><![CDATA[引语]]></category>
          </item>
          <item>
            <title>经典文章</title>
            <dc:creator><![CDATA[guest]]></dc:creator>
            <content:encoded><![CDATA[第一段

        第二段
        换行

        https://www.youtube.com/watch?v=abc

        <blockquote>引文</blockquote>]]></content:encoded>
            <wp:post_id>11</wp:post_id>
            <wp:post_date_gmt><![CDATA[2024-01-16 00:00:00]]></wp:post_date_gmt>
            <wp:comment_status><![CDATA[closed]]></wp:comment_status>
            <wp:post_name><![CDATA[classic-post]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[post]]></wp:post_type>
            <category domain="post_format" nicename="post-format-quote"><![CDATA[引语]]></category>
            <wp:comment>
              <wp:comment_id>5</wp:comment_id>
              <wp:comment_author><![CDATA[老读者]]></wp:comment_author>
              <wp:comment_author_email><![CDATA[reader@example.com]]></wp:comment_author_email>
              <wp:comment_date><![CDATA[2024-01-16 09:00:00]]></wp:comment_date>
              <wp:comment_date_gmt><![CDATA[2024-01-16 01:00:00]]></wp:comment_date_gmt>
              <wp:comment_content><![CDATA[写得好]]></wp:comment_content>
              <wp:comment_approved><![CDATA[1]]></wp:comment_approved>
              <wp:comment_type><![CDATA[comment]]></wp:comment_type>
              <wp:comment_parent>0</wp:comment_parent>
              <wp:comment_user_id>0</wp:comment_user_id>
            </wp:comment>
          </item>
          <item>
            <title>photo</title>
            <dc:creator><![CDATA[wpadmin]]></dc:creator>
            <content:encoded><![CDATA[<p>附件描述 &amp; 原文</p>
        第二行 ]]]]><![CDATA[> 边界]]></content:encoded>
            <excerpt:encoded><![CDATA[附件图片说明]]></excerpt:encoded>
            <wp:post_id>9</wp:post_id>
            <wp:post_name><![CDATA[photo]]></wp:post_name>
            <wp:status><![CDATA[inherit]]></wp:status>
            <wp:post_parent>10</wp:post_parent>
            <wp:post_type><![CDATA[attachment]]></wp:post_type>
            <wp:attachment_url><![CDATA[https://old.example.com/wp-content/uploads/2024/01/photo.jpg]]></wp:attachment_url>
            <wp:postmeta><wp:meta_key><![CDATA[_wp_attachment_image_alt]]></wp:meta_key><wp:meta_value><![CDATA[照片替代文本]]></wp:meta_value></wp:postmeta>
          </item>
          <item>
            <title>联系卡片</title>
            <dc:creator><![CDATA[wpadmin]]></dc:creator>
            <content:encoded><![CDATA[<!-- wp:paragraph -->
        <p>电话 123</p>
        <!-- /wp:paragraph -->]]></content:encoded>
            <wp:post_id>30</wp:post_id>
            <wp:post_name><![CDATA[contact-card]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[wp_block]]></wp:post_type>
            <category domain="wp_pattern_category" nicename="contact"><![CDATA[联系]]></category>
          </item>
          <item>
            <title>提示</title>
            <dc:creator><![CDATA[wpadmin]]></dc:creator>
            <content:encoded><![CDATA[<!-- wp:paragraph -->
        <p>小提示</p>
        <!-- /wp:paragraph -->]]></content:encoded>
            <wp:post_id>31</wp:post_id>
            <wp:post_name><![CDATA[notice]]></wp:post_name>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[wp_block]]></wp:post_type>
            <wp:postmeta><wp:meta_key><![CDATA[wp_pattern_sync_status]]></wp:meta_key><wp:meta_value><![CDATA[unsynced]]></wp:meta_value></wp:postmeta>
          </item>
          <item>
            <title>首页</title>
            <wp:post_id>20</wp:post_id>
            <wp:status><![CDATA[publish]]></wp:status>
            <wp:post_type><![CDATA[nav_menu_item]]></wp:post_type>
          </item>
        </channel>
        </rss>
        """;

    /// <summary>查询公开出口只能渲染保存外壳；所有入口拒绝含查询的子树，其余交给真实渲染器。</summary>
    private sealed class QueryExportRendererGuard(IBlockRenderer inner) : IBlockRenderer
    {
        public IReadOnlyList<string> SupportedTypes => inner.SupportedTypes;

        public List<string> RenderedBlockTypes { get; } = [];

        public Html Render(BlockTree tree)
        {
            AssertNoQuery(tree);
            return inner.Render(tree);
        }

        public ValueTask<Html> RenderAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
        {
            AssertNoQuery(tree);
            return inner.RenderAsync(tree, options, cancellationToken);
        }

        public ValueTask<BlockRenderResult> RenderDocumentAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
        {
            AssertNoQuery(tree);
            return inner.RenderDocumentAsync(tree, options, cancellationToken);
        }

        public ValueTask<BlockRenderResult> RenderBlockAsync(Block block, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
        {
            AssertNoQuery(new BlockTree { Blocks = [block] });
            RenderedBlockTypes.Add(block.Type);
            return inner.RenderBlockAsync(block, options, cancellationToken);
        }

        private static void AssertNoQuery(BlockTree tree) =>
            Assert.DoesNotContain(tree.Flatten(), static block => block.Type == "core/query");
    }

    /// <summary>假下载器：不管什么地址都给同一张图，记下要过哪些地址。</summary>
    private sealed class FakeFetcher(byte[] bytes) : IAttachmentFetcher
    {
        public List<string> Requested { get; } = [];

        public Task<FetchedAttachment?> FetchAsync(Uri url, CancellationToken cancellationToken = default)
        {
            Requested.Add(url.ToString());
            return Task.FromResult<FetchedAttachment?>(new FetchedAttachment(new MemoryStream(bytes), url.Segments[^1], "image/png"));
        }
    }
}
