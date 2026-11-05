using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>一个真实站点贯通独立评论表单、已有提交入口、编辑预览和公开迁移。</summary>
public sealed class PostCommentsFormTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 独立评论表单遵守讨论与回复范围且真实防伪提交预览和迁移一致()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(PostCommentsFormScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var comments = services.GetRequiredService<ICommentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var settings = services.GetRequiredService<ISiteOptions>();
        var author = users.Admin.GetUserId()!.Value;
        var tree = new HtmlBlockConverter().Convert("""
            <!-- wp:post-comments-form {"anchor":"scene-respond","textAlign":"right","className":"is-style-custom form-extra","textColor":"primary","backgroundColor":"secondary","metadata":{"name":"文章回复"},"style":{"spacing":{"padding":{"top":"12px"}},"typography":{"fontSize":"19px"},"border":{"radius":"8px"}}} /-->
            """);
        Assert.Equal("core/post-comments-form", Assert.Single(tree.Blocks).Type);
        var first = await SaveAsync("FormScene A", "form-first", tree);
        var second = await SaveAsync("FormScene B", "form-second", new BlockTree());
        var firstRoot = await CommentAsync(first.Id, "第一页", CommentStatus.Approved);
        var secondRoot = await CommentAsync(first.Id, "第二页 <img src=x onerror=bad()>", CommentStatus.Approved);
        var foreign = await CommentAsync(second.Id, "别篇", CommentStatus.Approved);
        var pending = await CommentAsync(first.Id, "待审", CommentStatus.Pending);
        await DiscussionAsync(new DiscussionSettings { ApproveKnown = false, ModerateAll = true, ThreadDepth = 2, Paginate = true, CommentsPerPage = 1 });

        // 只从新块内读取字段，主题原有评论区不能替它提供通过证据。
        var response = await site.SendAsync("/form-first?cpage=2", Ct);
        Assert.Equal(200, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        using var page = Parse(response.Body);
        Assert.True(page.QuerySelector(".np-post-comments-form") is not null, response.Body);
        var wrapper = Assert.Single(page.QuerySelectorAll(".np-post-comments-form"));
        Assert.Equal("scene-respond", wrapper.Id);
        Assert.NotNull(wrapper.QuerySelector("#respond"));
        Assert.Contains("has-text-align-right", wrapper.ClassList);
        Assert.Contains("form-extra", wrapper.ClassList);
        Assert.Contains("has-primary-color", wrapper.ClassList);
        Assert.Contains("padding-top:12px", wrapper.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("font-size:19px", wrapper.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal("发表回复", wrapper.QuerySelector("h3")!.TextContent.Trim());
        var form = wrapper.QuerySelector("form")!;
        Assert.Equal("post", form.GetAttribute("method"), ignoreCase: true);
        Assert.Equal("/api/v1/comments/form", form.GetAttribute("action"));
        Assert.True(form.QuerySelector("[name=authorName]")!.HasAttribute("required"));
        Assert.True(form.QuerySelector("[name=authorEmail]")!.HasAttribute("required"));
        Assert.Equal("45", form.QuerySelector("textarea")!.GetAttribute("cols"));
        Assert.Equal("8", form.QuerySelector("textarea")!.GetAttribute("rows"));
        var fields = form.QuerySelectorAll("input[type=hidden]").ToDictionary(static input => input.GetAttribute("name")!, static input => input.GetAttribute("value")!);
        Assert.Equal(first.Id.ToString(CultureInfo.InvariantCulture), fields["contentId"]);
        Assert.Equal("/form-first?cpage=2", fields["returnUrl"]);
        Assert.False(string.IsNullOrEmpty(fields["__RequestVerificationToken"]));
        var cookie = ApiClient.Cookie(response, "np_csrf");
        fields["authorName"] = "真实访客";
        fields["authorEmail"] = "form@example.com";
        fields["body"] = "来自新块的真实提交";
        var missingToken = new Dictionary<string, string>(fields);
        missingToken.Remove("__RequestVerificationToken");
        Assert.Equal(403, (await ApiClient.FormAsync(site, form.GetAttribute("action")!, missingToken, ApiClient.Headers(("Cookie", cookie)), Ct)).StatusCode);
        var submitted = await ApiClient.FormAsync(site, form.GetAttribute("action")!, fields, ApiClient.Headers(("Cookie", cookie)), Ct);
        Assert.Equal(302, submitted.StatusCode);
        var location = submitted.Headers.Location.ToString();
        Assert.StartsWith("/form-first?cpage=2&unapproved=", location, StringComparison.Ordinal);
        Assert.EndsWith("#comments", location, StringComparison.Ordinal);
        var submittedId = long.Parse(location.Split("unapproved=", StringSplitOptions.None)[1].Split('#')[0], CultureInfo.InvariantCulture);
        var stored = (await comments.GetAsync(submittedId, Ct))!;
        Assert.Equal(first.Id, stored.ContentId);
        Assert.Equal("真实访客", stored.AuthorName);
        Assert.Equal(fields["body"], stored.Body);
        Assert.Equal(CommentStatus.Pending, stored.Status);
        using (var moderation = Parse((await site.SendAsync(location.Split('#')[0], Ct)).Body))
            Assert.NotNull(moderation.QuerySelector(".np-post-comments-form .comment-awaiting-moderation"));
        await DiscussionAsync(new DiscussionSettings { ApproveKnown = false, ThreadDepth = 2, Paginate = true, CommentsPerPage = 1 });
        fields["body"] = "直接通过的真实提交";
        var approved = await ApiClient.FormAsync(site, form.GetAttribute("action")!, fields, ApiClient.Headers(("Cookie", cookie)), Ct);
        Assert.Equal(302, approved.StatusCode);
        Assert.StartsWith("/form-first?cpage=2#comment-", approved.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("unapproved", approved.Headers.Location.ToString(), StringComparison.Ordinal);
        var approvedId = long.Parse(approved.Headers.Location.ToString().Split("#comment-", StringSplitOptions.None)[1], CultureInfo.InvariantCulture);
        Assert.Equal(CommentStatus.Approved, (await comments.GetAsync(approvedId, Ct))!.Status);

        // 只接受当前文章当前评论页上允许回复的目标，深度和审核状态由原视图契约决定。
        using (var reply = await FormPageAsync($"/form-first?cpage=2&replytocom={secondRoot.Id}"))
        {
            Assert.Equal(secondRoot.Id.ToString(CultureInfo.InvariantCulture), reply.QuerySelector(".np-post-comments-form [name=parentId]")!.GetAttribute("value"));
            Assert.Equal("/form-first?cpage=2#comments", reply.QuerySelector(".np-post-comments-form .cancel-reply")!.GetAttribute("href"));
            Assert.Null(reply.QuerySelector(".np-post-comments-form img, .np-post-comments-form [onerror]"));
            Assert.Contains("<img src=x onerror=bad()>", reply.QuerySelector(".np-post-comments-form h3")!.TextContent, StringComparison.Ordinal);
        }
        foreach (var invalid in new[] { firstRoot.Id, foreign.Id, pending.Id, long.MaxValue })
        {
            using var reply = await FormPageAsync($"/form-first?cpage=2&replytocom={invalid}");
            Assert.Null(reply.QuerySelector(".np-post-comments-form [name=parentId]"));
        }
        await DiscussionAsync(new DiscussionSettings { ThreadDepth = 1 });
        using (var flat = await FormPageAsync($"/form-first?replytocom={firstRoot.Id}"))
            Assert.Null(flat.QuerySelector(".np-post-comments-form [name=parentId]"));
        await DiscussionAsync(new DiscussionSettings { RequireNameEmail = false });
        using (var optional = await FormPageAsync("/form-first"))
        {
            Assert.False(optional.QuerySelector(".np-post-comments-form [name=authorName]")!.HasAttribute("required"));
            Assert.False(optional.QuerySelector(".np-post-comments-form [name=authorEmail]")!.HasAttribute("required"));
        }
        await DiscussionAsync(new DiscussionSettings { RequireLogin = true });
        using (var login = await FormPageAsync("/form-first?cpage=2"))
        {
            Assert.Null(login.QuerySelector(".np-post-comments-form form"));
            Assert.Equal("/account/login?returnUrl=%2Fform-first%3Fcpage%3D2", login.QuerySelector(".np-post-comments-form .must-log-in a")!.GetAttribute("href"));
        }
        using (var loggedIn = Parse((await ApiClient.GetAsync(site, "/form-first", users.Author, cancellationToken: Ct)).Body))
        {
            Assert.NotNull(loggedIn.QuerySelector(".np-post-comments-form [name=__RequestVerificationToken]"));
            Assert.Null(loggedIn.QuerySelector(".np-post-comments-form [name=authorName], .np-post-comments-form [name=authorEmail], .np-post-comments-form [name=authorUrl]"));
        }
        await DiscussionAsync(new DiscussionSettings());

        // Query 中每篇文章自己的表单字段和返回路径必须保持独立，外层回复参数不能串入。
        var query = new BlockTree { Blocks = [new Block { Type = "core/query", Attrs = JsonSerializer.SerializeToElement(new { search = "FormScene", perPage = 10, sticky = "ignore", orderBy = "title", order = "asc" }), Children = [new Block { Type = "core/post-template", Children = [new Block { Type = "core/post-comments-form" }] }] }] };
        await SaveAsync("查询宿主", "form-query", query);
        using (var loop = Parse((await site.SendAsync($"/form-query?cpage=2&replytocom={firstRoot.Id}", Ct)).Body))
        {
            var forms = loop.QuerySelectorAll(".np-post-template .np-post-comments-form form");
            Assert.Equal(2, forms.Length);
            Assert.Equal([first.Id.ToString(CultureInfo.InvariantCulture), second.Id.ToString(CultureInfo.InvariantCulture)], forms.Select(static item => item.QuerySelector("[name=contentId]")!.GetAttribute("value")));
            Assert.Equal(["/form-first", "/form-second"], forms.Select(static item => item.QuerySelector("[name=returnUrl]")!.GetAttribute("value")));
            Assert.All(forms, static item => Assert.Null(item.QuerySelector("[name=parentId]")));
        }

        // 外层为关闭评论的文章时，查询预览仍须分别标出每个内层文章的真实状态。
        Assert.False((await contents.SaveAsync(first.ToDraft() with { CommentsOpen = false }, Ct)).Vetoed);
        var queryPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = query.Blocks[0], context = new { contentId = first.Id, contentType = "post" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, queryPreview.StatusCode);
        using (var loopPreview = Parse(ApiClient.Json(queryPreview).GetProperty("html").GetString()!))
        {
            var owners = loopPreview.QuerySelectorAll(".np-post-template .np-post-comments-form");
            Assert.Equal(2, owners.Length);
            Assert.Equal([first.Id.ToString(CultureInfo.InvariantCulture), second.Id.ToString(CultureInfo.InvariantCulture)], owners.Select(static item => item.GetAttribute("data-np-comment-owner")));
            Assert.Equal(["closed", "open"], owners.Select(static item => item.GetAttribute("data-np-comments-open")));
            Assert.All(owners, static item =>
            {
                Assert.Equal("post", item.GetAttribute("data-np-comment-type"));
                Assert.Equal("true", item.GetAttribute("data-np-comments-supported"));
            });
        }
        Assert.False((await contents.SaveAsync((await contents.GetAsync(first.Id, Ct))!.ToDraft() with { CommentsOpen = true }, Ct)).Vetoed);
        var unsupportedPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = tree.Blocks[0], context = new { contentType = "form-commentless", draft = new { title = "不支持评论" } } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, unsupportedPreview.StatusCode);
        using (var unsupported = Parse(ApiClient.Json(unsupportedPreview).GetProperty("html").GetString()!))
        {
            var owner = Assert.Single(unsupported.QuerySelectorAll(".np-post-comments-form"));
            Assert.Equal("0", owner.GetAttribute("data-np-comment-owner"));
            Assert.Equal("form-commentless", owner.GetAttribute("data-np-comment-type"));
            Assert.Equal("false", owner.GetAttribute("data-np-comments-supported"));
        }

        Assert.Equal("", (await renderer.RenderBlockAsync(tree.Blocks[0], Options(first), Ct)).Html.Value);
        await AssertPreviewAsync(new { contentType = "post", draft = new { title = "新文章" } });
        await AssertPreviewAsync(new { contentId = first.Id, contentType = "post", draft = new { title = "未保存", commentsOpen = false } });
        foreach (var password in new[] { "", "secret" })
        {
            var changed = (await contents.GetAsync(first.Id, Ct))!.ToDraft() with { CommentsOpen = password.Length > 0, Password = password };
            Assert.False((await contents.SaveAsync(changed, Ct)).Vetoed);
            using var closed = await FormPageAsync("/form-first");
            Assert.Null(closed.QuerySelector(".np-post-comments-form"));
        }
        Assert.False((await contents.SaveAsync((await contents.GetAsync(first.Id, Ct))!.ToDraft() with { CommentsOpen = true, Password = "" }, Ct)).Vetoed);
        await DiscussionAsync(new DiscussionSettings { AutoCloseDays = 1 });
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(1));
        using (var boundary = await FormPageAsync("/form-first"))
            Assert.NotNull(boundary.QuerySelector(".np-post-comments-form"));
        factory.Fixture.Clock.Advance(TimeSpan.FromTicks(1));
        using (var expired = await FormPageAsync("/form-first"))
            Assert.Null(expired.QuerySelector(".np-post-comments-form"));

        // 只保留公开 WXR：移除私有树元数据后，原始作者属性仍能从自闭合标记恢复。
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var exported = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var item = exported.Descendants("item").Single(element => element.Element(wp + "post_name")?.Value == first.Slug);
        exported.Descendants("item").Where(element => element != item).Remove();
        var markup = item.Element(content + "encoded")!.Value;
        Assert.StartsWith("<!-- wp:post-comments-form ", markup, StringComparison.Ordinal);
        Assert.EndsWith("/-->", markup.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain("<form", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("__RequestVerificationToken", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("contentId", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "form-public";
        using var incoming = new MemoryStream(Encoding.UTF8.GetBytes(exported.ToString()));
        var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(incoming, new WxrImportOptions { FallbackAuthorId = author }, Ct);
        Assert.Equal(1, report.Contents);
        Assert.Empty(report.Problems);
        var restored = (await contents.FindAsync("post", "form-public", Ct))!;
        var restoredBlock = Assert.Single(restored.Body.Blocks);
        Assert.Equal("core/post-comments-form", restoredBlock.Type);
        foreach (var attr in tree.Blocks[0].Attrs!.Value.EnumerateObject())
            Assert.True(JsonElement.DeepEquals(attr.Value, restoredBlock.Attrs!.Value.GetProperty(attr.Name)), attr.Name);
        Assert.True(JsonElement.DeepEquals(tree.Blocks[0].Attrs!.Value, (await contents.GetAsync(first.Id, Ct))!.Body.Blocks[0].Attrs!.Value));

        async Task<Content> SaveAsync(string title, string slug, BlockTree body)
        {
            var result = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, Body = body, AuthorId = author, Status = ContentStatus.Published, CommentsOpen = true }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!;
        }

        async Task<Comment> CommentAsync(long id, string name, string status)
        {
            var result = await comments.SaveAsync(new CommentDraft(id) { AuthorName = name, AuthorEmail = "seed@example.com", Body = "既有评论", Status = status }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Comment!;
        }

        Task DiscussionAsync(DiscussionSettings value) => settings.SaveDiscussionAsync(value, Ct);

        async Task<AngleSharp.Html.Dom.IHtmlDocument> FormPageAsync(string path)
        {
            var result = await site.SendAsync(path, Ct);
            Assert.Equal(200, result.StatusCode);
            return Parse(result.Body);
        }

        async Task AssertPreviewAsync(object context)
        {
            var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = tree.Blocks[0], context }, users.Admin, cancellationToken: Ct);
            Assert.Equal(200, preview.StatusCode);
            using var document = Parse(ApiClient.Json(preview).GetProperty("html").GetString()!);
            var previewForm = document.QuerySelector(".np-post-comments-form form")!;
            Assert.Equal("发表回复", document.QuerySelector("h3")!.TextContent);
            Assert.True(previewForm.QuerySelector("textarea")!.HasAttribute("readonly"));
            Assert.Equal("45", previewForm.QuerySelector("textarea")!.GetAttribute("cols"));
            Assert.Equal("8", previewForm.QuerySelector("textarea")!.GetAttribute("rows"));
            Assert.Equal("true", previewForm.QuerySelector("[type=submit]")!.GetAttribute("aria-disabled"));
            Assert.Null(previewForm.GetAttribute("action"));
            Assert.Null(previewForm.QuerySelector("input[type=hidden]"));
        }
    }

    private static BlockRenderOptions Options(Content content) => new() { Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = content.Id, [BlockContextKeys.ContentType] = content.Type, [BlockContextKeys.Content] = content } };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}

/// <summary>注册独立的不支持评论的内容类型，验证预览的所属内容能力标记。</summary>
public sealed class PostCommentsFormScenePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell) =>
        shell.ContentTypes.Add("form-commentless", static type => type.Label("无评论表单类型").Supports(ContentFeature.Title | ContentFeature.Body).Public("/form-commentless/{slug}"));
}
