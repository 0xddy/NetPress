using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>仪表盘（照 WordPress index.php）：站点健康状态、概览、动态与「快速草稿」——草稿真存进内容存储、出现在「您最近的草稿」里；
/// 动作端点的能力判定、空表单与防伪。</summary>
public sealed partial class DashboardTests
{
    private const string Path = Endpoints.AdminActionEndpoints.QuickDraftPath;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 快速草稿存成当前用户的草稿并出现在最近的草稿里()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Author);
        var response = await site.FormAsync(
            Path,
            Fields(("type", "post"), ("title", "随手记一笔"), ("content", "第一段\r\n\r\n第二段"), ("__RequestVerificationToken", token)),
            site.Author,
            Headers(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(AdminPaths.Root, response.Headers.Location.ToString());
        Assert.Equal(("success", "草稿已保存。"), Flash(response));

        await using (var scope = site.Site.CreateScope())
        {
            var page = await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Draft) with { NoCache = true }, Ct);
            var draft = Assert.Single(page.Items, static c => c.Title == "随手记一笔");
            Assert.Equal(site.Author.GetUserId(), draft.AuthorId);
            Assert.Equal(2, draft.Body.Blocks.Count);
            Assert.All(draft.Body.Blocks, static b => Assert.Equal("core/paragraph", b.Type));
        }

        var dashboard = await site.GetAsync(AdminPaths.Root, site.Author, Ct);
        Assert.Contains("您最近的草稿", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"编辑「随手记一笔」\">随手记一笔</a>", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("第一段 第二段", dashboard.Body, StringComparison.Ordinal);
        // 作者看不到站点健康状态
        Assert.DoesNotContain("站点健康状态", dashboard.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 管理员看到四个小工具()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var response = await site.GetAsync(AdminPaths.Root, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">仪表盘</h1>", html, StringComparison.Ordinal);
        foreach (var (key, title) in new[] { ("health", "站点健康状态"), ("glance", "概览"), ("activity", "动态"), ("quick-draft", "快速草稿") })
        {
            Assert.Contains($"id=\"np-dash-{key}-title\">{title}</h2>", html, StringComparison.Ordinal);
            Assert.Contains($"data-np-toggle=\"np-dash-{key}-inside\"", html, StringComparison.Ordinal);
        }

        // 站点健康状态：圆环、总评与诊断页链接；概览：已发布条数、评论数、版本与主题
        Assert.Contains("class=\"pg-health-ring\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/diagnostics\">站点健康界面</a>", html, StringComparison.Ordinal);
        Assert.Contains("0 篇已发布的文章", html, StringComparison.Ordinal);
        Assert.Contains("0 条评论", html, StringComparison.Ordinal);
        Assert.Contains("NetPress ", html, StringComparison.Ordinal);
        Assert.Contains("还没有任何动态！", html, StringComparison.Ordinal);
        Assert.Contains($"action=\"{Path}\"", html, StringComparison.Ordinal);
        Assert.Contains("placeholder=\"在想些什么？\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 标题与内容都空不建草稿()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var response = await site.FormAsync(Path, Fields(("type", "post"), ("title", " "), ("content", ""), ("__RequestVerificationToken", token)), site.Admin, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(("error", "标题和内容不能都为空。"), Flash(response));

        await using var scope = site.Site.CreateScope();
        var page = await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Draft) with { NoCache = true }, Ct);
        Assert.Equal(0, page.Total);
    }

    [Fact]
    public async Task 没有新建能力匿名与防伪过期都建不了()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // 订阅者没有新建文章的能力：仪表盘不显示快速草稿，提交也被拒
        var dashboard = await site.GetAsync(AdminPaths.Root, site.Subscriber, Ct);
        Assert.DoesNotContain("快速草稿", dashboard.Body, StringComparison.Ordinal);
        var (token, cookie) = await CsrfAsync(site, site.Subscriber);
        var forbidden = await site.FormAsync(Path, Fields(("type", "post"), ("title", "不该存"), ("__RequestVerificationToken", token)), site.Subscriber, Headers(cookie), Ct);
        Assert.Equal(StatusCodes.Status302Found, forbidden.StatusCode);
        Assert.Equal(("error", "没有权限新建草稿。"), Flash(forbidden));

        var anonymous = await site.FormAsync(Path, Fields(("type", "post"), ("title", "不该存")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);

        var expired = await site.FormAsync(Path, Fields(("type", "post"), ("title", "不该存")), site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, expired.StatusCode);
        Assert.Equal(("error", "表单已过期，请重试。"), Flash(expired));

        await using var scope = site.Site.CreateScope();
        var page = await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Draft) with { NoCache = true }, Ct);
        Assert.DoesNotContain(page.Items, static c => c.Title == "不该存");
    }

    [Fact]
    public async Task 动态列出最近发布与即将发布()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var authorId = site.Admin.GetUserId();
            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "已经发了", Status = ContentStatus.Published, AuthorId = authorId }, Ct)).Vetoed);
            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "明天再发", Status = ContentStatus.Scheduled, PublishedAt = DateTimeOffset.UtcNow.AddDays(3), AuthorId = authorId }, Ct)).Vetoed);
        }

        var html = (await site.GetAsync(AdminPaths.Root, site.Admin, Ct)).Body;
        Assert.Contains("<h3>最近发布</h3>", html, StringComparison.Ordinal);
        Assert.Contains("<h3>即将发布</h3>", html, StringComparison.Ordinal);
        Assert.Contains(">已经发了</a>", html, StringComparison.Ordinal);
        Assert.Contains(">明天再发</a>", html, StringComparison.Ordinal);
        Assert.Contains("1 篇已发布的文章", html, StringComparison.Ordinal);
        Assert.DoesNotContain("还没有任何动态！", html, StringComparison.Ordinal);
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
