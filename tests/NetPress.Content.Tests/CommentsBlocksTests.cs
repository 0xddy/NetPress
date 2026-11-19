using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Media;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>在同站贯通十三种评论块的运行时、分页、权限、密码、缓存和公共迁移。</summary>
public sealed class CommentsBlocksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 评论模板与最新评论在真实站点遵守可见性分页权限缓存和迁移契约()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(CommentsBlockScenePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var comments = services.GetRequiredService<ICommentStore>();
        var settings = services.GetRequiredService<ISiteOptions>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var registry = services.GetRequiredService<IBlockRegistry>();
        string[] names = ["comments", "comment-template", "comments-title", "comment-author-name", "comment-date", "comment-content", "comment-edit-link", "comment-reply-link", "comments-pagination", "comments-pagination-previous", "comments-pagination-numbers", "comments-pagination-next", "latest-comments"];
        foreach (var name in names)
            Assert.NotNull(registry.Find("core/" + name));

        var template = B("comment-template", children: [B("avatar"), B("comment-author-name"), B("comment-date"), B("comment-content"), B("comment-edit-link"), B("comment-reply-link")]);
        var navigation = B("comments-pagination", new { paginationArrow = "chevron", orientation = "vertical", justifyContent = "center" }, [B("comments-pagination-previous", new { label = "<strong>较早</strong>" }), B("comments-pagination-numbers"), B("comments-pagination-next", new { label = "<em>较新</em>" })]);
        var container = B("comments", children: [B("comments-title"), template, navigation]);
        var latest = B("latest-comments", new { commentsToShow = 2, displayContent = "full" });
        var article = await SaveAsync("场景文章", "comment-block-scene", new BlockTree { Blocks = [container, latest] });
        var empty = await SaveAsync("空文章", "comment-block-empty", BlockTree.Empty);
        var protectedPost = await SaveAsync("密码文章标题", "comment-block-protected", new BlockTree { Blocks = [container] }, password: "secret");
        var draft = await SaveAsync("草稿文章", "comment-block-draft", BlockTree.Empty, status: ContentStatus.Draft);
        var hidden = await SaveAsync("内部文章", "comment-block-hidden", BlockTree.Empty, type: "scene-private");
        var roots = new List<Comment>();
        for (var index = 0; index < 5; index++)
            roots.Add(await CommentAsync(article, "root-" + index, userId: users.Author.GetUserId()));
        var reply = await CommentAsync(article, "reply-body", roots[0].Id, userId: users.Author.GetUserId());
        var grandchild = await CommentAsync(article, "grandchild-body", reply.Id, userId: users.Author.GetUserId());
        var pending = await CommentAsync(article, "pending-secret", status: CommentStatus.Pending);
        await CommentAsync(article, "spam-secret", status: CommentStatus.Spam);
        await CommentAsync(protectedPost, "protected-secret-body");
        await CommentAsync(draft, "draft-secret-body");
        await CommentAsync(hidden, "hidden-secret-body");
        var discussion = new DiscussionSettings { Paginate = true, CommentsPerPage = 2, ThreadDepth = 3, DefaultLastPage = true };
        await settings.SaveDiscussionAsync(discussion, Ct);

        // 空容器保留作者编辑结构，旧块才补出完整默认树。
        using (var normal = Parse((await renderer.RenderBlockAsync(B("comments"), Options(article), Ct)).Html.Value))
            Assert.Empty(normal.QuerySelector(".wp-block-comments")!.Children);
        using (var legacy = Parse((await renderer.RenderBlockAsync(B("comments", new { legacy = true }), Options(article), Ct)).Html.Value))
        {
            Assert.NotNull(legacy.QuerySelector(".wp-block-comments-title"));
            Assert.NotNull(legacy.QuerySelector(".wp-block-comment-template"));

        }
        var legacyPost = await SaveAsync("旧式评论", "comment-block-legacy", new BlockTree { Blocks = [B("comments", new { legacy = true })] });
        using (var legacyHttp = await RequestAsync("/comment-block-legacy"))
            Assert.NotNull(legacyHttp.QuerySelector("#respond form"));
        using (var last = await RequestAsync("/comment-block-scene"))
        {
            Assert.Equal([roots[4].Id], Ids(last));
            Assert.Equal("3", last.QuerySelector(".page-numbers.current")!.TextContent);
            Assert.Contains("cpage=3#comment-", last.QuerySelector(".wp-block-comment-date a")!.GetAttribute("href"), StringComparison.Ordinal);
            Assert.Null(last.QuerySelector(".wp-block-comments-pagination-next"));
            Assert.NotNull(last.QuerySelector(".wp-block-comments-pagination-previous strong"));
            Assert.Contains("flex-direction:column", last.QuerySelector(".wp-block-comments-pagination")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Null(last.QuerySelector(".wp-block-comment-edit-link"));
            var recent = last.QuerySelectorAll(".wp-block-latest-comments__comment");
            Assert.Equal(2, recent.Length);
            Assert.Contains("密码文章标题", recent[0].TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("protected-secret-body", recent[0].TextContent, StringComparison.Ordinal);
            Assert.NotEmpty(recent[0].QuerySelector(".wp-block-latest-comments__comment-excerpt")!.TextContent);
            Assert.DoesNotContain("draft-secret-body", last.Body!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("hidden-secret-body", last.Body.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("pending-secret", last.Body.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("spam-secret", last.Body.TextContent, StringComparison.Ordinal);
        }
        using (var first = await RequestAsync("/comment-block-scene?cpage=1"))
        {
            Assert.Equal([roots[0].Id, reply.Id, grandchild.Id, roots[1].Id], Ids(first));
            Assert.Equal(["1", "2", "3", "1"], first.QuerySelectorAll("[data-np-comment-depth]").Select(node => node.GetAttribute("data-np-comment-depth")));
            Assert.Null(first.QuerySelector("#comment-" + grandchild.Id + " .comment-reply-link"));
            Assert.Contains("cpage=1#comment-", first.QuerySelector(".wp-block-comment-date a")!.GetAttribute("href"), StringComparison.Ordinal);
            Assert.NotNull(first.QuerySelector(".wp-block-comments-pagination-next em"));
            Assert.Null(first.QuerySelector(".wp-block-comments-pagination-previous"));
        }
        using (var admin = Parse((await site.SendAsync("/comment-block-scene?cpage=1", users.Admin, Ct)).Body))
            Assert.Equal(4, admin.QuerySelectorAll(".wp-block-comment-edit-link a[href^='/admin/comments/']").Length);
        using (var author = Parse((await site.SendAsync("/comment-block-scene?cpage=1", users.Author, Ct)).Body))
            Assert.Null(author.QuerySelector(".wp-block-comment-edit-link"));
        using (var locked = await RequestAsync("/comment-block-protected"))
        {
            Assert.Empty(Ids(locked));
            Assert.DoesNotContain("protected-secret-body", locked.Body!.TextContent, StringComparison.Ordinal);
        }
        await settings.SaveDiscussionAsync(discussion with { RequireLogin = true }, Ct);
        using (var login = await RequestAsync("/comment-block-scene?cpage=1"))
            Assert.StartsWith("/account/login?returnUrl=", login.QuerySelector(".comment-reply-link")!.GetAttribute("href"), StringComparison.Ordinal);
        using (var loggedIn = Parse((await site.SendAsync("/comment-block-scene?cpage=1", users.Author, Ct)).Body))
            Assert.StartsWith("/comment-block-scene?", loggedIn.QuerySelector(".comment-reply-link")!.GetAttribute("href"), StringComparison.Ordinal);
        await settings.SaveDiscussionAsync(discussion with { NewestFirst = true }, Ct);
        using (var reversed = await RequestAsync("/comment-block-scene?cpage=2"))
            Assert.Equal([roots[3].Id, roots[2].Id], Ids(reversed));
        using (var preview = Parse((await renderer.RenderBlockAsync(container, Options(article, true), Ct)).Html.Value))
            Assert.Equal([roots[4].Id], Ids(preview));
        await settings.SaveDiscussionAsync(discussion with { DefaultLastPage = false, NewestFirst = true }, Ct);
        using (var preview = Parse((await renderer.RenderBlockAsync(container, Options(article, true), Ct)).Html.Value))
            Assert.Equal([roots[1].Id, roots[0].Id, reply.Id, grandchild.Id], Ids(preview));
        using (var emptyPreview = Parse((await renderer.RenderBlockAsync(container, Options(empty, true), Ct)).Html.Value))
        {
            Assert.Empty(Ids(emptyPreview));
            Assert.Equal("对“空文章”的 0 条回复", emptyPreview.QuerySelector(".wp-block-comments-title")!.TextContent);
        }
        using (var samples = Parse((await renderer.RenderBlockAsync(container, new BlockRenderOptions { Preview = true }, Ct)).Html.Value))
            Assert.Equal(["1", "2", "3"], samples.QuerySelectorAll("[data-np-comment-depth]").Select(node => node.GetAttribute("data-np-comment-depth")));
        await settings.SaveDiscussionAsync(discussion with { Threaded = false, DefaultLastPage = false }, Ct);
        using (var flat = await RequestAsync("/comment-block-scene?cpage=1"))
        {
            Assert.Equal(2, Ids(flat).Length);
            Assert.All(flat.QuerySelectorAll("[data-np-comment-depth]"), node => Assert.Equal("1", node.GetAttribute("data-np-comment-depth")));
            Assert.Null(flat.QuerySelector(".comment-reply-link"));
        }
        await settings.SaveDiscussionAsync(discussion with { AutoCloseDays = 1 }, Ct);
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(1).Add(TimeSpan.FromTicks(1)));
        using (var closed = await RequestAsync("/comment-block-scene?cpage=1"))
        {
            Assert.NotEmpty(Ids(closed));
            Assert.Null(closed.QuerySelector(".comment-reply-link"));
        }
        await settings.SaveDiscussionAsync(discussion, Ct);

        // 八种标题组合覆盖单复数与两个开关，始终采用真实聚合结果。
        await CommentAsync(empty, "single-body");
        foreach (var owner in new[] { empty, article })
        {
            foreach (var showTitle in new[] { false, true })
            {
                foreach (var showCount in new[] { false, true })
                {
                    using var title = Parse((await renderer.RenderBlockAsync(B("comments-title", new { showPostTitle = showTitle, showCommentsCount = showCount, level = 0 }), Options(owner), Ct)).Html.Value);
                    var heading = Assert.Single(title.QuerySelectorAll("p.wp-block-comments-title"));
                    Assert.Equal(showTitle, heading.TextContent.Contains(owner.Title, StringComparison.Ordinal));
                    var expected = showCount ? showTitle ? owner.Id == empty.Id ? "对“空文章”的一条回复" : "对“场景文章”的 7 条回复" : owner.Id == empty.Id ? "1 条回复" : "7 条回复" : showTitle ? "对“" + owner.Title + "”的回复" : "回复";
                    Assert.Equal(expected, heading.TextContent);
                }
            }
        }
        foreach (var mode in new[] { "none", "excerpt", "full" })
        {
            using var recent = Parse((await renderer.RenderBlockAsync(B("latest-comments", new { commentsToShow = 20, displayContent = mode, displayExcerpt = false }), cancellationToken: Ct)).Html.Value);
            Assert.Equal(mode != "none", recent.QuerySelector(".wp-block-latest-comments__comment-excerpt") is not null);
            Assert.DoesNotContain("protected-secret-body", recent.Body!.TextContent, StringComparison.Ordinal);
        }
        using (var oldExcerpt = Parse((await renderer.RenderBlockAsync(B("latest-comments", new { displayExcerpt = false }), cancellationToken: Ct)).Html.Value))
            Assert.Null(oldExcerpt.QuerySelector(".wp-block-latest-comments__comment-excerpt"));
        // 作者与头像使用真实服务的只读计数代理，模板页与最新评论各只批量读取一次。
        var directory = services.GetRequiredService<IUserDirectory>();
        var media = services.GetRequiredService<IMediaLibrary>();
        using var bitmap = new SKBitmap(48, 48);
        bitmap.Erase(SKColors.Blue);
        using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var upload = await media.UploadAsync(new MediaUpload { FileName = "scene-avatar.png", Content = new MemoryStream(image.ToArray()), ContentType = "image/png" }, Ct);
        Assert.False(upload.Vetoed, string.Join("；", upload.Messages));
        var user = (await directory.GetAsync(users.Author.GetUserId()!.Value, Ct))!;
        Assert.False((await directory.SaveAsync(user.ToDraft() with { AvatarMediaId = upload.Item!.Id }, cancellationToken: Ct)).Vetoed);
        var userProxy = DispatchProxy.Create<IUserDirectory, ReadProbe>();
        var userProbe = (ReadProbe)userProxy;
        userProbe.Inner = directory;
        var mediaProxy = DispatchProxy.Create<IMediaLibrary, ReadProbe>();
        var mediaProbe = (ReadProbe)mediaProxy;
        mediaProbe.Inner = media;
        var commentProxy = DispatchProxy.Create<ICommentStore, ReadProbe>();
        var commentProbe = (ReadProbe)commentProxy;
        commentProbe.Inner = comments;
        var countedRenderer = new CoreBlockRenderer(registry, new SceneServices(services, new Dictionary<Type, object> { [typeof(IUserDirectory)] = userProxy, [typeof(IMediaLibrary)] = mediaProxy, [typeof(ICommentStore)] = commentProxy }));
        foreach (var block in new[] { container, B("latest-comments", new { commentsToShow = 20 }) })
        {
            userProbe.Calls.Clear();
            mediaProbe.Calls.Clear();
            commentProbe.Calls.Clear();
            using var counted = Parse((await countedRenderer.RenderBlockAsync(block, Options(article), Ct)).Html.Value);
            Assert.NotNull(counted.QuerySelector("img"));
            Assert.Equal(1, userProbe.Calls.GetValueOrDefault(nameof(IUserDirectory.ForIdsAsync)));
            Assert.Equal(0, userProbe.Calls.GetValueOrDefault(nameof(IUserDirectory.GetAsync)));
            Assert.Equal(1, mediaProbe.Calls.GetValueOrDefault(nameof(IMediaLibrary.ForIdsAsync)));
            Assert.Equal(0, mediaProbe.Calls.GetValueOrDefault(nameof(IMediaLibrary.GetAsync)));
            Assert.Equal(0, commentProbe.Calls.GetValueOrDefault(nameof(ICommentStore.GetAsync)));
        }
        var tags = await renderer.RenderDocumentAsync(new BlockTree { Blocks = [container, latest] }, Options(article), Ct);
        Assert.Contains(CacheTags.Content(article.Id), tags.CacheTags);
        Assert.Contains(CacheTags.Comments, tags.CacheTags);
        var latestTags = await renderer.RenderDocumentAsync(new BlockTree { Blocks = [B("latest-comments", new { commentsToShow = 20 })] }, Options(article), Ct);
        Assert.Contains("media:" + upload.Item!.Id.ToString(CultureInfo.InvariantCulture), latestTags.CacheTags);
        Assert.Contains("user:" + user.Id.ToString(CultureInfo.InvariantCulture), latestTags.CacheTags);

        // 反复请求实际缓存页；写入、审核、删除均使全站最新评论与单篇正文同步更新。
        await RequestAndDisposeAsync();
        var fresh = await CommentAsync(article, "fresh-cache-body");
        using (var saved = await RequestAsync("/comment-block-scene"))
            Assert.Contains("fresh-cache-body", saved.QuerySelector(".wp-block-latest-comments")!.TextContent, StringComparison.Ordinal);
        await comments.SetStatusAsync(fresh.Id, CommentStatus.Pending, Ct);
        using (var moderated = await RequestAsync("/comment-block-scene"))
            Assert.DoesNotContain("fresh-cache-body", moderated.Body!.TextContent, StringComparison.Ordinal);
        await comments.SetStatusAsync(pending.Id, CommentStatus.Approved, Ct);
        using (var approved = await RequestAsync("/comment-block-scene"))
            Assert.Contains("pending-secret", approved.Body!.TextContent, StringComparison.Ordinal);
        Assert.True(await comments.DeleteAsync(pending.Id, Ct));
        using (var deleted = await RequestAsync("/comment-block-scene"))
            Assert.DoesNotContain("pending-secret", deleted.Body!.TextContent, StringComparison.Ordinal);

        var migrated = new HtmlBlockConverter().Convert("""
            <!-- wp:comments {"tagName":"section","anchor":"migrated-comments","metadata":{"name":"评论配置"},"style":{"spacing":{"padding":{"top":"12px"}},"future":{"keep":"yes"}}} -->
            <section class="wp-block-comments"><!-- wp:comments-title {"showPostTitle":false} /-->
            <!-- wp:comment-template --><!-- wp:comment-author-name /--><!-- wp:comment-date {"format":"Y-m-d"} /--><!-- wp:comment-content /--><!-- wp:comment-edit-link /--><!-- wp:comment-reply-link /--><!-- /wp:comment-template -->
            <!-- wp:comments-pagination {"layout":{"type":"flex","orientation":"vertical"}} --><!-- wp:comments-pagination-previous {"label":"<strong>之前</strong>"} /--><!-- wp:comments-pagination-numbers /--><!-- wp:comments-pagination-next /--><!-- /wp:comments-pagination --></section><!-- /wp:comments -->
            <!-- wp:latest-comments {"displayExcerpt":false,"commentsToShow":2} /-->
            <!-- wp:post-comments /-->
            """);
        Assert.Equal(3, migrated.Blocks.Count);
        Assert.Equal(3, migrated.Blocks[0].Children.Count);
        Assert.Equal("Y-m-d", migrated.Blocks[0].Children[1].Children[1].GetString("wpDateFormat"));
        Assert.Null(migrated.Blocks[0].Children[1].Children[1].GetString("format"));
        Assert.Equal("none", migrated.Blocks[1].GetString("displayContent"));
        Assert.True(migrated.Blocks[2].GetBoolean("legacy"));
        var migration = await SaveAsync("迁移配置文章", "comments-block-migration", migrated);
        using var output = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions(), Ct);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace contentNs = "http://purl.org/rss/1.0/modules/content/";
        var item = xml.Descendants("item").Single(value => value.Element(wp + "post_name")?.Value == migration.Slug);
        xml.Descendants("item").Where(value => value != item).Remove();
        var markup = item.Element(contentNs + "encoded")!.Value;
        Assert.Contains(""""format":"Y-m-d"""", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-comment-id", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("fresh-cache-body", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("/admin/comments/", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("replytocom", markup, StringComparison.Ordinal);
        item.Elements(wp + "postmeta").Where(value => value.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
        item.Element(wp + "post_id")!.Value = "0";
        item.Element(wp + "post_name")!.Value = "comments-block-roundtrip";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml.ToString()));
        var imported = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId() }, Ct);
        Assert.Empty(imported.Problems);
        Assert.Equal(1, imported.Contents);
        var restored = (await contents.FindAsync("post", "comments-block-roundtrip", Ct))!;
        AssertTrees(migrated.Blocks, restored.Body.Blocks);

        async Task<Content> SaveAsync(string title, string slug, BlockTree body, string status = ContentStatus.Published, string type = "post", string? password = null)
        {
            var saved = await contents.SaveAsync(new ContentDraft(type) { Title = title, Slug = slug, Body = body, Status = status, AuthorId = users.Admin.GetUserId(), CommentsOpen = true, Password = password }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Content!;
        }
        async Task<Comment> CommentAsync(Content owner, string body, long? parent = null, string status = CommentStatus.Approved, long? userId = null)
        {
            factory.Fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            var saved = await comments.SaveAsync(new CommentDraft(owner.Id) { Imported = true, AuthorName = "访客", AuthorEmail = "scene@example.com", ParentId = parent, UserId = userId, Body = body, Status = status, CreatedAt = factory.Fixture.Clock.GetUtcNow() }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Comment!;
        }
        async Task<IHtmlDocument> RequestAsync(string path)
        {
            var response = await site.SendAsync(path, Ct);
            Assert.Equal(200, response.StatusCode);
            return Parse(response.Body);
        }
        async Task RequestAndDisposeAsync()
        {
            using var first = await RequestAsync("/comment-block-scene");
            using var cached = await RequestAsync("/comment-block-scene");
            Assert.Equal(Ids(first), Ids(cached));
        }
    }

    private sealed class SceneServices(IServiceProvider inner, IReadOnlyDictionary<Type, object> replacements) : IServiceProvider
    {
        public object? GetService(Type type) => replacements.GetValueOrDefault(type) ?? (type == typeof(IServiceScopeFactory) || type == typeof(IHttpContextAccessor) ? null : inner.GetService(type));
    }

    /// <summary>代理真实存储读取，记录批量和逐条入口，避免把缓存命中误当成批量读取。</summary>
    public class ReadProbe : DispatchProxy
    {
        /// <summary>真实服务。</summary>
        public object Inner { get; set; } = null!;
        /// <summary>各方法的实际调用次数。</summary>
        public Dictionary<string, int> Calls { get; } = [];
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls[targetMethod.Name] = Calls.GetValueOrDefault(targetMethod.Name) + 1;
            return targetMethod.Invoke(Inner, args);
        }
    }
    private static void AssertTrees(IReadOnlyList<Block> expected, IReadOnlyList<Block> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].Type, actual[index].Type);
            if (expected[index].Attrs is { } attrs)
            {
                foreach (var attr in attrs.EnumerateObject())
                    Assert.True(JsonElement.DeepEquals(attr.Value, actual[index].Attrs!.Value.GetProperty(attr.Name)), expected[index].Type + ":" + attr.Name);
            }
            AssertTrees(expected[index].Children, actual[index].Children);
        }
    }
    private static long[] Ids(IHtmlDocument document) => document.QuerySelectorAll("[data-np-comment-id]").Select(node => long.Parse(node.GetAttribute("data-np-comment-id")!, CultureInfo.InvariantCulture)).ToArray();
    private static Block B(string name, object? attrs = null, Block[]? children = null) => new() { Type = "core/" + name, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs), Children = children ?? [] };
    private static BlockRenderOptions Options(Content content, bool preview = false) => new() { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = content.Id, [BlockContextKeys.ContentType] = content.Type, [BlockContextKeys.Content] = content } };
    private static IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
}

/// <summary>提供非公开内容类型，验证最新评论在取数量前过滤公开范围。</summary>
public sealed class CommentsBlockScenePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell) => shell.ContentTypes.Add("scene-private", static type => type.Label("内部内容").Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Comments));
}
