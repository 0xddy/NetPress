using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>仪表盘（照 WordPress index.php），两条场景：管理员的四个小工具 → 作者的快速草稿存成草稿并出现在「您最近的草稿」里 → 排布与显隐存进 cookie → 近期评论的脚本批准 / 回收站 / 撤销；
/// 快速草稿的空表单 → 能力 / 匿名 / 防伪 → 脚本提交回提示 → 动态列出最近发布与即将发布。</summary>
public sealed partial class DashboardTests
{
    private const string Path = Endpoints.AdminActionEndpoints.QuickDraftPath;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 小工具快速草稿排布与近期评论()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(DashboardInitializationPlugin)], Ct);

        // —— 步骤：管理员看到四个小工具 ——
        var response = await site.GetAsync(AdminPaths.Root, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var initialization = site.Site.Services.GetRequiredService<DashboardInitializationProbe>();
        Assert.True(initialization.MenuYielded);
        Assert.True(initialization.ContentQueried);
        Assert.False(initialization.ContentQueriedBeforeMenuCompleted, "布局菜单异步初始化完成前，仪表盘不得开始查询共享请求作用域的数据。");
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">仪表盘</h1>", html, StringComparison.Ordinal);
        foreach (var (key, title) in new[] { ("health", "站点健康状态"), ("glance", "概览"), ("activity", "动态"), ("quick-draft", "快速草稿") })
        {
            Assert.Contains($"id=\"np-dash-{key}-title\">{title}</h2>", html, StringComparison.Ordinal);
            Assert.Contains($"data-np-dash-box=\"{key}\"", html, StringComparison.Ordinal);
            Assert.Contains($"aria-controls=\"np-dash-{key}-inside\" aria-expanded=\"true\"", html, StringComparison.Ordinal);
        }

        // 四列：缺省左列三个、右列快速草稿，三、四列空着（「拖动模块至此」）；首个框不能上移
        Assert.Matches(@"id=""np-dash-sortables-1""[^>]*>\s*<section[^>]*id=""np-dash-health""", html);
        Assert.Matches("id=\"np-dash-sortables-3\"[^>]*data-empty=\"拖动模块至此\"", html);
        Assert.Matches(@"data-np-dash-up[^>]*aria-describedby=""np-dash-health-title"" aria-disabled=""true""", html);
        Assert.Matches(@"data-np-dash-down[^>]*aria-describedby=""np-dash-quick-draft-title"" aria-disabled=""true""", html);
        Assert.Contains("data-np-screen-boxes=\"dashboard\"", html, StringComparison.Ordinal);
        Assert.Contains("<legend class=\"np-screen-meta__legend\">界面元素</legend>", html, StringComparison.Ordinal);

        // 站点健康状态：圆环（先是「结果载入中…」，脚本换成总评）、诊断页链接；概览：已发布条数、评论数、版本与主题
        Assert.Contains("class=\"pg-health-ring\"", html, StringComparison.Ordinal);
        Assert.Contains("结果载入中…", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/diagnostics\">站点健康界面</a>", html, StringComparison.Ordinal);
        Assert.Contains("0 篇已发布的文章", html, StringComparison.Ordinal);
        Assert.Contains("0 条评论", html, StringComparison.Ordinal);
        Assert.Contains("NetPress ", html, StringComparison.Ordinal);
        Assert.Contains("还没有任何动态！", html, StringComparison.Ordinal);
        Assert.Contains($"action=\"{Path}\"", html, StringComparison.Ordinal);
        Assert.Contains("placeholder=\"在想些什么？\"", html, StringComparison.Ordinal);

        // —— 步骤：快速草稿存成当前用户的草稿并出现在最近的草稿里 ——
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        var drafted = await site.FormAsync(
            Path,
            Fields(("type", "post"), ("title", "随手记一笔"), ("content", "第一段\r\n\r\n第二段"), ("__RequestVerificationToken", authorToken)),
            site.Author,
            Headers(authorCookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, drafted.StatusCode);
        Assert.Equal(AdminPaths.Root, drafted.Headers.Location.ToString());
        Assert.Equal(("success", "草稿创建成功。"), Flash(drafted));

        await using (var scope = site.Site.CreateScope())
        {
            var page = await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Draft) with { NoCache = true }, Ct);
            var draft = Assert.Single(page.Items, static c => c.Title == "随手记一笔");
            Assert.Equal(site.Author.GetUserId(), draft.AuthorId);
            Assert.Equal(2, draft.Body.Blocks.Count);
            Assert.All(draft.Body.Blocks, static b => Assert.Equal("core/paragraph", b.Type));
        }

        var authorDashboard = await site.GetAsync(AdminPaths.Root, site.Author, Ct);
        Assert.Contains("您最近的草稿", authorDashboard.Body, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"编辑「随手记一笔」\">随手记一笔</a>", authorDashboard.Body, StringComparison.Ordinal);
        Assert.Contains("第一段 第二段", authorDashboard.Body, StringComparison.Ordinal);
        // 作者看不到站点健康状态
        Assert.DoesNotContain("站点健康状态", authorDashboard.Body, StringComparison.Ordinal);

        // —— 步骤：排布与显隐存进 cookie，仪表盘按它渲染 ——
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var saved = await site.FormAsync(
            Endpoints.DashboardEndpoints.LayoutPath,
            Fields(("1", "activity,glance"), ("2", "health,quick-draft,不认识的"), ("3", ""), ("4", ""), ("closed", "glance"), ("__RequestVerificationToken", token)),
            site.Admin,
            Headers(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status204NoContent, saved.StatusCode);
        var layout = saved.Headers.SetCookie.Select(static c => c!.Split(';')[0]).Single(static c => c.StartsWith(Services.DashboardLayout.CookieName + "=", StringComparison.Ordinal));
        Assert.Equal("1=activity%2Cglance&2=health%2Cquick-draft&3=&4=&closed=glance", Uri.UnescapeDataString(layout[(Services.DashboardLayout.CookieName.Length + 1)..]));

        var arranged = (await site.GetAsync(AdminPaths.Root, site.Admin, Headers(layout + "; np_screen_dashboard=hide%3Dnp-dash-quick-draft"), Ct)).Body;
        Assert.Matches(@"id=""np-dash-sortables-1""[^>]*>\s*<section[^>]*id=""np-dash-activity""", arranged);
        Assert.Matches(@"id=""np-dash-sortables-2""[^>]*>\s*<section[^>]*id=""np-dash-health""", arranged);
        Assert.Contains("class=\"np-postbox np-postbox--rounded pg-dash__box is-closed\" id=\"np-dash-glance\"", arranged, StringComparison.Ordinal);
        Assert.Matches(@"id=""np-dash-quick-draft"" data-np-dash-box=""quick-draft"" hidden", arranged);
        Assert.Matches(@"<input type=""checkbox"" value=""np-dash-quick-draft""(?! checked)", arranged);

        // 没有防伪令牌不写
        var forged = await site.FormAsync(Endpoints.DashboardEndpoints.LayoutPath, Fields(("1", "glance")), site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, forged.StatusCode);

        // —— 步骤：近期评论脚本批准、回收站与撤销 ——
        long id;
        await using (var scope = site.Site.CreateScope())
        {
            var post = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post") { Title = "秋日登山", Status = ContentStatus.Published, AuthorId = site.Admin.GetUserId() }, Ct);
            var comment = await scope.ServiceProvider.GetRequiredService<NetPress.Comments.ICommentStore>().SaveAsync(
                new NetPress.Comments.CommentDraft(post.Content!.Id) { AuthorName = "王磊", AuthorEmail = "wanglei@example.com", Body = "登山杖选碳纤维还是铝合金？", Status = NetPress.Comments.CommentStatus.Pending },
                Ct);
            id = comment.Comment!.Id;
        }

        var dashboard = await site.GetAsync(AdminPaths.Root, site.Admin, Ct);
        Assert.Contains($"id=\"np-dash-comment-{id}\" data-np-dash-comment=\"{id}\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-dash-act=\"approve\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("<template id=\"np-dash-undo-trash\"><strong></strong> 的评论已移动至回收站。</template>", dashboard.Body, StringComparison.Ordinal);

        async Task<System.Text.Json.JsonElement> ActAsync(params (string Name, string Value)[] fields)
        {
            var acted = await site.FormAsync(Endpoints.DashboardEndpoints.CommentPath, Fields([.. fields, ("id", id.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("__RequestVerificationToken", token)]), site.Admin, Headers(cookie), Ct);
            Assert.Equal(StatusCodes.Status200OK, acted.StatusCode);
            using var json = System.Text.Json.JsonDocument.Parse(acted.Body);
            return json.RootElement.Clone();
        }

        var approved = await ActAsync(("action", "approve"));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(1, approved.GetProperty("counts").GetProperty("approved").GetInt32());
        Assert.Equal(0, approved.GetProperty("counts").GetProperty("pending").GetInt32());

        var trashed = await ActAsync(("action", "trash"));
        Assert.Equal("trashed", trashed.GetProperty("status").GetString());
        Assert.Equal(0, trashed.GetProperty("counts").GetProperty("all").GetInt32());
        Assert.Equal(1, trashed.GetProperty("counts").GetProperty("trashed").GetInt32());

        // 撤销：回到操作之前的状态（只认待审与已批准）
        var restored = await ActAsync(("action", "restore"), ("status", "approved"));
        Assert.Equal("approved", restored.GetProperty("status").GetString());
        var bad = await site.FormAsync(Endpoints.DashboardEndpoints.CommentPath, Fields(("action", "restore"), ("status", "spam"), ("id", id.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("__RequestVerificationToken", token)), site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, bad.StatusCode);

        // 不能审核评论的人
        var (authorToken2, authorCookie2) = await CsrfAsync(site, site.Author);
        var forbidden = await site.FormAsync(Endpoints.DashboardEndpoints.CommentPath, Fields(("action", "approve"), ("id", id.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("__RequestVerificationToken", authorToken2)), site.Author, Headers(authorCookie2), Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task 快速草稿的校验能力脚本提交与动态()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：标题与内容都空不建草稿 ——
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var blank = await site.FormAsync(Path, Fields(("type", "post"), ("title", " "), ("content", ""), ("__RequestVerificationToken", token)), site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, blank.StatusCode);
        Assert.Equal(("error", "无法创建标题和内容为空的草稿文章。"), Flash(blank));

        await using (var scope = site.Site.CreateScope())
        {
            var page = await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Draft) with { NoCache = true }, Ct);
            Assert.Equal(0, page.Total);
        }

        // —— 步骤：没有新建能力、匿名与防伪过期都建不了 ——
        // 订阅者没有新建文章的能力：仪表盘不显示快速草稿，提交也被拒
        var subscriberDashboard = await site.GetAsync(AdminPaths.Root, site.Subscriber, Ct);
        Assert.DoesNotContain("快速草稿", subscriberDashboard.Body, StringComparison.Ordinal);
        var (subscriberToken, subscriberCookie) = await CsrfAsync(site, site.Subscriber);
        var forbidden = await site.FormAsync(Path, Fields(("type", "post"), ("title", "不该存"), ("__RequestVerificationToken", subscriberToken)), site.Subscriber, Headers(subscriberCookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, forbidden.StatusCode);
        Assert.Equal(("error", "没有权限新建草稿。"), Flash(forbidden));

        var anonymous = await site.FormAsync(Path, Fields(("type", "post"), ("title", "不该存")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);

        var expired = await site.FormAsync(Path, Fields(("type", "post"), ("title", "不该存")), site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, expired.StatusCode);
        Assert.Equal(("error", "无法提交此表单，请刷新并重试。"), Flash(expired));

        await using (var scope = site.Site.CreateScope())
        {
            var page = await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Draft) with { NoCache = true }, Ct);
            Assert.DoesNotContain(page.Items, static c => c.Title == "不该存");
        }

        // —— 步骤：快速草稿脚本提交回提示与最近的草稿 ——
        var ok = await site.FormAsync(Path, Fields(("type", "post"), ("title", "脚本草稿"), ("content", "正文"), ("ajax", "1"), ("__RequestVerificationToken", token)), site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status200OK, ok.StatusCode);
        using (var json = System.Text.Json.JsonDocument.Parse(ok.Body))
        {
            Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("草稿创建成功。", json.RootElement.GetProperty("message").GetString());
            var first = json.RootElement.GetProperty("drafts")[0];
            Assert.Equal("脚本草稿", first.GetProperty("title").GetString());
            Assert.StartsWith("/admin/posts/", first.GetProperty("editUrl").GetString(), StringComparison.Ordinal);
            Assert.Equal("正文", first.GetProperty("excerpt").GetString());
        }

        // 不写闪存（页面就地出提示）
        Assert.DoesNotContain(ok.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));

        var empty = await site.FormAsync(Path, Fields(("type", "post"), ("title", ""), ("content", " "), ("ajax", "1"), ("__RequestVerificationToken", token)), site.Admin, Headers(cookie), Ct);
        using (var failed = System.Text.Json.JsonDocument.Parse(empty.Body))
        {
            Assert.False(failed.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("无法创建标题和内容为空的草稿文章。", failed.RootElement.GetProperty("message").GetString());
        }

        // —— 步骤：动态列出最近发布与即将发布（定时文章遵循 EditOthers 边界） ——
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var adminId = site.Admin.GetUserId();
            var authorId = site.Author.GetUserId();
            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "已经发了", Status = ContentStatus.Published, AuthorId = adminId }, Ct)).Vetoed);
            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "明天再发", Status = ContentStatus.Scheduled, PublishedAt = DateTimeOffset.UtcNow.AddDays(3), AuthorId = adminId }, Ct)).Vetoed);
            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "作者定时", Status = ContentStatus.Scheduled, PublishedAt = DateTimeOffset.UtcNow.AddDays(2), AuthorId = authorId }, Ct)).Vetoed);
        }

        var html = (await site.GetAsync(AdminPaths.Root, site.Admin, Ct)).Body;
        Assert.Contains("<h3>最近发布</h3>", html, StringComparison.Ordinal);
        Assert.Contains("<h3>即将发布</h3>", html, StringComparison.Ordinal);
        Assert.Contains(">已经发了</a>", html, StringComparison.Ordinal);
        Assert.Contains(">明天再发</a>", html, StringComparison.Ordinal);
        Assert.Contains(">作者定时</a>", html, StringComparison.Ordinal);
        Assert.Contains("1 篇已发布的文章", html, StringComparison.Ordinal);
        Assert.DoesNotContain("还没有任何动态！", html, StringComparison.Ordinal);

        var authorHtml = (await site.GetAsync(AdminPaths.Root, site.Author, Ct)).Body;
        Assert.Contains(">作者定时</a>", authorHtml, StringComparison.Ordinal);
        Assert.DoesNotContain(">明天再发</a>", authorHtml, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> Headers(string cookie) => new(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user)
    {
        var page = await site.GetAsync(AdminPaths.Root, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    /// <summary>读闪存 cookie（URL 编码的 JSON）：色调与文字。</summary>
    private static (string Tone, string Text) Flash(TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
