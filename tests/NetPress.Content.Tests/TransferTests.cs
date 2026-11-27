using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// WXR 导出与导入核心场景：站点 A 准备作者、分类、标签、媒体、文章、子页面与评论，导出 WXR 并通过 REST 下载；
/// 站点 B 导入并校验内容一字不差，再次导入全部跳过；最后导入一份 WordPress WXR 验证区块与经典内容转换。
/// </summary>
public sealed class TransferTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
            // 仅发表评论、未发文章的注册用户（editor）也应导出到 wp:author
            Assert.False((await comments.SaveAsync(new CommentDraft(post.Id) { UserId = sourceUsers.Editor.GetUserId(), Body = "编辑补充", Status = CommentStatus.Approved }, Ct)).Vetoed);
            Assert.False((await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "访客乙", AuthorEmail = "b@example.com", Body = "待审", Status = CommentStatus.Pending }, Ct)).Vetoed);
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
            Assert.Equal(4, count);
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
        Assert.Contains("<wp:author_login><![CDATA[editor]]></wp:author_login>", wxr, StringComparison.Ordinal);
        Assert.Equal(6, CountOf(wxr, "<wp:comment>"));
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
            Assert.Equal(["editor", "author"], inspection.Authors.Select(static a => a.Login));
            Assert.Equal((1, 2, 1, 6, 4), (inspection.Posts, inspection.Pages, inspection.Attachments, inspection.Comments, inspection.Terms));

            report = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(wxr)), new WxrImportOptions { FetchAttachments = true, FallbackAuthorId = targetUsers.Admin.GetUserId() }, Ct);
        }

        Assert.Empty(report.Problems);
        Assert.Equal((3, 1, 6, 3, 0, 0), (report.Contents, report.Media, report.Comments, report.Terms, report.Users, report.Skipped));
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
            Assert.Equal(4, comments.Total);
            var first = comments.Items.Single(static c => c.AuthorName == "访客甲");
            var reply = comments.Items.Single(static c => c.ParentId is not null);
            Assert.Equal((CommentStatus.Approved, "https://a.example.com", "203.0.113.9", first.Id), (first.Status, first.AuthorUrl, first.AuthorIp, reply.ParentId));
            Assert.Equal(replyAt, reply.CreatedAt);
            Assert.Equal(targetUsers.Author.GetUserId(), reply.UserId);
            Assert.Equal(targetUsers.Editor.GetUserId(), comments.Items.Single(static c => c.Body == "编辑补充").UserId);
            Assert.Equal(CommentStatus.Pending, comments.Items.Single(static c => c.AuthorName == "访客乙").Status);
        }

        var rendered = await target.SendAsync("/hello-world", Ct);
        Assert.Equal(StatusCodes.Status200OK, rendered.StatusCode);
        Assert.Contains("post-password-form", rendered.Body, StringComparison.Ordinal);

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
            Assert.Equal([mediaUrl], fetcher.Requested);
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
        Assert.Contains("href=\"/block-post\"", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/hello-world\"", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/about\"", archive.Body, StringComparison.Ordinal);

        // —— 步骤：外部特色图 WXR 往返 + WordPress FIFU 兼容（防 CustomFields 双存）与坏地址拦截 ——
        await using (var scope = target.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var exporter = scope.ServiceProvider.GetRequiredService<IWxrExporter>();
            var importer = scope.ServiceProvider.GetRequiredService<IWxrImporter>();

            var externalPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "外链特色图往返",
                Slug = "external-featured-roundtrip",
                Status = ContentStatus.Published,
                FeaturedImageUrl = "https://cdn.example.com/wxr-cover.webp",
                FeaturedImageAlt = "导出外链描述",
            }, Ct)).Content!;
            using var exportedStream = new MemoryStream();
            await exporter.ExportAsync(exportedStream, new WxrExportOptions { Content = "post" }, Ct);
            var exportedXml = Encoding.UTF8.GetString(exportedStream.ToArray());
            Assert.Contains("_netpress_featured_image_url", exportedXml, StringComparison.Ordinal);
            Assert.Contains("https://cdn.example.com/wxr-cover.webp", exportedXml, StringComparison.Ordinal);
            Assert.Contains("_netpress_featured_image_alt", exportedXml, StringComparison.Ordinal);
            Assert.Contains("导出外链描述", exportedXml, StringComparison.Ordinal);

            // 删除原帖后重新导回，验证 NetPress 自身外链特色图无损往返
            Assert.True(await contents.DeleteAsync(externalPost.Id, Ct));
            var reimported = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(exportedXml)), new WxrImportOptions(), Ct);
            Assert.True(reimported.Contents >= 1);
            var restoredExternal = await contents.FindAsync("post", "external-featured-roundtrip", Ct);
            Assert.NotNull(restoredExternal);
            Assert.Null(restoredExternal.FeaturedMediaId);
            Assert.Equal(("https://cdn.example.com/wxr-cover.webp", "导出外链描述"), (restoredExternal.FeaturedImageUrl, restoredExternal.FeaturedImageAlt));

            // WordPress FIFU 导入兼容：合法地址映射为外部特色图且不重复写入 CustomFields；坏地址报错跳过特色图且保留正文
            const string fifuWxr = """
                <?xml version="1.0" encoding="UTF-8"?>
                <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:wp="http://wordpress.org/export/1.2/">
                <channel>
                  <title>FIFU</title>
                  <wp:wxr_version>1.2</wp:wxr_version>
                  <item>
                    <title>FIFU 正常文章</title>
                    <wp:post_id>901</wp:post_id>
                    <wp:post_name>fifu-valid-post</wp:post_name>
                    <wp:status>publish</wp:status>
                    <wp:post_type>post</wp:post_type>
                    <content:encoded><![CDATA[<p>FIFU 正文</p>]]></content:encoded>
                    <wp:postmeta><wp:meta_key>fifu_image_url</wp:meta_key><wp:meta_value>https://img.example.com/fifu.jpg</wp:meta_value></wp:postmeta>
                    <wp:postmeta><wp:meta_key>fifu_image_alt</wp:meta_key><wp:meta_value>FIFU 替代文字</wp:meta_value></wp:postmeta>
                    <wp:postmeta><wp:meta_key>custom_note</wp:meta_key><wp:meta_value>保留字段</wp:meta_value></wp:postmeta>
                  </item>
                  <item>
                    <title>FIFU 坏链接文章</title>
                    <wp:post_id>902</wp:post_id>
                    <wp:post_name>fifu-bad-post</wp:post_name>
                    <wp:status>publish</wp:status>
                    <wp:post_type>post</wp:post_type>
                    <content:encoded><![CDATA[<p>正文应保留</p>]]></content:encoded>
                    <wp:postmeta><wp:meta_key>fifu_image_url</wp:meta_key><wp:meta_value>javascript:alert(1)</wp:meta_value></wp:postmeta>
                    <wp:postmeta><wp:meta_key>fifu_image_alt</wp:meta_key><wp:meta_value>应跳过</wp:meta_value></wp:postmeta>
                  </item>
                </channel>
                </rss>
                """;
            var fifuResult = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(fifuWxr)), new WxrImportOptions(), Ct);
            Assert.Equal(2, fifuResult.Contents);
            Assert.Contains(fifuResult.Problems, static p => p.Contains("FIFU 坏链接文章", StringComparison.Ordinal));
            var fifuValid = await contents.FindAsync("post", "fifu-valid-post", Ct);
            Assert.NotNull(fifuValid);
            Assert.Equal(("https://img.example.com/fifu.jpg", "FIFU 替代文字"), (fifuValid.FeaturedImageUrl, fifuValid.FeaturedImageAlt));
            Assert.False(fifuValid.CustomFields.ContainsKey("fifu_image_url"));
            Assert.False(fifuValid.CustomFields.ContainsKey("fifu_image_alt"));
            Assert.Equal(["保留字段"], fifuValid.CustomFields["custom_note"]);
            var fifuBad = await contents.FindAsync("post", "fifu-bad-post", Ct);
            Assert.NotNull(fifuBad);
            Assert.Null(fifuBad.FeaturedImageUrl);
            Assert.False(fifuBad.CustomFields.ContainsKey("fifu_image_url"));
            Assert.Equal("正文应保留", fifuBad.Body.Blocks[0].GetString("text"));
        }

        // —— 步骤：深层编码分类树（>8层 + 百分号中文父别名）、重复 wp:post_id 评论隔离、以及中断重试补全评论 ——
        const string edgeWxr = """
            <?xml version="1.0" encoding="UTF-8" ?>
            <rss version="2.0" xmlns:excerpt="http://wordpress.org/export/1.2/excerpt/" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:wp="http://wordpress.org/export/1.2/">
            <channel>
              <title>边界测试</title>
              <link>https://edge.example.com</link>
              <wp:wxr_version>1.2</wp:wxr_version>
              <wp:base_site_url>https://edge.example.com</wp:base_site_url>
              <wp:category><wp:term_id>110</wp:term_id><wp:category_nicename><![CDATA[deep-10]]></wp:category_nicename><wp:category_parent><![CDATA[deep-9]]></wp:category_parent><wp:cat_name><![CDATA[层10]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>109</wp:term_id><wp:category_nicename><![CDATA[deep-9]]></wp:category_nicename><wp:category_parent><![CDATA[deep-8]]></wp:category_parent><wp:cat_name><![CDATA[层9]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>108</wp:term_id><wp:category_nicename><![CDATA[deep-8]]></wp:category_nicename><wp:category_parent><![CDATA[deep-7]]></wp:category_parent><wp:cat_name><![CDATA[层8]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>107</wp:term_id><wp:category_nicename><![CDATA[deep-7]]></wp:category_nicename><wp:category_parent><![CDATA[deep-6]]></wp:category_parent><wp:cat_name><![CDATA[层7]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>106</wp:term_id><wp:category_nicename><![CDATA[deep-6]]></wp:category_nicename><wp:category_parent><![CDATA[deep-5]]></wp:category_parent><wp:cat_name><![CDATA[层6]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>105</wp:term_id><wp:category_nicename><![CDATA[deep-5]]></wp:category_nicename><wp:category_parent><![CDATA[deep-4]]></wp:category_parent><wp:cat_name><![CDATA[层5]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>104</wp:term_id><wp:category_nicename><![CDATA[deep-4]]></wp:category_nicename><wp:category_parent><![CDATA[deep-3]]></wp:category_parent><wp:cat_name><![CDATA[层4]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>103</wp:term_id><wp:category_nicename><![CDATA[deep-3]]></wp:category_nicename><wp:category_parent><![CDATA[deep-2]]></wp:category_parent><wp:cat_name><![CDATA[层3]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>102</wp:term_id><wp:category_nicename><![CDATA[deep-2]]></wp:category_nicename><wp:category_parent><![CDATA[%e4%b8%ad%e6%96%87%e6%a0%b9]]></wp:category_parent><wp:cat_name><![CDATA[层2]]></wp:cat_name></wp:category>
              <wp:category><wp:term_id>101</wp:term_id><wp:category_nicename><![CDATA[%e4%b8%ad%e6%96%87%e6%a0%b9]]></wp:category_nicename><wp:category_parent><![CDATA[]]></wp:category_parent><wp:cat_name><![CDATA[中文根]]></wp:cat_name></wp:category>
              <item>
                <title>同号甲</title>
                <content:encoded><![CDATA[<p>甲正文</p>]]></content:encoded>
                <wp:post_id>500</wp:post_id>
                <wp:post_date_gmt><![CDATA[2024-02-01 00:00:00]]></wp:post_date_gmt>
                <wp:post_name><![CDATA[dup-alpha]]></wp:post_name>
                <wp:status><![CDATA[publish]]></wp:status>
                <wp:post_type><![CDATA[post]]></wp:post_type>
                <wp:comment>
                  <wp:comment_id>5001</wp:comment_id>
                  <wp:comment_author><![CDATA[甲读者]]></wp:comment_author>
                  <wp:comment_date_gmt><![CDATA[2024-02-01 01:00:00]]></wp:comment_date_gmt>
                  <wp:comment_content><![CDATA[只属于甲]]></wp:comment_content>
                  <wp:comment_approved><![CDATA[1]]></wp:comment_approved>
                  <wp:comment_type><![CDATA[comment]]></wp:comment_type>
                  <wp:comment_parent>0</wp:comment_parent>
                </wp:comment>
              </item>
              <item>
                <title>同号乙</title>
                <content:encoded><![CDATA[<p>乙正文</p>]]></content:encoded>
                <wp:post_id>500</wp:post_id>
                <wp:post_date_gmt><![CDATA[2024-02-02 00:00:00]]></wp:post_date_gmt>
                <wp:post_name><![CDATA[dup-beta]]></wp:post_name>
                <wp:status><![CDATA[publish]]></wp:status>
                <wp:post_type><![CDATA[post]]></wp:post_type>
                <wp:comment>
                  <wp:comment_id>5002</wp:comment_id>
                  <wp:comment_author><![CDATA[乙读者]]></wp:comment_author>
                  <wp:comment_date_gmt><![CDATA[2024-02-02 01:00:00]]></wp:comment_date_gmt>
                  <wp:comment_content><![CDATA[只属于乙]]></wp:comment_content>
                  <wp:comment_approved><![CDATA[1]]></wp:comment_approved>
                  <wp:comment_type><![CDATA[comment]]></wp:comment_type>
                  <wp:comment_parent>0</wp:comment_parent>
                </wp:comment>
              </item>
            </channel>
            </rss>
            """;

        const string resumeWxr = """
            <?xml version="1.0" encoding="UTF-8" ?>
            <rss version="2.0" xmlns:excerpt="http://wordpress.org/export/1.2/excerpt/" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:wp="http://wordpress.org/export/1.2/">
            <channel>
              <title>续传测试</title>
              <link>https://resume.example.com</link>
              <wp:wxr_version>1.2</wp:wxr_version>
              <wp:base_site_url>https://resume.example.com</wp:base_site_url>
              <item>
                <title>中断文章</title>
                <content:encoded><![CDATA[<p>正文</p>]]></content:encoded>
                <wp:post_id>700</wp:post_id>
                <wp:post_date_gmt><![CDATA[2024-03-01 00:00:00]]></wp:post_date_gmt>
                <wp:post_name><![CDATA[interrupted-post]]></wp:post_name>
                <wp:status><![CDATA[publish]]></wp:status>
                <wp:post_type><![CDATA[post]]></wp:post_type>
                <wp:comment>
                  <wp:comment_id>7001</wp:comment_id>
                  <wp:comment_author><![CDATA[续传读者]]></wp:comment_author>
                  <wp:comment_date_gmt><![CDATA[2024-03-01 02:00:00]]></wp:comment_date_gmt>
                  <wp:comment_content><![CDATA[中断后补录的评论]]></wp:comment_content>
                  <wp:comment_approved><![CDATA[1]]></wp:comment_approved>
                  <wp:comment_type><![CDATA[comment]]></wp:comment_type>
                  <wp:comment_parent>0</wp:comment_parent>
                </wp:comment>
              </item>
            </channel>
            </rss>
            """;

        await using (var scope = target.CreateScope())
        {
            var importer = scope.ServiceProvider.GetRequiredService<IWxrImporter>();
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();

            var edgeReport = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(edgeWxr)), new WxrImportOptions(), Ct);
            Assert.Equal(2, edgeReport.Contents);
            Assert.Equal(2, edgeReport.Comments);
            var leaf = await terms.FindAsync("category", "deep-10", Ct);
            Assert.NotNull(leaf);
            var depth = 1;
            var cursor = leaf;
            while (cursor.ParentId is { } pid)
            {
                cursor = (await terms.GetAsync(pid, Ct))!;
                depth++;
            }
            Assert.Equal(10, depth);
            Assert.Equal("中文根", cursor.Slug);

            var dupAlpha = (await contents.FindAsync("post", "dup-alpha", Ct))!;
            var dupBeta = (await contents.FindAsync("post", "dup-beta", Ct))!;
            Assert.Equal(["只属于甲"], (await comments.QueryAsync(new CommentQuery { ContentId = dupAlpha.Id }, Ct)).Items.Select(static c => c.Body));
            Assert.Equal(["只属于乙"], (await comments.QueryAsync(new CommentQuery { ContentId = dupBeta.Id }, Ct)).Items.Select(static c => c.Body));

            // 模拟正文已提交但后处理中断（文档表残留待补标记）：重试跳过已建正文但补全评论，再次重试不产生重复评论
            var resumeKey = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("NetPress.WXR/1\nhttps://resume.example.com\npost\n700")));
            var preCreated = (await contents.SaveAsync(new ContentDraft("post")
            {
                ImportKey = resumeKey,
                Title = "中断文章",
                Slug = "interrupted-post",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("正文"),
                PublishedAt = new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero),
            }, Ct)).Content!;
            var pendingDocs = scope.ServiceProvider.GetRequiredService<NetPress.Documents.IDocumentStoreFactory>()
                .Create("netpress.transfer", NetPress.Transfer.Wxr.WxrPendingJsonContext.Default.WxrPendingMarker, new NetPress.Documents.DocumentIndexes<NetPress.Transfer.Wxr.WxrPendingMarker>());
            await pendingDocs.SaveAsync("wxr-pending", resumeKey, new NetPress.Transfer.Wxr.WxrPendingMarker { PendingComments = true }, Ct);

            var resumed = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(resumeWxr)), new WxrImportOptions(), Ct);
            Assert.Equal((0, 1, 1), (resumed.Contents, resumed.Comments, resumed.Skipped));
            Assert.Equal(["中断后补录的评论"], (await comments.QueryAsync(new CommentQuery { ContentId = preCreated.Id }, Ct)).Items.Select(static c => c.Body));
            Assert.Null(await pendingDocs.GetAsync("wxr-pending", resumeKey, Ct));

            var third = await importer.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(resumeWxr)), new WxrImportOptions(), Ct);
            Assert.Equal((0, 0, 1), (third.Contents, third.Comments, third.Skipped));
            Assert.Single((await comments.QueryAsync(new CommentQuery { ContentId = preCreated.Id }, Ct)).Items);

            // 流式两遍导入校验：不可定位流可正常检查与导入；尾部截断损坏 XML 必须在任何写库前抛出 WxrFormatException。
            var nonSeekableInspect = await importer.InspectAsync(new NonSeekableStream(Encoding.UTF8.GetBytes(resumeWxr)), Ct);
            Assert.Equal((1, 1), (nonSeekableInspect.Posts, nonSeekableInspect.Comments));
            var nonSeekableImport = await importer.ImportAsync(new NonSeekableStream(Encoding.UTF8.GetBytes(resumeWxr)), new WxrImportOptions(), Ct);
            Assert.Equal((0, 0, 1), (nonSeekableImport.Contents, nonSeekableImport.Comments, nonSeekableImport.Skipped));

            const string tailCorruptWxr = """
                <?xml version="1.0" encoding="UTF-8" ?>
                <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:wp="http://wordpress.org/export/1.2/">
                <channel>
                  <title>尾部损坏</title>
                  <link>https://corrupt.example.com</link>
                  <wp:wxr_version>1.2</wp:wxr_version>
                  <wp:base_site_url>https://corrupt.example.com</wp:base_site_url>
                  <wp:author><wp:author_id>901</wp:author_id><wp:author_login><![CDATA[ghost-author]]></wp:author_login></wp:author>
                  <wp:category><wp:term_id>902</wp:term_id><wp:category_nicename><![CDATA[ghost-cat]]></wp:category_nicename><wp:cat_name><![CDATA[幽灵分类]]></wp:cat_name></wp:category>
                  <item>
                    <title>不应写入的文章</title>
                    <dc:creator><![CDATA[ghost-author]]></dc:creator>
                    <content:encoded><![CDATA[<p>前半合法</p>]]></content:encoded>
                    <wp:post_id>903</wp:post_id>
                    <wp:post_name><![CDATA[ghost-post]]></wp:post_name>
                    <wp:status><![CDATA[publish]]></wp:status>
                    <wp:post_type><![CDATA[post]]></wp:post_type>
                  </item>
                  <item><title>截断在尾部
                """;
            await Assert.ThrowsAsync<WxrFormatException>(() => importer.ImportAsync(new NonSeekableStream(Encoding.UTF8.GetBytes(tailCorruptWxr)), new WxrImportOptions(), Ct));
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync("ghost-author", Ct));
            Assert.Null(await terms.FindAsync("category", "ghost-cat", Ct));
            Assert.Null(await contents.FindAsync("post", "ghost-post", Ct));

            // 导出按年月下推过滤：只命中 2024-03 的中断文章，排除 2025-10 的 hello-world。
            using var marchOnly = new MemoryStream();
            var marchCount = await scope.ServiceProvider.GetRequiredService<IWxrExporter>().ExportAsync(marchOnly, new WxrExportOptions
            {
                Content = "post",
                From = new DateOnly(2024, 3, 1),
                To = new DateOnly(2024, 3, 1),
            }, Ct);
            Assert.Equal(1, marchCount);
            var marchXml = Encoding.UTF8.GetString(marchOnly.ToArray());
            Assert.Contains("interrupted-post", marchXml, StringComparison.Ordinal);
            Assert.DoesNotContain("hello-world", marchXml, StringComparison.Ordinal);
        }
    }

    private sealed class NonSeekableStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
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
