using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>内容列表页（35 P04 / G2），两条场景：管理员看到全部内容、状态计数与插件列 → 搜索 / 术语筛选 / 插件筛选 / 排序 → 作者只看到自己的 → 行操作与批量操作经动作端点改状态并按对象授权；
/// 标题后面的标注（密码保护 / 状态 / 置顶）与不支持的类型不出控件。</summary>
public sealed partial class ContentListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 列表筛选范围与动作端点()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var ids = await SeedAsync(site);

        // —— 步骤：管理员看到全部内容与状态计数和插件列 ——
        var response = await site.GetAsync("/admin/content/post", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">文章</h1>", html, StringComparison.Ordinal);
        Assert.Contains("写文章", html, StringComparison.Ordinal);
        Assert.Contains("全部<span class=\"np-views__count\">（4）</span>", html, StringComparison.Ordinal);
        Assert.Contains("已发布<span class=\"np-views__count\">（2）</span>", html, StringComparison.Ordinal);
        Assert.Contains("待审核<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        Assert.Contains("回收站<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        foreach (var title in new[] { "秋日登山装备清单", "川西小环线", "冬季装备保养", "徒步鞋的选择与保养" })
        {
            Assert.Contains(title, html, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("已删除的旧文", html, StringComparison.Ordinal);
        // 插件登记的列、筛选、批量操作；核心列与排序表头
        Assert.Contains(">字数<", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"gear\">装备相关</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"bulk:acme-tag\">标记为 Acme</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"trash\">移至回收站</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"publish\">发布</option>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-filter-author\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-filter-category\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-sort=\"descending\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"trash:{ids.Published}\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/post/{ids.Published}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"content:post:all\"", html, StringComparison.Ordinal);

        // 回收站标签页：还原与永久删除
        var trash = await site.GetAsync("/admin/content/post?status=trashed", site.Admin, Ct);
        Assert.Contains("已删除的旧文", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"restore:{ids.Trashed}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{ids.Trashed}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\" data-np-danger=\"不能恢复。\">永久删除</option>", trash.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("秋日登山装备清单", trash.Body, StringComparison.Ordinal);

        // —— 步骤：搜索、术语筛选、插件筛选与排序 ——
        var search = await site.GetAsync("/admin/content/post?q=%E5%B7%9D%E8%A5%BF", site.Admin, Ct);
        Assert.Contains("川西小环线", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("秋日登山装备清单", search.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"川西\"", search.Body, StringComparison.Ordinal);

        var byTerm = await site.GetAsync("/admin/content/post?term.category=gear", site.Admin, Ct);
        Assert.Contains("秋日登山装备清单", byTerm.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("川西小环线", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("np-chip__key", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("装备", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("清除筛选", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("全部<span class=\"np-views__count\">（1）</span>", byTerm.Body, StringComparison.Ordinal);

        var filtered = await site.GetAsync("/admin/content/post?filter=gear", site.Admin, Ct);
        Assert.Contains("装备相关", filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("川西小环线", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("冬季装备保养", filtered.Body, StringComparison.Ordinal);

        var byTitle = await site.GetAsync("/admin/content/post?order=title", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, byTitle.StatusCode);
        Assert.Matches("aria-sort=\"ascending\"[^>]*>\\s*<a[^>]*href=\"/admin/content/post\\?order=-title\"", byTitle.Body);
        Assert.True(byTitle.Body.IndexOf("冬季装备保养", StringComparison.Ordinal) < byTitle.Body.IndexOf("秋日登山装备清单", StringComparison.Ordinal));

        // —— 步骤：作者只看到自己的内容，没有作者筛选 ——
        var author = await site.GetAsync("/admin/content/post", site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, author.StatusCode);
        Assert.Contains("秋日登山装备清单", author.Body, StringComparison.Ordinal);
        Assert.Contains("冬季装备保养", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("徒步鞋的选择与保养", author.Body, StringComparison.Ordinal);
        Assert.Contains("全部<span class=\"np-views__count\">（3）</span>", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-author\"", author.Body, StringComparison.Ordinal);
        // 作者有发布能力，批量里有「发布」
        Assert.Contains("<option value=\"publish\">发布</option>", author.Body, StringComparison.Ordinal);

        var subscriber = await site.GetAsync("/admin/content/post", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, subscriber.StatusCode);
        Assert.Contains("没有权限打开这一页", subscriber.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/content/nope", site.Admin, Ct)).StatusCode);

        // —— 步骤：行操作与批量操作经动作端点改状态并按对象授权 ——
        var (token, cookie) = await CsrfAsync(site, site.Editor);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        // 行操作：编辑把作者的草稿移到回收站 → 302 回列表、地址带结果（同 WordPress 的 trashed=1&ids=…，标题下出提示与「撤销」）、状态变了
        var trashed = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"trash:{ids.Draft}"), ("returnUrl", "/admin/content/post?status=draft"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, trashed.StatusCode);
        Assert.Equal($"/admin/content/post?status=draft&trashed=1&ids={ids.Draft}", trashed.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Trashed, (await GetAsync(site, ids.Draft)).Status);

        // 行操作按钮与顶上的批量下拉同名：两个都提交时行操作优先（批量下拉没选是空值）
        var both = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", ""), ("action", $"trash:{ids.Scheduled}"), ("returnUrl", "/admin/content/post"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal($"/admin/content/post?trashed=1&ids={ids.Scheduled}", both.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Trashed, (await GetAsync(site, ids.Scheduled)).Status);

        // 批量：发布待审与已发布（已是目标状态的算成功）→ updated=2（「2 篇文章已更新。」）
        var publish = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "publish"), ("ids", ids.Pending.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("ids", ids.Published.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", "/admin/content/post"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, publish.StatusCode);
        Assert.Equal(ContentStatus.Published, (await GetAsync(site, ids.Pending)).Status);
        Assert.Equal("/admin/content/post?updated=2", publish.Headers.Location.ToString());

        // 恢复 → 草稿（untrashed=1）；彻底删除 → 没了（deleted=1）
        var restore = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"restore:{ids.Trashed}"), ("returnUrl", "/admin/content/post"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, restore.StatusCode);
        Assert.Equal("/admin/content/post?untrashed=1", restore.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Draft, (await GetAsync(site, ids.Trashed)).Status);
        var delete = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "delete"), ("ids", ids.Draft.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", "/admin/content/post"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, delete.StatusCode);
        Assert.Equal("/admin/content/post?deleted=1", delete.Headers.Location.ToString());
        await using (var scope = site.Site.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(ids.Draft, Ct));
        }

        // 插件的批量操作：处理器自己给结果文字
        var plugin = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "bulk:acme-tag"), ("ids", ids.Published.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", "/admin/content/post"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, plugin.StatusCode);
        Assert.Equal(("success", "已标记 1 项"), Flash(plugin));

        // 作者动不了别人的：闪存出错、状态不变
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        var forbidden = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"trash:{ids.Pending}"), ("returnUrl", "/admin/content/post"), ("__RequestVerificationToken", authorToken)), site.Author, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = authorCookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, forbidden.StatusCode);
        Assert.Equal("error", Flash(forbidden).Tone);
        Assert.Equal(ContentStatus.Published, (await GetAsync(site, ids.Pending)).Status);

        // 没有防伪令牌：回列表带错误；匿名 401
        var expired = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"trash:{ids.Published}"), ("returnUrl", "/admin/content/post")), site.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, expired.StatusCode);
        Assert.Equal(("error", "表单已过期，请重试。"), Flash(expired));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "trash:1")), cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 标题后面的标注与不支持的类型不出控件()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var admin = site.Admin.GetUserId()!.Value;
        long published;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            published = await Save(contents, new ContentDraft("post") { Title = "置顶的公告", Status = ContentStatus.Published, AuthorId = site.Author.GetUserId(), Sticky = true });
            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            foreach (var status in new[] { CommentStatus.Approved, CommentStatus.Approved, CommentStatus.Pending })
            {
                var result = await comments.SaveAsync(new CommentDraft(published) { UserId = admin, Body = "读者留言", Status = status }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
            }
            await Save(contents, new ContentDraft("post") { Title = "带密码的稿", Status = ContentStatus.Published, AuthorId = admin, Password = "秋天", Excerpt = "只有解锁后才出现的摘要" });
            await Save(contents, new ContentDraft("post") { Title = "密码又置顶的草稿", Status = ContentStatus.Draft, AuthorId = admin, Password = "秋天", Sticky = true });
            await Save(contents, new ContentDraft("post") { Title = "只给自己看", Status = ContentStatus.Private, AuthorId = admin });
            await Save(contents, new ContentDraft("page") { Title = "关于", Status = ContentStatus.Published, AuthorId = admin, Excerpt = "层级页面摘要" });
            await Save(contents, new ContentDraft("post") { AuthorId = admin, Body = new BlockTree { Blocks = [BlockTree.Paragraph("一二三四五六七八九十一二三四五<strong>六</strong>正文")] } });
        }

        // 页面不支持评论与置顶：快速 / 批量编辑里不出这些控件
        var pages = (await site.GetAsync("/admin/content/page", site.Admin, Ct)).Body;
        Assert.DoesNotContain("允许评论", pages, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-col=\"comments\"", pages, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-inline-sticky", pages, StringComparison.Ordinal);

        var html = (await site.GetAsync("/admin/content/post", site.Admin, Ct)).Body;
        var commentsUrl = $"href=\"/admin/comments?content={published}&amp;status=approved\"";
        Assert.Contains(commentsUrl, html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"2 条已批准的评论\"><span class=\"np-comment-count__num\">2</span></a>", html, StringComparison.Ordinal);
        Assert.Contains("没有已批准的评论", html, StringComparison.Ordinal);
        var author = (await site.GetAsync("/admin/content/post", site.Author, Ct)).Body;
        Assert.DoesNotContain(commentsUrl, author, StringComparison.Ordinal);
        Assert.Matches("data-np-col=\"comments\"[^>]*>\\s*2\\s*</td>", author);
        // 照 WordPress _post_states()：密码保护 → 状态 → 置顶，逗号分隔；已发布的不标
        Assert.Contains("置顶的公告</a><span class=\"np-cell-state\"> — 置顶</span>", html, StringComparison.Ordinal);
        Assert.Contains("带密码的稿</a><span class=\"np-cell-state\"> — 密码保护</span>", html, StringComparison.Ordinal);
        Assert.Contains("密码又置顶的草稿</a><span class=\"np-cell-state\"> — 密码保护, 草稿, 置顶</span>", html, StringComparison.Ordinal);
        Assert.Contains("只给自己看</a><span class=\"np-cell-state\"> — 私密</span>", html, StringComparison.Ordinal);
        Assert.Contains("一二三四五六七八九十一二三四五…", html, StringComparison.Ordinal);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        Task<Testing.TestResponse> ApplyMode(string mode) => site.FormAsync(Endpoints.ScreenOptionsEndpoints.Path,
            Fields(("list", "content.post"), ("returnUrl", "/admin/content/post"), ("mode", mode), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, (await ApplyMode("excerpt")).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApplyMode("invalid")).StatusCode);
        // 不传上次浏览器的 Cookie，以同一账号和另一个账号分别打开另一种内容列表。
        var expanded = (await site.GetAsync("/admin/content/post", site.Admin, Ct)).Body;
        Assert.Contains("table-view-excerpt", expanded, StringComparison.Ordinal);
        Assert.Contains("一二三四五六七八九十一二三四五六正文", expanded, StringComparison.Ordinal);
        Assert.Contains("无法提供摘要。这是一篇受保护的文章。", expanded, StringComparison.Ordinal);
        Assert.DoesNotContain("只有解锁后才出现的摘要", expanded, StringComparison.Ordinal);
        var expandedPages = (await site.GetAsync("/admin/content/page", site.Admin, Ct)).Body;
        Assert.Contains("table-view-excerpt", expandedPages, StringComparison.Ordinal);
        Assert.DoesNotContain("层级页面摘要", expandedPages, StringComparison.Ordinal);
        Assert.Contains("table-view-list", (await site.GetAsync("/admin/content/page", site.Editor, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status302Found, (await ApplyMode("list")).StatusCode);
        Assert.Contains("table-view-list", (await site.GetAsync("/admin/content/post", site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    private sealed record Seeded(long Published, long Scheduled, long Draft, long Pending, long Trashed);

    /// <summary>作者：已发布 2（一篇挂「装备」分类）、草稿 1；编辑：待审 1；管理员：回收站 1。</summary>
    private static async Task<Seeded> SeedAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var gear = await terms.SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "装备", Slug = "gear" }, Ct);
        Assert.False(gear.Vetoed, string.Join("；", gear.Messages));
        var author = site.Author.GetUserId()!.Value;
        var editor = site.Editor.GetUserId()!.Value;
        var admin = site.Admin.GetUserId()!.Value;
        var published = await Save(contents, new ContentDraft("post") { Title = "秋日登山装备清单", Status = ContentStatus.Published, AuthorId = author, Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { [PostsPlugin.CategoryTaxonomy] = [gear.Term!.Id] } });
        var second = await Save(contents, new ContentDraft("post") { Title = "川西小环线", Status = ContentStatus.Published, AuthorId = author });
        var draft = await Save(contents, new ContentDraft("post") { Title = "冬季装备保养", Status = ContentStatus.Draft, AuthorId = author });
        var pending = await Save(contents, new ContentDraft("post") { Title = "徒步鞋的选择与保养", Status = ContentStatus.Pending, AuthorId = editor });
        var trashed = await Save(contents, new ContentDraft("post") { Title = "已删除的旧文", Status = ContentStatus.Trashed, AuthorId = admin });
        return new Seeded(published, second, draft, pending, trashed);
    }

    private static async Task<long> Save(IContentStore contents, ContentDraft draft)
    {
        var result = await contents.SaveAsync(draft, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }

    private static async Task<Content> GetAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct))!;
    }

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user)
    {
        var page = await site.GetAsync("/admin/content/post", user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    /// <summary>读闪存 cookie（URL 编码的 JSON，中文是 \uXXXX 转义）：色调与文字。</summary>
    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    /// <summary>表单字段（同名可重复，如多个 ids）。</summary>
    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
