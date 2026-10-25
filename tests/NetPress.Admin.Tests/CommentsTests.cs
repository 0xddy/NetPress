using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>评论页（照 WordPress edit-comments.php）：状态标签页与计数、各行的作者 / 正文 / 所属内容、按状态筛选、行操作与批量操作的动作端点、行内回复、彻底删除、能力。</summary>
public sealed partial class CommentsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 编辑看到全部评论与状态计数()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var response = await site.GetAsync("/admin/comments", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">评论</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>评论 · ", html, StringComparison.Ordinal);

        // 视图链接：全部 = 待审 + 已批准 + 垃圾（不含回收站）
        Assert.Contains("全部<span class=\"np-views__count\">（5）</span>", html, StringComparison.Ordinal);
        Assert.Contains("待审<span class=\"np-views__count\">（2）</span>", html, StringComparison.Ordinal);
        Assert.Contains("已批准<span class=\"np-views__count\">（2）</span>", html, StringComparison.Ordinal);
        Assert.Contains("垃圾<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("回收站<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);

        // 行：访客（名 + 邮箱）、登录用户（显示名 + 资料页链接）、正文、回复至（内容的编辑页、评论数气泡）
        Assert.Contains("王磊", html, StringComparison.Ordinal);
        Assert.Contains("href=\"mailto:wanglei@example.com\"", html, StringComparison.Ordinal);
        Assert.Contains("登山杖选碳纤维还是铝合金？", html, StringComparison.Ordinal);
        Assert.Contains("author显示名", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/users/{site.Author.GetUserId()!.Value.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/post/{ids.Post.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/comments?content={ids.Post.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains("秋日登山装备清单", html, StringComparison.Ordinal);
        Assert.Contains("np-comment-count__pending", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/comments?content={ids.Post.ToString(CultureInfo.InvariantCulture)}&amp;status=pending\"", html, StringComparison.Ordinal);
        // 待审的行浅黄底 + 左边红线
        Assert.Contains("<tr class=\"is-warn is-unapproved\">", html, StringComparison.Ordinal);

        // 行操作按当前状态给可去的状态；批量操作、回复链接
        Assert.Contains($"value=\"approve:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"spam:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"trash:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"pending:{ids.Approved.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/comments?reply={ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"approve\">批准</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"trash\">移动至回收站</option>", html, StringComparison.Ordinal);
        Assert.Contains(">批准</button>", html, StringComparison.Ordinal);
        Assert.Contains(">移至回收站</button>", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/admin/_actions/comments\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 按状态与内容筛选并能搜索()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var pending = await site.GetAsync("/admin/comments?status=pending", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, pending.StatusCode);
        Assert.Contains("登山杖选碳纤维还是铝合金？", pending.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("碳纤维轻，但侧向受力容易断", pending.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("户外装备批发", pending.Body, StringComparison.Ordinal);

        // 垃圾与回收站各自一条；回收站页给「彻底删除」与确认话术
        var spam = await site.GetAsync("/admin/comments?status=spam", site.Editor, Ct);
        Assert.Contains("户外装备批发", spam.Body, StringComparison.Ordinal);
        var trash = await site.GetAsync("/admin/comments?status=trashed", site.Editor, Ct);
        Assert.Contains("这条已经删掉了", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{ids.Trashed.ToString(CultureInfo.InvariantCulture)}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-confirm=\"回复会一起删除。\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\">永久删除</option>", trash.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("登山杖选碳纤维还是铝合金？", trash.Body, StringComparison.Ordinal);

        // 按内容筛选：另一篇下的评论不见了，筛选芯片上是那篇的标题
        var byContent = await site.GetAsync($"/admin/comments?content={ids.Other.ToString(CultureInfo.InvariantCulture)}", site.Editor, Ct);
        Assert.Contains("川西小环线", byContent.Body, StringComparison.Ordinal);
        Assert.Contains("收藏了，明年秋天去。", byContent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("登山杖选碳纤维还是铝合金？", byContent.Body, StringComparison.Ordinal);
        Assert.Contains("np-chip__key", byContent.Body, StringComparison.Ordinal);
        Assert.Contains("清除全部", byContent.Body, StringComparison.Ordinal);

        var search = await site.GetAsync("/admin/comments?q=" + Uri.EscapeDataString("登山杖"), site.Editor, Ct);
        Assert.Contains("登山杖选碳纤维还是铝合金？", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("收藏了，明年秋天去。", search.Body, StringComparison.Ordinal);

        var empty = await site.GetAsync("/admin/comments?q=" + Uri.EscapeDataString("没有这种评论"), site.Editor, Ct);
        Assert.Contains("未找到评论。", empty.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 行操作与批量操作经动作端点改状态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Editor);

        // 行操作：通过一条待审 → 302 回列表、闪存成功、状态变了
        var approve = await PostAsync(site, site.Editor, cookie, [("action", $"approve:{ids.Pending}"), ("returnUrl", "/admin/comments?status=pending"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, approve.StatusCode);
        Assert.Equal("/admin/comments?status=pending", approve.Headers.Location.ToString());
        Assert.Contains("success", Flash(approve), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, ids.Pending)).Status);

        // 批量：两条一起标垃圾
        var spam = await PostAsync(site, site.Editor, cookie, [("action", "spam"), ("ids", ids.Pending.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, spam.StatusCode);
        Assert.Equal("已标为垃圾 2 条。", FlashText(spam));
        Assert.Equal(CommentStatus.Spam, (await GetAsync(site, ids.Pending)).Status);
        Assert.Equal(CommentStatus.Spam, (await GetAsync(site, ids.Approved)).Status);

        // 打回待审
        var pending = await PostAsync(site, site.Editor, cookie, [("action", $"pending:{ids.Approved}"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, pending.StatusCode);
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, ids.Approved)).Status);

        // 回收站页彻底删除 → 没了
        var delete = await PostAsync(site, site.Editor, cookie, [("action", $"delete:{ids.Trashed}"), ("returnUrl", "/admin/comments?status=trashed"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, delete.StatusCode);
        Assert.Contains("success", Flash(delete), StringComparison.Ordinal);
        Assert.Null(await FindAsync(site, ids.Trashed));
        Assert.DoesNotContain("这条已经删掉了", (await site.GetAsync("/admin/comments?status=trashed", site.Editor, Ct)).Body, StringComparison.Ordinal);

        // 没有防伪令牌：回列表带错误；匿名 401
        var expired = await PostAsync(site, site.Editor, null, [("action", $"trash:{ids.Spam}"), ("returnUrl", "/admin/comments")]);
        Assert.Equal(StatusCodes.Status302Found, expired.StatusCode);
        Assert.Contains("error", Flash(expired), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Spam, (await GetAsync(site, ids.Spam)).Status);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await PostAsync(site, null, null, [("action", "trash:1")])).StatusCode);
    }

    [Fact]
    public async Task 行内回复框提交后新评论挂在被回复的那条下面()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var expanded = await site.GetAsync($"/admin/comments?reply={ids.Pending.ToString(CultureInfo.InvariantCulture)}", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, expanded.StatusCode);
        Assert.Contains("np-reply-box", expanded.Body, StringComparison.Ordinal);
        Assert.Contains("回复 王磊", expanded.Body, StringComparison.Ordinal);
        Assert.Contains($"id=\"np-reply-{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", expanded.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"reply:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", expanded.Body, StringComparison.Ordinal);
        var token = TokenPattern().Match(expanded.Body).Groups[1].Value;
        var cookie = expanded.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));

        var reply = await PostAsync(site, site.Editor, cookie, [("action", $"reply:{ids.Pending}"), ("body", "碎石坡多的话铝合金更放心。"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, reply.StatusCode);
        Assert.Contains("success", Flash(reply), StringComparison.Ordinal);

        // 新评论：挂在那条下面、属于同一篇内容、作者是当前用户、能审核的人发的直接通过
        var created = await LatestAsync(site, ids.Post);
        Assert.Equal(ids.Pending, created.ParentId);
        Assert.Equal(site.Editor.GetUserId(), created.UserId);
        Assert.Equal(CommentStatus.Approved, created.Status);
        var list = await site.GetAsync("/admin/comments", site.Editor, Ct);
        Assert.Contains("碎石坡多的话铝合金更放心。", list.Body, StringComparison.Ordinal);
        Assert.Contains("回复给 王磊。", list.Body, StringComparison.Ordinal);

        // 空正文：回列表带错误，不会多出评论
        var blank = await PostAsync(site, site.Editor, cookie, [("action", $"reply:{ids.Pending}"), ("body", "   "), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, blank.StatusCode);
        Assert.Contains("error", Flash(blank), StringComparison.Ordinal);
        Assert.Equal(created.Id, (await LatestAsync(site, ids.Post)).Id);
    }

    [Fact]
    public async Task 没有审核能力的人进不来()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var author = await site.GetAsync("/admin/comments", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, author.StatusCode);
        Assert.Contains("没有权限打开这一页", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("登山杖选碳纤维还是铝合金？", author.Body, StringComparison.Ordinal);

        // 动作端点也要能力：作者拿到的是 403，评论不变（防伪令牌取自他自己能打开的页面）
        var page = await site.GetAsync("/admin", site.Author, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var response = await PostAsync(site, site.Author, cookie, [("action", $"approve:{ids.Pending}"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, ids.Pending)).Status);

        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync("/admin/comments", cancellationToken: Ct)).StatusCode);
    }

    private sealed record Seeded(long Post, long Other, long Pending, long Pending2, long Approved, long Spam, long Trashed);

    /// <summary>一篇已发布文章下：访客待审 2（一条是登录用户的已通过）、垃圾 1、回收站 1；另一篇下已通过 1。</summary>
    private static async Task<Seeded> SeedAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
        var post = await SaveContent(contents, new ContentDraft("post") { Title = "秋日登山装备清单", Status = ContentStatus.Published, AuthorId = site.Editor.GetUserId() });
        var other = await SaveContent(contents, new ContentDraft("post") { Title = "川西小环线", Status = ContentStatus.Published, AuthorId = site.Editor.GetUserId() });
        var pending = await Save(comments, new CommentDraft(post) { AuthorName = "王磊", AuthorEmail = "wanglei@example.com", Body = "登山杖选碳纤维还是铝合金？", Status = CommentStatus.Pending });
        var pending2 = await Save(comments, new CommentDraft(post) { AuthorName = "张先生", AuthorEmail = "zhang@example.net", Body = "十一月上山还能露营吗？", Status = CommentStatus.Pending });
        var approved = await Save(comments, new CommentDraft(post) { UserId = site.Author.GetUserId(), Body = "碳纤维轻，但侧向受力容易断。", Status = CommentStatus.Approved });
        var spam = await Save(comments, new CommentDraft(post) { AuthorName = "推广", AuthorEmail = "promo@example.net", Body = "户外装备批发，全网最低价。", Status = CommentStatus.Spam });
        var trashed = await Save(comments, new CommentDraft(post) { AuthorName = "旧访客", AuthorEmail = "old@example.net", Body = "这条已经删掉了。", Status = CommentStatus.Trashed });
        await Save(comments, new CommentDraft(other) { AuthorName = "林间小鹿", AuthorEmail = "xiaolu@example.org", Body = "收藏了，明年秋天去。", Status = CommentStatus.Approved });
        return new Seeded(post, other, pending, pending2, approved, spam, trashed);
    }

    private static async Task<long> SaveContent(IContentStore contents, ContentDraft draft)
    {
        var result = await contents.SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }

    private static async Task<long> Save(ICommentStore comments, CommentDraft draft)
    {
        var result = await comments.SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Comment!.Id;
    }

    private static async Task<Comment> GetAsync(AdminSite site, long id) => (await FindAsync(site, id))!;

    private static async Task<Comment?> FindAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(id, Ct);
    }

    private static async Task<Comment> LatestAsync(AdminSite site, long contentId)
    {
        await using var scope = site.Site.CreateScope();
        var page = await scope.ServiceProvider.GetRequiredService<ICommentStore>()
            .QueryAsync(new CommentQuery { ContentId = contentId, Order = CommentOrder.NewestFirst, PageSize = 1 }, Ct);
        return page.Items[0];
    }

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, ClaimsPrincipal user)
    {
        var page = await site.GetAsync("/admin/comments", user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    /// <summary>提交动作表单：同名多值（<c>ids</c>）自己拼正文，不走字典。</summary>
    private static Task<TestResponse> PostAsync(AdminSite site, ClaimsPrincipal? user, string? cookie, IReadOnlyList<(string Name, string Value)> fields)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (cookie is not null)
        {
            headers["Cookie"] = cookie;
        }

        return site.Site.SendAsync(new TestRequest(Endpoints.CommentActionEndpoints.Path)
        {
            Method = "POST",
            User = user,
            Body = string.Join('&', fields.Select(static f => Uri.EscapeDataString(f.Name) + "=" + Uri.EscapeDataString(f.Value))),
            ContentType = "application/x-www-form-urlencoded",
            Headers = headers,
        }, Ct);
    }

    private static string Flash(TestResponse response) =>
        response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal)) ?? "";

    /// <summary>闪存 cookie 里那句话（URL 编码的 JSON）。</summary>
    private static string FlashText(TestResponse response)
    {
        var raw = Flash(response);
        var value = Uri.UnescapeDataString(raw["np_flash=".Length..].Split(';')[0]);
        return System.Text.Json.JsonDocument.Parse(value).RootElement.GetProperty("text").GetString() ?? "";
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
