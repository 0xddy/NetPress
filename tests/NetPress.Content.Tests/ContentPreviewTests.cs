using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>草稿预览 <c>/_np/preview/{id}</c>（35 P05「预览」）：能编辑这条的人按前台模板看任何状态的内容，匿名访问草稿的固定链接仍然 404。</summary>
public sealed class ContentPreviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 作者能按前台模板预览自己的草稿()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var postId = await CreateAsync(site, users.Author, "未发布的稿子", "草稿里的正文", "draft");

        var preview = await site.SendAsync(ContentPreview.Path(postId), users.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.StartsWith("text/html", preview.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<h1>未发布的稿子</h1>", preview.Body, StringComparison.Ordinal);
        Assert.Contains("<p>草稿里的正文</p>", preview.Body, StringComparison.Ordinal);

        // 预览页不进缓存、不进搜索引擎（防伪令牌还会往 Cache-Control 里加 no-cache）
        Assert.Contains("no-store", preview.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Equal("noindex", preview.Headers["X-Robots-Tag"].ToString());

        // 其它非公开状态同样能预览
        foreach (var status in new[] { "pending", "private" })
        {
            var id = await CreateAsync(site, users.Editor, $"{status} 的稿子", "正文", status);
            var response = await site.SendAsync(ContentPreview.Path(id), users.Editor, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Contains($"<h1>{status} 的稿子</h1>", response.Body, StringComparison.Ordinal);
        }

        // 固定链接照旧只给已发布的：匿名访问草稿的固定链接仍然 404，同一条内容的预览地址给 200
        var hidden = await CreateAsync(site, users.Author, "Hidden Draft", "藏着的正文", "draft");
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/hidden-draft", Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(ContentPreview.Path(hidden), users.Author, Ct)).StatusCode);
        var published = await CreateAsync(site, users.Author, "Published Post", "正文", "published");
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync("/published-post", Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(ContentPreview.Path(published), users.Author, Ct)).StatusCode);
    }

    [Fact]
    public async Task 预览能叠加自己的自动保存()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var postId = await CreateAsync(site, users.Author, "存着的标题", "存着的正文", "draft");
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/content/post/{postId}/autosave", new { title = "自动保存的标题", text = "自动保存的正文" }, users.Author, cancellationToken: Ct)).StatusCode);

        // 不带开关：看的是存着的那一版
        var stored = await site.SendAsync(ContentPreview.Path(postId), users.Author, Ct);
        Assert.Contains("<h1>存着的标题</h1>", stored.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("自动保存的标题", stored.Body, StringComparison.Ordinal);

        // ?autosave=1：标题与正文都换成自动保存里的
        var autosaved = await site.SendAsync(ContentPreview.Path(postId, autosave: true), users.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, autosaved.StatusCode);
        Assert.Contains("<h1>自动保存的标题</h1>", autosaved.Body, StringComparison.Ordinal);
        Assert.Contains("<p>自动保存的正文</p>", autosaved.Body, StringComparison.Ordinal);

        // 没有自动保存时开关不碍事
        var other = await CreateAsync(site, users.Author, "没自动保存", "正文", "draft");
        var fallback = await site.SendAsync(ContentPreview.Path(other, autosave: true), users.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, fallback.StatusCode);
        Assert.Contains("<h1>没自动保存</h1>", fallback.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 预览要登录能编辑回收站里的看不到()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var postId = await CreateAsync(site, users.Author, "草稿", "正文", "draft");

        // 匿名要登录；订阅者没有编辑能力
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.SendAsync(ContentPreview.Path(postId), Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(ContentPreview.Path(postId), users.Subscriber, Ct)).StatusCode);

        // 别人的草稿：作者只能编辑自己的
        var others = await CreateAsync(site, users.Editor, "编辑的草稿", "正文", "draft");
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(ContentPreview.Path(others), users.Author, Ct)).StatusCode);

        // 不存在的内容、回收站里的内容都是 404（按前台的 404 模板渲染）
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(ContentPreview.Path(999999), users.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new { status = "trashed" }, users.Editor, cancellationToken: Ct)).StatusCode);
        var trashed = await site.SendAsync(ContentPreview.Path(postId), users.Editor, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, trashed.StatusCode);

        // 不是预览地址的 /_np/… 照旧走前端控制器（404）
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/_np/preview/abc", users.Editor, Ct)).StatusCode);
    }

    private static async Task<long> CreateAsync(TestSite site, ClaimsPrincipal user, string title, string text, string status)
    {
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title, text, status }, user, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        return ApiClient.Json(created).GetProperty("id").GetInt64();
    }
}
