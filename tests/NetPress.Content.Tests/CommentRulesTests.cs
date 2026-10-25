using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>
/// 「讨论」设置里的评论规则（41 §三 第 3 周）：分类（禁用关键词 / 必须人工批准 / 审核关键词 / 链接数 / 先前须有评论通过）、
/// 嵌套层数，以及前台评论区的分页、顺序、回复链接、头像与提示。
/// </summary>
public sealed class CommentRulesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 分类规则逐条生效()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "talk");

        // 系统身份能审核评论：照旧直接通过，下面的规则一概不看
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ModerateAll = true, Blocklist = ["广告"] });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            Assert.Equal(CommentStatus.Approved, (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "广告"), Ct)).Comment!.Status);

            // 「甲」先前有一条通过的评论，后面「先前须有评论通过」要用；调用方指定了状态就照办，规则不插手
            Assert.Equal(CommentStatus.Approved, (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "老评论"), Ct)).Comment!.Status);
            Assert.Equal(CommentStatus.Pending, (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "先压着") with { Status = CommentStatus.Pending }, Ct)).Comment!.Status);
        }

        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        try
        {
            // 禁用关键词：名字、邮箱、网址、正文、IP 任一命中就进回收站，而且压过别的规则
            var blocklist = new DiscussionSettings { Blocklist = ["广告", "spam.example", "198.51.100."], ModerateAll = true, ApproveKnown = false };
            await AssertStatusAsync(site, blocklist, Draft(post, "乙", "yi@example.com", "来点广告"), CommentStatus.Trashed);
            await AssertStatusAsync(site, blocklist, Draft(post, "广告哥", "yi@example.com", "你好"), CommentStatus.Trashed);
            await AssertStatusAsync(site, blocklist, Draft(post, "乙", "yi@spam.example", "你好"), CommentStatus.Trashed);
            await AssertStatusAsync(site, blocklist, Draft(post, "乙", "yi@example.com", "你好") with { AuthorUrl = "http://spam.example/x" }, CommentStatus.Trashed);
            await AssertStatusAsync(site, blocklist, Draft(post, "乙", "yi@example.com", "你好") with { IpAddress = "198.51.100.7" }, CommentStatus.Trashed);
            await AssertStatusAsync(site, blocklist, Draft(post, "乙", "yi@example.com", "你好"), CommentStatus.Pending);

            // 必须人工批准：一律待审
            await AssertStatusAsync(site, new DiscussionSettings { ModerateAll = true, ApproveKnown = false }, Draft(post, "甲", "jia@example.com", "你好"), CommentStatus.Pending);

            // 审核关键词：命中待审，没命中按下面的规则
            var keys = new DiscussionSettings { ModerationKeys = ["赌场"], ApproveKnown = false };
            await AssertStatusAsync(site, keys, Draft(post, "乙", "yi@example.com", "去赌场"), CommentStatus.Pending);
            await AssertStatusAsync(site, keys, Draft(post, "乙", "yi@example.com", "你好"), CommentStatus.Approved);

            // 链接数：到了上限（同 WordPress「含这么多个以上链接」）就待审
            var links = new DiscussionSettings { MaxLinks = 2, ApproveKnown = false };
            await AssertStatusAsync(site, links, Draft(post, "乙", "yi@example.com", "看 http://a.example 和 https://b.example"), CommentStatus.Pending);
            await AssertStatusAsync(site, links, Draft(post, "乙", "yi@example.com", "看 http://a.example"), CommentStatus.Approved);
            await AssertStatusAsync(site, links with { MaxLinks = 0 }, Draft(post, "乙", "yi@example.com", "http://a.example http://b.example http://c.example"), CommentStatus.Approved);

            // 先前须有评论通过：这个邮箱来过就通过（上面「乙」也已经有通过的了），陌生人待审
            var known = new DiscussionSettings { ApproveKnown = true };
            await AssertStatusAsync(site, known, Draft(post, "甲", "JIA@example.com", "又来了"), CommentStatus.Approved);
            await AssertStatusAsync(site, known, Draft(post, "乙", "yi@example.com", "又来了"), CommentStatus.Approved);
            await AssertStatusAsync(site, known, Draft(post, "丙", "bing@example.com", "第一次"), CommentStatus.Pending);

            // 开关关着：一律通过
            await AssertStatusAsync(site, new DiscussionSettings { ApproveKnown = false }, Draft(post, "丁", "ding@example.com", "第一次"), CommentStatus.Approved);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    [Fact]
    public void 链接数按协议头数()
    {
        Assert.Equal(0, CommentModeration.CountLinks("没有链接"));
        Assert.Equal(0, CommentModeration.CountLinks(null));
        Assert.Equal(2, CommentModeration.CountLinks("看 HTTP://a.example 和 https://b.example"));
        Assert.Equal(3, CommentModeration.CountLinks("<a href=\"http://a.example\">http://a.example</a> ftp://b.example"));
    }

    [Fact]
    public async Task 嵌套层数超了就拒()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "talk");

        long top;
        long reply;
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 2 });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            top = (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "顶层"), Ct)).Comment!.Id;
            reply = (await comments.SaveAsync(Draft(post, "乙", "yi@example.com", "第二层") with { ParentId = top }, Ct)).Comment!.Id;
            Assert.Equal(["回复太深"], (await comments.SaveAsync(Draft(post, "丙", "bing@example.com", "第三层") with { ParentId = reply }, Ct)).Messages);
        }

        // 不嵌套（1 层）：连第二层都不收
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 1 });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            Assert.Equal(["回复太深"], (await comments.SaveAsync(Draft(post, "丁", "ding@example.com", "想回复") with { ParentId = top }, Ct)).Messages);
        }
    }

    [Fact]
    public async Task 前台评论区分页与顺序()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "talk");
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 2, Paginate = true, CommentsPerPage = 2 });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var first = (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "第一条"), Ct)).Comment!;
            await comments.SaveAsync(Draft(post, "乙", "yi@example.com", "第二条"), Ct);
            await comments.SaveAsync(Draft(post, "丙", "bing@example.com", "第三条"), Ct);
            await comments.SaveAsync(Draft(post, "丁", "ding@example.com", "回第一条") with { ParentId = first.Id }, Ct);
        }

        // 每页两条顶级评论，回复跟着它的顶级评论走
        var page1 = await site.SendAsync("/talk", Ct);
        Assert.Equal(200, page1.StatusCode);
        Assert.Contains("第一条", page1.Body, StringComparison.Ordinal);
        Assert.Contains("回第一条", page1.Body, StringComparison.Ordinal);
        Assert.Contains("第二条", page1.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第三条", page1.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/talk?cpage=2#comments\"", page1.Body, StringComparison.Ordinal);

        var page2 = await site.SendAsync("/talk?cpage=2", Ct);
        Assert.Contains("第三条", page2.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第一条", page2.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/talk#comments\"", page2.Body, StringComparison.Ordinal);

        // 越界的页码夹到最后一页
        Assert.Contains("第三条", (await site.SendAsync("/talk?cpage=9", Ct)).Body, StringComparison.Ordinal);

        // 新的在前：第一页换成最新的两条，回复仍按时间
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 2, Paginate = true, CommentsPerPage = 2, NewestFirst = true });
        }

        var newest = await site.SendAsync("/talk", Ct);
        Assert.Contains("第三条", newest.Body, StringComparison.Ordinal);
        Assert.Contains("第二条", newest.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("第一条", newest.Body, StringComparison.Ordinal);
        Assert.True(newest.Body.IndexOf("第三条", StringComparison.Ordinal) < newest.Body.IndexOf("第二条", StringComparison.Ordinal));

        // 不分页：三条都在，没有分页导航
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 2 });
        }

        var all = await site.SendAsync("/talk", Ct);
        Assert.Contains("第一条", all.Body, StringComparison.Ordinal);
        Assert.Contains("第三条", all.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("comment-pagination", all.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 前台回复链接与头像跟着设置走()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "talk");
        long top;
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 2 });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            top = (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "顶层"), Ct)).Comment!.Id;
            await comments.SaveAsync(Draft(post, "乙", "yi@example.com", "第二层") with { ParentId = top }, Ct);
        }

        // 两层：顶层能回复，第二层已经到底，所以只有一个回复链接
        var two = await site.SendAsync("/talk", Ct);
        Assert.Equal(1, Count(two.Body, "comment-reply-link"));
        Assert.Contains($"href=\"/talk?replytocom={top}#respond\"", two.Body, StringComparison.Ordinal);
        Assert.Contains("avatar.svg", two.Body, StringComparison.Ordinal);

        // 点了「回复」：表单带上 parentId 与「取消回复」
        var replying = await site.SendAsync($"/talk?replytocom={top}", Ct);
        Assert.Contains($"name=\"parentId\" value=\"{top}\"", replying.Body, StringComparison.Ordinal);
        Assert.Contains("取消回复", replying.Body, StringComparison.Ordinal);

        // 不嵌套、不显示头像
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 1, ShowAvatars = false });
        }

        var flat = await site.SendAsync("/talk", Ct);
        Assert.DoesNotContain("comment-reply-link", flat.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("avatar.svg", flat.Body, StringComparison.Ordinal);
        // 层数不够，?replytocom= 也不认
        Assert.DoesNotContain("name=\"parentId\"", (await site.SendAsync($"/talk?replytocom={top}", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 前台表单按必须登录与名字邮箱必填()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "talk");
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings());
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "顶层"), Ct);
        }

        // 缺省：访客能填名字 / 邮箱，两个都 required
        var guest = await site.SendAsync("/talk", Ct);
        Assert.Contains("name=\"authorName\" maxlength=\"100\" required", guest.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"authorEmail\" type=\"email\" required", guest.Body, StringComparison.Ordinal);

        // 不要求名字邮箱：去掉 required
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { RequireNameEmail = false });
        }

        var loose = await site.SendAsync("/talk", Ct);
        Assert.Contains("name=\"authorName\" maxlength=\"100\">", loose.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"authorEmail\" type=\"email\">", loose.Body, StringComparison.Ordinal);

        // 必须登录：没登录就只有登录提示，没有表单
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { RequireLogin = true });
        }

        var mustLogin = await site.SendAsync("/talk", Ct);
        Assert.Contains("必须登录才能发表评论。", mustLogin.Body, StringComparison.Ordinal);
        Assert.Contains("/account/login?returnUrl=%2Ftalk", mustLogin.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"authorName\"", mustLogin.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 关了评论的内容照样显示旧评论并提示已关闭()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "talk");
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings());
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "老评论"), Ct);

            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var content = (await contents.GetAsync(post, Ct))!;
            await contents.SaveAsync(content.ToDraft() with { CommentsOpen = false }, Ct);
        }

        var closed = await site.SendAsync("/talk", Ct);
        Assert.Contains("老评论", closed.Body, StringComparison.Ordinal);
        Assert.Contains("评论已关闭。", closed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"authorName\"", closed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("comment-reply-link", closed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有主题时核心兜底模板也有评论区()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], configure: null, theme: "", themesPath: null, Ct);
        var post = await SeedPostAsync(site, "talk");
        long top;
        await using (var scope = site.CreateScope())
        {
            await Save(scope, new DiscussionSettings { ThreadDepth = 2 });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            top = (await comments.SaveAsync(Draft(post, "甲", "jia@example.com", "顶层"), Ct)).Comment!.Id;
            await comments.SaveAsync(Draft(post, "乙", "yi@example.com", "第二层") with { ParentId = top }, Ct);
        }

        var page = await site.SendAsync("/talk", Ct);
        Assert.Equal(200, page.StatusCode);
        Assert.Contains("<section class=\"comments\" id=\"comments\">", page.Body, StringComparison.Ordinal);
        Assert.Contains("顶层", page.Body, StringComparison.Ordinal);
        Assert.Contains("第二层", page.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/talk?replytocom={top}#respond\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"authorName\"", page.Body, StringComparison.Ordinal);
    }

    private static int Count(string body, string needle)
    {
        var count = 0;
        for (var i = body.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = body.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static CommentDraft Draft(long contentId, string name, string email, string body) =>
        new(contentId) { AuthorName = name, AuthorEmail = email, Body = body };

    private static Task Save(AsyncServiceScope scope, DiscussionSettings settings) =>
        scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(settings, Ct);

    private static async Task<long> SeedPostAsync(TestSite site, string slug)
    {
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var result = await contents.SaveAsync(new ContentDraft("post") { Title = "说两句", Slug = slug, Status = ContentStatus.Published }, Ct);
        return result.Content!.Id;
    }

    private static async Task AssertStatusAsync(TestSite site, DiscussionSettings settings, CommentDraft draft, string expected)
    {
        await using var scope = site.CreateScope();
        await Save(scope, settings);
        var result = await scope.ServiceProvider.GetRequiredService<ICommentStore>().SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        Assert.Equal(expected, result.Comment!.Status);
    }
}
