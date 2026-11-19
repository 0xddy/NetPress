using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Localization;
using NetPress.Modules.Posts;
using NetPress.Themes;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证原生计数、作者保存正文、草稿与查询隔离、访客分页及公开迁移。</summary>
public sealed class PostTimeToReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 阅读时长按原生正文计算且草稿查询分页与公开迁移保持隔离()
    {
        // 预期来自独立执行的原生 JS/PHP；保留两端数字、实体和空白规则的差异。
        using (var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wordpress-wordcount.json"), Ct)))
        {
            var types = fixture.RootElement.GetProperty("types").EnumerateArray().Select(static value => value.GetString()!).ToArray();
            var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
            Assert.Equal(22, cases.Length);
            var cells = 0;
            foreach (var sample in cases)
            {
                foreach (var preview in new[] { true, false })
                {
                    for (var index = 0; index < types.Length; index++)
                    {
                        var endpoint = preview ? "editor" : "visitor";
                        var expected = sample.GetProperty(endpoint)[index].GetInt32();
                        var actual = NativeWordCount.Count(sample.GetProperty("html").GetString()!, types[index], preview);
                        Assert.True(expected == actual, $"{sample.GetProperty("id").GetString()}/{types[index]}/{endpoint}: expected {expected}, actual {actual}");
                        cells++;
                    }
                }
            }
            Assert.Equal(132, cells);
        }

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var translator = services.GetRequiredService<IStringLocalizer>();
        var author = users.Admin.GetUserId()!.Value;
        var first = await SaveAsync("ReadingScene A", "reading-first", new BlockTree());
        var second = await SaveAsync("ReadingScene B", "reading-second", BlockTree.FromText("one two three four five six seven"));
        var words = Reading(new { displayMode = "words" });
        var single = Reading(new { displayAsRange = false });
        Assert.Equal(translator["PostTimeToRead.Range", "1", "2"].Value, await LabelAsync(Reading(), first));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, translator.TranslatePlural("PostTimeToRead.Minutes", "PostTimeToRead.Minutes", 1), "1"), await LabelAsync(single, first));
        Assert.Contains("0", await LabelAsync(words, first), StringComparison.Ordinal);
        Assert.Equal("", (await renderer.RenderBlockAsync(words, cancellationToken: Ct)).Html.Value);
        using (var emptyPreview = Parse((await renderer.RenderBlockAsync(words, new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
            Assert.Contains("0", emptyPreview.QuerySelector(".np-post-time-to-read")!.TextContent, StringComparison.Ordinal);

        var siteStore = site.Services.GetRequiredService<SiteStore>();
        var info = (await siteStore.LoadAsync(Ct))!;
        await siteStore.SaveAsync(info.Name, info.PrimaryUrl, "en-US", info.TimeZone, info.Description, Ct);
        site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
        var priorCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            first = (await contents.SaveAsync(first.ToDraft() with { Body = BlockTree.FromText("one two three four five") }, Ct)).Content!;
            Assert.Equal("5 words", await LabelAsync(words, first));
            Assert.Equal("3 minutes", await LabelAsync(Reading(new { displayAsRange = false, averageReadingSpeed = 2 }), first));
            Assert.Equal("1–2 minutes", await LabelAsync(Reading(new { averageReadingSpeed = 5 }), first));
            Assert.Equal("2 minutes", await LabelAsync(Reading(new { displayAsRange = false, averageReadingSpeed = 2.5 }), first));
            foreach (var invalid in new object[] { 0, -1, "fast" })
                Assert.Equal("1 minute", await LabelAsync(Reading(new { displayAsRange = false, averageReadingSpeed = invalid }), first));
            Assert.Equal("", await LabelAsync(Reading(new { displayMode = "unknown" }), first));
            Assert.Equal("1,234 words", await LabelAsync(words, first with { Body = BlockTree.FromText(string.Join(' ', Enumerable.Repeat("word", 1234))) }));

            // 原生保存标记只贡献作者文字；链接目标、alt、元数据与动态配置不计入正文。
            var samples = new (string Html, int Words)[]
            {
                ("<!-- wp:paragraph --><p><a href=\"https://ignored.example/many/words\">one two</a></p><!-- /wp:paragraph -->", 2),
                ("<!-- wp:list --><ul><!-- wp:list-item --><li>one two</li><!-- /wp:list-item --></ul><!-- /wp:list -->", 2),
                ("<!-- wp:quote --><blockquote><!-- wp:paragraph --><p>one two</p><!-- /wp:paragraph --><cite>three four</cite></blockquote><!-- /wp:quote -->", 4),
                ("<!-- wp:pullquote --><figure class=\"wp-block-pullquote\"><blockquote><p>one two</p><cite>three</cite></blockquote></figure><!-- /wp:pullquote -->", 3),
                ("<!-- wp:code --><pre class=\"wp-block-code\"><code>&lt;tag&gt; one &amp; two</code></pre><!-- /wp:code -->", 3),
                ("<!-- wp:preformatted --><pre class=\"wp-block-preformatted\">one two</pre><!-- /wp:preformatted -->", 2),
                ("<!-- wp:verse --><pre class=\"wp-block-verse\">one<br>two</pre><!-- /wp:verse -->", 2),
                ("<!-- wp:image --><figure class=\"wp-block-image\"><img src=\"https://ignored.example/picture.jpg\" alt=\"ignored alternate words\"><figcaption>one two</figcaption></figure><!-- /wp:image -->", 2),
                ("<!-- wp:video --><figure class=\"wp-block-video\"><video src=\"https://ignored.example/video.mp4\"></video><figcaption>one two</figcaption></figure><!-- /wp:video -->", 2),
                ("<!-- wp:gallery --><figure class=\"wp-block-gallery\"><!-- wp:image --><figure class=\"wp-block-image\"><img src=\"https://ignored.example/a.jpg\"><figcaption>one two</figcaption></figure><!-- /wp:image --><figcaption>three four</figcaption></figure><!-- /wp:gallery -->", 4),
                ("<!-- wp:table --><figure class=\"wp-block-table\"><table><tbody><tr><td>one</td><td>two three</td></tr></tbody></table><figcaption>four</figcaption></figure><!-- /wp:table -->", 4),
                ("<!-- wp:embed {\"url\":\"https://example.com/video\"} --><figure class=\"wp-block-embed\"><div class=\"wp-block-embed__wrapper\">https://example.com/video</div></figure><!-- /wp:embed -->", 1),
                ("<!-- wp:html --><p>one <strong>two</strong><!-- ignored words --></p><!-- /wp:html -->", 2),
            };
            foreach (var sample in samples)
            {
                var body = new HtmlBlockConverter().Convert(sample.Html);
                var expected = sample.Words == 1 ? "1 word" : $"{sample.Words} words";
                var visitorLabel = await LabelAsync(words, first with { Body = body });
                Assert.True(expected == visitorLabel, $"visitor: expected {expected}, actual {visitorLabel}; {sample.Html}; {body.ToJson()}");
                var editorLabel = await LabelAsync(words, first with { Body = body }, preview: true);
                Assert.True(expected == editorLabel, $"editor: expected {expected}, actual {editorLabel}; {sample.Html}; {body.ToJson()}");
            }
            // E-041 尚未提供嵌入说明导入；已有树字段的说明仍属于作者正文。
            var embedCaption = new BlockTree { Blocks = [new Block { Type = "core/embed", Attrs = JsonSerializer.SerializeToElement(new { url = "https://example.com/video", caption = "one two" }) }] };
            Assert.Equal("3 words", await LabelAsync(words, first with { Body = embedCaption }));
            var authored = new BlockTree
            {
                Blocks = [
                    Paragraph("one two", new { name = "ignored metadata words" }),
                    new Block { Type = "core/post-terms", Attrs = JsonSerializer.SerializeToElement(new { prefix = "ignored prefix words" }) },
                    new Block { Type = "core/post-author" }, new Block { Type = "core/post-author-biography" },
                    new Block { Type = "core/pattern-ref", Attrs = JsonSerializer.SerializeToElement(new { @ref = second.Id }) },
                    new Block { Type = "core/read-more", Attrs = JsonSerializer.SerializeToElement(new { content = "ignored link label" }) },
                    Query(Paragraph("three four"), new Block { Type = "core/read-more", Attrs = JsonSerializer.SerializeToElement(new { content = "ignored nested label" }) }, words), words, single,
                ],
            };
            Assert.Equal("4 words", await LabelAsync(words, first with { Body = authored }));

            // 同 ID 外层草稿与查询存储快照并存；两个查询各自保留文章归属。
            var group = new Block { Type = "core/group", Children = [words, single, Query(words), Query(words)] };
            var draftBody = BlockTree.FromText("draft has three");
            var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = group, context = new { contentId = first.Id, contentType = "post", draft = new { body = draftBody } } }, users.Admin, cancellationToken: Ct);
            Assert.Equal(200, preview.StatusCode);
            using (var document = Parse(ApiClient.Json(preview).GetProperty("html").GetString()!))
            {
                Assert.Equal("3 words", document.QuerySelector(".np-post-time-to-read")!.TextContent);
                var rows = document.QuerySelectorAll(".np-post-template > li .np-post-time-to-read");
                Assert.Equal(["5 words", "7 words", "5 words", "7 words"], rows.Select(static row => row.TextContent));
            }
            Assert.Equal(first.Body.ToJson(), (await contents.GetAsync(first.Id, Ct))!.Body.ToJson());

            // 真 HTTP 使用当前正文页和更多边界；预览仍读取完整作者正文。
            var paged = await SaveAsync("Paged reading", "reading-paged", new BlockTree { Blocks = [Paragraph("one two"), new Block { Type = "core/nextpage" }, Paragraph("three four five")] });
            var template = "<main>{% blocks '" + new BlockTree { Blocks = [words, new Block { Type = "core/post-content" }] }.ToJson() + "' %}</main>";
            Assert.False((await services.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/single-post.liquid", template, Ct)).Vetoed);
            await AssertHttpAsync("/reading-paged", "2 words");
            await AssertHttpAsync("/reading-paged?page=2", "3 words");
            Assert.Equal("5 words", await LabelAsync(words, paged, preview: true));
            var more = await SaveAsync("More reading", "reading-more", new BlockTree { Blocks = [Paragraph("hidden teaser"), new Block { Type = "core/more", Attrs = JsonSerializer.SerializeToElement(new { noTeaser = true }) }, Paragraph("one two three")] });
            await AssertHttpAsync("/reading-more", "3 words");
            Assert.Equal("5 words", await LabelAsync(words, more, preview: true));
            var withTeaser = new BlockTree { Blocks = [Paragraph("hidden teaser"), new Block { Type = "core/more", Attrs = JsonSerializer.SerializeToElement(new { noTeaser = false, customText = "continue reading" }) }, Paragraph("one two three")] };
            more = (await contents.SaveAsync(more.ToDraft() with { Body = withTeaser }, Ct)).Content!;
            await AssertHttpAsync("/reading-more", "5 words");
            var archiveQuery = new Block
            {
                Type = "core/query",
                Attrs = JsonSerializer.SerializeToElement(new { search = "More reading", perPage = 10, sticky = "ignore" }),
                Children = [new Block { Type = "core/post-template", Children = [words] }],
            };
            using (var archive = Parse((await renderer.RenderBlockAsync(archiveQuery, cancellationToken: Ct)).Html.Value))
                Assert.Equal("4 words", archive.QuerySelector(".np-post-time-to-read")!.TextContent);
            var locked = (await contents.SaveAsync(more.ToDraft() with { Slug = "reading-locked", Password = "secret" }, Ct)).Content!;
            var lockedPage = await site.SendAsync("/reading-locked", Ct);
            Assert.Equal(200, lockedPage.StatusCode);
            Assert.DoesNotContain("hidden teaser", lockedPage.Body, StringComparison.Ordinal);
            using (var document = Parse(lockedPage.Body))
            {
                var protectedCount = NativeWordCount.Count(services.GetRequiredService<IContentPasswordGate>().PasswordForm(locked).Value, "words", preview: false);
                Assert.Equal($"{protectedCount} words", document.QuerySelector(".np-post-time-to-read")!.TextContent);
                Assert.NotEqual(5, protectedCount);
            }
            Assert.Equal("5 words", await LabelAsync(words, locked, preview: true));

            // 公开 WXR 的自闭合动态块保存配置，去除私有树元数据后仍完整往返。
            var transferTree = new HtmlBlockConverter().Convert("""
                <!-- wp:post-time-to-read {"displayMode":"words","displayAsRange":false,"averageReadingSpeed":2.5,"textAlign":"right","className":"reading-custom","metadata":{"name":"阅读统计"},"style":{"spacing":{"padding":{"top":"12px"}}}} /-->
                <!-- wp:post-time-to-read {"displayMode":"unknown","displayAsRange":true,"averageReadingSpeed":190.25} /-->
                """);
            var transferPost = await SaveAsync("Transfer reading", "reading-transfer", transferTree);
            using var output = new MemoryStream();
            await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
            var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
            XNamespace wp = "http://wordpress.org/export/1.2/";
            XNamespace content = "http://purl.org/rss/1.0/modules/content/";
            var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == transferPost.Slug);
            exported.Descendants("item").Where(element => element != item).Remove();
            var markup = item.Element(content + "encoded")!.Value;
            Assert.Equal(2, markup.Split(" /-->", StringSplitOptions.None).Length - 1);
            Assert.DoesNotContain("<div", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("0 words", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("hidden teaser", markup, StringComparison.Ordinal);
            item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = "reading-public";
            using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
            Assert.Equal(1, report.Contents);
            Assert.Empty(report.Problems);
            var restored = (await contents.FindAsync("post", "reading-public", Ct))!;
            Assert.Equal(2, restored.Body.Blocks.Count);
            for (var index = 0; index < transferTree.Blocks.Count; index++)
            {
                foreach (var attribute in transferTree.Blocks[index].Attrs!.Value.EnumerateObject())
                    Assert.Equal(attribute.Value.GetRawText(), restored.Body.Blocks[index].Attrs!.Value.GetProperty(attribute.Name).GetRawText());
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
        }

        async Task<Content> SaveAsync(string title, string slug, BlockTree body)
        {
            var result = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, AuthorId = author, Body = body, Status = ContentStatus.Published }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!;
        }

        async Task<string> LabelAsync(Block block, Content owner, bool preview = false)
        {
            var result = await renderer.RenderBlockAsync(block, new BlockRenderOptions { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.Content] = owner, [BlockContextKeys.ContentId] = owner.Id, [BlockContextKeys.ContentType] = owner.Type } }, Ct);
            using var document = Parse(result.Html.Value);
            var element = document.QuerySelector(".np-post-time-to-read");
            Assert.NotNull(element);
            return element.TextContent;
        }

        async Task AssertHttpAsync(string path, string expected)
        {
            var response = await site.SendAsync(path, Ct);
            Assert.Equal(200, response.StatusCode);
            using var document = Parse(response.Body);
            Assert.Equal(expected, document.QuerySelector(".np-post-time-to-read")!.TextContent);
        }
    }

    private static Block Reading(object? attrs = null) => new() { Type = "core/post-time-to-read", Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs) };
    private static Block Paragraph(string text, object? metadata = null) => new() { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text, metadata }) };
    private static Block Query(params Block[] children) => new()
    {
        Type = "core/query",
        Attrs = JsonSerializer.SerializeToElement(new { search = "ReadingScene", perPage = 10, sticky = "ignore", orderBy = "title", order = "asc" }),
        Children = [new Block { Type = "core/post-template", Children = [.. children] }],
    };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}
