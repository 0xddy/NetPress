using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>编辑页要的两个修订端点：<c>POST …/autosave</c> 自动保存、<c>GET …/revisions/{revisionId}</c> 读一条修订（35 P05 / P06）。</summary>
public sealed class AutosaveApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 自动保存每人每篇一条不改内容也不动版本号()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;
        var postId = await CreateDraftAsync(site, users.Author, "原标题", "原正文");

        // 作者给自己的草稿自动保存：返回一条 kind=autosave 的修订，带编辑器里的标题、摘要与正文
        var saved = await ApiClient.SendAsync(site, "POST", Autosave(postId), new { title = "改了标题", excerpt = "改了摘要", text = "改了正文" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        var revision = ApiClient.Json(saved);
        var revisionId = revision.GetProperty("id").GetInt64();
        Assert.Equal("autosave", revision.GetProperty("kind").GetString());
        Assert.Equal(postId, revision.GetProperty("contentId").GetInt64());
        Assert.Equal(authorId, revision.GetProperty("authorId").GetInt64());
        Assert.Equal("改了标题", revision.GetProperty("title").GetString());
        Assert.Equal("改了摘要", revision.GetProperty("excerpt").GetString());
        Assert.Equal("改了正文", Text(revision));

        // 修订列表要带 autosaves=true 才看得到它；正式修订还是创建时那一条
        var all = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions?autosaves=true", users.Author, cancellationToken: Ct));
        Assert.Contains(revisionId, all.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("id").GetInt64()));
        Assert.Equal(1, all.GetProperty("items").EnumerateArray().Count(static i => i.GetProperty("kind").GetString() == "autosave"));
        var manual = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions", users.Author, cancellationToken: Ct));
        Assert.Equal(1, manual.GetProperty("total").GetInt32());

        // 内容本身没动：标题、正文、版本号都是原来的
        var content = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}", users.Author, cancellationToken: Ct));
        Assert.Equal("原标题", content.GetProperty("title").GetString());
        Assert.Equal(0, content.GetProperty("version").GetInt32());
        Assert.Equal("draft", content.GetProperty("status").GetString());

        // 再保存一次：还是同一条（每人每篇一条），内容版本号仍然不变
        var again = await ApiClient.SendAsync(site, "POST", Autosave(postId), new { title = "又改了", text = "又改了正文" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, again.StatusCode);
        Assert.Equal(revisionId, ApiClient.Json(again).GetProperty("id").GetInt64());
        Assert.Equal("又改了", ApiClient.Json(again).GetProperty("title").GetString());
        var after = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions?autosaves=true", users.Author, cancellationToken: Ct));
        Assert.Equal(1, after.GetProperty("items").EnumerateArray().Count(static i => i.GetProperty("kind").GetString() == "autosave"));
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}", users.Author, cancellationToken: Ct)).GetProperty("version").GetInt32());

        // 没给的属性沿用当前内容（不是上一次自动保存）：只提交标题时正文还是内容里的那一版
        var partial = ApiClient.Json(await ApiClient.SendAsync(site, "POST", Autosave(postId), new { title = "只改标题" }, users.Author, cancellationToken: Ct));
        Assert.Equal("只改标题", partial.GetProperty("title").GetString());
        Assert.Equal("原正文", Text(partial));

        // 匿名 401；订阅者 403（没有编辑能力）
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", Autosave(postId), new { title = "匿名" }, cancellationToken: Ct)).StatusCode);
        var forbidden = await ApiClient.SendAsync(site, "POST", Autosave(postId), new { title = "订阅者" }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);

        // 别人的内容：作者只能编辑自己的，403 带所缺能力
        var others = await CreateDraftAsync(site, users.Editor, "编辑的草稿", "编辑的正文");
        var denied = await ApiClient.SendAsync(site, "POST", Autosave(others), new { title = "偷改" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.Contains("content:post:edit_others", ApiClient.Json(denied).GetProperty("detail").GetString(), StringComparison.Ordinal);

        // 内容不存在、类型不符、类型没注册都是 404
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post/999999/autosave", new { title = "x" }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", $"/api/v1/content/page/{postId}/autosave", new { title = "x" }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", $"/api/v1/content/nope/{postId}/autosave", new { title = "x" }, users.Editor, cancellationToken: Ct)).StatusCode);

        // OpenAPI 文档里有这个端点
        var paths = ApiClient.Json(await ApiClient.GetAsync(site, "/api/openapi/v1.json", cancellationToken: Ct)).GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/content/{type}/{id}/autosave", out _));
    }

    [Fact]
    public async Task 单条修订端点给出正文与字段()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var postId = await CreateDraftAsync(site, users.Author, "初稿", "第一版");
        var otherId = await CreateDraftAsync(site, users.Author, "另一篇", "另一版");

        var revisions = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions", users.Author, cancellationToken: Ct));
        var revisionId = revisions.GetProperty("items")[0].GetProperty("id").GetInt64();

        // 正：带正文与字段，给对比视图用
        var one = await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions/{revisionId}", users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, one.StatusCode);
        var revision = ApiClient.Json(one);
        Assert.Equal(revisionId, revision.GetProperty("id").GetInt64());
        Assert.Equal(postId, revision.GetProperty("contentId").GetInt64());
        Assert.Equal("manual", revision.GetProperty("kind").GetString());
        Assert.Equal("初稿", revision.GetProperty("title").GetString());
        Assert.Equal("第一版", Text(revision));
        Assert.Equal(JsonValueKind.Object, revision.GetProperty("fields").ValueKind);

        // 反：修订不属于这条内容 404；修订不存在 404；订阅者 403；匿名 401
        var otherRevision = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{otherId}/revisions", users.Author, cancellationToken: Ct)).GetProperty("items")[0].GetProperty("id").GetInt64();
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions/{otherRevision}", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions/999999", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions/{revisionId}", users.Subscriber, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions/{revisionId}", cancellationToken: Ct)).StatusCode);
    }

    private static string Autosave(long id) => $"/api/v1/content/post/{id}/autosave";

    private static string? Text(JsonElement revision) =>
        revision.GetProperty("body").GetProperty("blocks")[0].GetProperty("attrs").GetProperty("text").GetString();

    private static async Task<long> CreateDraftAsync(TestSite site, ClaimsPrincipal user, string title, string text)
    {
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title, text, status = "draft" }, user, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        return ApiClient.Json(created).GetProperty("id").GetInt64();
    }
}
