using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Kernel.Http;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 评论审核管线补齐（41 第 5 周）：移进垃圾 / 回收站记下原状态、内容作者本人不受「讨论」规则拦、关键词去掉 HTML 再比一次、
/// 浏览器用户代理（存、截断、两份关键词都比）、IP 归一、REST 给能审核的人多带邮箱 / IP / UA、前台表单只有待审才带 unapproved。
/// </summary>
public sealed class CommentModerationGapsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 移进垃圾或回收站记下原状态移出时清掉()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "status-before");
        await using var scope = site.CreateScope();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
        var id = (await comments.SaveAsync(Guest(post, "甲", "通过的") with { Status = CommentStatus.Approved }, Ct)).Comment!.Id;

        // 已批准 → 回收站：记下 approved；在回收站里标垃圾：记下的是 trashed（同 WordPress）
        Assert.Equal(CommentStatus.Approved, (await comments.SetStatusAsync(id, CommentStatus.Trashed, Ct)).StatusBefore);
        var spammed = await comments.SetStatusAsync(id, CommentStatus.Spam, Ct);
        Assert.Equal(CommentStatus.Trashed, spammed.StatusBefore);
        Assert.Equal(CommentStatus.Trashed, (await comments.GetAsync(id, Ct))!.StatusBefore);

        // 回到记着的那个状态（垃圾 → 回收站的「不是垃圾评论」）：同 wp_unspam_comment 设完就删记录，不再记 spam
        Assert.Null((await comments.SetStatusAsync(id, CommentStatus.Trashed, Ct)).StatusBefore);

        // 移出去清掉
        await comments.SetStatusAsync(id, CommentStatus.Spam, Ct);
        Assert.Null((await comments.SetStatusAsync(id, CommentStatus.Pending, Ct)).StatusBefore);

        // 编辑页（SaveAsync）改状态也照这条规则
        var current = (await comments.GetAsync(id, Ct))!;
        var edited = (await comments.SaveAsync(current.ToDraft() with { Status = CommentStatus.Spam }, Ct)).Comment!;
        Assert.Equal(CommentStatus.Pending, edited.StatusBefore);
        edited = (await comments.SaveAsync(edited.ToDraft() with { Body = "只改正文" }, Ct)).Comment!;
        Assert.Equal(CommentStatus.Pending, edited.StatusBefore);
        Assert.Null((await comments.SaveAsync(edited.ToDraft() with { Status = CommentStatus.Approved }, Ct)).Comment!.StatusBefore);

        // 建的时候就在回收站 / 垃圾里的没有「之前的状态」
        Assert.Null((await comments.SaveAsync(Guest(post, "乙", "直接进回收站") with { Status = CommentStatus.Trashed }, Ct)).Comment!.StatusBefore);
        Assert.Null((await comments.SaveAsync(Guest(post, "丙", "直接是垃圾") with { Status = CommentStatus.Spam }, Ct)).Comment!.StatusBefore);
    }

    [Fact]
    public async Task 内容作者在自己的内容下评论不受规则拦()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var author = await UserAsync(site, "gap-author", CoreRoles.Author);
        var other = await UserAsync(site, "gap-other", CoreRoles.Author);
        long post;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>()
                .SaveAsync(new ContentDraft("post") { Title = "作者的文章", Slug = "own-post", Status = ContentStatus.Published, AuthorId = author.Id }, Ct);
            post = saved.Content!.Id;
        }

        var settings = new DiscussionSettings { Blocklist = ["广告"], ModerateAll = true, ApproveKnown = false };

        // 作者角色没有 comments:moderate：在自己的文章下照样直接通过（WordPress user_id === post_author），在别人的就按规则
        Assert.Equal(CommentStatus.Approved, await StatusAsUserAsync(site, author, settings, new CommentDraft(post) { UserId = author.Id, Body = "补一句广告" }));
        Assert.Equal(CommentStatus.Trashed, await StatusAsUserAsync(site, other, settings, new CommentDraft(post) { UserId = other.Id, Body = "补一句广告" }));
        Assert.Equal(CommentStatus.Pending, await StatusAsUserAsync(site, other, settings, new CommentDraft(post) { UserId = other.Id, Body = "补一句" }));
    }

    [Fact]
    public async Task 关键词也比去掉标签的正文与浏览器用户代理()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "agent");
        var settings = new DiscussionSettings { Blocklist = ["广告", "EvilCrawler"], ModerationKeys = ["badbot"], ApproveKnown = false };

        // 广<b></b>告：前台显示出来就是「广告」
        Assert.Equal(CommentStatus.Trashed, await StatusAsGuestAsync(site, settings, Guest(post, "乙", "广<b></b>告")));
        Assert.Equal(CommentStatus.Trashed, await StatusAsGuestAsync(site, settings, Guest(post, "乙", "<em>广</em>告位招租")));
        // 两份关键词都比 UA（不分大小写）
        Assert.Equal(CommentStatus.Trashed, await StatusAsGuestAsync(site, settings, Guest(post, "乙", "你好") with { UserAgent = "Mozilla/5.0 (compatible; EvilCrawler/2.1)" }));
        Assert.Equal(CommentStatus.Pending, await StatusAsGuestAsync(site, settings, Guest(post, "乙", "你好") with { UserAgent = "BadBot/1.0" }));
        Assert.Equal(CommentStatus.Approved, await StatusAsGuestAsync(site, settings, Guest(post, "乙", "你好") with { UserAgent = "Mozilla/5.0" }));

        // 只有新评论记 UA，超过 254 个字符截断；修改时草稿里的 UA 不管用
        await using var scope = site.CreateScope();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
        var saved = (await comments.SaveAsync(Guest(post, "丁", "长 UA") with { Status = CommentStatus.Approved, UserAgent = "  " + new string('a', 300) + "  " }, Ct)).Comment!;
        Assert.Equal(new string('a', 254), saved.AuthorUserAgent);
        var edited = (await comments.SaveAsync(saved.ToDraft() with { Body = "改了", UserAgent = "Other/1.0" }, Ct)).Comment!;
        Assert.Equal(new string('a', 254), edited.AuthorUserAgent);
        Assert.Null((await comments.SaveAsync(Guest(post, "戊", "没有 UA") with { Status = CommentStatus.Approved, UserAgent = " " }, Ct)).Comment!.AuthorUserAgent);
    }

    [Fact]
    public async Task IP照WordPress归一()
    {
        Assert.Equal("203.0.113.9", ClientAddresses.Normalize(IPAddress.Parse("::ffff:203.0.113.9")));
        Assert.Equal("fe80::1", ClientAddresses.Normalize(IPAddress.Parse("fe80::1%12")));
        Assert.Equal("2001:db8::7", ClientAddresses.Normalize(IPAddress.Parse("2001:db8::7")));
        Assert.Null(ClientAddresses.Normalize((IPAddress?)null));
        Assert.Equal("198.51.100.7", ClientAddresses.Normalize("::ffff:198.51.100.7"));
        // 只留十六进制数字、冒号、点、逗号与空格（同 wp_new_comment 的 preg_replace）
        Assert.Equal("198.51.100.7, 10.0.0.1", ClientAddresses.Normalize(" 198.51.100.7, 10.0.0.1 (proxy)\n"));
        Assert.Null(ClientAddresses.Normalize("   "));
        Assert.Null(ClientAddresses.Normalize("unknown"));

        // 存储按归一后的存，按 IP 的关键词也按它比
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var post = await SeedPostAsync(site, "ip");
        await using var scope = site.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<ICommentStore>()
            .SaveAsync(Guest(post, "甲", "双栈") with { IpAddress = "::ffff:198.51.100.7", Status = CommentStatus.Approved }, Ct);
        Assert.Equal("198.51.100.7", saved.Comment!.AuthorIp);
    }

    [Fact]
    public async Task REST给能审核的人多带邮箱IP与UA并记下UA()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var post = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "接口评论", status = "published" }, users.Editor, cancellationToken: Ct));
        var postId = post.GetProperty("id").GetInt64();

        // 访客发评论：UA 从请求头来；匿名的响应里没有这三项
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/comments", new { contentId = postId, authorName = "访客", authorEmail = "guest@example.com", body = "你好" }, headers: ApiClient.Headers(("User-Agent", "GapTest/1.0")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var id = ApiClient.Json(created).GetProperty("id").GetInt64();
        Assert.False(ApiClient.Json(created).TryGetProperty("authorEmail", out _));
        Assert.False(ApiClient.Json(created).TryGetProperty("authorUserAgent", out _));

        // 能审核的人：读得到邮箱与 UA；IP 取不到（内存请求）就不输出
        var read = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/comments/{id}", users.Editor, cancellationToken: Ct));
        Assert.Equal("guest@example.com", read.GetProperty("authorEmail").GetString());
        Assert.Equal("GapTest/1.0", read.GetProperty("authorUserAgent").GetString());
        Assert.False(read.TryGetProperty("authorIp", out _));
        var listed = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/comments?contentId={postId}&status=pending", users.Editor, cancellationToken: Ct));
        Assert.Equal("guest@example.com", listed.GetProperty("items")[0].GetProperty("authorEmail").GetString());

        // 改状态走存储：标垃圾记下原状态
        var spam = ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", $"/api/v1/comments/{id}/status", new { status = "spam" }, users.Editor, cancellationToken: Ct));
        Assert.Equal("guest@example.com", spam.GetProperty("authorEmail").GetString());
        await using (var scope = site.CreateScope())
        {
            Assert.Equal(CommentStatus.Pending, (await scope.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(id, Ct))!.StatusBefore);
        }

        // 已通过的评论匿名也读得到，但不带这三项
        await ApiClient.SendAsync(site, "PATCH", $"/api/v1/comments/{id}/status", new { status = "approved" }, users.Editor, cancellationToken: Ct);
        var anonymous = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/comments/{id}", cancellationToken: Ct));
        Assert.False(anonymous.TryGetProperty("authorEmail", out _));
        Assert.False(anonymous.TryGetProperty("authorUserAgent", out _));
    }

    [Fact]
    public async Task 前台表单只有待审的才带unapproved()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        await SeedPostAsync(site, "form-post");
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(new DiscussionSettings { Blocklist = ["广告"], ApproveKnown = false, ModerationKeys = ["待审"] }, Ct);
        }

        async Task<string> SubmitAsync(string body)
        {
            var page = await ApiClient.GetAsync(site, "/form-post", cancellationToken: Ct);
            var token = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var contentId = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"contentId\" value=\"([0-9]+)\"").Groups[1].Value;
            var fields = new Dictionary<string, string>
            {
                ["contentId"] = contentId,
                ["authorName"] = "表单访客",
                ["authorEmail"] = "form@example.com",
                ["body"] = body,
                ["returnUrl"] = "/form-post",
                ["__RequestVerificationToken"] = token,
            };
            var submitted = await ApiClient.FormAsync(site, "/api/v1/comments/form", fields, ApiClient.Headers(("Cookie", ApiClient.Cookie(page, "np_csrf"))), Ct);
            Assert.Equal(StatusCodes.Status302Found, submitted.StatusCode);
            return submitted.Headers.Location.ToString();
        }

        Assert.StartsWith("/form-post?unapproved=", await SubmitAsync("先待审"), StringComparison.Ordinal);
        // 被「禁止使用的评论关键字」送进回收站的：回到评论区，不说它在等审核
        Assert.Equal("/form-post#comments", await SubmitAsync("来点广告"));
        Assert.Matches("^/form-post#comment-[0-9]+$", await SubmitAsync("正常评论"));
    }

    private static CommentDraft Guest(long contentId, string name, string body) =>
        new(contentId) { AuthorName = name, AuthorEmail = "guest@example.com", Body = body };

    private static async Task<User> UserAsync(TestSite site, string name, string role)
    {
        await using var scope = site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .SaveAsync(new UserDraft { UserName = name, Email = name + "@example.com", DisplayName = name, Roles = [role] }, "Secret-Pass-2026", Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.User!;
    }

    private static async Task<long> SeedPostAsync(TestSite site, string slug)
    {
        await using var scope = site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IContentStore>()
            .SaveAsync(new ContentDraft("post") { Title = "说两句", Slug = slug, Status = ContentStatus.Published }, Ct);
        return result.Content!.Id;
    }

    /// <summary>以访客身份（没有身份的 HTTP 上下文 → 不能审核）按这份设置发一条，返回落到的状态。</summary>
    private static Task<string> StatusAsGuestAsync(TestSite site, DiscussionSettings settings, CommentDraft draft) =>
        StatusAsync(site, new DefaultHttpContext(), settings, draft);

    /// <summary>以某个登录用户的身份发一条。</summary>
    private static Task<string> StatusAsUserAsync(TestSite site, User user, DiscussionSettings settings, CommentDraft draft) =>
        StatusAsync(site, new DefaultHttpContext { User = NetPressClaims.ForUser(user.Id, user.UserName) }, settings, draft);

    private static async Task<string> StatusAsync(TestSite site, HttpContext http, DiscussionSettings settings, CommentDraft draft)
    {
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = http;
        try
        {
            await using var scope = site.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(settings, Ct);
            var result = await scope.ServiceProvider.GetRequiredService<ICommentStore>().SaveAsync(draft, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Comment!.Status;
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }
}
