using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Data.PostgreSql;
using NetPress.Media;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>阅读 / 讨论 / 媒体 / 隐私设置（41 第 3 周）：媒体目录与四组设置的存储读写合并；隐私页链接与阅读设置改写路由、每页篇数；允许评论的缺省、关闭、自动关闭与讨论规则。</summary>
public sealed class SiteOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task 首页路由与SEO共用阅读设置且写入和回滚后读取当前值(string engine)
    {
        var reads = new ReadingSettingsReads();
        await using var database = engine == "postgresql"
            ? await ContentQueryDatabase.CreateExternalPostgreSqlAsync(Ct, reads)
            : await ContentQueryDatabase.CreateAsync(engine == "mysql", "NETPRESS_READING_SETTINGS_POSTGRES", reads, Ct);
        await using var factory = new SiteFactory(database.Provider, database.ConnectionString);
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin)], cancellationToken: Ct);

        reads.Count = 0;
        Assert.Equal(200, (await site.SendAsync("/", Ct)).StatusCode);
        Assert.Equal(1, reads.Count);

        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var options = services.GetRequiredService<ISiteOptions>();
        var store = services.GetRequiredService<ISettingStore>();
        var batch = services.GetRequiredService<ISettingBatch>();
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Get;
        accessor.HttpContext = http;
        try
        {
            reads.Count = 0;
            var initial = await options.ReadingAsync(Ct);
            Assert.Equal(initial, await options.ReadingAsync(Ct));
            Assert.Equal(1, reads.Count);

            var saved = initial with { PostsPerPage = 7, SearchEngineVisible = false };
            await options.SaveReadingAsync(saved, Ct);
            Assert.Equal(saved, await options.ReadingAsync(Ct));

            await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(async ct =>
            {
                var edited = saved with { PostsPerPage = 3 };
                await options.SaveReadingAsync(edited, ct);
                Assert.Equal(edited, await options.ReadingAsync(ct));
                throw new InvalidOperationException("回滚测试设置");
            }, Ct));
            Assert.Equal(saved, await options.ReadingAsync(Ct));

            Assert.True(await store.DeleteAsync(ReadingSettings.Key, Ct));
            reads.Count = 0;
            Assert.Null(await store.GetAsync(ReadingSettings.Key, Ct));
            Assert.Equal(new ReadingSettings(), await options.ReadingAsync(Ct));
            Assert.Equal(1, reads.Count);
        }
        finally
        {
            accessor.HttpContext = null;
        }

        reads.Count = 0;
        Assert.Equal(200, (await site.SendAsync("/", Ct)).StatusCode);
        Assert.Equal(1, reads.Count);
    }

    [Fact]
    public async Task 四组设置读写只改自己的属性且隐私页与静态首页在前台生效()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var raw = scope.ServiceProvider.GetRequiredService<ISettingStore>();

        // —— 步骤：媒体设置关掉按年月放目录 ——
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var dated = await media.UploadAsync(new MediaUpload { FileName = "a.png", Content = new MemoryStream(ApiClient.Pixel), ContentType = "image/png" }, Ct);
        Assert.False(dated.Vetoed, string.Join("；", dated.Messages));
        Assert.Matches("^[0-9]{4}/[0-9]{2}/a\\.png$", dated.Item!.Path);

        await options.SaveMediaAsync(new MediaSettings { OrganizeByDate = false }, Ct);
        var flat = await media.UploadAsync(new MediaUpload { FileName = "b.png", Content = new MemoryStream(ApiClient.Pixel), ContentType = "image/png" }, Ct);
        Assert.False(flat.Vetoed, string.Join("；", flat.Messages));
        Assert.Equal("b.png", flat.Item!.Path);

        // —— 步骤：四组设置的缺省，读写只改自己的属性 ——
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

        // 阅读与隐私设置回到缺省，下面看前台
        await options.SaveReadingAsync(new ReadingSettings(), Ct);
        await options.SavePrivacyAsync(new PrivacySettings(), Ct);

        // —— 步骤：隐私政策页选了并发布才进页脚 ——
        long draftId;
        long publishedId;
        await using (var step = site.CreateScope())
        {
            var store = step.ServiceProvider.GetRequiredService<IContentStore>();
            draftId = (await SaveAsync(store, new ContentDraft("page") { Title = "隐私政策（草稿）", Slug = "privacy-draft", Status = ContentStatus.Draft })).Id;
            publishedId = (await SaveAsync(store, new ContentDraft("page") { Title = "隐私政策", Slug = "privacy", Status = ContentStatus.Published })).Id;
            await SaveAsync(store, new ContentDraft("post") { Title = "一篇", Status = ContentStatus.Published });
        }

        Assert.DoesNotContain("privacy-policy-link", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        await using (var step = site.CreateScope())
        {
            await step.ServiceProvider.GetRequiredService<ISiteOptions>().SavePrivacyAsync(new PrivacySettings { PolicyPageId = draftId }, Ct);
        }

        Assert.DoesNotContain("privacy-policy-link", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        await using (var step = site.CreateScope())
        {
            await step.ServiceProvider.GetRequiredService<ISiteOptions>().SavePrivacyAsync(new PrivacySettings { PolicyPageId = publishedId }, Ct);
        }

        var home = await site.SendAsync("/", Ct);
        Assert.Contains("class=\"privacy-policy-link\" href=\"/privacy\"", home.Body, StringComparison.Ordinal);
        Assert.Contains(">隐私政策<", home.Body, StringComparison.Ordinal);

        // —— 步骤：阅读设置的静态首页、文章页与每页篇数在前台生效 ——
        long homeId;
        long blogId;
        await using (var step = site.CreateScope())
        {
            var store = step.ServiceProvider.GetRequiredService<IContentStore>();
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

        await using (var step = site.CreateScope())
        {
            await step.ServiceProvider.GetRequiredService<ISiteOptions>().SaveReadingAsync(new ReadingSettings { FrontPage = FrontPageMode.Page, FrontPageId = homeId, PostsPageId = blogId, PostsPerPage = 2 }, Ct);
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
    public async Task 阅读入口分页保留正文置顶与日期归档边界()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var front = await SaveAsync(store, new ContentDraft("page")
        {
            Title = "Front sample",
            Slug = "reading-front",
            Status = ContentStatus.Published,
            Body = new BlockTree { Blocks = [BlockTree.Paragraph("Opening chapter"), new Block { Type = "core/nextpage" }, BlockTree.Paragraph("Closing chapter")] },
        });
        var blog = await SaveAsync(store, new ContentDraft("page")
        {
            Title = "Reading list",
            Slug = "reading-list",
            Status = ContentStatus.Published,
            Body = BlockTree.FromText("List page's own content"),
        });
        foreach (var (daysFromLeapDay, title, sticky) in new[] { (0, "February sticky", true), (1, "March regular", false), (2, "Newest regular", false) })
        {
            await SaveAsync(store, new ContentDraft("post")
            {
                Title = title,
                Sticky = sticky,
                Status = ContentStatus.Published,
                PublishedAt = new DateTimeOffset(2024, 2, 29, 12, 0, 0, TimeSpan.Zero).AddDays(daysFromLeapDay),
            });
        }

        await options.SaveReadingAsync(new ReadingSettings { PostsPerPage = 2 }, Ct);
        var latest = await site.SendAsync("/", Ct);
        Assert.Contains("February sticky", latest.Body, StringComparison.Ordinal);
        Assert.Contains("March regular", latest.Body, StringComparison.Ordinal);
        Assert.True(latest.Body.IndexOf("February sticky", StringComparison.Ordinal) < latest.Body.IndexOf("Newest regular", StringComparison.Ordinal));
        var latestSecond = await site.SendAsync("/?paged=2", Ct);
        Assert.Contains("February sticky", latestSecond.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Newest regular", latestSecond.Body, StringComparison.Ordinal);

        await options.SaveReadingAsync(new ReadingSettings { FrontPage = FrontPageMode.Page, FrontPageId = front.Id, PostsPageId = blog.Id, PostsPerPage = 2 }, Ct);
        Assert.Contains("href=\"/?page=2\"", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("Closing chapter", (await site.SendAsync("/?paged=2", Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("Opening chapter", (await site.SendAsync($"/?page_id={front.Id}", Ct)).Body, StringComparison.Ordinal);
        var invalidPage = await site.SendAsync("/?PAGE=9", Ct);
        Assert.Equal(301, invalidPage.StatusCode);
        Assert.Equal("/", invalidPage.Headers.Location.ToString());

        var listed = await site.SendAsync($"/?page_id={blog.Id}", Ct);
        Assert.Contains("February sticky", listed.Body, StringComparison.Ordinal);
        Assert.Contains("March regular", listed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("List page's own content", listed.Body, StringComparison.Ordinal);
        var listedSecond = await site.SendAsync("/reading-list?paged=2", Ct);
        Assert.Contains("February sticky", listedSecond.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("March regular", listedSecond.Body, StringComparison.Ordinal);

        var leap = await site.SendAsync("/?year=2024&monthnum=2&day=29", Ct);
        Assert.Equal(200, leap.StatusCode);
        Assert.Contains("February sticky", leap.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("March regular", leap.Body, StringComparison.Ordinal);
        var monthFallback = await site.SendAsync("/?year=2024&monthnum=2&day=30", Ct);
        Assert.Equal(200, monthFallback.StatusCode);
        Assert.Contains("February sticky", monthFallback.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("March regular", monthFallback.Body, StringComparison.Ordinal);
        Assert.Equal(404, (await site.SendAsync("/?year=2023&monthnum=2&day=29", Ct)).StatusCode);
    }

    [Fact]
    public async Task 允许评论的缺省关闭自动关闭与名字邮箱登录要求()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();

        // —— 步骤：允许评论的缺省、关闭与自动关闭 ——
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

        // —— 步骤：不要求名字邮箱与必须登录 ——
        var post = await SaveAsync(contents, new ContentDraft("post") { Title = "讨论", Status = ContentStatus.Published });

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

    /// <summary>从旧库升级时只关闭曾带有开启标志的页面，保留已批准评论，并拒绝用旧版本覆盖。</summary>
    [Fact]
    public async Task 页面讨论升级关闭旧页并保留评论且新页默认关闭()
    {
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_PAGE_DISCUSSION_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);

        await using var factory = new SiteFactory(postgres ? new PostgreSqlDatabaseProvider() : null, container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);

        Content legacyOpen;
        Content legacyClosed;
        Content legacyPost;
        Comment approved;
        await using (var scope = site.CreateScope())
        {
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<NetPressDbContext>();
            var migrations = db.Database.GetMigrations().ToArray();
            var discussionMigration = Array.FindIndex(migrations, static migration => migration.EndsWith("_CloseLegacyPageDiscussion", StringComparison.Ordinal));
            Assert.InRange(discussionMigration, 1, migrations.Length - 1);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(migrations[discussionMigration - 1], Ct);
            var applied = await db.Database.GetAppliedMigrationsAsync(Ct);
            Assert.Contains(migrations[discussionMigration - 1], applied);
            Assert.DoesNotContain(migrations[discussionMigration], applied);

            var contents = services.GetRequiredService<IContentStore>();
            var comments = services.GetRequiredService<ICommentStore>();
            await services.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(new DiscussionSettings { AllowComments = true }, Ct);
            legacyOpen = await SaveAsync(contents, new ContentDraft("page") { Title = "旧版开启的页面", Status = ContentStatus.Published, CommentsOpen = true });
            legacyClosed = await SaveAsync(contents, new ContentDraft("page") { Title = "旧版关闭的页面", Status = ContentStatus.Published, CommentsOpen = false });
            legacyPost = await SaveAsync(contents, new ContentDraft("post") { Title = "旧版文章", Status = ContentStatus.Published });
            Assert.True(legacyOpen.CommentsOpen);
            Assert.False(legacyClosed.CommentsOpen);
            Assert.True(legacyPost.CommentsOpen);

            var saved = await comments.SaveAsync(new CommentDraft(legacyOpen.Id)
            {
                Imported = true,
                AuthorName = "访客",
                AuthorEmail = "g@example.com",
                Body = "升级前已批准的评论",
                Status = CommentStatus.Approved,
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            approved = Assert.IsType<Comment>(saved.Comment);
            Assert.Equal(CommentStatus.Approved, approved.Status);

            await migrator.MigrateAsync(migrations[^1], Ct);
            Assert.Contains(migrations[discussionMigration], await db.Database.GetAppliedMigrationsAsync(Ct));
        }

        await using var upgraded = site.CreateScope();
        var store = upgraded.ServiceProvider.GetRequiredService<IContentStore>();
        var upgradedOpen = Assert.IsType<Content>(await store.GetAsync(legacyOpen.Id, Ct));
        var upgradedClosed = Assert.IsType<Content>(await store.GetAsync(legacyClosed.Id, Ct));
        var upgradedPost = Assert.IsType<Content>(await store.GetAsync(legacyPost.Id, Ct));
        Assert.False(upgradedOpen.CommentsOpen);
        Assert.Equal(legacyOpen.Version + 1, upgradedOpen.Version);
        Assert.Equal(legacyOpen.Title, upgradedOpen.Title);
        Assert.False(upgradedClosed.CommentsOpen);
        Assert.Equal(legacyClosed.Version, upgradedClosed.Version);
        Assert.True(upgradedPost.CommentsOpen);
        Assert.Equal(legacyPost.Version, upgradedPost.Version);
        Assert.Equal(approved, await upgraded.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(approved.Id, Ct));
        await Assert.ThrowsAsync<ContentConflictException>(() => store.SaveAsync(legacyOpen.ToDraft() with { Title = "升级前读到的草稿" }, Ct));

        var page = await SaveAsync(store, new ContentDraft("page") { Title = "新建页面", Status = ContentStatus.Published });
        Assert.False(page.CommentsOpen);
        var openedPage = await SaveAsync(store, new ContentDraft("page") { Title = "显式开启讨论的页面", Status = ContentStatus.Published, CommentsOpen = true });
        Assert.True(openedPage.CommentsOpen);
    }

    private sealed class ReadingSettingsReads : DbCommandInterceptor
    {
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("settings", StringComparison.OrdinalIgnoreCase) && command.Parameters.Count == 1 &&
                Equals(command.Parameters[0].Value, ReadingSettings.Key))
            {
                Count++;
            }
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<Content> SaveAsync(IContentStore store, ContentDraft draft)
    {
        var result = await store.SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!;
    }
}
