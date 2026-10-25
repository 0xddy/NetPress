using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>
/// 内容列表与编辑页照 WordPress 的交互（docs/plan/40-admin-wp-interactions-content.html）：快速编辑 / 批量编辑、结果提示与撤销、清空回收站、
/// 固定链接的样子（sample-permalink）、标签联想与标签云、编辑页显示选项的布局。脚本那一半在 client/npui 的 vitest 与 E2E 里。
/// </summary>
public sealed partial class ContentInteractionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task 列表页输出快速编辑与批量编辑的模板和每行的值()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var page = await site.GetAsync("/admin/content/post", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Contains("data-np-inline-template", html, StringComparison.Ordinal);
        Assert.Contains("data-np-bulk-template", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-inline-form\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"edit\">批量编辑</option>", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"快速编辑「苹果之歌」\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"移动「苹果之歌」到回收站\"", html, StringComparison.Ordinal);
        // 每行藏着快速编辑的值（WordPress 的 div#inline_{id}）：标签用顿号连起来
        Assert.Contains($"id=\"post-{seeded.Apple}\"", html, StringComparison.Ordinal);
        var inline = Regex.Match(html, $"<tr id=\"post-{seeded.Apple}\"[\\s\\S]*?data-np-inline=\"([^\"]+)\"").Groups[1].Value;
        using (var json = JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(inline)))
        {
            Assert.Equal("苹果之歌", json.RootElement.GetProperty("title").GetString());
            Assert.Equal("published", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("红色、甜", json.RootElement.GetProperty("terms").GetProperty(PostsPlugin.TagTaxonomy).GetString());
            Assert.Equal(Id(seeded.Fruit), json.RootElement.GetProperty("terms").GetProperty(PostsPlugin.CategoryTaxonomy)[0].GetString());
        }

        // 关掉的列也输出（hidden），脚本当场开关；勾选框带 data-np-col-toggle
        Assert.Contains("data-np-col=\"author\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-col-toggle=\"content.post\"", html, StringComparison.Ordinal);
        // 草稿的行操作是「预览」（在 np-preview-{id} 窗口里开）
        Assert.Contains($"target=\"np-preview-{seeded.Draft}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 结果提示与撤销()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var trashed = await site.GetAsync($"/admin/content/post?status=draft&trashed=1&ids={seeded.Draft}", site.Admin, Ct);
        Assert.Contains("已移动 1 篇文章到回收站。", trashed.Body, StringComparison.Ordinal);
        Assert.Contains("form=\"np-undo\"", trashed.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{seeded.Draft}\"", trashed.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"restore\"", trashed.Body, StringComparison.Ordinal);
        // 去掉结果参数后的地址（脚本换进地址栏），之后的链接、表单里都不再带这些参数
        Assert.Contains("data-np-clean-url=\"/admin/content/post?status=draft\"", trashed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"trashed\"", trashed.Body, StringComparison.Ordinal);

        var pages = await site.GetAsync("/admin/content/page?untrashed=2&deleted=1", site.Admin, Ct);
        Assert.Contains("已永久删除 1 个页面。 2 个页面已从回收站中恢复。", pages.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-undo", pages.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 快速编辑经端点保存并回新的一行()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/post");
        var headers = Cookie(cookie);
        var version = (await GetAsync(site, seeded.Apple)).Version;
        var response = await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Apple)), ("version", Id(version)), ("returnUrl", "/admin/content/post"),
            ("title", "苹果之歌（改）"), ("slug", "Apple Song 2"), ("status", "publish"), ("keepPrivate", "private"),
            ("terms.category.present", "1"), ("terms.tag.names", "红色、酸"),
            ("aa", "2026"), ("mm", "10"), ("jj", "01"), ("hh", "09"), ("mn", "30"), ("origDate", "2026-10-01T09:30")), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using (var json = JsonDocument.Parse(response.Body))
        {
            var row = json.RootElement.GetProperty("row").GetString()!;
            Assert.StartsWith($"<tr id=\"post-{seeded.Apple}\"", row, StringComparison.Ordinal);
            Assert.Contains("苹果之歌（改）", row, StringComparison.Ordinal);
            Assert.Contains(" — 私密", row, StringComparison.Ordinal);
        }

        var saved = await GetAsync(site, seeded.Apple);
        Assert.Equal("苹果之歌（改）", saved.Title);
        Assert.Equal("apple-song-2", saved.Slug);
        Assert.Equal(ContentStatus.Private, saved.Status);
        // 正文不动；分类全不勾 = 落回默认分类（同 WordPress：文章至少有一个分类）；标签按「、」拆开，没有的新建
        Assert.Equal("<p>苹果</p>", Services.ContentEditService.ClassicHtml(saved.Body));
        await using (var scope = site.Site.CreateScope())
        {
            var terms = await scope.ServiceProvider.GetRequiredService<ITermStore>().ForContentAsync(seeded.Apple, Ct);
            Assert.Equal(["uncategorized"], terms[PostsPlugin.CategoryTaxonomy].Select(static t => t.Slug).ToList());
            Assert.Equal(["红色", "酸"], terms[PostsPlugin.TagTaxonomy].Select(static t => t.Name).Order(StringComparer.Ordinal).ToList());
        }

        // 版本号过期（别人改过）：回一句错误，不保存
        var stale = await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Apple)), ("version", Id(version)), ("title", "又改")), site.Admin, headers, Ct);
        using (var json = JsonDocument.Parse(stale.Body))
        {
            Assert.False(json.RootElement.TryGetProperty("row", out _));
            Assert.Contains("改过这一项", json.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        }

        // 没有防伪令牌：400；匿名：401
        Assert.Equal(StatusCodes.Status400BadRequest, (await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(("type", "post"), ("id", Id(seeded.Apple))), site.Admin, headers, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(("type", "post")), cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 快速编辑保存密码私密与置顶()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/post");
        var headers = Cookie(cookie);

        // 快速编辑的模板里有密码框、「–或–」、私密与「置顶这篇文章」（照 WordPress 的 inline-edit-group）；每行的值带 password / sticky
        var html = (await site.GetAsync("/admin/content/post", site.Admin, Ct)).Body;
        Assert.Contains("data-np-inline-field=\"password\"", html, StringComparison.Ordinal);
        Assert.Contains("–或–", html, StringComparison.Ordinal);
        Assert.Contains("data-np-inline-private", html, StringComparison.Ordinal);
        Assert.Contains("data-np-inline-sticky", html, StringComparison.Ordinal);
        Assert.Contains("置顶这篇文章", html, StringComparison.Ordinal);
        Assert.Contains("name=\"stickyPresent\" value=\"1\"", html, StringComparison.Ordinal);
        var inline = Regex.Match(html, $"<tr id=\"post-{seeded.Apple}\"[\\s\\S]*?data-np-inline=\"([^\"]+)\"").Groups[1].Value;
        using (var json = JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(inline)))
        {
            Assert.Equal("", json.RootElement.GetProperty("password").GetString());
            Assert.False(json.RootElement.GetProperty("sticky").GetBoolean());
        }

        // 存密码 + 置顶：新的一行标注「密码保护, 置顶」
        var response = await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Apple)), ("version", Id((await GetAsync(site, seeded.Apple)).Version)), ("returnUrl", "/admin/content/post"),
            ("title", "苹果之歌"), ("status", "publish"), ("password", "秋天"), ("stickyPresent", "1"), ("sticky", "sticky")), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using (var json = JsonDocument.Parse(response.Body))
        {
            Assert.Contains(" — 密码保护, 置顶", json.RootElement.GetProperty("row").GetString(), StringComparison.Ordinal);
        }

        var saved = await GetAsync(site, seeded.Apple);
        Assert.Equal("秋天", saved.Password);
        Assert.True(saved.Sticky);

        // 勾「私密」：状态私密、密码清掉、置顶去掉（同 WordPress wp_ajax_inline_save 的 visibility = private）
        await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Apple)), ("version", Id(saved.Version)), ("returnUrl", "/admin/content/post"),
            ("title", "苹果之歌"), ("status", "publish"), ("keepPrivate", "private"), ("password", "秋天"), ("stickyPresent", "1"), ("sticky", "sticky")), site.Admin, headers, Ct);
        var secret = await GetAsync(site, seeded.Apple);
        Assert.Equal(ContentStatus.Private, secret.Status);
        Assert.Null(secret.Password);
        Assert.False(secret.Sticky);

        // 密码框留空 = 不保护；表单里没有置顶那一组（stickyPresent）就不动置顶
        await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Draft)), ("version", Id((await GetAsync(site, seeded.Draft)).Version)), ("returnUrl", "/admin/content/post"),
            ("title", "草稿一篇"), ("status", "draft"), ("password", "")), site.Admin, headers, Ct);
        var plain = await GetAsync(site, seeded.Draft);
        Assert.Null(plain.Password);
        Assert.False(plain.Sticky);
    }

    [Fact]
    public async Task 快速编辑与批量编辑开关评论()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/post");
        var headers = Cookie(cookie);

        // 快速编辑有「允许评论」复选（照 WordPress 的 comment_status），批量编辑有「评论」下拉；每行的值带 commentsOpen
        var html = (await site.GetAsync("/admin/content/post", site.Admin, Ct)).Body;
        Assert.Contains("data-np-inline-comments", html, StringComparison.Ordinal);
        Assert.Contains("允许评论", html, StringComparison.Ordinal);
        Assert.Contains("name=\"commentsPresent\" value=\"1\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"open\">允许</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"closed\">不允许</option>", html, StringComparison.Ordinal);
        var inline = Regex.Match(html, $"<tr id=\"post-{seeded.Apple}\"[\\s\\S]*?data-np-inline=\"([^\"]+)\"").Groups[1].Value;
        using (var json = JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(inline)))
        {
            Assert.True(json.RootElement.GetProperty("commentsOpen").GetBoolean());
        }

        // 快速编辑不勾 = 关掉；页面类型没有这个控件（不带 commentsPresent）就不动
        await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Apple)), ("version", Id((await GetAsync(site, seeded.Apple)).Version)), ("returnUrl", "/admin/content/post"),
            ("title", "苹果之歌"), ("status", "publish"), ("commentsPresent", "1")), site.Admin, headers, Ct);
        Assert.False((await GetAsync(site, seeded.Apple)).CommentsOpen);

        await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("id", Id(seeded.Apple)), ("version", Id((await GetAsync(site, seeded.Apple)).Version)), ("returnUrl", "/admin/content/post"),
            ("title", "苹果之歌"), ("status", "publish"), ("commentsPresent", "1"), ("commentsOpen", "open")), site.Admin, headers, Ct);
        Assert.True((await GetAsync(site, seeded.Apple)).CommentsOpen);

        // 批量：不允许 → 两条都关；「— 无更改 —」不动；允许 → 都开
        async Task BulkAsync(string comments)
        {
            var response = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(
                ("__RequestVerificationToken", token), ("type", "post"), ("action", "edit"), ("returnUrl", "/admin/content/post"),
                ("ids", Id(seeded.Apple)), ("ids", Id(seeded.Draft)), ("status", ""), ("authorId", ""), ("template", ""), ("commentsOpen", comments)), site.Admin, headers, Ct);
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        }

        await BulkAsync("closed");
        Assert.False((await GetAsync(site, seeded.Apple)).CommentsOpen);
        Assert.False((await GetAsync(site, seeded.Draft)).CommentsOpen);
        await BulkAsync("");
        Assert.False((await GetAsync(site, seeded.Apple)).CommentsOpen);
        await BulkAsync("open");
        Assert.True((await GetAsync(site, seeded.Apple)).CommentsOpen);
        Assert.True((await GetAsync(site, seeded.Draft)).CommentsOpen);
    }

    [Fact]
    public async Task 批量编辑的置顶下拉()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/post");
        var html = (await site.GetAsync("/admin/content/post", site.Admin, Ct)).Body;
        Assert.Contains("<option value=\"sticky\">置顶</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"unsticky\">不置顶</option>", html, StringComparison.Ordinal);

        async Task BulkAsync(string sticky)
        {
            var response = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(
                ("__RequestVerificationToken", token), ("type", "post"), ("action", "edit"), ("returnUrl", "/admin/content/post"),
                ("ids", Id(seeded.Apple)), ("ids", Id(seeded.Draft)), ("status", ""), ("authorId", ""), ("template", ""), ("sticky", sticky)), site.Admin, Cookie(cookie), Ct);
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        }

        await BulkAsync("sticky");
        Assert.True((await GetAsync(site, seeded.Apple)).Sticky);
        Assert.True((await GetAsync(site, seeded.Draft)).Sticky);

        // 「— 无更改 —」（空值）不动它
        await BulkAsync("");
        Assert.True((await GetAsync(site, seeded.Apple)).Sticky);

        await BulkAsync("unsticky");
        Assert.False((await GetAsync(site, seeded.Apple)).Sticky);
        Assert.False((await GetAsync(site, seeded.Draft)).Sticky);
    }

    [Fact]
    public async Task 批量编辑改状态追加标签并保留半选的分类()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/post");
        // 苹果有「水果」，草稿没有分类：水果仍半选（indeterminate）→ 各自保留；勾上「蔬菜」→ 都挂上
        var response = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(
            ("__RequestVerificationToken", token), ("type", "post"), ("action", "edit"), ("returnUrl", "/admin/content/post"),
            ("ids", Id(seeded.Apple)), ("ids", Id(seeded.Draft)),
            ("status", "pending"), ("authorId", ""), ("template", ""),
            ("terms.category.present", "1"), ("terms.category", Id(seeded.Fruit)), ("terms.category", Id(seeded.Vegetable)), ("terms.category.indeterminate", Id(seeded.Fruit)),
            ("terms.tag.names", "新标签")), site.Admin, Cookie(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/content/post?updated=2", response.Headers.Location.ToString());
        Assert.Equal(ContentStatus.Pending, (await GetAsync(site, seeded.Apple)).Status);
        Assert.Equal(ContentStatus.Pending, (await GetAsync(site, seeded.Draft)).Status);
        await using var scope = site.Site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var apple = await store.ForContentAsync(seeded.Apple, Ct);
        var draft = await store.ForContentAsync(seeded.Draft, Ct);
        Assert.Equal(["水果", "蔬菜"], apple[PostsPlugin.CategoryTaxonomy].Select(static t => t.Name).Order(StringComparer.Ordinal).ToList());
        Assert.Equal(["蔬菜"], draft[PostsPlugin.CategoryTaxonomy].Select(static t => t.Name).ToList());
        Assert.Equal(["新标签", "甜", "红色"], apple[PostsPlugin.TagTaxonomy].Select(static t => t.Name).Order(StringComparer.Ordinal).ToList());
        Assert.Equal(["新标签"], draft[PostsPlugin.TagTaxonomy].Select(static t => t.Name).ToList());
    }

    [Fact]
    public async Task 清空回收站只删回收站里的()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var trashPage = await site.GetAsync("/admin/content/post?status=trashed", site.Admin, Ct);
        Assert.Contains("value=\"empty-trash\"", trashPage.Body, StringComparison.Ordinal);
        Assert.Contains(">清空回收站</button>", trashPage.Body, StringComparison.Ordinal);
        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/post?status=trashed");
        var response = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(("__RequestVerificationToken", token), ("type", "post"), ("action", ""), ("action", "empty-trash"), ("returnUrl", "/admin/content/post?status=trashed")), site.Admin, Cookie(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/content/post?status=trashed&deleted=1", response.Headers.Location.ToString());
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        Assert.Null(await contents.GetAsync(seeded.Trashed, Ct));
        Assert.NotNull(await contents.GetAsync(seeded.Draft, Ct));
    }

    [Fact]
    public async Task 固定链接的样子与标签联想和标签云()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin, $"/admin/content/post/{seeded.Draft}");
        async Task<string> Sample(string slug, string title, long? id)
        {
            var response = await site.FormAsync(Endpoints.ContentEditEndpoints.SamplePermalinkPath, Fields(("__RequestVerificationToken", token), ("type", "post"), ("id", id is null ? "" : Id(id.Value)), ("slug", slug), ("title", title)), site.Admin, Cookie(cookie), Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.GetProperty("slug").GetString()!;
        }

        // 用户填的照保存的规则变干净；被别的内容占用就加 -2；自己的不算占用；没填按标题
        Assert.Equal("my-slug", await Sample("My Slug", "", seeded.Draft));
        Assert.Equal("apple-song-2", await Sample("apple-song", "", seeded.Draft));
        Assert.Equal("apple-song", await Sample("apple-song", "", seeded.Apple));
        Assert.Equal("新的标题", await Sample("", "新的标题", null));

        // 标签联想：至少两个字才问，名字里含就算
        var search = await site.GetAsync($"/admin/_actions/tag-search?taxonomy={PostsPlugin.TagTaxonomy}&q=%E7%BA%A2%E8%89%B2", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, search.StatusCode);
        Assert.Equal(["红色"], JsonSerializer.Deserialize<string[]>(search.Body)!);
        Assert.Empty(JsonSerializer.Deserialize<string[]>((await site.GetAsync($"/admin/_actions/tag-search?taxonomy={PostsPlugin.TagTaxonomy}&q=%E7%BA%A2", site.Admin, Ct)).Body)!);
        // 标签云：名字与次数，按名字排
        var cloud = await site.GetAsync($"/admin/_actions/tag-cloud?taxonomy={PostsPlugin.TagTaxonomy}", site.Admin, Ct);
        using (var json = JsonDocument.Parse(cloud.Body))
        {
            var items = json.RootElement.EnumerateArray().Select(static e => (e.GetProperty("name").GetString(), e.GetProperty("count").GetInt32())).ToList();
            Assert.Contains(("红色", 1), items);
            Assert.Contains(("甜", 1), items);
        }

        // 订阅者不能给内容挂标签：403；匿名 401；没有这个分类法 404
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync($"/admin/_actions/tag-cloud?taxonomy={PostsPlugin.TagTaxonomy}", site.Subscriber, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync($"/admin/_actions/tag-search?taxonomy={PostsPlugin.TagTaxonomy}&q=ab", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/_actions/tag-search?taxonomy=nope&q=ab", site.Admin, Ct)).StatusCode);
    }

    [Fact]
    public async Task 编辑页的显示选项列出全部编辑框与布局并记住一栏()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var path = $"/admin/content/post/{seeded.Apple}?editor=classic";
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Contains("data-np-screen-box=\"tagsdiv-tag\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-screen-box=\"postimagediv\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-screen-columns", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-sortable=\"edit.post\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-tag-cloud=\"tag\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-confirm-leave=\"离开这个页面，您所做的更改将丢失。\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("预览更改", page.Body, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-post\" data-np-post-body", page.Body, StringComparison.Ordinal);

        var (token, cookie) = await CsrfAsync(site, site.Admin, path);
        var saved = await site.FormAsync(Endpoints.ScreenOptionsEndpoints.Path, Fields(("__RequestVerificationToken", token), ("list", "edit.post"), ("ajax", "1"), ("columns", "postexcerpt"), ("layout", "1")), site.Admin, Cookie(cookie), Ct);
        Assert.Equal(StatusCodes.Status204NoContent, saved.StatusCode);
        var screen = saved.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_screen_edit_post=", StringComparison.Ordinal));
        Assert.Contains("cols=1", Uri.UnescapeDataString(screen), StringComparison.Ordinal);
        var oneColumn = await site.GetAsync(path, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = screen }, Ct);
        Assert.Contains("class=\"pg-post is-columns-1\"", oneColumn.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 快速编辑与批量编辑的模板下拉()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", Ct);
        long id;
        await using (var scope = site.Site.CreateScope())
        {
            id = await Save(scope.ServiceProvider.GetRequiredService<IContentStore>(), new ContentDraft("page")
            {
                Title = "关于我们",
                Status = ContentStatus.Published,
                Template = "page-no-title",
                AuthorId = site.Admin.GetUserId(),
            });
        }

        // 页面列表：快速编辑是下拉（默认模板 + 主题声明的），批量编辑同一个下拉最前面多「— 无更改 —」（空串）
        var pages = await site.GetAsync("/admin/content/page", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, pages.StatusCode);
        Assert.Contains("<select class=\"np-select\" name=\"template\" form=\"np-inline-form\" data-np-inline-field=\"template\">", pages.Body, StringComparison.Ordinal);
        Assert.Contains("<select class=\"np-select\" name=\"template\" form=\"np-actions\">", pages.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"default\">默认模板</option>", pages.Body, StringComparison.Ordinal);
        Assert.Contains("<option value=\"page-no-title\">无标题页面</option>", pages.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<input type=\"text\" class=\"np-input\" name=\"template\"", pages.Body, StringComparison.Ordinal);

        // 文章列表：主题没给文章声明模板，快速编辑与批量编辑里都没有这一项
        var posts = await site.GetAsync("/admin/content/post", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, posts.StatusCode);
        Assert.DoesNotContain("name=\"template\"", posts.Body, StringComparison.Ordinal);

        var (token, cookie) = await CsrfAsync(site, site.Admin, "/admin/content/page");
        var headers = Cookie(cookie);

        // 批量编辑：空串 = 无更改
        async Task BulkAsync(string template)
        {
            var response = await site.FormAsync(Endpoints.AdminActionEndpoints.ContentPath, Fields(
                ("__RequestVerificationToken", token), ("type", "page"), ("action", "edit"), ("returnUrl", "/admin/content/page"),
                ("ids", Id(id)), ("status", ""), ("authorId", ""), ("parentId", "-1"), ("template", template)), site.Admin, headers, Ct);
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        }

        await BulkAsync("");
        Assert.Equal("page-no-title", (await GetAsync(site, id)).Template);

        // default = 清空
        await BulkAsync(Services.ContentEditService.DefaultTemplate);
        Assert.Null((await GetAsync(site, id)).Template);

        // 快速编辑：清单里的名字存下来
        var inline = await site.FormAsync(Endpoints.ContentEditEndpoints.InlinePath, Fields(
            ("__RequestVerificationToken", token), ("type", "page"), ("id", Id(id)), ("version", Id((await GetAsync(site, id)).Version)), ("returnUrl", "/admin/content/page"),
            ("title", "关于我们"), ("status", "publish"), ("template", "page-no-title")), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, inline.StatusCode);
        Assert.Equal("page-no-title", (await GetAsync(site, id)).Template);
    }

    private sealed record Seeded(long Apple, long Draft, long Trashed, long Fruit, long Vegetable);

    /// <summary>已发布「苹果之歌」（分类「水果」、标签红色 / 甜）、草稿、回收站里一篇；另有分类「蔬菜」。</summary>
    private static async Task<Seeded> SeedAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var fruit = (await terms.SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "水果", Slug = "fruit" }, Ct)).Term!;
        var vegetable = (await terms.SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "蔬菜", Slug = "vegetable" }, Ct)).Term!;
        var red = (await terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "红色" }, Ct)).Term!;
        var sweet = (await terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "甜" }, Ct)).Term!;
        var admin = site.Admin.GetUserId()!.Value;
        var apple = await Save(contents, new ContentDraft("post")
        {
            Title = "苹果之歌",
            Slug = "apple-song",
            Status = ContentStatus.Published,
            AuthorId = admin,
            Body = Services.ContentEditService.Classic("<p>苹果</p>"),
            Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { [PostsPlugin.CategoryTaxonomy] = [fruit.Id], [PostsPlugin.TagTaxonomy] = [red.Id, sweet.Id] },
        });
        var draft = await Save(contents, new ContentDraft("post") { Title = "草稿一篇", Status = ContentStatus.Draft, AuthorId = admin });
        var trashed = await Save(contents, new ContentDraft("post") { Title = "回收站里的", Status = ContentStatus.Trashed, AuthorId = admin });
        return new Seeded(apple, draft, trashed, fruit.Id, vegetable.Id);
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

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user, string path)
    {
        var page = await site.GetAsync(path, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    private static Dictionary<string, string> Cookie(string cookie) => new(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
