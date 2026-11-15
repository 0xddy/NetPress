using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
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

/// <summary>评论页（照 WordPress edit-comments.php）：状态计数、筛选、搜索与行内回复；表单与脚本的审核操作；所属内容的编辑和查看链接按权限显示。</summary>
public sealed partial class CommentsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 列表筛选能力与行内回复()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);

        // —— 步骤：编辑看到全部评论与状态计数 ——
        var response = await site.GetAsync("/admin/comments", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">评论</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>评论 · ", html, StringComparison.Ordinal);

        // 视图链接：全部 = 待审 + 已批准（同 WordPress，不含垃圾与回收站）
        Assert.Contains("全部<span class=\"np-views__count\">（4）</span>", html, StringComparison.Ordinal);
        Assert.Contains("待审<span class=\"np-views__count\">（2）</span>", html, StringComparison.Ordinal);
        Assert.Contains("已批准<span class=\"np-views__count\">（2）</span>", html, StringComparison.Ordinal);
        Assert.Contains("垃圾<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("回收站<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);

        // 行（照 WordPress column_author / column_comment）：粗体名字，下面网址（去掉协议与末尾斜杠）、邮箱各占一行，名字不链到资料页；
        // 正文按 wpautop 成段；回复至（内容的编辑页、评论数气泡）
        Assert.Contains("<strong class=\"pg-comments__name\">王磊</strong>", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"http://wanglei.example/blog/\" rel=\"noopener noreferrer\">wanglei.example/blog</a>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"mailto:wanglei@example.com\"", html, StringComparison.Ordinal);
        // IP 在邮箱下面，链到按这个 IP 搜评论（同 WordPress 的 ?s=IP）
        Assert.Contains("<a href=\"/admin/comments?q=203.0.113.7\">203.0.113.7</a>", html, StringComparison.Ordinal);
        var byIp = (await site.GetAsync("/admin/comments?q=203.0.113.7", site.Editor, Ct)).Body;
        Assert.Contains("登山杖选碳纤维还是铝合金？", byIp, StringComparison.Ordinal);
        Assert.DoesNotContain("十一月上山还能露营吗？", byIp, StringComparison.Ordinal);
        Assert.Contains("<p>登山杖选碳纤维还是铝合金？</p>", html, StringComparison.Ordinal);
        Assert.Contains("author显示名", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"/admin/users/{site.Author.GetUserId()!.Value.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/post/{ids.Post.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/comments?content={ids.Post.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains("秋日登山装备清单", html, StringComparison.Ordinal);
        Assert.Contains("np-comment-count__pending", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/comments?content={ids.Post.ToString(CultureInfo.InvariantCulture)}&amp;status=pending\"", html, StringComparison.Ordinal);
        // 待审的行浅黄底 + 左边红线；行上带脚本就地操作要的 id / 状态 / 所属内容
        Assert.Contains($"<tr id=\"comment-{ids.Pending}\" class=\"is-warn is-unapproved\" data-np-comment=\"{ids.Pending}\" data-np-post=\"{ids.Post}\" data-np-status=\"pending\">", html, StringComparison.Ordinal);

        // 行操作按当前状态给可去的状态；批量操作、回复链接
        Assert.Contains($"value=\"approve:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"spam:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"trash:{ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"pending:{ids.Approved.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/comments?reply={ids.Pending.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        // 「编辑」进单条评论的编辑页，排在「快速编辑」后面（同 WordPress handle_row_actions）
        Assert.Matches($"快速编辑</button></span>\\s*<span class=\"pg-comments__act pg-comments__act--edit\"><a href=\"/admin/comments/{ids.Pending.ToString(CultureInfo.InvariantCulture)}\" aria-label=\"编辑此评论\">编辑</a></span>", html);
        Assert.Contains("<option value=\"approve\">批准</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"trash\">移动至回收站</option>", html, StringComparison.Ordinal);
        Assert.Contains(">批准</button>", html, StringComparison.Ordinal);
        Assert.Contains(">移至回收站</button>", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/admin/_actions/comments\"", html, StringComparison.Ordinal);

        // 「全部」里批准与驳回都画（按行状态由 CSS 显示其一，脚本就地 dim）；移到回收站 / 标为垃圾留撤销行；快速编辑只在有脚本时出现；#replyrow 模板
        Assert.Contains($"value=\"pending:{ids.Pending}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-comment-act=\"dim\" data-np-flash=\"dim\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-comment-act=\"remove\" data-np-flash=\"delete\" data-np-undo=\"trash\"", html, StringComparison.Ordinal);
        Assert.Contains("pg-comments__act--quickedit np-hide-if-no-js", html, StringComparison.Ordinal);
        Assert.Contains("data-np-comment-inline=\"edit\"", html, StringComparison.Ordinal);
        Assert.Contains("<template id=\"np-replyrow-template\">", html, StringComparison.Ordinal);
        Assert.Contains("data-np-comments=\"/admin/comments\"", html, StringComparison.Ordinal);
        // 「全部」里没有垃圾评论（同 WordPress）
        Assert.DoesNotContain("户外装备批发", html, StringComparison.Ordinal);

        // —— 步骤：按状态与内容筛选并能搜索 ——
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
        // 回收站：标记为垃圾 | 恢复 | 永久删除（照 WordPress）；垃圾：不是垃圾评论 | 永久删除
        Assert.Contains($"value=\"untrash:{ids.Trashed}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"spam:{ids.Trashed}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"untrash\">恢复</option>", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"unspam:{ids.Spam}\"", spam.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{ids.Spam}\"", spam.Body, StringComparison.Ordinal);
        Assert.Contains("回收站中没有评论。", (await site.GetAsync("/admin/comments?status=trashed&q=" + Uri.EscapeDataString("没有这种评论"), site.Editor, Ct)).Body, StringComparison.Ordinal);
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
        Assert.Contains("无评论。", empty.Body, StringComparison.Ordinal);

        // —— 步骤：没有审核能力的人进不来 ——
        var author = await site.GetAsync("/admin/comments", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, author.StatusCode);
        Assert.Contains("没有权限打开这一页", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("登山杖选碳纤维还是铝合金？", author.Body, StringComparison.Ordinal);

        // 动作端点也要能力：作者拿到的是 403，评论不变（防伪令牌取自他自己能打开的页面）
        var authorPage = await site.GetAsync("/admin", site.Author, Ct);
        var authorToken = TokenPattern().Match(authorPage.Body).Groups[1].Value;
        var authorCookie = authorPage.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var forbidden = await PostAsync(site, site.Author, authorCookie, [("action", $"approve:{ids.Pending}"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", authorToken)]);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, ids.Pending)).Status);

        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync("/admin/comments", cancellationToken: Ct)).StatusCode);

        // —— 步骤：行内回复框提交后新评论挂在被回复的那条下面 ——
        var expanded = await site.GetAsync($"/admin/comments?reply={ids.Pending.ToString(CultureInfo.InvariantCulture)}", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, expanded.StatusCode);
        Assert.Contains("pg-comments__reply-row", expanded.Body, StringComparison.Ordinal);
        // 回复的是待审评论：按钮是「批准并回复」（WordPress 同样会顺带批准它）
        Assert.Contains(">批准并回复</button>", expanded.Body, StringComparison.Ordinal);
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
        Assert.Matches($"回复给 <a href=\"[^\"]+#comment-{ids.Pending.ToString(CultureInfo.InvariantCulture)}\">王磊</a>。", list.Body);

        // 空正文：回列表带错误，不会多出评论
        var blank = await PostAsync(site, site.Editor, cookie, [("action", $"reply:{ids.Pending}"), ("body", "   "), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, blank.StatusCode);
        Assert.Contains("error", Flash(blank), StringComparison.Ordinal);
        Assert.Equal(created.Id, (await LatestAsync(site, ids.Post)).Id);
    }

    [Fact]
    public async Task 行操作与批量操作经动作端点改状态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Editor);

        // —— 步骤：行操作（没有脚本）通过一条待审 ——
        // 302 回列表，地址带 approved=1（照 WordPress，页面据此出提示）、状态变了
        var approve = await PostAsync(site, site.Editor, cookie, [("action", $"approve:{ids.Pending}"), ("returnUrl", "/admin/comments?status=pending"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, approve.StatusCode);
        Assert.Equal("/admin/comments?approved=1&status=pending", approve.Headers.Location.ToString());
        Assert.Equal("", Flash(approve));
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, ids.Pending)).Status);
        Assert.Contains("已批准 1 条评论。", (await site.GetAsync(approve.Headers.Location.ToString(), site.Editor, Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：批量标垃圾与撤销 ——
        // 两条一起标垃圾 → spammed=2&ids=id:原状态；提示带「撤销」，撤销回到各自原来的状态
        var spam = await PostAsync(site, site.Editor, cookie, [("action", "spam"), ("ids", ids.Pending.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, spam.StatusCode);
        var spammed = spam.Headers.Location.ToString();
        Assert.Contains("spammed=2", spammed, StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Spam, (await GetAsync(site, ids.Pending)).Status);
        Assert.Equal(CommentStatus.Spam, (await GetAsync(site, ids.Approved)).Status);
        var notice = (await site.GetAsync(spammed, site.Editor, Ct)).Body;
        Assert.Contains("已标记 2 条评论为垃圾评论。", notice, StringComparison.Ordinal);
        Assert.Contains("value=\"unspam\" class=\"pg-comments__undo\">撤销</button>", notice, StringComparison.Ordinal);
        Assert.Contains($"name=\"from.{ids.Approved}\" value=\"approved\"", notice, StringComparison.Ordinal);
        var undo = await PostAsync(site, site.Editor, cookie, [("action", "unspam"), ("ids", ids.Pending.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)), ($"from.{ids.Approved}", "approved"), ($"from.{ids.Pending}", "approved"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Contains("unspammed=2", undo.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, ids.Approved)).Status);
        await PostAsync(site, site.Editor, cookie, [("action", "spam"), ("ids", ids.Pending.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);

        // —— 步骤：打回待审 ——
        var pending = await PostAsync(site, site.Editor, cookie, [("action", $"pending:{ids.Approved}"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, pending.StatusCode);
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, ids.Approved)).Status);

        // —— 步骤：混合批量去重，正常评论移回收站，垃圾与回收站永久删除；撤销仅恢复软删项 ——
        var mixed = await PostAsync(site, site.Editor, cookie,
            [("action", "delete"), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)),
             ("ids", ids.Spam.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Spam.ToString(CultureInfo.InvariantCulture)),
             ("ids", ids.Trashed.ToString(CultureInfo.InvariantCulture)), ("ids", ids.Trashed.ToString(CultureInfo.InvariantCulture)),
             ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Equal(StatusCodes.Status302Found, mixed.StatusCode);
        var mixedQuery = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri("http://localhost" + mixed.Headers.Location).Query);
        Assert.Equal("1", mixedQuery["trashed"].ToString());
        Assert.Equal("2", mixedQuery["deleted"].ToString());
        Assert.Equal($"{ids.Approved}:pending", mixedQuery["ids"].ToString());
        Assert.Equal(CommentStatus.Trashed, (await GetAsync(site, ids.Approved)).Status);
        Assert.Null(await FindAsync(site, ids.Spam));
        Assert.Null(await FindAsync(site, ids.Trashed));
        var mixedNotice = (await site.GetAsync(mixed.Headers.Location.ToString(), site.Editor, Ct)).Body;
        Assert.Contains("已移动 1 条评论到回收站。", mixedNotice, StringComparison.Ordinal);
        Assert.Contains("已永久删除 2 条评论。", mixedNotice, StringComparison.Ordinal);
        Assert.Contains($"name=\"from.{ids.Approved}\" value=\"pending\"", mixedNotice, StringComparison.Ordinal);
        Assert.DoesNotContain($"name=\"from.{ids.Spam}\"", mixedNotice, StringComparison.Ordinal);
        Assert.DoesNotContain($"name=\"from.{ids.Trashed}\"", mixedNotice, StringComparison.Ordinal);
        var mixedUndo = await PostAsync(site, site.Editor, cookie,
            [("action", "untrash"), ("ids", ids.Approved.ToString(CultureInfo.InvariantCulture)),
             ($"from.{ids.Approved}", "pending"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
        Assert.Contains("untrashed=1", mixedUndo.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, ids.Approved)).Status);
        Assert.Null(await FindAsync(site, ids.Spam));
        Assert.Null(await FindAsync(site, ids.Trashed));

        // —— 步骤：没有防伪令牌回列表带错误，匿名 401 ——
        var expired = await PostAsync(site, site.Editor, null, [("action", $"trash:{ids.Pending}"), ("returnUrl", "/admin/comments")]);
        Assert.Equal(StatusCodes.Status302Found, expired.StatusCode);
        Assert.Contains("error", Flash(expired), StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Spam, (await GetAsync(site, ids.Pending)).Status);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await PostAsync(site, null, null, [("action", "trash:1")])).StatusCode);
    }

    [Fact]
    public async Task 脚本就地改状态回复与快速编辑回JSON()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var ids = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Editor);
        Task<TestResponse> Ajax(params (string Name, string Value)[] fields) =>
            PostAsync(site, site.Editor, cookie, [.. fields, ("ajax", "1"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);

        // —— 步骤：批准（「全部」视图里的 dim） ——
        // 新状态、标签页计数、全站待审、这篇的气泡，不写闪存、不跳转
        var approved = await Ajax(("action", $"approve:{ids.Pending}"));
        Assert.Equal(StatusCodes.Status200OK, approved.StatusCode);
        Assert.Equal("", Flash(approved));
        using (var json = System.Text.Json.JsonDocument.Parse(approved.Body))
        {
            var root = json.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.Equal("approved", root.GetProperty("status").GetString());
            var counts = root.GetProperty("counts");
            Assert.Equal(4, counts.GetProperty("all").GetInt32());
            Assert.Equal(1, counts.GetProperty("pending").GetInt32());
            Assert.Equal(3, counts.GetProperty("approved").GetInt32());
            Assert.Equal(1, counts.GetProperty("pendingTotal").GetInt32());
            Assert.Equal(4, counts.GetProperty("total").GetInt32());
            Assert.Equal(ids.Post, root.GetProperty("post").GetProperty("id").GetInt64());
            Assert.Equal(2, root.GetProperty("post").GetProperty("approved").GetInt32());
        }

        // —— 步骤：待审评论直接 delete 也移到回收站，反馈真实状态与计数，再撤销 ——
        var pendingDelete = await Ajax(("action", $"delete:{ids.Pending2}"));
        using (var json = System.Text.Json.JsonDocument.Parse(pendingDelete.Body))
        {
            var root = json.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.Equal("trashed", root.GetProperty("status").GetString());
            Assert.Equal(0, root.GetProperty("counts").GetProperty("pending").GetInt32());
            Assert.Equal(2, root.GetProperty("counts").GetProperty("trashed").GetInt32());
        }
        Assert.Equal(CommentStatus.Trashed, (await GetAsync(site, ids.Pending2)).Status);
        var restored = await Ajax(("action", $"untrash:{ids.Pending2}"), ($"from.{ids.Pending2}", "pending"));
        Assert.Contains("\"status\":\"pending\"", restored.Body, StringComparison.Ordinal);
        Assert.Equal(CommentStatus.Pending, (await GetAsync(site, ids.Pending2)).Status);

        // —— 步骤：回复待审的那条，顺带批准它（parentApproved），回画好的新行 ——
        var reply = await Ajax(("action", $"reply:{ids.Pending2}"), ("body", "十一月可以，带好防寒睡袋。"));
        using (var json = System.Text.Json.JsonDocument.Parse(reply.Body))
        {
            var root = json.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.Equal(ids.Pending2, root.GetProperty("parentApproved").GetInt64());
            var row = root.GetProperty("row").GetString();
            Assert.NotNull(row);
            Assert.Contains("十一月可以，带好防寒睡袋。", row, StringComparison.Ordinal);
            Assert.Matches($"回复给 <a href=\"[^\"]+#comment-{ids.Pending2.ToString(CultureInfo.InvariantCulture)}\">张先生</a>。", row);
            Assert.StartsWith("<tr id=\"comment-", row, StringComparison.Ordinal);
        }

        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, ids.Pending2)).Status);

        // 空正文：WordPress 的原话，200 + ok=false
        var blank = await Ajax(("action", $"reply:{ids.Approved}"), ("body", " "));
        Assert.Equal(StatusCodes.Status200OK, blank.StatusCode);
        Assert.Contains("\"ok\":false", blank.Body, StringComparison.Ordinal);
        Assert.Contains("请输入您的评论文字。", System.Text.RegularExpressions.Regex.Unescape(blank.Body), StringComparison.Ordinal);

        // —— 步骤：快速编辑访客评论，正文与名字、网址一起改（网址没写协议的补 http://） ——
        var edited = await Ajax(("action", $"edit:{ids.Pending}"), ("body", "登山杖到底选哪种？"), ("authorName", "王磊磊"), ("authorEmail", "wanglei@example.com"), ("authorUrl", "wanglei.example"));
        Assert.Contains("\"ok\":true", edited.Body, StringComparison.Ordinal);
        var after = await GetAsync(site, ids.Pending);
        Assert.Equal("登山杖到底选哪种？", after.Body);
        Assert.Equal("王磊磊", after.AuthorName);
        Assert.Equal("http://wanglei.example", after.AuthorUrl);

        // —— 步骤：已批准评论直接 delete 也只移回收站，回收站评论才永久删除 ——
        var approvedDelete = await Ajax(("action", $"delete:{ids.Pending2}"));
        using (var json = System.Text.Json.JsonDocument.Parse(approvedDelete.Body))
        {
            var root = json.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.Equal("trashed", root.GetProperty("status").GetString());
            Assert.Equal(4, root.GetProperty("counts").GetProperty("approved").GetInt32());
            Assert.Equal(2, root.GetProperty("counts").GetProperty("trashed").GetInt32());
        }

        Assert.Equal(CommentStatus.Trashed, (await GetAsync(site, ids.Pending2)).Status);
        var trashedDelete = await Ajax(("action", $"delete:{ids.Trashed}"));
        using (var json = System.Text.Json.JsonDocument.Parse(trashedDelete.Body))
        {
            var root = json.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.True(!root.TryGetProperty("status", out var status) || status.ValueKind == System.Text.Json.JsonValueKind.Null);
            Assert.Equal(4, root.GetProperty("counts").GetProperty("all").GetInt32());
            Assert.Equal(1, root.GetProperty("counts").GetProperty("trashed").GetInt32());
        }

        Assert.Null(await FindAsync(site, ids.Trashed));
    }

    [Fact]
    public async Task 审核评论时按所属文章权限显示链接()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        const string privateUrl = "/private-comment-post";
        const string publicUrl = "/public-comment-post";
        const string replyBody = "私密文章的回复。";
        long privatePost, publicPost, parent, reply;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            privatePost = await SaveContent(contents, new ContentDraft(PostsPlugin.PostType)
            {
                Slug = privateUrl[1..],
                Title = "私密文章的标题",
                Status = ContentStatus.Private,
                AuthorId = site.Author.GetUserId(),
            });
            publicPost = await SaveContent(contents, new ContentDraft(PostsPlugin.PostType)
            {
                Slug = publicUrl[1..],
                Title = "公开文章的标题",
                Status = ContentStatus.Published,
                AuthorId = site.Author.GetUserId(),
            });
            parent = await Save(comments, new CommentDraft(privatePost)
            {
                AuthorName = "私密文章的访客",
                Body = "私密文章的上级评论。",
                Status = CommentStatus.Approved,
                Imported = true,
            });
            reply = await Save(comments, new CommentDraft(privatePost)
            {
                ParentId = parent,
                AuthorName = "回复访客",
                AuthorEmail = "reply@example.com",
                Body = replyBody,
                Status = CommentStatus.Pending,
                Imported = true,
            });
            await Save(comments, new CommentDraft(publicPost)
            {
                AuthorName = "公开文章的访客",
                Body = "公开文章的评论。",
                Status = CommentStatus.Approved,
                Imported = true,
            });
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Subscriber, [Capabilities.CommentsModerate], Ct);
        }

        var editCommentUrl = AdminPaths.CommentEdit(reply);
        var approvalPage = await site.GetAsync($"{editCommentUrl}/moderate?action=approve", site.Subscriber, Ct);
        Assert.Contains($"value=\"approve:{reply}\"", approvalPage.Body, StringComparison.Ordinal);
        var (approveToken, approveCookie) = Csrf(approvalPage);
        var approval = await PostAsync(site, site.Subscriber, approveCookie,
            [("action", $"approve:{reply}"), ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", approveToken)]);
        Assert.Equal(StatusCodes.Status302Found, approval.StatusCode);
        Assert.Equal(CommentStatus.Approved, (await GetAsync(site, reply)).Status);

        await VerifyLinksAsync(site.Subscriber, canReadPrivate: false, canEdit: false);

        await using (var scope = site.Site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Subscriber,
                [Capabilities.Content(PostsPlugin.PostType, Capabilities.ReadPrivate)], Ct);
        }

        await VerifyLinksAsync(site.Subscriber, canReadPrivate: true, canEdit: false);
        await VerifyLinksAsync(site.Editor, canReadPrivate: true, canEdit: true);

        async Task VerifyLinksAsync(ClaimsPrincipal user, bool canReadPrivate, bool canEdit)
        {
            var list = await site.GetAsync("/admin/comments", user, Ct);
            var edit = await site.GetAsync(editCommentUrl, user, Ct);
            var confirm = await site.GetAsync($"{editCommentUrl}/moderate?action=spam", user, Ct);
            var (token, cookie) = Csrf(list);
            var ajax = await PostAsync(site, user, cookie, [("action", $"edit:{reply}"), ("body", replyBody), ("ajax", "1"),
                ("returnUrl", "/admin/comments"), ("__RequestVerificationToken", token)]);
            Assert.Equal(StatusCodes.Status200OK, ajax.StatusCode);
            using var json = JsonDocument.Parse(ajax.Body);
            Assert.True(json.RootElement.GetProperty("ok").GetBoolean(), ajax.Body);
            var row = json.RootElement.GetProperty("row").GetString();
            Assert.NotNull(row);

            var privateEditUrl = AdminPaths.ContentEdit(PostsPlugin.PostType, privatePost);
            var replyAnchor = $"{privateUrl}#comment-{reply}";
            var parentAnchor = $"{privateUrl}#comment-{parent}";
            foreach (var page in new[] { list, edit, confirm })
            {
                Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
                Assert.Contains(replyBody, page.Body, StringComparison.Ordinal);
                Assert.Contains("私密文章的标题", page.Body, StringComparison.Ordinal);
                AssertLink(page.Body, privateEditUrl, canEdit);
            }

            AssertLink(list.Body, AdminPaths.ContentEdit(PostsPlugin.PostType, publicPost), canEdit);
            AssertLink(list.Body, publicUrl, expected: true);
            AssertLink(row, privateEditUrl, canEdit);
            Assert.Contains(replyBody, row, StringComparison.Ordinal);
            foreach (var html in new[] { list.Body, row })
            {
                AssertLink(html, privateUrl, canReadPrivate);
                AssertLink(html, replyAnchor, canReadPrivate);
                AssertLink(html, parentAnchor, canReadPrivate);
            }

            foreach (var html in new[] { edit.Body, confirm.Body })
            {
                AssertLink(html, "http://localhost" + replyAnchor, canReadPrivate);
                AssertLink(html, "http://localhost" + parentAnchor, canReadPrivate);
            }
        }

        static void AssertLink(string html, string url, bool expected)
        {
            var href = $"href=\"{url}\"";
            if (expected)
                Assert.Contains(href, html, StringComparison.Ordinal);
            else
                Assert.DoesNotContain(href, html, StringComparison.Ordinal);
        }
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
        var pending = await Save(comments, new CommentDraft(post) { AuthorName = "王磊", AuthorEmail = "wanglei@example.com", AuthorUrl = "wanglei.example/blog/", IpAddress = "203.0.113.7", Body = "登山杖选碳纤维还是铝合金？", Status = CommentStatus.Pending });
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

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, ClaimsPrincipal user) =>
        Csrf(await site.GetAsync("/admin/comments", user, Ct));

    private static (string Token, string Cookie) Csrf(TestResponse page)
    {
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

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
