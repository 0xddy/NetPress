using System.Globalization;
using System.Text.Json;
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
        var response = await site.GetAsync("/admin/posts", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">文章</h1>", html, StringComparison.Ordinal);
        Assert.Contains("写文章", html, StringComparison.Ordinal);
        Assert.Contains("全部<span class=\"np-views__count\">（4）</span>", html, StringComparison.Ordinal);
        Assert.Contains("已发布<span class=\"np-views__count\">（2）</span>", html, StringComparison.Ordinal);
        Assert.Contains("待审<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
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
        Assert.Contains($"href=\"/admin/posts/{ids.Published}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"content:post:all\"", html, StringComparison.Ordinal);

        // 回收站标签页：还原与永久删除
        var trash = await site.GetAsync("/admin/posts?status=trashed", site.Admin, Ct);
        Assert.Contains("已删除的旧文", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"restore:{ids.Trashed}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{ids.Trashed}\"", trash.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\" data-np-danger=\"不能恢复。\">永久删除</option>", trash.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("秋日登山装备清单", trash.Body, StringComparison.Ordinal);

        // —— 步骤：搜索、术语筛选、插件筛选与排序 ——
        var search = await site.GetAsync("/admin/posts?q=%E5%B7%9D%E8%A5%BF", site.Admin, Ct);
        Assert.Contains("川西小环线", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("秋日登山装备清单", search.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"川西\"", search.Body, StringComparison.Ordinal);

        var byTerm = await site.GetAsync("/admin/posts?term.category=gear", site.Admin, Ct);
        Assert.Contains("秋日登山装备清单", byTerm.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("川西小环线", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("np-chip__key", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("装备", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("清除筛选", byTerm.Body, StringComparison.Ordinal);
        Assert.Contains("全部<span class=\"np-views__count\">（1）</span>", byTerm.Body, StringComparison.Ordinal);

        var filtered = await site.GetAsync("/admin/posts?filter=gear", site.Admin, Ct);
        Assert.Contains("装备相关", filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("川西小环线", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("冬季装备保养", filtered.Body, StringComparison.Ordinal);

        var byTitle = await site.GetAsync("/admin/posts?order=title", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, byTitle.StatusCode);
        Assert.Matches("aria-sort=\"ascending\"[^>]*>\\s*<a[^>]*href=\"/admin/posts\\?order=-title\"", byTitle.Body);
        Assert.True(byTitle.Body.IndexOf("冬季装备保养", StringComparison.Ordinal) < byTitle.Body.IndexOf("秋日登山装备清单", StringComparison.Ordinal));

        // —— 步骤：作者只看到自己的内容，没有作者筛选 ——
        var author = await site.GetAsync("/admin/posts", site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, author.StatusCode);
        Assert.Contains("秋日登山装备清单", author.Body, StringComparison.Ordinal);
        Assert.Contains("冬季装备保养", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("徒步鞋的选择与保养", author.Body, StringComparison.Ordinal);
        Assert.Contains("全部<span class=\"np-views__count\">（3）</span>", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-author\"", author.Body, StringComparison.Ordinal);
        // 作者有发布能力，批量里有「发布」
        Assert.Contains("<option value=\"publish\">发布</option>", author.Body, StringComparison.Ordinal);

        var subscriber = await site.GetAsync("/admin/posts", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, subscriber.StatusCode);
        Assert.Contains("没有权限打开这一页", subscriber.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/content/nope", site.Admin, Ct)).StatusCode);

        // —— 步骤：行操作与批量操作经动作端点改状态并按对象授权 ——
        var (token, cookie) = await CsrfAsync(site, site.Editor);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        // 行操作：编辑把作者的草稿移到回收站 → 302 回列表、地址带结果（同 WordPress 的 trashed=1&ids=…，标题下出提示与「撤销」）、状态变了
        var trashed = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"trash:{ids.Draft}"), ("returnUrl", "/admin/posts?status=draft"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, trashed.StatusCode);
        Assert.Equal($"/admin/posts?status=draft&trashed=1&ids={ids.Draft}", trashed.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Trashed, (await GetAsync(site, ids.Draft)).Status);

        // 行操作按钮与顶上的批量下拉同名：两个都提交时行操作优先（批量下拉没选是空值）
        var both = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", ""), ("action", $"trash:{ids.Scheduled}"), ("returnUrl", "/admin/posts"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal($"/admin/posts?trashed=1&ids={ids.Scheduled}", both.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Trashed, (await GetAsync(site, ids.Scheduled)).Status);

        // 批量：发布待审与已发布（已是目标状态的算成功）→ updated=2（「2 篇文章已更新。」）
        var publish = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "publish"), ("ids", ids.Pending.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("ids", ids.Published.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", "/admin/posts"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, publish.StatusCode);
        Assert.Equal(ContentStatus.Published, (await GetAsync(site, ids.Pending)).Status);
        Assert.Equal("/admin/posts?updated=2", publish.Headers.Location.ToString());

        // 恢复 → 草稿（untrashed=1）；彻底删除 → 没了（deleted=1）
        var restore = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"restore:{ids.Trashed}"), ("returnUrl", "/admin/posts"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, restore.StatusCode);
        Assert.Equal("/admin/posts?untrashed=1", restore.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Draft, (await GetAsync(site, ids.Trashed)).Status);
        var delete = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "delete"), ("ids", ids.Draft.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", "/admin/posts"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, delete.StatusCode);
        Assert.Equal("/admin/posts?deleted=1", delete.Headers.Location.ToString());
        await using (var scope = site.Site.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(ids.Draft, Ct));
        }

        // 插件的批量操作：处理器自己给结果文字
        var plugin = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", "bulk:acme-tag"), ("ids", ids.Published.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", "/admin/posts"), ("__RequestVerificationToken", token)), site.Editor, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, plugin.StatusCode);
        Assert.Equal(("success", "已标记 1 项"), Flash(plugin));

        // 作者动不了别人的：闪存出错、状态不变
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        var forbidden = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"trash:{ids.Pending}"), ("returnUrl", "/admin/posts"), ("__RequestVerificationToken", authorToken)), site.Author, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = authorCookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, forbidden.StatusCode);
        Assert.Equal("error", Flash(forbidden).Tone);
        Assert.Equal(ContentStatus.Published, (await GetAsync(site, ids.Pending)).Status);

        // 没有防伪令牌：回列表带错误；匿名 401
        var expired = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("type", "post"), ("action", $"trash:{ids.Published}"), ("returnUrl", "/admin/posts")), site.Editor, cancellationToken: Ct);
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

        // 页面支持讨论与评论计数，快速 / 批量编辑仍隐藏置顶控件。
        var pages = (await site.GetAsync("/admin/pages", site.Admin, Ct)).Body;
        Assert.Contains("允许评论", pages, StringComparison.Ordinal);
        Assert.Contains("data-np-col=\"comments\"", pages, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-inline-sticky", pages, StringComparison.Ordinal);

        var html = (await site.GetAsync("/admin/posts", site.Admin, Ct)).Body;
        var commentsUrl = $"href=\"/admin/comments?content={published}&amp;status=approved\"";
        Assert.Contains(commentsUrl, html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"2 条已批准的评论\"><span class=\"np-comment-count__num\">2</span></a>", html, StringComparison.Ordinal);
        Assert.Contains("没有已批准的评论", html, StringComparison.Ordinal);
        var author = (await site.GetAsync("/admin/posts", site.Author, Ct)).Body;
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
            Fields(("list", "content.post"), ("returnUrl", "/admin/posts"), ("mode", mode), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, (await ApplyMode("excerpt")).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApplyMode("invalid")).StatusCode);
        // 不传上次浏览器的 Cookie，以同一账号和另一个账号分别打开另一种内容列表。
        var expanded = (await site.GetAsync("/admin/posts", site.Admin, Ct)).Body;
        Assert.Contains("table-view-excerpt", expanded, StringComparison.Ordinal);
        Assert.Contains("一二三四五六七八九十一二三四五六正文", expanded, StringComparison.Ordinal);
        Assert.Contains("无法提供摘要。这是一篇受保护的文章。", expanded, StringComparison.Ordinal);
        Assert.DoesNotContain("只有解锁后才出现的摘要", expanded, StringComparison.Ordinal);
        var expandedPages = (await site.GetAsync("/admin/pages", site.Admin, Ct)).Body;
        Assert.Contains("table-view-excerpt", expandedPages, StringComparison.Ordinal);
        Assert.DoesNotContain("层级页面摘要", expandedPages, StringComparison.Ordinal);
        Assert.Contains("table-view-list", (await site.GetAsync("/admin/pages", site.Editor, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status302Found, (await ApplyMode("list")).StatusCode);
        Assert.Contains("table-view-list", (await site.GetAsync("/admin/posts", site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 内容列表缺省隐藏列与显示选项快速编辑联动()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(DefaultHiddenListPlugin)], Ct);
        var adminId = site.Admin.GetUserId()!.Value;
        long postId;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            postId = await Save(contents, new ContentDraft("post") { Title = "初版标题", Status = ContentStatus.Published, AuthorId = adminId });
        }

        static void AssertCheckbox(string html, string id, bool expectedChecked)
        {
            var match = Regex.Match(html, $@"<input\b[^>]*name=""show""[^>]*value=""{Regex.Escape(id)}""[^>]*>");
            Assert.True(match.Success, $"未找到显示选项复选框：{id}");
            Assert.Equal(expectedChecked, Regex.IsMatch(match.Value, @"\bchecked\b"));
        }

        static void AssertColumnHidden(string html, string id, bool expectedHidden, int expectedMinMatches = 1)
        {
            var matches = Regex.Matches(html, $@"<(?:th|td)\b[^>]*data-np-col=""{Regex.Escape(id)}""[^>]*>");
            Assert.True(matches.Count >= expectedMinMatches, $"列 {id} 匹配元素数量不足：实际 {matches.Count}");
            foreach (Match match in matches)
            {
                Assert.Equal(expectedHidden, Regex.IsMatch(match.Value, @"\bhidden(?:\s*=|\s|>|/)"));
            }
        }

        string[] allColumns = ["author", PostsPlugin.CategoryTaxonomy, PostsPlugin.TagTaxonomy, "summary", "metric", "date"];
        string[] defaultHiddenColumns = ["author", PostsPlugin.TagTaxonomy, "metric"];
        string[] defaultVisibleColumns = [PostsPlugin.CategoryTaxonomy, "summary", "date"];

        // —— 步骤 1：首次访问 /admin/posts（无显示选项 Cookie）按 DefaultHiddenColumns 默认不勾选并输出 hidden ——
        var initial = await site.GetAsync("/admin/posts", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, initial.StatusCode);
        Assert.DoesNotContain("name=\"show\" value=\"comments\"", initial.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-col=\"comments\"", initial.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"show\" value=\"secret\"", initial.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-col=\"secret\"", initial.Body, StringComparison.Ordinal);
        foreach (var id in defaultHiddenColumns)
        {
            AssertCheckbox(initial.Body, id, expectedChecked: false);
            AssertColumnHidden(initial.Body, id, expectedHidden: true, expectedMinMatches: 3);
        }

        foreach (var id in defaultVisibleColumns)
        {
            AssertCheckbox(initial.Body, id, expectedChecked: true);
            AssertColumnHidden(initial.Body, id, expectedHidden: false, expectedMinMatches: 3);
        }

        Assert.Contains("colspan=\"5\" data-np-colspan", initial.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-list__compact-sort", initial.Body, StringComparison.Ordinal);
        var emptyDrafts = await site.GetAsync("/admin/posts?status=draft", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, emptyDrafts.StatusCode);
        Assert.Contains("<td colspan=\"5\">", emptyDrafts.Body, StringComparison.Ordinal);

        var (token, csrfCookie) = await CsrfAsync(site, site.Admin);
        var csrfHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = csrfCookie };

        // —— 步骤 2：未保存显示选项 Cookie 时快速编辑保存，返回的局部行仍沿用缺省隐藏集合 ——
        var version1 = (await GetAsync(site, postId)).Version;
        var inlineInitial = await site.FormAsync(
            Endpoints.ContentEditEndpoints.InlinePath,
            Fields(
                ("type", "post"),
                ("id", postId.ToString(CultureInfo.InvariantCulture)),
                ("version", version1.ToString(CultureInfo.InvariantCulture)),
                ("title", "快速编辑一次"),
                ("returnUrl", "/admin/posts"),
                ("__RequestVerificationToken", token)),
            site.Admin,
            csrfHeaders,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, inlineInitial.StatusCode);
        using (var doc = JsonDocument.Parse(inlineInitial.Body))
        {
            Assert.True(doc.RootElement.TryGetProperty("row", out var rowElement), inlineInitial.Body);
            var rowHtml = rowElement.GetString()!;
            Assert.Contains("快速编辑一次", rowHtml, StringComparison.Ordinal);
            foreach (var id in defaultHiddenColumns)
            {
                AssertColumnHidden(rowHtml, id, expectedHidden: true);
            }

            foreach (var id in defaultVisibleColumns)
            {
                AssertColumnHidden(rowHtml, id, expectedHidden: false);
            }
        }

        // —— 步骤 3：保存显示选项勾选全部 6 列后，列表页与快速编辑局部行均展开全部列 ——
        var saveAllFields = new List<KeyValuePair<string, string>>
        {
            new("list", "content.post"),
            new("ajax", "1"),
            new("returnUrl", "/admin/posts"),
            new("__RequestVerificationToken", token),
        };
        foreach (var id in allColumns)
        {
            saveAllFields.Add(new("columns", id));
            saveAllFields.Add(new("show", id));
        }

        var saveAll = await site.FormAsync(Endpoints.ScreenOptionsEndpoints.Path, saveAllFields, site.Admin, csrfHeaders, Ct);
        Assert.Equal(StatusCodes.Status204NoContent, saveAll.StatusCode);
        var allShownCookie = saveAll.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_screen_content_post=", StringComparison.Ordinal));
        var allShownHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = $"{csrfCookie}; {allShownCookie}" };

        var reopenedAll = await site.GetAsync("/admin/posts", site.Admin, allShownHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, reopenedAll.StatusCode);
        foreach (var id in allColumns)
        {
            AssertCheckbox(reopenedAll.Body, id, expectedChecked: true);
            AssertColumnHidden(reopenedAll.Body, id, expectedHidden: false, expectedMinMatches: 3);
        }

        Assert.Contains("colspan=\"8\" data-np-colspan", reopenedAll.Body, StringComparison.Ordinal);

        var version2 = (await GetAsync(site, postId)).Version;
        var inlineSaved = await site.FormAsync(
            Endpoints.ContentEditEndpoints.InlinePath,
            Fields(
                ("type", "post"),
                ("id", postId.ToString(CultureInfo.InvariantCulture)),
                ("version", version2.ToString(CultureInfo.InvariantCulture)),
                ("title", "快速编辑二次"),
                ("returnUrl", "/admin/posts"),
                ("__RequestVerificationToken", token)),
            site.Admin,
            allShownHeaders,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, inlineSaved.StatusCode);
        using (var doc = JsonDocument.Parse(inlineSaved.Body))
        {
            Assert.True(doc.RootElement.TryGetProperty("row", out var rowElement), inlineSaved.Body);
            var rowHtml = rowElement.GetString()!;
            Assert.Contains("快速编辑二次", rowHtml, StringComparison.Ordinal);
            foreach (var id in allColumns)
            {
                AssertColumnHidden(rowHtml, id, expectedHidden: false);
            }
        }

        // —— 步骤 4：再次保存显示选项仅隐藏 category，用户显式设置优先于 DefaultHiddenColumns ——
        var saveCustomFields = new List<KeyValuePair<string, string>>
        {
            new("list", "content.post"),
            new("ajax", "1"),
            new("returnUrl", "/admin/posts"),
            new("__RequestVerificationToken", token),
        };
        foreach (var id in allColumns)
        {
            saveCustomFields.Add(new("columns", id));
            if (id != PostsPlugin.CategoryTaxonomy)
            {
                saveCustomFields.Add(new("show", id));
            }
        }

        var saveCustom = await site.FormAsync(Endpoints.ScreenOptionsEndpoints.Path, saveCustomFields, site.Admin, allShownHeaders, Ct);
        Assert.Equal(StatusCodes.Status204NoContent, saveCustom.StatusCode);
        var customCookie = saveCustom.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_screen_content_post=", StringComparison.Ordinal));
        var customHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = $"{csrfCookie}; {customCookie}" };

        var reopenedCustom = await site.GetAsync("/admin/posts", site.Admin, customHeaders, Ct);
        Assert.Equal(StatusCodes.Status200OK, reopenedCustom.StatusCode);
        AssertCheckbox(reopenedCustom.Body, PostsPlugin.CategoryTaxonomy, expectedChecked: false);
        AssertColumnHidden(reopenedCustom.Body, PostsPlugin.CategoryTaxonomy, expectedHidden: true, expectedMinMatches: 3);
        foreach (var id in defaultHiddenColumns)
        {
            AssertCheckbox(reopenedCustom.Body, id, expectedChecked: true);
            AssertColumnHidden(reopenedCustom.Body, id, expectedHidden: false, expectedMinMatches: 3);
        }

        Assert.Contains("colspan=\"7\" data-np-colspan", reopenedCustom.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 内容列表筛选克制与更多筛选浮层分级()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(FilterPopoverListPlugin)], Ct);
        var adminId = site.Admin.GetUserId()!.Value;
        await using (var scope = site.Site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var gear = (await terms.SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "装备", Slug = "gear" }, Ct)).Term!;
            var whisper = (await terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "轻语", Slug = "whisper" }, Ct)).Term!;
            var calm = (await terms.SaveAsync(new TermDraft("mood") { Name = "舒缓", Slug = "calm" }, Ct)).Term!;
            var internalTerm = (await terms.SaveAsync(new TermDraft("internal-group") { Name = "内部", Slug = "internal" }, Ct)).Term!;
            var jp = (await terms.SaveAsync(new TermDraft("tb-region") { Name = "日本", Slug = "jp" }, Ct)).Term!;
            var dlsite = (await terms.SaveAsync(new TermDraft("tb-platform") { Name = "DLsite", Slug = "dlsite" }, Ct)).Term!;

            await Save(contents, new ContentDraft("post")
            {
                Title = "目标作品",
                Status = ContentStatus.Published,
                AuthorId = adminId,
                Sticky = true,
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
                {
                    [PostsPlugin.CategoryTaxonomy] = [gear.Id],
                    [PostsPlugin.TagTaxonomy] = [whisper.Id],
                    ["mood"] = [calm.Id],
                    ["internal-group"] = [internalTerm.Id],
                    ["tb-region"] = [jp.Id],
                    ["tb-platform"] = [dlsite.Id],
                },
            });

            await Save(contents, new ContentDraft("post")
            {
                Title = "无关作品",
                Status = ContentStatus.Published,
                AuthorId = adminId,
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
                {
                    [PostsPlugin.CategoryTaxonomy] = [gear.Id],
                    ["tb-region"] = [jp.Id],
                },
            });
        }

        // —— 步骤 1：扁平标签、FilterInList(false) 与 HideFilter 默认不渲染下拉；FilterInList(true) 可用；主行仅外露 2 个主筛 + 更多筛选按钮 ——
        var initial = await site.GetAsync("/admin/posts", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, initial.StatusCode);
        Assert.DoesNotContain("id=\"np-filter-tag\"", initial.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-internal-group\"", initial.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">隐藏组<", initial.Body, StringComparison.Ordinal);

        var popoverStart = initial.Body.IndexOf("id=\"np-more-filters\"", StringComparison.Ordinal);
        var tableStart = initial.Body.IndexOf("class=\"np-table-wrap\"", StringComparison.Ordinal);
        Assert.True(popoverStart > 0 && tableStart > popoverStart);
        var toolbarHtml = initial.Body[..popoverStart];
        var popoverHtml = initial.Body[popoverStart..tableStart];

        Assert.Contains("id=\"np-filter-category\"", toolbarHtml, StringComparison.Ordinal);
        Assert.Contains(">作品筛选</option>", toolbarHtml, StringComparison.Ordinal);
        Assert.Contains("id=\"np-more-filters-btn\"", toolbarHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-author\"", toolbarHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-tb-region\"", toolbarHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-mood\"", toolbarHtml, StringComparison.Ordinal);

        foreach (var overflowId in new[] { "np-filter-tb-region", "np-filter-tb-platform", "np-filter-mood", "np-filter-author" })
        {
            Assert.Contains($"id=\"{overflowId}\"", popoverHtml, StringComparison.Ordinal);
        }

        Assert.Contains(">SEO 评分</label>", popoverHtml, StringComparison.Ordinal);
        Assert.Contains(">可读性评分</label>", popoverHtml, StringComparison.Ordinal);

        // —— 步骤 2：URL 组合筛选（含无下拉的 tag + 主行 + 浮层多项）正确过滤并保留隐藏字段、角标与按值清除链接 ——
        var filtered = await site.GetAsync("/admin/posts?term.tag=whisper&term.category=gear&term.tb-region=jp&filter=work-audio&filter=seo-good", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, filtered.StatusCode);
        Assert.Contains("目标作品", filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("无关作品", filtered.Body, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"term.tag\" value=\"whisper\"", filtered.Body, StringComparison.Ordinal);

        var filteredPopoverStart = filtered.Body.IndexOf("id=\"np-more-filters\"", StringComparison.Ordinal);
        var filteredToolbarHtml = filtered.Body[..filteredPopoverStart];
        var filteredPopoverHtml = filtered.Body[filteredPopoverStart..];
        Assert.Contains("pg-list__more-filters-btn is-active", filteredToolbarHtml, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pg-list__filter-count\">2</span>", filteredToolbarHtml, StringComparison.Ordinal);

        // SEO 评分芯片移除链接仅移除 filter=seo-good，保留主行 filter=work-audio
        var seoChipMatch = Regex.Match(filtered.Body, "<span class=\"np-chip__key\">SEO 评分</span>.*?<a[^>]*href=\"([^\"]+)\"", RegexOptions.Singleline);
        Assert.True(seoChipMatch.Success);
        var seoChipRemove = System.Net.WebUtility.HtmlDecode(seoChipMatch.Groups[1].Value);
        Assert.Contains("filter=work-audio", seoChipRemove, StringComparison.Ordinal);
        Assert.DoesNotContain("seo-good", seoChipRemove, StringComparison.Ordinal);

        // 浮层「重置」链接仅清除折叠项（term.tb-region 与 seo-good），保留 term.category、term.tag 与 filter=work-audio
        var resetMatch = Regex.Match(filteredPopoverHtml, "<a class=\"np-btn np-btn--sm\" href=\"([^\"]+)\">重置</a>");
        Assert.True(resetMatch.Success);
        var resetHref = System.Net.WebUtility.HtmlDecode(resetMatch.Groups[1].Value);
        Assert.Contains("term.category=gear", resetHref, StringComparison.Ordinal);
        Assert.Contains("term.tag=whisper", resetHref, StringComparison.Ordinal);
        Assert.Contains("filter=work-audio", resetHref, StringComparison.Ordinal);
        Assert.DoesNotContain("term.tb-region", resetHref, StringComparison.Ordinal);
        Assert.DoesNotContain("seo-good", resetHref, StringComparison.Ordinal);

        // —— 步骤 3：全站只剩 1 位作者时不再渲染作者筛选下拉 ——
        await using (var scope = site.Site.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var allUsers = (await users.QueryAsync(new UserQuery { PageSize = 100 }, Ct)).Items;
            foreach (var user in allUsers.Where(u => u.Id != adminId))
            {
                Assert.True(await users.DeleteAsync(user.Id, adminId, Ct));
            }
        }

        var singleAuthor = await site.GetAsync("/admin/posts", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, singleAuthor.StatusCode);
        Assert.DoesNotContain("id=\"np-filter-author\"", singleAuthor.Body, StringComparison.Ordinal);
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
        var page = await site.GetAsync("/admin/posts", user, Ct);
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

/// <summary>测试多插件列表声明并集合并缺省隐藏列、彻底隐藏列及可排序计算列。</summary>
public sealed class DefaultHiddenListPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Admin.Lists.For("post", list => list
            .Computed("summary", "摘要字数", static context => ValueTask.FromResult<string?>(context.Content.Title.Length.ToString(CultureInfo.InvariantCulture)))
            .Computed("secret", "内部标记", static _ => ValueTask.FromResult<string?>("secret"), hidden: true)
            .AddComputed(new AdminListColumn
            {
                Id = "metric",
                Label = "热度",
                Align = AdminAlign.End,
                NumberOrder = new ContentNumericOrder($"SELECT 0 AS content_id, 0 AS content_version, 0 AS sort_value WHERE 1 = 0", Descending: true),
                Render = static _ => ValueTask.FromResult<string?>("42"),
            })
            .HideColumn("comments")
            .DefaultHiddenColumn(PostsPlugin.TagTaxonomy, "metric"));

        shell.Admin.Lists.For("post", list => list.DefaultHiddenColumn("author"));
    }
}

/// <summary>测试列表筛选克制策略（扁平分类法、FilterInList、HideFilter、PrimaryFilter 与「更多筛选」浮层）。</summary>
public sealed class FilterPopoverListPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Taxonomies.Add("mood", t => t.Label("情绪").FilterInList().Public("mood").For("post"));
        shell.Taxonomies.Add("internal-group", t => t.Label("内部分组").Hierarchical().FilterInList(false).For("post"));
        shell.Taxonomies.Add("tb-region", t => t.Label("创作地区").Hierarchical().Public("tb-region").For("post"));
        shell.Taxonomies.Add("tb-platform", t => t.Label("来源平台").Hierarchical().Public("tb-platform").For("post"));

        shell.Admin.Lists.For("post", list => list
            .FilterInGroup("作品筛选", "work-audio", "音声", static (q, _) => q with { Sticky = true })
            .FilterInGroup("SEO 评分", "seo-good", "良好", static (q, _) => q with { Search = "目标" })
            .FilterInGroup("可读性评分", "read-good", "易读", static (q, _) => q)
            .FilterInGroup("隐藏组", "hidden-only", "隐藏项", static (q, _) => q)
            .PrimaryFilter(PostsPlugin.CategoryTaxonomy, "作品筛选")
            .HideFilter("隐藏组"));
    }
}
