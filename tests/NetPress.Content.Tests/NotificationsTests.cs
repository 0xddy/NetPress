using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NetPress.Comments;
using NetPress.Jobs;
using NetPress.Modules.Notifications;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 通知模块（41 第 1 周）：没设管理员邮箱时用第一个管理员的、评论等待审核发给管理员邮箱（带作者 IP 与三条审核链接）、评论通过发给文章作者、
/// 作者自己评论不发、密码已更改、两个开关关了都不发。邮件由任务队列投到站点的投递目录，断言读 .eml。
/// </summary>
public sealed class NotificationsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 评论与密码通知的收件人内容与开关()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(NotificationsPlugin)], cancellationToken: Ct);
        var url = site.Services.GetRequiredService<Sites.ISiteInfo>().Current.Url;

        // —— 步骤：没设管理员邮箱就用第一个管理员的 ——
        var fallbackAuthor = await UserAsync(site, "fb-author", "fb-author@example.com", CoreRoles.Author);
        await UserAsync(site, "fb-root", "fb-root@example.com", CoreRoles.Administrator);
        var fallbackPost = await PostAsync(site, "兜底收件人", fallbackAuthor.Id);
        Assert.Null(await site.Settings.GetAsync(GeneralSettings.Key, Ct));

        var before = Files(site);
        await GuestCommentAsync(site, fallbackPost.Id, "丁", "ding@example.com", null, "谁来审这条？");
        var fallback = Assert.Single(await DeliveredAsync(site, before), m => m.To.Contains("fb-root@example.com", StringComparer.OrdinalIgnoreCase));
        Assert.Equal("comment-moderation", fallback.Kind);

        // —— 步骤：评论等待审核发给管理员邮箱 ——
        var modAuthor = await UserAsync(site, "mod-author", "mod-author@example.com", CoreRoles.Author);
        var modPost = await PostAsync(site, "黄山三日", modAuthor.Id);
        await SaveSettingAsync(site, GeneralSettings.Key, """{"adminEmail":"mod-boss@example.com"}""");

        before = Files(site);
        var comment = await GuestCommentAsync(site, modPost.Id, "甲", "jia@example.com", "https://jia.example.com", "好文，路线很清楚。");
        Assert.Equal(CommentStatus.Pending, comment.Status);

        var moderation = Assert.Single(await DeliveredAsync(site, before), m => m.To.Contains("mod-boss@example.com", StringComparer.OrdinalIgnoreCase));
        Assert.Equal("comment-moderation", moderation.Kind);
        Assert.Equal("[NetPress] 请审核：「黄山三日」上的新评论", moderation.Subject);
        Assert.Contains("文章：《黄山三日》", moderation.Body, StringComparison.Ordinal);
        Assert.Contains("作者：甲", moderation.Body, StringComparison.Ordinal);
        Assert.Contains("邮箱：jia@example.com", moderation.Body, StringComparison.Ordinal);
        Assert.Contains("网址：https://jia.example.com", moderation.Body, StringComparison.Ordinal);
        Assert.Contains("好文，路线很清楚。", moderation.Body, StringComparison.Ordinal);
        Assert.Contains("审核请到：" + url + "/admin/comments?status=pending", moderation.Body, StringComparison.Ordinal);

        // 待审时不给作者发
        Assert.DoesNotContain("mod-author@example.com", moderation.To);

        // —— 步骤：审核通知带作者 IP 与三条审核链接 ——
        var ipAuthor = await UserAsync(site, "ip-author", "ip-author@example.com", CoreRoles.Author);
        var ipPost = await PostAsync(site, "带上 IP", ipAuthor.Id);
        await SaveSettingAsync(site, GeneralSettings.Key, """{"adminEmail":"ip-boss@example.com"}""");

        before = Files(site);
        Comment withIp;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<ICommentStore>()
                .SaveAsync(new CommentDraft(ipPost.Id) { AuthorName = "己", AuthorEmail = "ji@example.com", Body = "从双栈来的。", IpAddress = "::ffff:203.0.113.20", Status = CommentStatus.Pending }, Ct);
            withIp = saved.Comment!;
        }

        var ipMail = Assert.Single(await DeliveredAsync(site, before), m => m.To.Contains("ip-boss@example.com", StringComparer.OrdinalIgnoreCase));
        var id = withIp.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // 照 wp_notify_moderator：作者行带 IP（不反查主机名），批准 / 移至回收站 / 标记为垃圾评论各一条，都指向后台的审核确认页
        Assert.Contains("作者：己（IP 地址：203.0.113.20）\n", ipMail.Body.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains($"批准：{url}/admin/comments/{id}/moderate?action=approve", ipMail.Body, StringComparison.Ordinal);
        Assert.Contains($"移至回收站：{url}/admin/comments/{id}/moderate?action=trash", ipMail.Body, StringComparison.Ordinal);
        Assert.Contains($"标记为垃圾评论：{url}/admin/comments/{id}/moderate?action=spam", ipMail.Body, StringComparison.Ordinal);

        // —— 步骤：评论通过发给文章作者，带前台链接 ——
        var okAuthor = await UserAsync(site, "ok-author", "ok-author@example.com", CoreRoles.Author);
        var okPost = await PostAsync(site, "雨中登山", okAuthor.Id);
        await SaveSettingAsync(site, GeneralSettings.Key, """{"adminEmail":"ok-boss@example.com"}""");

        var pending = await GuestCommentAsync(site, okPost.Id, "乙", "yi@example.com", null, "跟着走了一遍。");
        await DeliveredAsync(site, Files(site));

        // 待审 → 通过：审核人（系统身份）改状态
        before = Files(site);
        await using (var scope = site.CreateScope())
        {
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var saved = await comments.SaveAsync(pending.ToDraft() with { Status = CommentStatus.Approved }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        var delivered = await DeliveredAsync(site, before);
        var approved = Assert.Single(delivered, m => m.To.Contains("ok-author@example.com", StringComparer.OrdinalIgnoreCase));
        Assert.Equal("comment-author", approved.Kind);
        Assert.Equal("[NetPress] 「雨中登山」上有新评论", approved.Subject);
        Assert.Contains("《雨中登山》有了新评论。", approved.Body, StringComparison.Ordinal);
        Assert.Contains("作者：乙", approved.Body, StringComparison.Ordinal);
        Assert.Contains("邮箱：yi@example.com", approved.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("网址：", approved.Body, StringComparison.Ordinal);
        Assert.Contains("#comment-" + pending.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), approved.Body, StringComparison.Ordinal);
        Assert.Contains("所有评论：" + url + "/admin/comments", approved.Body, StringComparison.Ordinal);

        // 批准这一次只发作者那一封，不再发审核通知
        Assert.DoesNotContain(delivered, m => m.To.Contains("ok-boss@example.com", StringComparer.OrdinalIgnoreCase));

        // —— 步骤：作者自己评论不发通知 ——
        var selfAuthor = await UserAsync(site, "self-author", "self-author@example.com", CoreRoles.Author);
        var selfPost = await PostAsync(site, "自言自语", selfAuthor.Id);

        // 登录身份就是作者：新建即通过（系统身份能审核），不该有作者通知
        before = Files(site);
        await using (var scope = site.CreateScope())
        {
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var mine = await comments.SaveAsync(new CommentDraft(selfPost.Id) { UserId = selfAuthor.Id, Body = "补一句。" }, Ct);
            Assert.Equal(CommentStatus.Approved, mine.Comment!.Status);
        }

        Assert.DoesNotContain(await DeliveredAsync(site, before), m => m.To.Contains("self-author@example.com", StringComparer.OrdinalIgnoreCase));

        // 访客用的是作者的邮箱（没登录）：按邮箱认出来，也不发
        var guestBefore = Files(site);
        var guest = await GuestCommentAsync(site, selfPost.Id, "作者本人", "self-author@example.com", null, "访客身份补一句。");
        await using (var scope = site.CreateScope())
        {
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            await comments.SaveAsync(guest.ToDraft() with { Status = CommentStatus.Approved }, Ct);
        }

        Assert.DoesNotContain(await DeliveredAsync(site, guestBefore), m => m.To.Contains("self-author@example.com", StringComparer.OrdinalIgnoreCase));

        // —— 步骤：改密码后收到「密码已更改」 ——
        var lin = await UserAsync(site, "pw-lin", "pw-lin@example.com", CoreRoles.Author);

        before = Files(site);
        await using (var scope = site.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SetPasswordAsync(lin.Id, "New-Pass-2026", Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }

        var passwordChanged = Assert.Single(await DeliveredAsync(site, before), m => m.To.Contains("pw-lin@example.com", StringComparer.OrdinalIgnoreCase));
        Assert.Equal("password-changed", passwordChanged.Kind);
        Assert.Equal("[NetPress] 密码已更改", passwordChanged.Subject);
        Assert.Contains("账户「pw-lin」的密码刚刚被更改。", passwordChanged.Body, StringComparison.Ordinal);

        // —— 步骤：开关关了两封都不发 ——
        var offAuthor = await UserAsync(site, "off-author", "off-author@example.com", CoreRoles.Author);
        var offPost = await PostAsync(site, "关掉通知", offAuthor.Id);
        await SaveSettingAsync(site, GeneralSettings.Key, """{"adminEmail":"off-boss@example.com"}""");
        await SaveSettingAsync(site, DiscussionSettings.Key, """{"notifyAuthor":false,"notifyModeration":false}""");

        before = Files(site);
        var muted = await GuestCommentAsync(site, offPost.Id, "丙", "bing@example.com", null, "不要通知我。");
        await using (var scope = site.CreateScope())
        {
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            await comments.SaveAsync(muted.ToDraft() with { Status = CommentStatus.Approved }, Ct);
        }

        var silent = await DeliveredAsync(site, before);
        Assert.DoesNotContain(silent, m => m.To.Contains("off-boss@example.com", StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(silent, m => m.To.Contains("off-author@example.com", StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>投递目录里现有的 .eml（投递目录按程序集共用，所以只看这次新出现的文件）。</summary>
    private static string[] Files(TestSite site) =>
        Directory.Exists(site.MailDirectory!) ? Directory.GetFiles(site.MailDirectory!, "*.eml") : [];

    /// <summary>跑一轮任务队列，把这次新投出来的邮件读回来。</summary>
    private static async Task<IReadOnlyList<Delivered>> DeliveredAsync(TestSite site, string[] before)
    {
        await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        var mails = new List<Delivered>();
        foreach (var file in Files(site).Except(before, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            using var mime = await MimeMessage.LoadAsync(file, Ct);
            mails.Add(new Delivered(
                mime.Subject ?? "",
                mime.TextBody ?? "",
                mime.Headers["X-NetPress-Mail"],
                [.. mime.To.Mailboxes.Select(static box => box.Address)]));
        }

        return mails;
    }

    private static async Task<User> UserAsync(TestSite site, string name, string email, string role)
    {
        await using var scope = site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .SaveAsync(new UserDraft { UserName = name, Email = email, DisplayName = name, Roles = [role] }, "Secret-Pass-2026", Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.User!;
    }

    private static async Task<Content> PostAsync(TestSite site, string title, long authorId)
    {
        await using var scope = site.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>()
            .SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Published, AuthorId = authorId }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        return saved.Content!;
    }

    /// <summary>以访客身份评论（没有身份的 HTTP 上下文 → 不能审核 → 待审核）。</summary>
    private static async Task<Comment> GuestCommentAsync(TestSite site, long contentId, string name, string email, string? url, string body)
    {
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        try
        {
            await using var scope = site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<ICommentStore>()
                .SaveAsync(new CommentDraft(contentId) { AuthorName = name, AuthorEmail = email, AuthorUrl = url, Body = body }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            return saved.Comment!;
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private static async Task SaveSettingAsync(TestSite site, string key, string json)
    {
        await using var scope = site.CreateScope();
        using var document = JsonDocument.Parse(json);
        await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(key, document.RootElement.Clone(), null, Ct);
    }

    /// <summary>投出来的一封邮件。</summary>
    private sealed record Delivered(string Subject, string Body, string? Kind, IReadOnlyList<string> To);
}
