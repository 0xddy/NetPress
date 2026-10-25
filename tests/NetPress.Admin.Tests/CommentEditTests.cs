using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>编辑评论页（照 WordPress comment.php?action=editcomment）：作者 / 正文 / 「保存」框的渲染、上级评论的候选、保存（正文、状态、提交时间、上级、访客作者）、更新后跳回哪里、登录用户的作者只读、校验、并发冲突、回收站、能力。</summary>
public sealed partial class CommentEditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 打开编辑页看到作者正文与保存框()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Referer"] = "http://localhost/admin/comments?status=approved&approved=1" };
        var response = await site.GetAsync(Path(ids.Target), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<title>编辑评论 · ", html, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"np-h1\">编辑评论</h1>", html, StringComparison.Ordinal);

        // 已批准：「固定链接：」是前台这条评论的完整网址
        Assert.Contains("<strong>固定链接：</strong>", html, StringComparison.Ordinal);
        Assert.Matches($"<a href=\"https?://[^\"]+#comment-{ids.Target}\"", html);

        // 作者：访客评论三项可改，显示名称自动聚焦；邮箱与网址等宽
        Assert.Contains("name=\"authorName\" value=\"张先生\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"authorEmail\" value=\"zhang@example.net\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"authorUrl\" value=\"http://zhang.example.net\"", html, StringComparison.Ordinal);
        Assert.Matches("id=\"np-comment-name\"[^>]*autofocus", html);
        Assert.Contains("class=\"np-input np-input--mono\" id=\"np-comment-email\"", html, StringComparison.Ordinal);
        Assert.Contains(">碎石坡多的话铝合金更放心。</textarea>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-qt=\"np-comment-content\"", html, StringComparison.Ordinal);

        // 「保存」框：状态单选、提交于（年月日时分）、回应给（能编辑内容时链到编辑页）、回复给（上级评论的链接）
        Assert.Contains("状态： <strong>已批准</strong>", html, StringComparison.Ordinal);
        Assert.Matches("name=\"status\" value=\"approved\" checked", html);
        Assert.Contains("name=\"status\" value=\"pending\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"status\" value=\"spam\"", html, StringComparison.Ordinal);
        Assert.Matches("提交于：<b>\\d{4} 年 \\d{1,2} 月 \\d{1,2} 日 \\d{2}:\\d{2}</b>", html);
        Assert.Contains("name=\"aa\"", html, StringComparison.Ordinal);
        Assert.Contains("data-text=\"10 月\"", html, StringComparison.Ordinal);
        Assert.Contains($"回应给：<b><a href=\"/admin/content/post/{ids.Post}\">秋日登山装备清单</a></b>", html, StringComparison.Ordinal);
        Assert.Matches($"回复给：<b><a href=\"https?://[^\"]+#comment-{ids.Parent}\" data-enhance-nav=\"false\">王磊</a></b>", html);

        // 上级评论的候选：同一篇下已批准的（这条已批准），不含自己与自己的回复、待审、垃圾、别的内容下的；摘要按字取 20 个
        Assert.Contains("<option value=\"0\">无（顶级评论）</option>", html, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{ids.Parent}\" data-author=\"王磊\" selected>王磊: 登山杖选碳纤维还是铝合金？我平时走碎石坡…</option>", html, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{ids.Member}\" data-author=\"author显示名\">author显示名: 碳纤维轻，但侧向受力容易断。</option>", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{ids.Target}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{ids.Reply}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{ids.Pending}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{ids.Spam}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{ids.Elsewhere}\"", html, StringComparison.Ordinal);

        // 底部：移动至回收站（另一张表单，回到点进来的那一页，去掉上一次的提示参数）+ 更新；从哪来的记在 referredby
        Assert.Contains($"form=\"np-comment-trash\" name=\"action\" value=\"trash:{ids.Target}\">移动至回收站</button>", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/admin/_actions/comments\" id=\"np-comment-trash\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/comments?status=approved\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"referredby\" value=\"/admin/comments?status=approved&amp;approved=1\"", html, StringComparison.Ordinal);
        Assert.Contains(">更新</button>", html, StringComparison.Ordinal);

        // 待审的评论：没有「固定链接」；上级的候选连同待审的一起列出
        var pending = await site.GetAsync(Path(ids.Pending), site.Editor, Ct);
        Assert.DoesNotContain("固定链接：", pending.Body, StringComparison.Ordinal);
        Assert.Contains("回复给：<b>无</b>", pending.Body, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{ids.Target}\"", pending.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/comments?content=" + ids.Post.ToString(CultureInfo.InvariantCulture) + "\"", pending.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 保存访客评论的正文状态时间上级与作者()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var before = await GetAsync(site, ids.Target);
        var (fields, headers) = await FormAsync(
            site,
            ids.Target,
            ("authorName", "张磊"),
            ("authorEmail", "zhanglei@example.com"),
            ("authorUrl", "trail.example.org"),
            ("content", "<strong>碎石坡</strong>多的话铝合金更放心。"),
            ("status", CommentStatus.Pending),
            ("aa", "2025"),
            ("mm", "03"),
            ("jj", "5"),
            ("hh", "7"),
            ("mn", "03"),
            ("parent", ids.Member.ToString(CultureInfo.InvariantCulture)),
            ("referredby", "/admin/comments?status=approved&approved=1&ids=9"));
        var saved = await site.FormAsync(Path(ids.Target), fields, site.Editor, headers, Ct);
        Redirected(saved);
        // 同 WordPress：回到点进来的那一页的这一条，不出提示
        Assert.Equal($"/admin/comments?status=approved#comment-{ids.Target}", LocationOf(saved));
        Assert.DoesNotContain(saved.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));

        var after = await GetAsync(site, ids.Target);
        Assert.Equal("张磊", after.AuthorName);
        Assert.Equal("zhanglei@example.com", after.AuthorEmail);
        Assert.Equal("http://trail.example.org", after.AuthorUrl);
        Assert.Equal("<strong>碎石坡</strong>多的话铝合金更放心。", after.Body);
        Assert.Equal(CommentStatus.Pending, after.Status);
        Assert.Equal(ids.Member, after.ParentId);
        // 提交时间按站点时区改成 2025-03-05 07:03，秒取原来的
        var (local, original) = await LocalAsync(site, after.CreatedAt, before.CreatedAt);
        Assert.Equal("2025-03-05 07:03", local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        Assert.Equal(original.Second, local.Second);
    }

    [Fact]
    public async Task 没有来源时回到这篇内容的评论列表且没改的时间不动()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var before = await GetAsync(site, ids.Target);
        var page = await site.GetAsync(Path(ids.Target), site.Editor, Ct);
        Assert.DoesNotContain("name=\"referredby\"", page.Body, StringComparison.Ordinal);
        var date = DateFields().Match(page.Body);
        Assert.True(date.Success);

        // 时分写成不补零的「7」与打开时的「07」算一样（同 WordPress 按值比）；上级改成顶级评论
        var (fields, headers) = await FormAsync(
            site,
            ids.Target,
            ("authorName", "张先生"),
            ("authorEmail", "zhang@example.net"),
            ("authorUrl", ""),
            ("content", "碎石坡多的话铝合金更放心。"),
            ("status", CommentStatus.Approved),
            ("aa", date.Groups["aa"].Value),
            ("mm", date.Groups["mm"].Value),
            ("jj", date.Groups["jj"].Value),
            ("hh", int.Parse(date.Groups["hh"].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)),
            ("mn", date.Groups["mn"].Value),
            ("parent", "0"));
        var saved = await site.FormAsync(Path(ids.Target), fields, site.Editor, headers, Ct);
        Redirected(saved);
        Assert.Equal($"/admin/comments?content={ids.Post}#comment-{ids.Target}", LocationOf(saved));

        var after = await GetAsync(site, ids.Target);
        Assert.Equal(before.CreatedAt, after.CreatedAt);
        Assert.Null(after.ParentId);
        Assert.Null(after.AuthorUrl);
        Assert.Equal(before.Version + 1, after.Version);
    }

    [Fact]
    public async Task 登录用户的评论作者只读并跟着账户走()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var page = await site.GetAsync(Path(ids.Member), site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Matches("id=\"np-comment-name\" value=\"author显示名\"[^>]*readonly", page.Body);
        Assert.Matches("id=\"np-comment-email\" value=\"author@example.com\"[^>]*readonly", page.Body);
        Assert.DoesNotContain("name=\"authorName\"", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"authorEmail\"", page.Body, StringComparison.Ordinal);

        // 伪造的作者字段不起作用；正文照改
        var (fields, headers) = await FormAsync(site, ids.Member, ("authorName", "冒名"), ("authorEmail", "fake@example.com"), ("content", "碳纤维轻，但侧向受力容易断，选铝合金。"), ("status", CommentStatus.Approved));
        var saved = await site.FormAsync(Path(ids.Member), fields, site.Editor, headers, Ct);
        Redirected(saved);
        var after = await GetAsync(site, ids.Member);
        Assert.Equal("author显示名", after.AuthorName);
        Assert.Equal("author@example.com", after.AuthorEmail);
        Assert.Equal("碳纤维轻，但侧向受力容易断，选铝合金。", after.Body);
    }

    [Fact]
    public async Task 不合法的字段与时间回到页面并留住填过的值()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var before = await GetAsync(site, ids.Target);
        var (fields, headers) = await FormAsync(
            site,
            ids.Target,
            ("authorName", " "),
            ("authorEmail", "not-an-email"),
            ("authorUrl", "ftp://files.example.net"),
            ("content", "  "),
            ("status", CommentStatus.Approved),
            ("aa", "2025"),
            ("mm", "02"),
            ("jj", "30"),
            ("hh", "10"),
            ("mn", "00"));
        var rejected = await site.FormAsync(Path(ids.Target), fields, site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        var html = rejected.Body;
        Assert.Contains("np-errsum", html, StringComparison.Ordinal);
        Assert.Contains("填显示名称。", html, StringComparison.Ordinal);
        Assert.Contains("邮箱不合法。", html, StringComparison.Ordinal);
        Assert.Contains("网址不合法。", html, StringComparison.Ordinal);
        Assert.Contains("请输入您的评论文字。", html, StringComparison.Ordinal);
        Assert.Contains("提交时间无效。", html, StringComparison.Ordinal);
        Assert.Contains("value=\"not-an-email\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"ftp://files.example.net\"", html, StringComparison.Ordinal);
        Assert.Matches("id=\"np-comment-email\"[^>]*aria-invalid=\"true\"", html);
        // 日期面板展开、五个框标红，填过的 2 月 30 日还在
        Assert.Contains("pg-cedit__date is-invalid", html, StringComparison.Ordinal);
        Assert.Matches("data-np-cedit-date open", html);
        Assert.Contains("name=\"jj\" value=\"30\"", html, StringComparison.Ordinal);
        Assert.Equal(before, await GetAsync(site, ids.Target));
    }

    [Fact]
    public async Task 上级评论照WordPress核对()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        async Task<string> TryParent(long parent, string status = CommentStatus.Approved)
        {
            var (fields, headers) = await FormAsync(site, ids.Target, ("authorName", "张先生"), ("authorEmail", "zhang@example.net"), ("content", "碎石坡多的话铝合金更放心。"), ("status", status), ("parent", parent.ToString(CultureInfo.InvariantCulture)));
            var response = await site.FormAsync(Path(ids.Target), fields, site.Editor, headers, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            // 没通过时「回复给」的面板展开着，选中的是填过的那条
            Assert.Matches("data-np-cedit-parent open", response.Body);
            return response.Body;
        }

        Assert.Contains("评论不能是对其本身的回复。", await TryParent(ids.Target), StringComparison.Ordinal);
        Assert.Contains("评论不能是对其自己的回复之一的回复。", await TryParent(ids.Reply), StringComparison.Ordinal);
        Assert.Contains("无效上级评论。", await TryParent(ids.Spam), StringComparison.Ordinal);
        Assert.Contains("无效上级评论。", await TryParent(ids.Elsewhere), StringComparison.Ordinal);
        // 已批准的评论只能挂在已批准的下面；改成待审就可以挂到待审的下面
        Assert.Contains("无效上级评论。", await TryParent(ids.Pending), StringComparison.Ordinal);
        Assert.Equal(ids.Parent, (await GetAsync(site, ids.Target)).ParentId);

        var (fields, headers) = await FormAsync(site, ids.Target, ("authorName", "张先生"), ("authorEmail", "zhang@example.net"), ("content", "碎石坡多的话铝合金更放心。"), ("status", CommentStatus.Pending), ("parent", ids.Pending.ToString(CultureInfo.InvariantCulture)));
        Redirected(await site.FormAsync(Path(ids.Target), fields, site.Editor, headers, Ct));
        var moved = await GetAsync(site, ids.Target);
        Assert.Equal(ids.Pending, moved.ParentId);
        Assert.Equal(CommentStatus.Pending, moved.Status);
    }

    [Fact]
    public async Task 打开后被人改过就不覆盖()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var (fields, headers) = await FormAsync(site, ids.Target, ("authorName", "张先生"), ("authorEmail", "zhang@example.net"), ("content", "我这版。"), ("status", CommentStatus.Approved));
        await using (var scope = site.Site.CreateScope())
        {
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            var current = (await comments.GetAsync(ids.Target, Ct))!;
            Assert.False((await comments.SaveAsync(current.ToDraft() with { Body = "别人那版。" }, Ct)).Vetoed);
        }

        var rejected = await site.FormAsync(Path(ids.Target), fields, site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("这条评论刚被人改过，重新打开再试。", rejected.Body, StringComparison.Ordinal);
        Assert.Equal("别人那版。", (await GetAsync(site, ids.Target)).Body);
    }

    [Fact]
    public async Task 移动至回收站回到来的那一页并能撤销()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Referer"] = "http://localhost/admin/comments?status=approved" };
        var page = await site.GetAsync(Path(ids.Target), site.Editor, headers, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var trashed = await site.Site.SendAsync(new TestRequest(Endpoints.CommentActionEndpoints.Path)
        {
            Method = "POST",
            User = site.Editor,
            Body = $"action=trash%3A{ids.Target}&returnUrl={Uri.EscapeDataString("/admin/comments?status=approved")}&__RequestVerificationToken={Uri.EscapeDataString(token)}",
            ContentType = "application/x-www-form-urlencoded",
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
        }, Ct);
        Assert.Equal(StatusCodes.Status302Found, trashed.StatusCode);
        Assert.StartsWith("/admin/comments?", trashed.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Contains("trashed=1", trashed.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Contains("status=approved", trashed.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Trashed, (await GetAsync(site, ids.Target)).Status);
    }

    [Fact]
    public async Task 评论或内容在回收站里只显示一句话()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var trashed = await site.GetAsync(Path(ids.Trashed), site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, trashed.StatusCode);
        Assert.Contains(CommentEditService.TrashedMessage, trashed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-comment\"", trashed.Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var post = (await contents.GetAsync(ids.Post, Ct))!;
            Assert.False((await contents.SaveAsync(post.ToDraft() with { Status = ContentStatus.Trashed }, Ct)).Vetoed);
        }

        var inTrash = await site.GetAsync(Path(ids.Target), site.Editor, Ct);
        Assert.Contains(CommentEditService.ContentTrashedMessage, inTrash.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-comment\"", inTrash.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有审核能力打不开且不存在的是404()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var forbidden = await site.GetAsync(Path(ids.Target), site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Contains("没有权限打开这一页", forbidden.Body, StringComparison.Ordinal);
        Assert.Contains("编辑评论", forbidden.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("碎石坡多的话铝合金更放心。", forbidden.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(Path(ids.Target), site.Subscriber, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(Path(987654), site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync(Path(ids.Target), site.Admin, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("登山杖选碳纤维还是铝合金？", "登山杖选碳纤维还是铝合金？")]
    [InlineData("<em>一二三四五</em>\n六七八九十  一二三四五六七八九十一", "一二三四五 六七八九十 一二三四五六七八…")]
    [InlineData("A &amp; B", "A & B")]
    public void 选项摘要按字取二十个连空格算在内(string body, string expected) => Assert.Equal(expected, CommentEditService.Excerpt(body));

    private sealed record Seeded(long Post, long Other, long Parent, long Target, long Reply, long Member, long Pending, long Spam, long Trashed, long Elsewhere);

    private static string Path(long id) => AdminPaths.CommentEdit(id);

    private static async Task<Seeded> SeedAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
        var post = await SaveContent(contents, new ContentDraft("post") { Title = "秋日登山装备清单", Status = ContentStatus.Published, AuthorId = site.Editor.GetUserId() });
        var other = await SaveContent(contents, new ContentDraft("post") { Title = "川西小环线", Status = ContentStatus.Published, AuthorId = site.Editor.GetUserId() });
        var parent = await Save(comments, new CommentDraft(post) { AuthorName = "王磊", AuthorEmail = "wanglei@example.com", Body = "登山杖选碳纤维还是铝合金？我平时走碎石坡比较多。", Status = CommentStatus.Approved });
        var target = await Save(comments, new CommentDraft(post) { ParentId = parent, AuthorName = "张先生", AuthorEmail = "zhang@example.net", AuthorUrl = "zhang.example.net", Body = "碎石坡多的话铝合金更放心。", Status = CommentStatus.Approved });
        var reply = await Save(comments, new CommentDraft(post) { ParentId = target, AuthorName = "林间小鹿", AuthorEmail = "xiaolu@example.org", Body = "同意。", Status = CommentStatus.Approved });
        var member = await Save(comments, new CommentDraft(post) { UserId = site.Author.GetUserId(), Body = "碳纤维轻，但侧向受力容易断。", Status = CommentStatus.Approved });
        var pending = await Save(comments, new CommentDraft(post) { AuthorName = "旅人", AuthorEmail = "trip@example.net", Body = "十一月上山还能露营吗？", Status = CommentStatus.Pending });
        var spam = await Save(comments, new CommentDraft(post) { AuthorName = "推广", AuthorEmail = "promo@example.net", Body = "户外装备批发，全网最低价。", Status = CommentStatus.Spam });
        var trashed = await Save(comments, new CommentDraft(post) { AuthorName = "旧访客", AuthorEmail = "old@example.net", Body = "这条已经删掉了。", Status = CommentStatus.Trashed });
        var elsewhere = await Save(comments, new CommentDraft(other) { AuthorName = "林间小鹿", AuthorEmail = "xiaolu@example.org", Body = "收藏了，明年秋天去。", Status = CommentStatus.Approved });
        return new Seeded(post, other, parent, target, reply, member, pending, spam, trashed, elsewhere);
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

    private static async Task<Comment> GetAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(id, Ct))!;
    }

    /// <summary>换算到站点时区（同页面上的「提交于」）。</summary>
    private static async Task<(DateTimeOffset Local, DateTimeOffset Original)> LocalAsync(AdminSite site, DateTimeOffset value, DateTimeOffset original)
    {
        await using var scope = site.Site.CreateScope();
        var clock = scope.ServiceProvider.GetRequiredService<AdminClock>();
        return (clock.Local(value), clock.Local(original));
    }

    /// <summary>打开编辑页取防伪令牌、表单名与版本号，再拼上要提交的字段。</summary>
    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(AdminSite site, long id, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path(id), site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token) };
        if (handler.Length > 0)
        {
            list.Add(new KeyValuePair<string, string>("_handler", handler));
        }

        list.Add(new KeyValuePair<string, string>("version", VersionPattern().Match(page.Body).Groups[1].Value));
        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    /// <summary>Location 头的路径、查询串与片段（Blazor 的跳转给绝对地址）。</summary>
    private static string LocationOf(TestResponse response)
    {
        var location = response.Headers.Location.ToString();
        return Uri.TryCreate(location, UriKind.Absolute, out var uri) ? uri.PathAndQuery + uri.Fragment : location;
    }

    /// <summary>断言是 302；不是就把页面上的错误汇总带进失败信息。</summary>
    private static void Redirected(TestResponse response)
    {
        if (response.StatusCode == StatusCodes.Status302Found)
        {
            return;
        }

        var summary = Regex.Match(response.Body, "<ul class=\"np-errsum__list\">(.*?)</ul>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Fail($"期望 302，实际 {response.StatusCode}：{Regex.Replace(summary, "<[^>]+>", " ").Trim()}");
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex("name=\"version\" value=\"([0-9]+)\"")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("name=\"aa\" value=\"(?<aa>\\d+)\"[\\s\\S]*?<option value=\"(?<mm>\\d+)\" data-text=\"[^\"]+\" selected[\\s\\S]*?name=\"jj\" value=\"(?<jj>\\d+)\"[\\s\\S]*?name=\"hh\" value=\"(?<hh>\\d+)\"[\\s\\S]*?name=\"mn\" value=\"(?<mn>\\d+)\"")]
    private static partial Regex DateFields();
}
