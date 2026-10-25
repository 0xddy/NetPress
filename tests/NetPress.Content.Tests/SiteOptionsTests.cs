using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Media;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;

namespace NetPress.Contents.Tests;

/// <summary>阅读 / 讨论 / 媒体 / 隐私设置（41 第 3 周）：存储读写合并；阅读改写路由与每页篇数；允许评论的缺省、关闭与讨论规则；媒体目录；隐私页链接。</summary>
public sealed class SiteOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 四组设置读写只改自己的属性()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var raw = scope.ServiceProvider.GetRequiredService<ISettingStore>();

        var reading = await options.ReadingAsync(Ct);
        Assert.Equal(FrontPageMode.Posts, reading.FrontPage);
        Assert.Equal(10, reading.PostsPerPage);
        Assert.True(reading.SearchEngineVisible);
        var discussion = await options.DiscussionAsync(Ct);
        Assert.True(discussion.AllowComments);
        Assert.Equal(5, discussion.ThreadDepth);
        Assert.True(discussion.NotifyAuthor);
        Assert.Equal(150, (await options.MediaAsync(Ct)).ThumbnailWidth);
        Assert.Null((await options.PrivacyAsync(Ct)).PolicyPageId);

        // 第 1 周通知模块写过的 netpress.discussion 里别的属性要留着
        using (var seeded = JsonDocument.Parse("""{"notifyAuthor":false,"custom":"x"}"""))
        {
            await raw.SaveAsync(DiscussionSettings.Key, seeded.RootElement.Clone(), null, Ct);
        }

        var read = await options.DiscussionAsync(Ct);
        Assert.False(read.NotifyAuthor);
        await options.SaveDiscussionAsync(read with { ThreadDepth = 3, ModerationKeys = [" 广告 ", "", "广告", "casino"], Paginate = true }, Ct);
        var after = await options.DiscussionAsync(Ct);
        Assert.Equal(3, after.ThreadDepth);
        Assert.Equal(["广告", "casino"], after.ModerationKeys);
        Assert.True(after.Paginate);
        Assert.False(after.NotifyAuthor);
        Assert.Equal("x", (await raw.GetAsync(DiscussionSettings.Key, Ct))!.Value.GetProperty("custom").GetString());

        await options.SaveReadingAsync(new ReadingSettings { FrontPage = FrontPageMode.Page, FrontPageId = 7, PostsPageId = 8, PostsPerPage = 3, SearchEngineVisible = false }, Ct);
        var savedReading = await options.ReadingAsync(Ct);
        Assert.Equal((FrontPageMode.Page, 7L, 8L, 3, false), (savedReading.FrontPage, savedReading.FrontPageId, savedReading.PostsPageId, savedReading.PostsPerPage, savedReading.SearchEngineVisible));
        await options.SaveMediaAsync(new MediaSettings { ThumbnailWidth = 100, ThumbnailCrop = false, OrganizeByDate = false }, Ct);
        var savedMedia = await options.MediaAsync(Ct);
        Assert.Equal((100, false, false, 300), (savedMedia.ThumbnailWidth, savedMedia.ThumbnailCrop, savedMedia.OrganizeByDate, savedMedia.MediumWidth));
        await options.SavePrivacyAsync(new PrivacySettings { PolicyPageId = 9 }, Ct);
        Assert.Equal(9, (await options.PrivacyAsync(Ct)).PolicyPageId);
    }

    [Fact]
    public async Task 阅读设置的静态首页文章页与每页篇数在前台生效()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        long homeId;
        long blogId;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            homeId = (await SaveAsync(store, new ContentDraft("page") { Title = "欢迎", Slug = "home", Status = ContentStatus.Published, Body = BlockTree.FromText("这是静态首页的正文") })).Id;
            blogId = (await SaveAsync(store, new ContentDraft("page") { Title = "博客", Slug = "blog", Status = ContentStatus.Published, Body = BlockTree.FromText("博客页自己的正文") })).Id;
            foreach (var title in new[] { "第一篇", "第二篇", "第三篇" })
            {
                factory.Fixture.Clock.Advance(TimeSpan.FromMinutes(1));
                await SaveAsync(store, new ContentDraft("post") { Title = title, Status = ContentStatus.Published });
            }
        }

        // 缺省：首页是最新文章
        var front = await site.SendAsync("/", Ct);
        Assert.Contains("第三篇", front.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("这是静态首页的正文", front.Body, StringComparison.Ordinal);

        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveReadingAsync(new ReadingSettings { FrontPage = FrontPageMode.Page, FrontPageId = homeId, PostsPageId = blogId, PostsPerPage = 2 }, Ct);
        }

        var staticFront = await site.SendAsync("/", Ct);
        Assert.Equal(200, staticFront.StatusCode);
        Assert.Contains("这是静态首页的正文", staticFront.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第三篇", staticFront.Body, StringComparison.Ordinal);

        var posts = await site.SendAsync("/blog", Ct);
        Assert.Equal(200, posts.StatusCode);
        Assert.Contains("第三篇", posts.Body, StringComparison.Ordinal);
        Assert.Contains("第二篇", posts.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第一篇", posts.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("博客页自己的正文", posts.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/blog/page/2\"", posts.Body, StringComparison.Ordinal);
        var second = await site.SendAsync("/blog/page/2", Ct);
        Assert.Equal(200, second.StatusCode);
        Assert.Contains("第一篇", second.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第三篇", second.Body, StringComparison.Ordinal);

        // 静态首页那一页本来的地址仍能打开（WordPress 也是）；文章归档每页也按设置
        Assert.Contains("这是静态首页的正文", (await site.SendAsync("/home", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 允许评论的缺省关闭与自动关闭()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();

        var open = await SaveAsync(contents, new ContentDraft("post") { Title = "开着", Status = ContentStatus.Published });
        Assert.True(open.CommentsOpen);
        await options.SaveDiscussionAsync(new DiscussionSettings { AllowComments = false }, Ct);
        var closedByDefault = await SaveAsync(contents, new ContentDraft("post") { Title = "缺省关", Status = ContentStatus.Published });
        Assert.False(closedByDefault.CommentsOpen);
        var forcedOpen = await SaveAsync(contents, new ContentDraft("post") { Title = "指定开", Status = ContentStatus.Published, CommentsOpen = true });
        Assert.True(forcedOpen.CommentsOpen);
        // 已有内容没给就不动
        var kept = await SaveAsync(contents, open.ToDraft() with { Title = "开着（改标题）", Version = open.Version });
        Assert.True(kept.CommentsOpen);

        var rejected = await comments.SaveAsync(new CommentDraft(closedByDefault.Id) { AuthorName = "访客", AuthorEmail = "g@example.com", Body = "你好" }, Ct);
        Assert.True(rejected.Vetoed);
        Assert.Contains("已关闭评论", rejected.Messages[0], StringComparison.Ordinal);
        Assert.False((await comments.SaveAsync(new CommentDraft(open.Id) { AuthorName = "访客", AuthorEmail = "g@example.com", Body = "你好" }, Ct)).Vetoed);

        // 自动关闭：发布 1 天后关，时钟拨过 2 天
        await options.SaveDiscussionAsync(new DiscussionSettings { AutoCloseDays = 1 }, Ct);
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(2));
        var expired = await comments.SaveAsync(new CommentDraft(open.Id) { AuthorName = "访客", AuthorEmail = "g@example.com", Body = "晚了" }, Ct);
        Assert.True(expired.Vetoed);
        var fresh = await SaveAsync(contents, new ContentDraft("post") { Title = "新发的", Slug = "fresh", Status = ContentStatus.Published, CommentsOpen = true });
        Assert.False((await comments.SaveAsync(new CommentDraft(fresh.Id) { AuthorName = "访客", AuthorEmail = "g@example.com", Body = "还来得及" }, Ct)).Vetoed);
        // 前台：到期的不出评论表单，新发的有
        var page = await site.SendAsync("/" + open.Slug, Ct);
        Assert.DoesNotContain("name=\"body\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"body\"", (await site.SendAsync("/fresh", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 不要求名字邮箱与必须登录()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var post = await SaveAsync(scope.ServiceProvider.GetRequiredService<IContentStore>(), new ContentDraft("post") { Title = "讨论", Status = ContentStatus.Published });
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();

        var missing = await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "", Body = "没名字" }, Ct);
        Assert.True(missing.Vetoed);

        await options.SaveDiscussionAsync(new DiscussionSettings { RequireNameEmail = false }, Ct);
        var anonymous = await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "", Body = "没名字也行" }, Ct);
        Assert.False(anonymous.Vetoed, string.Join("；", anonymous.Messages));
        Assert.Equal("匿名", anonymous.Comment!.AuthorName);
        Assert.Null(anonymous.Comment.AuthorEmail);

        await options.SaveDiscussionAsync(new DiscussionSettings { RequireLogin = true }, Ct);
        var guest = await comments.SaveAsync(new CommentDraft(post.Id) { AuthorName = "访客", AuthorEmail = "g@example.com", Body = "没登录" }, Ct);
        Assert.True(guest.Vetoed);
        Assert.Contains("必须登录", guest.Messages[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task 媒体设置关掉按年月放目录()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();

        var dated = await media.UploadAsync(new MediaUpload { FileName = "a.png", Content = new MemoryStream(ApiClient.Pixel), ContentType = "image/png" }, Ct);
        Assert.False(dated.Vetoed, string.Join("；", dated.Messages));
        Assert.Matches("^[0-9]{4}/[0-9]{2}/a\\.png$", dated.Item!.Path);

        await options.SaveMediaAsync(new MediaSettings { OrganizeByDate = false }, Ct);
        var flat = await media.UploadAsync(new MediaUpload { FileName = "b.png", Content = new MemoryStream(ApiClient.Pixel), ContentType = "image/png" }, Ct);
        Assert.False(flat.Vetoed, string.Join("；", flat.Messages));
        Assert.Equal("b.png", flat.Item!.Path);
    }

    [Fact]
    public async Task 隐私政策页选了并发布才进页脚()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        long draftId;
        long publishedId;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            draftId = (await SaveAsync(store, new ContentDraft("page") { Title = "隐私政策（草稿）", Slug = "privacy-draft", Status = ContentStatus.Draft })).Id;
            publishedId = (await SaveAsync(store, new ContentDraft("page") { Title = "隐私政策", Slug = "privacy", Status = ContentStatus.Published })).Id;
            await SaveAsync(store, new ContentDraft("post") { Title = "一篇", Status = ContentStatus.Published });
        }

        Assert.DoesNotContain("privacy-policy-link", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SavePrivacyAsync(new PrivacySettings { PolicyPageId = draftId }, Ct);
        }

        Assert.DoesNotContain("privacy-policy-link", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SavePrivacyAsync(new PrivacySettings { PolicyPageId = publishedId }, Ct);
        }

        var home = await site.SendAsync("/", Ct);
        Assert.Contains("class=\"privacy-policy-link\" href=\"/privacy\"", home.Body, StringComparison.Ordinal);
        Assert.Contains(">隐私政策<", home.Body, StringComparison.Ordinal);
    }

    private static async Task<Content> SaveAsync(IContentStore store, ContentDraft draft)
    {
        var result = await store.SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!;
    }
}
