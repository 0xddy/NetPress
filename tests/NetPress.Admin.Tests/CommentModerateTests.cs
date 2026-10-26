using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>
/// 评论审核补齐（41 第 5 周）：「恢复」「不是垃圾评论」回到原状态（表单与脚本两条路径）、搜索结果副标题、后台回复记 UA、
/// 编辑评论页的上级评论照嵌套层数筛与核对、审核确认页（comment.php?action=approve|trash|spam|delete）与 ?same=。
/// </summary>
public sealed partial class CommentModerateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 恢复与不是垃圾评论回到原状态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "恢复去哪");
        var approved = await CommentAsync(site, post, "王磊", "通过过的。", CommentStatus.Approved);
        var pending = await CommentAsync(site, post, "张先生", "待审的。", CommentStatus.Pending);
        var born = await CommentAsync(site, post, "旧访客", "建的时候就在回收站里。", CommentStatus.Trashed);
        var other = await CommentAsync(site, post, "林间小鹿", "另一条通过的。", CommentStatus.Approved);
        var (token, cookie) = await CsrfAsync(site);
        Task<TestResponse> Form(params (string Name, string Value)[] fields) =>
            ActionAsync(site, cookie, [.. fields, ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Task<TestResponse> Ajax(params (string Name, string Value)[] fields) => Form([.. fields, ("ajax", "1")]);

        // 没有脚本：移到回收站再点「恢复」（不带 from）→ 回到移进去之前的已批准，而不是一律已批准或一律待审
        await Form(("action", $"trash:{approved}"));
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, approved)).StatusBefore);
        Assert.Contains("untrashed=1", (await Form(("action", $"untrash:{approved}"))).Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, approved)).Status);
        Assert.Null((await GetAsync(site, approved)).StatusBefore);

        // 建的时候就在回收站里（比如被「禁止使用的评论关键字」送进去）：恢复到待审，不会直接公开
        await Form(("action", $"untrash:{born}"));
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, born)).Status);

        // 脚本就地：待审的标垃圾，再「不是垃圾评论」（不带 from）→ 回到待审
        Assert.Contains("\"status\":\"spam\"", (await Ajax(("action", $"spam:{pending}"))).Body, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"pending\"", (await Ajax(("action", $"unspam:{pending}"))).Body, StringComparison.Ordinal);

        // 回收站里标垃圾记下的是 trashed：「不是垃圾评论」回到回收站，再「恢复」就只剩待审（同 WordPress 恢复完就删记录）
        await Form(("action", $"trash:{approved}"));
        await Ajax(("action", $"spam:{approved}"));
        Assert.Equal(CommentStatus.Trashed, (await GetAsync(site, approved)).StatusBefore);
        Assert.Contains("\"status\":\"trashed\"", (await Ajax(("action", $"unspam:{approved}"))).Body, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"pending\"", (await Ajax(("action", $"untrash:{approved}"))).Body, StringComparison.Ordinal);

        // 撤销带来的 from.{id} 优先于记着的（这条记着的是 approved）；别的动作不看 from（以前脚本的路径对什么动作都认）
        await Ajax(("action", $"spam:{other}"));
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, other)).StatusBefore);
        Assert.Contains("\"status\":\"pending\"", (await Ajax(("action", $"unspam:{other}"), ($"from.{other}", "pending"))).Body, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"approved\"", (await Ajax(("action", $"approve:{pending}"), ($"from.{pending}", "spam"))).Body, StringComparison.Ordinal);
        // 不在回收站里的评论点「恢复」：原地不动
        Assert.Contains("\"status\":\"pending\"", (await Ajax(("action", $"untrash:{other}"))).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 搜索时标题后面写搜索结果()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "搜一搜");
        await CommentAsync(site, post, "王磊", "从这个 IP 来的。", CommentStatus.Approved, ip: "203.0.113.7");
        var searched = await site.GetAsync("/admin/comments?q=203.0.113.7", site.Editor, Ct);
        Assert.Contains("<span class=\"pg-comments__subtitle\">搜索结果：<strong>203.0.113.7</strong></span>", searched.Body, StringComparison.Ordinal);
        Assert.Contains("从这个 IP 来的。", searched.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-comments__subtitle", (await site.GetAsync("/admin/comments", site.Editor, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 后台回复记下浏览器用户代理()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "回复一下");
        var parent = await CommentAsync(site, post, "王磊", "问一句。", CommentStatus.Approved);
        var (token, cookie) = await CsrfAsync(site);
        var reply = await ActionAsync(site, cookie, [("action", $"reply:{parent}"), ("body", "答一句。"), ("ajax", "1"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)], ("User-Agent", "AdminBrowser/7.1"));
        using var json = JsonDocument.Parse(reply.Body);
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
        var created = await GetAsync(site, json.RootElement.GetProperty("id").GetInt64());
        Assert.Equal(parent, created.ParentId);
        Assert.Equal("AdminBrowser/7.1", created.AuthorUserAgent);
    }

    [Fact]
    public async Task 上级评论的候选与保存照嵌套层数()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        await SaveDiscussionAsync(site, new DiscussionSettings { ThreadDepth = 3 });
        var post = await PostAsync(site, "三层");
        var top = await CommentAsync(site, post, "王磊", "第一层。", CommentStatus.Approved);
        var target = await CommentAsync(site, post, "张先生", "第二层，要挪的这条。", CommentStatus.Approved, parent: top);
        var reply = await CommentAsync(site, post, "林间小鹿", "第三层，跟着挪。", CommentStatus.Approved, parent: target);
        var sibling = await CommentAsync(site, post, "旅人", "第二层的另一条。", CommentStatus.Approved, parent: top);
        var other = await CommentAsync(site, post, "推广", "另一条第一层。", CommentStatus.Approved);

        // 这条连同回复高 2：只有第一层的能当上级（1 + 2 ≤ 3），第二层的 sibling 不列（2 + 2 > 3）
        var page = (await site.GetAsync(AdminPaths.CommentEdit(target), site.Editor, Ct)).Body;
        Assert.Contains("data-np-cedit-parent", page, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{top}\"", page, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{other}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{sibling}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{reply}\"", page, StringComparison.Ordinal);
        // 第三层那条高 1：第二层的都能当上级
        Assert.Contains($"<option value=\"{sibling}\"", (await site.GetAsync(AdminPaths.CommentEdit(reply), site.Editor, Ct)).Body, StringComparison.Ordinal);

        // 硬挪过去：WordPress 的原话，上级不变
        var rejected = await SaveEditAsync(site, target, ("parent", sibling.ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains(CommentEditService.TooDeepMessage, rejected.Body, StringComparison.Ordinal);
        Assert.Equal(top, (await GetAsync(site, target)).ParentId);

        // 挪到另一条第一层下面：放得下
        Assert.Equal(StatusCodes.Status302Found, (await SaveEditAsync(site, target, ("parent", other.ToString(CultureInfo.InvariantCulture)))).StatusCode);
        Assert.Equal(other, (await GetAsync(site, target)).ParentId);
    }

    [Fact]
    public async Task 嵌套关着时不画编辑也不能换上级()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "不嵌套");
        var top = await CommentAsync(site, post, "王磊", "顶层。", CommentStatus.Approved);
        var target = await CommentAsync(site, post, "张先生", "以前嵌套时回的。", CommentStatus.Approved, parent: top);
        var other = await CommentAsync(site, post, "林间小鹿", "另一条顶层。", CommentStatus.Approved);
        await SaveDiscussionAsync(site, new DiscussionSettings { ThreadDepth = 1 });

        // 「回复给：」照旧，没有「编辑」与下拉
        var page = (await site.GetAsync(AdminPaths.CommentEdit(target), site.Editor, Ct)).Body;
        Assert.Matches("回复给：<b><a [^>]*>王磊</a></b>", page);
        Assert.DoesNotContain("data-np-cedit-parent", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"parent\"", page, StringComparison.Ordinal);

        // 表单里没有 parent：保存不动上级
        Assert.Equal(StatusCodes.Status302Found, (await SaveEditAsync(site, target)).StatusCode);
        Assert.Equal(top, (await GetAsync(site, target)).ParentId);

        // 伪造的 parent：WordPress 的原话
        var forged = await SaveEditAsync(site, target, ("parent", other.ToString(CultureInfo.InvariantCulture)));
        Assert.Contains(CommentEditService.ThreadingDisabledMessage, forged.Body, StringComparison.Ordinal);
        Assert.Equal("由于嵌套评论已禁用，因此无法更改评论的上级。", CommentEditService.ThreadingDisabledMessage);
        Assert.Equal(top, (await GetAsync(site, target)).ParentId);
    }

    [Fact]
    public async Task 审核确认页照WordPress()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "秋日登山装备清单");
        var parent = await CommentAsync(site, post, "王磊", "登山杖选哪种？", CommentStatus.Approved);
        var pending = await CommentAsync(site, post, "张先生", "十一月上山还能露营吗？", CommentStatus.Pending, url: "zhang.example.net", parent: parent);
        var trashed = await CommentAsync(site, post, "旧访客", "这条已经删掉了。", CommentStatus.Trashed);
        var spam = await CommentAsync(site, post, "推广", "户外装备批发。", CommentStatus.Spam);

        // 待审的「批准」：只有警告，没有「此评论当前……」；表照 comment-ays 的行序
        var approve = await site.GetAsync(AdminPaths.CommentModerate(pending, "approve"), site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, approve.StatusCode);
        var html = approve.Body;
        Assert.Contains("<title>审核评论 · ", html, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"np-h1\">审核评论</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<strong>注意：</strong> 您正在批准以下评论：", html, StringComparison.Ordinal);
        Assert.DoesNotContain("此评论当前", html, StringComparison.Ordinal);
        // 「提交在」是 comment.php 不带上下文的「Submitted on」（列表表头那个带 column name 上下文，才是「提交于」）
        Assert.True(Order(html, ">作者<", ">张先生<", ">邮箱<", "guest@example.com", ">网址<", "href=\"http://zhang.example.net\"", ">回复至<", ">提交在<", ">评论<", "十一月上山还能露营吗？"));
        Assert.DoesNotContain(">提交于<", html, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/admin/content/post/{post}\">秋日登山装备清单</a>", html, StringComparison.Ordinal);
        Assert.Matches($" \\| 回复给 <a href=\"[^\"]+#comment-{parent}\"[^>]*>王磊</a>。", html);
        Assert.Matches("\\d{4}-\\d{2}-\\d{2} (上午|下午)\\d{1,2}:\\d{2}", html);
        Assert.Contains($"<a href=\"/admin/comments/{pending}\">编辑</a>", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"action\" value=\"approve:{pending}\">批准评论</button>", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"returnUrl\" value=\"/admin/comments?content={post}\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/comments\">取消</a>", html, StringComparison.Ordinal);

        // 已批准的「移动至回收站」「标记为垃圾评论」：先说它眼下已获准；做完回到评论列表
        var trash = (await site.GetAsync(AdminPaths.CommentModerate(parent, "trash"), site.Editor, Ct)).Body;
        Assert.Contains("此评论当前已获准。", trash, StringComparison.Ordinal);
        Assert.Contains("<strong>注意：</strong> 您将移动以下评论到回收站：", trash, StringComparison.Ordinal);
        Assert.Contains($"value=\"trash:{parent}\">移动至回收站</button>", trash, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/comments\"", trash, StringComparison.Ordinal);
        Assert.Matches($"<a href=\"[^\"]+#comment-{parent}\"[^>]*>\\d{{4}}-", trash);
        var spamIt = (await site.GetAsync(AdminPaths.CommentModerate(parent, "spam"), site.Editor, Ct)).Body;
        Assert.Contains("您将标记以下评论为垃圾评论：", spamIt, StringComparison.Ordinal);
        Assert.Contains($"value=\"spam:{parent}\">标记为垃圾评论</button>", spamIt, StringComparison.Ordinal);

        // 垃圾的「永久删除」、回收站里的「批准」
        var delete = (await site.GetAsync(AdminPaths.CommentModerate(spam, "delete"), site.Editor, Ct)).Body;
        Assert.Contains("此评论当前已被标记为垃圾评论。", delete, StringComparison.Ordinal);
        Assert.Contains("您将删除以下评论：", delete, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{spam}\">永久删除评论</button>", delete, StringComparison.Ordinal);
        Assert.Contains("此评论当前在回收站中。", (await site.GetAsync(AdminPaths.CommentModerate(trashed, "approve"), site.Editor, Ct)).Body, StringComparison.Ordinal);

        // 不认识的动作、不存在的评论 404；没有审核能力 403
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(AdminPaths.CommentModerate(pending, "bogus"), site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(AdminPaths.CommentModerate(987654, "approve"), site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(AdminPaths.CommentModerate(pending, "approve"), site.Author, Ct)).StatusCode);
    }

    [Fact]
    public async Task 审核确认页提交与已是那个状态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "确认一下");
        var pending = await CommentAsync(site, post, "张先生", "批准我。", CommentStatus.Pending);
        var trashed = await CommentAsync(site, post, "旧访客", "已经在回收站里。", CommentStatus.Trashed);

        // 主按钮提交到评论动作端点：批准后回到这篇内容的评论列表，带 approved=1
        var page = await site.GetAsync(AdminPaths.CommentModerate(pending, "approve"), site.Editor, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var done = await ActionAsync(site, cookie, [("action", $"approve:{pending}"), ("returnUrl", $"/admin/comments?content={post}"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, done.StatusCode);
        Assert.Contains("approved=1", done.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Contains($"content={post}", done.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, pending)).Status);

        // 再批准一次：直接回到列表 ?same=ID，那边说一句并给「编辑评论」
        var same = await site.GetAsync(AdminPaths.CommentModerate(pending, "approve"), site.Editor, Ct);
        Assert.Equal(StatusCodes.Status302Found, same.StatusCode);
        Assert.Equal($"/admin/comments?same={pending}", LocationOf(same));
        var list = (await site.GetAsync(LocationOf(same), site.Editor, Ct)).Body;
        Assert.Contains($"此条评论已获准过了。 <a href=\"/admin/comments/{pending}\">编辑评论</a>", list, StringComparison.Ordinal);

        // 回收站里的再移到回收站：「查看回收站」
        var again = await site.GetAsync(AdminPaths.CommentModerate(trashed, "trash"), site.Editor, Ct);
        var trashList = (await site.GetAsync(LocationOf(again), site.Editor, Ct)).Body;
        Assert.Contains("此条评论已在回收站中。 <a href=\"/admin/comments?status=trashed\">查看回收站</a>", trashList, StringComparison.Ordinal);

        // 所属内容在回收站里：整页只有一句话
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var content = (await contents.GetAsync(post, Ct))!;
            Assert.False((await contents.SaveAsync(content.ToDraft() with { Status = ContentStatus.Trashed }, Ct)).Vetoed);
        }

        var blocked = (await site.GetAsync(AdminPaths.CommentModerate(pending, "trash"), site.Editor, Ct)).Body;
        Assert.Contains(CommentEditService.ContentTrashedMessage, blocked, StringComparison.Ordinal);
        Assert.DoesNotContain("移动至回收站</button>", blocked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 审核确认页删除不在回收站的只移到回收站()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var post = await PostAsync(site, "删不掉");
        var pending = await CommentAsync(site, post, "张先生", "待审的，点了永久删除。", CommentStatus.Pending);
        var approved = await CommentAsync(site, post, "王磊", "已批准的，点了永久删除。", CommentStatus.Approved);
        var spam = await CommentAsync(site, post, "推广", "垃圾的，真删。", CommentStatus.Spam);

        // 同 wp_delete_comment()（不带 $force_delete）：页面照旧是删除的那句与按钮，提交上去只移到回收站，「恢复」回得去
        foreach (var (id, before) in new[] { (pending, CommentStatus.Pending), (approved, CommentStatus.Approved) })
        {
            var page = await site.GetAsync(AdminPaths.CommentModerate(id, "delete"), site.Editor, Ct);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            Assert.Contains("<strong>注意：</strong> 您将删除以下评论：", page.Body, StringComparison.Ordinal);
            Assert.Contains($"value=\"trash:{id}\">永久删除评论</button>", page.Body, StringComparison.Ordinal);
            var done = await SubmitModerateAsync(site, page);
            Assert.Equal(StatusCodes.Status302Found, done.StatusCode);
            Assert.Contains("trashed=1", done.Headers.Location.ToString(), StringComparison.Ordinal);
            var trashed = await GetAsync(site, id);
            Assert.Equal(CommentStatus.Trashed, trashed.Status);
            Assert.Equal(before, trashed.StatusBefore);
        }

        // 垃圾的（回收站里的同样）才真删
        var spamPage = await site.GetAsync(AdminPaths.CommentModerate(spam, "delete"), site.Editor, Ct);
        Assert.Contains($"value=\"delete:{spam}\">永久删除评论</button>", spamPage.Body, StringComparison.Ordinal);
        Assert.Contains("deleted=1", (await SubmitModerateAsync(site, spamPage)).Headers.Location.ToString(), StringComparison.Ordinal);
        await using var scope = site.Site.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(spam, Ct));
    }

    /// <summary>照审核确认页上的表单原样提交（主按钮的动作、returnUrl、防伪令牌都取页面上的）。</summary>
    private static Task<TestResponse> SubmitModerateAsync(AdminSite site, TestResponse page)
    {
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return ActionAsync(site, cookie,
        [
            ("action", SubmitPattern().Match(page.Body).Groups[1].Value),
            ("returnUrl", ReturnUrlPattern().Match(page.Body).Groups[1].Value),
            ("__RequestVerificationToken", TokenPattern().Match(page.Body).Groups[1].Value),
        ]);
    }

    /// <summary>几段文字在页面里按这个顺序出现。</summary>
    private static bool Order(string html, params string[] parts)
    {
        var at = 0;
        foreach (var part in parts)
        {
            at = html.IndexOf(part, at, StringComparison.Ordinal);
            if (at < 0)
            {
                Assert.Fail($"没找到（或顺序不对）：{part}");
            }

            at += part.Length;
        }

        return true;
    }

    private static async Task<long> PostAsync(AdminSite site, string title)
    {
        await using var scope = site.Site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IContentStore>()
            .SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Published, AuthorId = site.Editor.GetUserId() }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }

    private static async Task<long> CommentAsync(AdminSite site, long post, string name, string body, string status, string? url = null, long? parent = null, string? ip = null)
    {
        await using var scope = site.Site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommentStore>()
            .SaveAsync(new CommentDraft(post) { AuthorName = name, AuthorEmail = "guest@example.com", AuthorUrl = url, Body = body, Status = status, ParentId = parent, IpAddress = ip }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Comment!.Id;
    }

    private static async Task<Comment> GetAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(id, Ct))!;
    }

    private static async Task SaveDiscussionAsync(AdminSite site, DiscussionSettings settings)
    {
        await using var scope = site.Site.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(settings, Ct);
    }

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site)
    {
        var page = await site.GetAsync("/admin/comments", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    /// <summary>以编辑身份提交评论动作端点（同名多值自己拼正文）。</summary>
    private static Task<TestResponse> ActionAsync(AdminSite site, string cookie, IReadOnlyList<(string Name, string Value)> fields, params (string Name, string Value)[] headers)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        foreach (var (name, value) in headers)
        {
            all[name] = value;
        }

        return site.Site.SendAsync(new TestRequest(Endpoints.CommentActionEndpoints.Path)
        {
            Method = "POST",
            User = site.Editor,
            Body = string.Join('&', fields.Select(static f => Uri.EscapeDataString(f.Name) + "=" + Uri.EscapeDataString(f.Value))),
            ContentType = "application/x-www-form-urlencoded",
            Headers = all,
        }, Ct);
    }

    /// <summary>在编辑评论页上原样提交（正文、作者、状态取页面上的值），另加几项。</summary>
    private static async Task<TestResponse> SaveEditAsync(AdminSite site, long id, params (string Name, string Value)[] extra)
    {
        var page = await site.GetAsync(AdminPaths.CommentEdit(id), site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var comment = await GetAsync(site, id);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var fields = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", TokenPattern().Match(page.Body).Groups[1].Value),
            new("version", VersionPattern().Match(page.Body).Groups[1].Value),
            new("authorName", comment.AuthorName),
            new("authorEmail", comment.AuthorEmail ?? ""),
            new("content", comment.Body),
            new("status", comment.Status),
        };
        if (HandlerPattern().Match(page.Body) is { Success: true } handler)
        {
            fields.Add(new KeyValuePair<string, string>("_handler", handler.Groups[1].Value));
        }

        fields.AddRange(extra.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return await site.FormAsync(AdminPaths.CommentEdit(id), fields, site.Editor, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
    }

    /// <summary>Location 头的路径与查询串（Blazor 的跳转给绝对地址）。</summary>
    private static string LocationOf(TestResponse response)
    {
        var location = response.Headers.Location.ToString();
        return Uri.TryCreate(location, UriKind.Absolute, out var uri) ? uri.PathAndQuery + uri.Fragment : location;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();

    [GeneratedRegex("name=\"version\" value=\"([0-9]+)\"")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("type=\"submit\"[^>]*name=\"action\" value=\"([^\"]+)\"")]
    private static partial Regex SubmitPattern();

    [GeneratedRegex("name=\"returnUrl\" value=\"([^\"]+)\"")]
    private static partial Regex ReturnUrlPattern();
}
