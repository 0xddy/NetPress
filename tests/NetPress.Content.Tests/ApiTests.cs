using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Api;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Identity;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Comments;
using NetPress.Modules.Mcp;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Contents.Tests;

/// <summary>活动类型（两个可索引字段）、一组插件端点（公开 / 按能力）、给文章响应加一个字段的钩子。</summary>
public sealed class SignedInProbe
{
    public UserSignedIn? Last { get; set; }
}

public sealed class ApiPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        services.AddSingleton<SignedInProbe>();
    }

    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.On(UserHooks.SignedIn, static (e, ctx) =>
        {
            ctx.Services.GetRequiredService<SignedInProbe>().Last = e;
            return ValueTask.CompletedTask;
        }, id: "api-signin-ip-probe");
        shell.ContentTypes.Add("event", t => t
            .Label("活动")
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Author)
            .Public("/events/{slug}")
            .Fields(f => f
                .DateTime("starts_at", "开始时间", indexed: true)
                .Integer("capacity", "名额", indexed: true, min: 0)
                .Select("tags", "标签", ["a", "b", "c"], indexed: true, multiple: true)));
        shell.Api.Map("v1", api =>
        {
            api.MapGet("/ping", static () => Results.Ok(new Dictionary<string, bool> { ["pong"] = true }));
            api.MapGet("/secret", static () => Results.Ok("ok")).RequireCapability(Capabilities.SiteSettings);
            api.MapGet("/whoami", static (HttpContext http) => Results.Ok(new Dictionary<string, object?>
            {
                ["name"] = http.User.Identity?.Name,
                ["isEditor"] = http.User.IsInRole(CoreRoles.Editor),
                ["isSubscriber"] = http.User.IsInRole(CoreRoles.Subscriber),
                ["roles"] = http.User.FindAll(ClaimTypes.Role).Select(static c => c.Value).Order(StringComparer.Ordinal).ToArray(),
            })).RequireAuthorization();
        });
        shell.Hooks.FilterAsync(ApiHooks.ContentResponse.For("post"), static (json, _, _) => ValueTask.FromResult(json.With("wordCount", 42)), id: "word-count");
    }
}

internal static class ApiClient
{
    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static Task<TestResponse> GetAsync(TestSite site, string path, ClaimsPrincipal? user = null, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default) =>
        site.SendAsync(new TestRequest(path) { User = user, Headers = headers ?? NoHeaders }, cancellationToken);

    public static Task<TestResponse> SendAsync(TestSite site, string method, string path, object? body = null, ClaimsPrincipal? user = null, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default) =>
        site.SendAsync(new TestRequest(path) { Method = method, User = user, Body = body is null ? null : JsonSerializer.Serialize(body, body.GetType(), JsonSerializerOptions.Web), ContentType = "application/json", Headers = headers ?? NoHeaders }, cancellationToken);

    public static Task<TestResponse> FormAsync(TestSite site, string path, IReadOnlyDictionary<string, string> fields, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default) =>
        site.SendAsync(new TestRequest(path) { Method = "POST", Body = string.Join('&', fields.Select(static kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))), ContentType = "application/x-www-form-urlencoded", Headers = headers ?? NoHeaders }, cancellationToken);

    public static JsonElement Json(TestResponse response) => JsonDocument.Parse(response.Body).RootElement.Clone();

    public static string Cookie(TestResponse response, string name)
    {
        foreach (var header in response.Headers.SetCookie)
        {
            var pair = header!.Split(';')[0];
            if (pair.StartsWith(name + "=", StringComparison.Ordinal))
            {
                return pair;
            }
        }

        throw new InvalidOperationException($"响应没有设 {name} cookie：{string.Join(" | ", response.Headers.SetCookie!)}");
    }

    public static Dictionary<string, string> Headers(params (string Name, string Value)[] headers) =>
        headers.ToDictionary(static h => h.Name, static h => h.Value, StringComparer.OrdinalIgnoreCase);

    public static (byte[] Body, string ContentType) Multipart(string fileField, string fileName, byte[] content, string mime, params (string Name, string Value)[] fields)
    {
        var boundary = "----np" + Guid.NewGuid().ToString("N");
        using var stream = new MemoryStream();
        foreach (var (name, value) in fields)
        {
            stream.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n"));
        }

        stream.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{fileField}\"; filename=\"{fileName}\"\r\nContent-Type: {mime}\r\n\r\n"));
        stream.Write(content);
        stream.Write(Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n"));
        return (stream.ToArray(), $"multipart/form-data; boundary={boundary}");
    }

    /// <summary>1×1 的 PNG。</summary>
    public static byte[] Pixel { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}

internal sealed record TestUsers(ClaimsPrincipal Admin, ClaimsPrincipal Editor, ClaimsPrincipal Author, ClaimsPrincipal Contributor, ClaimsPrincipal Subscriber)
{
    public const string Password = "secret-pass-1";

    public static async Task<TestUsers> CreateAsync(TestSite site, CancellationToken cancellationToken)
    {
        await using var scope = site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        async Task<ClaimsPrincipal> Create(string name, string role)
        {
            var result = await users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.com", Roles = [role] }, Password, cancellationToken);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return NetPressClaims.ForUser(result.User!.Id, name);
        }

        return new TestUsers(await Create("admin", CoreRoles.Administrator), await Create("editor", CoreRoles.Editor), await Create("author", CoreRoles.Author), await Create("contributor", CoreRoles.Contributor), await Create("subscriber", CoreRoles.Subscriber));
    }
}

/// <summary>内容资源的 REST，一个站点走完：增删改查、条件请求、能力与草稿可见性、列表与过滤、修订与恢复，最后按角色跑一遍能力矩阵。</summary>
public sealed class ContentApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 作者和投稿者只从公开无密码内容复用字段名()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        async Task<long> SaveAsync(string type, string title, string status, ClaimsPrincipal user, string? password, params string[] keys)
        {
            var saved = await store.SaveAsync(new ContentDraft(type)
            {
                Title = title,
                Status = status,
                AuthorId = user.GetUserId(),
                Password = password,
                CustomFields = keys.ToDictionary(static key => key, static _ => (IReadOnlyList<string>)["字段值不返回"]),
            }, Ct);
            return saved.Content!.Id;
        }

        await SaveAsync("page", "公开页面", ContentStatus.Published, users.Admin, null, "共享名称", "source");
        await SaveAsync("post", "公开文章", ContentStatus.Published, users.Admin, null, "source");
        await SaveAsync("page", "密码页面", ContentStatus.Published, users.Admin, "secret", "密码字段");
        await SaveAsync("post", "私密文章", ContentStatus.Private, users.Admin, null, "私密字段");
        var foreign = await SaveAsync("post", "他人草稿", ContentStatus.Draft, users.Admin, null, "他人字段");
        var own = await SaveAsync("post", "投稿草稿", ContentStatus.Draft, users.Contributor, null, "当前稿件字段");

        const string path = "/api/v1/content/post/custom-field-keys";
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, path, users.Subscriber, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, $"{path}?id={foreign}", users.Contributor, cancellationToken: Ct)).StatusCode);
        var author = await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct);
        var contributor = await ApiClient.GetAsync(site, $"{path}?id={own}", users.Contributor, cancellationToken: Ct);
        foreach (var response in new[] { author, contributor })
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Equal("private, no-store", response.Headers.CacheControl.ToString());
            Assert.Equal(["source", "共享名称"], ApiClient.Json(response).EnumerateArray().Select(static key => key.GetString()));
        }
    }

    [Fact]
    public async Task 单独修改文章形式后旧版本读取新值并拒绝过期写入()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(ApiPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: static services =>
            {
                services.RemoveAll<NetPressIdentityOptions>();
                services.AddSingleton(new NetPressIdentityOptions { AllowInsecureOAuth = true });
            });
        var users = await TestUsers.CreateAsync(site, Ct);
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "引用", status = "published", format = "quote" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var path = created.Headers.Location.ToString();
        var old = created.Headers.ETag.ToString();
        var updated = await ApiClient.SendAsync(site, "PUT", path, new { format = "standard" }, users.Author, ApiClient.Headers(("If-Match", old)), Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        Assert.NotEqual(old, updated.Headers.ETag.ToString());
        var reread = await ApiClient.GetAsync(site, path, headers: ApiClient.Headers(("If-None-Match", old)), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, reread.StatusCode);
        Assert.Equal("standard", ApiClient.Json(reread).GetProperty("format").GetString());
        Assert.Equal(StatusCodes.Status304NotModified, (await ApiClient.GetAsync(site, path, headers: ApiClient.Headers(("If-None-Match", updated.Headers.ETag.ToString())), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, (await ApiClient.SendAsync(site, "PUT", path, new { format = "quote" }, users.Author, ApiClient.Headers(("If-Match", old)), Ct)).StatusCode);
    }

    [Fact]
    public async Task 内容资源的增删改查条件请求过滤与能力矩阵()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(ApiPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: static services =>
            {
                services.RemoveAll<NetPressIdentityOptions>();
                services.AddSingleton(new NetPressIdentityOptions { AllowInsecureOAuth = true });
            });
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;

        // —— 步骤：创建 ——
        // 匿名 401；作者 201，作者缺省是自己，slug 自动生成，URL 来自固定链接
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "匿名" }, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/nope", new { title = "x" }, users.Author, cancellationToken: Ct)).StatusCode);
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "Hello API", text = "第一段\n第二段", excerpt = "摘要", status = "published" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var post = ApiClient.Json(created);
        var postId = post.GetProperty("id").GetInt64();
        Assert.Equal("hello-api", post.GetProperty("slug").GetString());
        Assert.Equal(authorId, post.GetProperty("authorId").GetInt64());
        Assert.Equal("/hello-api", post.GetProperty("url").GetString());
        Assert.Equal(42, post.GetProperty("wordCount").GetInt32());
        Assert.Equal("W/\"0\"", created.Headers.ETag.ToString());
        Assert.Equal($"/api/v1/content/post/{postId}", created.Headers.Location.ToString());

        // —— 步骤：读 ——
        // 匿名可读已发布；ETag 命中 304；include 内嵌作者与术语
        var read = await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}?include=author,terms", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, read.StatusCode);
        var detail = ApiClient.Json(read);
        Assert.Equal("author", detail.GetProperty("author").GetProperty("userName").GetString());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { displayName = "新署名" }, users.Author, cancellationToken: Ct)).StatusCode);
        var reread = await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}?include=author,terms", headers: ApiClient.Headers(("If-None-Match", read.Headers.ETag.ToString())), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, reread.StatusCode);
        Assert.Equal("新署名", ApiClient.Json(reread).GetProperty("author").GetProperty("displayName").GetString());
        Assert.False(detail.TryGetProperty("revisionCount", out _));
        var countPath = $"/api/v1/content/post/{postId}?revisionCount=1";
        var counted = await ApiClient.GetAsync(site, countPath, users.Author, ApiClient.Headers(("If-None-Match", "W/\"0\"")), Ct);
        Assert.Equal("private, no-store", counted.Headers.CacheControl.ToString());
        Assert.Equal(1, ApiClient.Json(counted).GetProperty("revisionCount").GetInt32());
        Assert.False(ApiClient.Json(await ApiClient.GetAsync(site, countPath, cancellationToken: Ct)).TryGetProperty("revisionCount", out _));
        Assert.False(ApiClient.Json(await ApiClient.GetAsync(site, countPath, users.Subscriber, cancellationToken: Ct)).TryGetProperty("revisionCount", out _));
        Assert.False(detail.GetProperty("author").TryGetProperty("email", out _));
        Assert.Equal(StatusCodes.Status304NotModified, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}", headers: ApiClient.Headers(("If-None-Match", "W/\"0\"")), cancellationToken: Ct)).StatusCode);

        // —— 步骤：改 ——
        // 两个执笔人的自动草稿相互独立；编辑代作者正式保存，仅清除编辑自己的自动草稿。
        Assert.Equal(StatusCodes.Status412PreconditionFailed, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new { title = "改" }, users.Author, ApiClient.Headers(("If-Match", "W/\"9\"")), Ct)).StatusCode);
        var autosavePath = $"/api/v1/content/post/{postId}/autosave";
        var authorAuto = ApiClient.Json(await ApiClient.SendAsync(site, "POST", autosavePath, new { title = "作者草稿" }, users.Author, cancellationToken: Ct));
        var editorAuto = ApiClient.Json(await ApiClient.SendAsync(site, "POST", autosavePath, new { title = "编辑草稿" }, users.Editor, cancellationToken: Ct));
        Assert.NotEqual(authorAuto.GetProperty("id").GetInt64(), editorAuto.GetProperty("id").GetInt64());
        Assert.Equal(users.Editor.GetUserId(), editorAuto.GetProperty("authorId").GetInt64());
        var updated = await ApiClient.SendAsync(site, "PUT", countPath, new { title = "Hello API 2" }, users.Editor, ApiClient.Headers(("If-Match", "W/\"0\"")), Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        Assert.Equal(1, ApiClient.Json(updated).GetProperty("version").GetInt32());
        Assert.Equal("Hello API 2", ApiClient.Json(updated).GetProperty("title").GetString());
        Assert.Equal(2, ApiClient.Json(updated).GetProperty("revisionCount").GetInt32());
        Assert.Equal(authorId, ApiClient.Json(updated).GetProperty("authorId").GetInt64());
        // 正式保存后迟到的旧版本自动保存不得覆盖复活为新的备份，匹配当前版本号仍可正常自动保存（D6-BUG-07）。
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "POST", autosavePath, new { title = "迟到的旧草稿", version = 0 }, users.Editor, cancellationToken: Ct)).StatusCode);
        var history = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions?autosaves=true", users.Editor, cancellationToken: Ct)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(authorAuto.GetProperty("id").GetInt64(), Assert.Single(history, r => r.GetProperty("kind").GetString() == "autosave").GetProperty("id").GetInt64());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", autosavePath, new { title = "基于最新版本的自动草稿", version = 1 }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(users.Editor.GetUserId(), Assert.Single(history, r => r.GetProperty("title").GetString() == "Hello API 2").GetProperty("authorId").GetInt64());
        var summaryPath = $"/api/v1/content/post/{postId}/revisions?summary=1";
        var summaries = await ApiClient.GetAsync(site, summaryPath, users.Editor, cancellationToken: Ct);
        Assert.Equal("private, no-store", summaries.Headers.CacheControl.ToString());
        var timeline = ApiClient.Json(summaries).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(history.Where(r => r.GetProperty("kind").GetString() != "autosave").Select(r => r.GetProperty("id").GetInt64()), timeline.Select(r => r.GetProperty("id").GetInt64()));
        Assert.All(timeline, r =>
        {
            Assert.False(r.TryGetProperty("body", out _));
            Assert.False(r.TryGetProperty("fields", out _));
            Assert.False(r.TryGetProperty("excerpt", out _));
            Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("authorName").GetString()));
        });
        Assert.True(history[0].TryGetProperty("body", out _));
        Assert.Equal(3, ApiClient.Json(await ApiClient.GetAsync(site, summaryPath + "&autosaves=true", users.Editor, cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, summaryPath, users.Subscriber, cancellationToken: Ct)).StatusCode);

        // 投稿者：不能改别人的，也不能发布自己的（403 带所缺能力）
        var forbidden = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new { title = "偷改" }, users.Contributor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Contains("content:post:edit_others", ApiClient.Json(forbidden).GetProperty("detail").GetString(), StringComparison.Ordinal);
        var draft = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "投稿" }, users.Contributor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, draft.StatusCode);
        var draftId = ApiClient.Json(draft).GetProperty("id").GetInt64();
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{draftId}", new { status = "published" }, users.Contributor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "直接发布", status = "published" }, users.Contributor, cancellationToken: Ct)).StatusCode);

        // —— 步骤：草稿只有能编辑的人看得到 ——
        // 匿名 401 / 404，作者看不到投稿者的，编辑看得到
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{draftId}", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{draftId}", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{draftId}", users.Editor, cancellationToken: Ct)).StatusCode);

        // —— 步骤：列表 ——
        // 匿名只有已发布；status=draft 匿名 401；作者只看自己的草稿、编辑看全部；分页头
        var anonymous = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post", cancellationToken: Ct));
        Assert.Equal(1, anonymous.GetProperty("total").GetInt32());
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/content/post?status=draft", cancellationToken: Ct)).StatusCode);
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?status=draft", users.Author, cancellationToken: Ct)).GetProperty("total").GetInt32());
        var drafts = await ApiClient.GetAsync(site, "/api/v1/content/post?status=draft,published&pageSize=1", users.Editor, cancellationToken: Ct);
        Assert.Equal("2", drafts.Headers["X-Total-Count"].ToString());
        Assert.Contains("rel=\"next\"", drafts.Headers.Link.ToString(), StringComparison.Ordinal);

        // —— 步骤：校验失败 422 与字段、术语过滤 ——
        // 活动名额为负
        long tech;
        await using (var scope = site.CreateScope())
        {
            tech = (await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech" }, Ct)).Term!.Id;
        }

        var invalid = await ApiClient.SendAsync(site, "POST", "/api/v1/content/event", new { title = "坏活动", status = "published", fields = new { capacity = -1 } }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, invalid.StatusCode);
        Assert.Single(ApiClient.Json(invalid).GetProperty("errors").EnumerateArray());
        foreach (var (title, capacity) in new[] { ("小活动", 10), ("大活动", 500) })
        {
            Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/event", new { title, status = "published", fields = new { capacity, starts_at = "2026-12-01T10:00:00Z", tags = new[] { "a", "c" } } }, users.Editor, cancellationToken: Ct)).StatusCode);
        }

        Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "带分类", status = "published", terms = new Dictionary<string, long[]> { ["category"] = [tech] } }, users.Editor, cancellationToken: Ct)).StatusCode);
        // 匿名带字段筛选时，密码保护内容必须在数据库分页前排除，不能虚高 total。
        Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/event", new { title = "密码活动", status = "published", password = "event-secret", fields = new { capacity = 600, starts_at = "2026-12-02T10:00:00Z" } }, users.Editor, cancellationToken: Ct)).StatusCode);
        var big = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/event?field.capacity=gte:100&pageSize=1", cancellationToken: Ct));
        Assert.Equal(1, big.GetProperty("total").GetInt32());
        Assert.Equal(["大活动"], big.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("title").GetString()));
        Assert.Equal(2, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/event?field.capacity=gte:100", users.Editor, cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(["a", "c"], big.GetProperty("items")[0].GetProperty("fields").GetProperty("tags").EnumerateArray().Select(static t => t.GetString()));   // 多值字段（数组）能序列化
        var ordered = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/event?orderBy=capacity:desc", cancellationToken: Ct));
        Assert.Equal(["密码活动", "大活动", "小活动"], ordered.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("title").GetString()));
        var tagged = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?term.category=tech&include=terms", cancellationToken: Ct));
        Assert.Equal(1, tagged.GetProperty("total").GetInt32());
        Assert.Equal("技术", tagged.GetProperty("items")[0].GetProperty("termDetails").GetProperty("category")[0].GetProperty("name").GetString());
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.GetAsync(site, "/api/v1/content/post?field.nope=1", cancellationToken: Ct)).StatusCode);

        // —— 步骤：修订与恢复，删除 ——
        var revisions = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions", users.Author, cancellationToken: Ct));
        Assert.Equal(2, revisions.GetProperty("total").GetInt32());
        var first = revisions.GetProperty("items").EnumerateArray().Last().GetProperty("id").GetInt64();
        var restored = await ApiClient.SendAsync(site, "POST", $"/api/v1/content/post/{postId}/revisions/{first}/restore", null, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, restored.StatusCode);
        Assert.Equal("Hello API", ApiClient.Json(restored).GetProperty("title").GetString());
        var afterRestore = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/revisions?autosaves=true", users.Editor, cancellationToken: Ct)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, afterRestore.Length);
        Assert.Equal(authorId, afterRestore[0].GetProperty("authorId").GetInt64());
        var editorVersion = timeline[0].GetProperty("id").GetInt64();
        var restoredByOwner = await ApiClient.SendAsync(site, "POST", $"/api/v1/content/post/{postId}/revisions/{editorVersion}/restore", null, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, restoredByOwner.StatusCode);
        Assert.Equal("Hello API 2", ApiClient.Json(restoredByOwner).GetProperty("title").GetString());
        Assert.Equal(authorId, ApiClient.Json(restoredByOwner).GetProperty("authorId").GetInt64());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{postId}", null, users.Contributor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{postId}", null, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}", cancellationToken: Ct)).StatusCode);

        // —— 步骤：能力矩阵 ——
        var editorsPost = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "编辑的文章", status = "published" }, users.Editor, cancellationToken: Ct)).GetProperty("id").GetInt64();

        var roles = new (string Role, ClaimsPrincipal? User, int Create, int PublishOwn, int EditOthersPublished, int DeleteOthersPublished)[]
        {
            ("匿名", null, 401, 401, 401, 401),
            ("订阅者", users.Subscriber, 403, 403, 403, 403),
            ("投稿者", users.Contributor, 201, 403, 403, 403),
            ("作者", users.Author, 201, 200, 403, 403),
            ("编辑", users.Editor, 201, 200, 200, 204),
            ("管理员", users.Admin, 201, 200, 200, 204),
        };
        foreach (var (role, user, create, publishOwn, editOthers, deleteOthers) in roles)
        {
            var roleDraft = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = $"{role}的草稿" }, user, cancellationToken: Ct);
            Assert.True(create == roleDraft.StatusCode, $"{role} 创建草稿：期望 {create}，实际 {roleDraft.StatusCode}");
            if (roleDraft.StatusCode == 201)
            {
                var own = ApiClient.Json(roleDraft).GetProperty("id").GetInt64();
                var published = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{own}", new { status = "published" }, user, cancellationToken: Ct);
                Assert.True(publishOwn == published.StatusCode, $"{role} 发布自己的：期望 {publishOwn}，实际 {published.StatusCode}");
            }

            var edited = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{editorsPost}", new { excerpt = $"{role}改的" }, user, cancellationToken: Ct);
            Assert.True(editOthers == edited.StatusCode, $"{role} 改别人的已发布：期望 {editOthers}，实际 {edited.StatusCode}");
            if (deleteOthers == 204)
            {
                var victim = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = $"给{role}删的", status = "published" }, users.Editor, cancellationToken: Ct)).GetProperty("id").GetInt64();
                var deleted = await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{victim}", null, user, cancellationToken: Ct);
                Assert.True(deleteOthers == deleted.StatusCode, $"{role} 删别人的：期望 {deleteOthers}，实际 {deleted.StatusCode}");
            }
            else
            {
                var deleted = await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{editorsPost}", null, user, cancellationToken: Ct);
                Assert.True(deleteOthers == deleted.StatusCode, $"{role} 删别人的：期望 {deleteOthers}，实际 {deleted.StatusCode}");
            }
        }

        // 编辑批准投稿并排期后，投稿者可以读自己的文章，但不能再改写或删除它。
        var submission = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "已审定的投稿" }, users.Contributor, cancellationToken: Ct));
        var scheduledUrl = $"/api/v1/content/post/{submission.GetProperty("id").GetInt64()}";
        var approval = await ApiClient.SendAsync(site, "PUT", scheduledUrl, new { status = "scheduled", publishedAt = DateTimeOffset.UnixEpoch.AddYears(100) }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, approval.StatusCode);
        var ownScheduled = await ApiClient.SendAsync(site, "GET", scheduledUrl, null, users.Contributor, cancellationToken: Ct);
        Assert.Equal("scheduled", ApiClient.Json(ownScheduled).GetProperty("status").GetString());
        var editScheduled = await ApiClient.SendAsync(site, "PUT", scheduledUrl, new { title = "未经复审的修改" }, users.Contributor, cancellationToken: Ct);
        var deleteScheduled = await ApiClient.SendAsync(site, "DELETE", scheduledUrl, null, users.Contributor, cancellationToken: Ct);
        Assert.Equal((StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden), (editScheduled.StatusCode, deleteScheduled.StatusCode));
        var approved = ApiClient.Json(await ApiClient.SendAsync(site, "GET", scheduledUrl, null, users.Editor, cancellationToken: Ct));
        Assert.Equal("已审定的投稿", approved.GetProperty("title").GetString());
        Assert.Equal("scheduled", approved.GetProperty("status").GetString());

        // —— 步骤：回收站状态也要求删除能力，不能借普通编辑绕过 ——
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().CreateAsync("post-updater", "仅编辑文章", ["content:post:edit", "content:post:edit_others", "content:post:edit_published"], Ct);
            Assert.False((await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SetRolesAsync(users.Subscriber.GetUserId()!.Value, ["post-updater"], Ct)).Vetoed);
        }

        var editable = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{editorsPost}", new { text = "回收前正文", excerpt = "回收前摘要" }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, editable.StatusCode);
        var beforeTrash = ApiClient.Json(editable);
        var version = beforeTrash.GetProperty("version").GetInt32();
        var deniedTrash = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{editorsPost}", new { status = "trashed", version, text = "越权改正文" }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedTrash.StatusCode);
        Assert.Contains("content:post:delete", ApiClient.Json(deniedTrash).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(beforeTrash.GetRawText(), ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{editorsPost}", users.Editor, cancellationToken: Ct)).GetRawText());

        // 有删除能力也必须提供当前版本；仅修改状态不会清空正文或永久删除记录。
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{editorsPost}", new { status = "trashed", version = version - 1 }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(beforeTrash.GetRawText(), ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{editorsPost}", users.Editor, cancellationToken: Ct)).GetRawText());
        var trashed = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{editorsPost}", new { status = "trashed", version }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, trashed.StatusCode);
        var retained = await ApiClient.GetAsync(site, $"/api/v1/content/post/{editorsPost}", users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, retained.StatusCode);
        var inTrash = ApiClient.Json(retained);
        Assert.Equal("trashed", inTrash.GetProperty("status").GetString());
        Assert.Equal(version + 1, inTrash.GetProperty("version").GetInt32());
        Assert.Equal(beforeTrash.GetProperty("body").GetRawText(), inTrash.GetProperty("body").GetRawText());
        Assert.Equal(beforeTrash.GetProperty("title").GetString(), inTrash.GetProperty("title").GetString());
        Assert.Equal("回收前摘要", inTrash.GetProperty("excerpt").GetString());
    }
}

/// <summary>身份与会话，一个站点走完：cookie 登录与 /me、写请求的防伪令牌、个人访问令牌（创建、Bearer、限定能力、吊销）、改密码与登出，再走一遍前台登录页面与表单。</summary>
public sealed class AuthApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task cookie登录防伪令牌个人访问令牌与前台登录页()
    {
        var sharedKeysDir = Path.Combine(Path.GetTempPath(), "netpress-tests", $"oauth-keys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sharedKeysDir);
        var oauthConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:AllowInsecureOAuth"] = "true",
                ["Identity:KeysDirectory"] = sharedKeysDir,
            })
            .Build();
        try
        {
            await using var factory = new SiteFactory();
            var coldStart = Stopwatch.StartNew();
            await using var site = await factory.CreateAsync(
                [typeof(PostsPlugin), typeof(ApiPlugin), typeof(McpPlugin)],
                configure: null,
                theme: null,
                themesPath: null,
                install: true,
                cancellationToken: Ct,
                configuration: oauthConfig);
            coldStart.Stop();
            var users = await TestUsers.CreateAsync(site, Ct);

            // —— 步骤：cookie 登录 ——
            // 未登录：/me 401；错密码 401；登录成功发 cookie，响应带邮箱
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = "wrong" }, cancellationToken: Ct)).StatusCode);
            var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
            Assert.Equal("author@example.com", ApiClient.Json(login).GetProperty("email").GetString());
            Assert.False(ApiClient.Json(login).TryGetProperty("lastLoginIp", out _));
            var auth = ApiClient.Cookie(login, "np_auth");

            // —— 步骤：防伪令牌 ——
            // 带 cookie：/me 200、角色从库里来；写请求没防伪头 403；取令牌后带头就行
            var me = await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, me.StatusCode);
            Assert.False(ApiClient.Json(me).TryGetProperty("lastLoginIp", out _));
            await using (var loginCheckScope = site.CreateScope())
            {
                var signedAuthor = await loginCheckScope.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync("author", Ct);
                Assert.NotNull(signedAuthor?.LastLoginAt);
            }
            var adminUsersRes = await ApiClient.GetAsync(site, "/api/v1/users", users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, adminUsersRes.StatusCode);
            Assert.DoesNotContain("lastLoginIp", adminUsersRes.Body, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(["author"], ApiClient.Json(me).GetProperty("roles").EnumerateArray().Select(static r => r.GetString()));
            // 普通 Cookie 登录请求内，Cookie 校验、角色转换与能力判定合并为单次主库鉴权投影查询。
            var authSqlCount = 0;
            using (EfAuthSqlCounter.Begin(cmd =>
            {
                if (cmd.Contains("users", StringComparison.OrdinalIgnoreCase)
                    || cmd.Contains("user_roles", StringComparison.OrdinalIgnoreCase)
                    || cmd.Contains("role_claims", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref authSqlCount);
                }
            }))
            {
                var deniedByCap = await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
                Assert.Equal(StatusCodes.Status403Forbidden, deniedByCap.StatusCode);
            }
            Assert.Equal(1, Volatile.Read(ref authSqlCount));
            var noCsrf = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "没防伪" }, headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, noCsrf.StatusCode);
            Assert.Contains("防伪", ApiClient.Json(noCsrf).GetProperty("title").GetString(), StringComparison.Ordinal);
            var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, csrf.StatusCode);
            var csrfToken = ApiClient.Json(csrf).GetProperty("token").GetString()!;
            Assert.Equal("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("headerName").GetString());
            var cookies = auth + "; " + ApiClient.Cookie(csrf, "np_csrf");
            var withCsrf = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "有防伪" }, headers: ApiClient.Headers(("Cookie", cookies), ("X-CSRF-Token", csrfToken)), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status201Created, withCsrf.StatusCode);
            Assert.Equal(users.Author.GetUserId(), ApiClient.Json(withCsrf).GetProperty("authorId").GetInt64());

            // —— 步骤：个人访问令牌 ——
            // 创建只返回一次明文；Bearer 调用；限定能力的令牌只能做范围内的事；令牌不能再造令牌；吊销后 401
            var tokenHeaders = ApiClient.Headers(("Cookie", cookies), ("X-CSRF-Token", csrfToken));
            var createdToken = await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "ci" }, headers: tokenHeaders, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status201Created, createdToken.StatusCode);
            var secret = ApiClient.Json(createdToken).GetProperty("secret").GetString()!;
            Assert.StartsWith("np_", secret, StringComparison.Ordinal);
            var tokenId = ApiClient.Json(createdToken).GetProperty("token").GetProperty("id").GetInt64();
            var bearer = ApiClient.Headers(("Authorization", "Bearer " + secret));
            Assert.Equal("author", ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: bearer, cancellationToken: Ct)).GetProperty("userName").GetString());
            Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "令牌发的" }, headers: bearer, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "again" }, headers: bearer, cancellationToken: Ct)).StatusCode);
            // 改本人邮箱：令牌会话拒绝 403，Cookie 会话缺/错当前密码 400，带正确当前密码 200
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { email = "token-hijack@example.com", currentPassword = TestUsers.Password }, headers: bearer, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { email = "new-author@example.com" }, headers: tokenHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { email = "new-author@example.com", currentPassword = "wrong" }, headers: tokenHeaders, cancellationToken: Ct)).StatusCode);
            var emailUpdated = await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { email = "new-author@example.com", currentPassword = TestUsers.Password }, headers: tokenHeaders, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, emailUpdated.StatusCode);
            Assert.Equal("new-author@example.com", ApiClient.Json(emailUpdated).GetProperty("email").GetString());
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { email = "author@example.com", currentPassword = TestUsers.Password }, headers: tokenHeaders, cancellationToken: Ct)).StatusCode);
            var scoped = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "只读", scopes = new[] { "content:post:create" } }, headers: tokenHeaders, cancellationToken: Ct)).GetProperty("secret").GetString()!;
            var scopedBearer = ApiClient.Headers(("Authorization", "Bearer " + scoped));
            var scopedPost = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "限定令牌发的" }, headers: scopedBearer, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status201Created, scopedPost.StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{ApiClient.Json(scopedPost).GetProperty("id").GetInt64()}", headers: scopedBearer, cancellationToken: Ct)).StatusCode);
            Assert.Equal(2, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me/tokens", headers: bearer, cancellationToken: Ct)).GetArrayLength());

            // —— 步骤：账号锁定与到期/解锁恢复对 Cookie、PAT 与 OAuth 的拦截 ——
            await 验证账号锁定对Cookie_PAT_与OAuth的拦截Async(factory, site, users, auth, secret, bearer, Ct);

            Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/me/tokens/{tokenId}", headers: tokenHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: bearer, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer np_00000000_" + new string('0', 32))), cancellationToken: Ct)).StatusCode);

            // —— 步骤：改密码与登出 ——
            // 旧密码不对 400；改完旧密码登不上；登出
            Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", "/api/v1/me/password", new { currentPassword = "wrong", newPassword = "another-pass-2" }, headers: tokenHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", "/api/v1/me/password", new { currentPassword = TestUsers.Password, newPassword = "another-pass-2" }, headers: tokenHeaders, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Cookie", auth)), cancellationToken: Ct)).StatusCode);
            // 改密必须在同一事务中同步吊销所有既有 PAT。
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: scopedBearer, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct)).StatusCode);
            var logout = await ApiClient.SendAsync(site, "POST", "/api/v1/account/logout", null, headers: tokenHeaders, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status204NoContent, logout.StatusCode);
            Assert.Contains("np_auth=;", ApiClient.Cookie(logout, "np_auth") + ";", StringComparison.Ordinal);

            // —— 步骤：前台登录页面与表单 ——
            var page = await ApiClient.GetAsync(site, "/account/login?returnUrl=/hello", cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            Assert.Contains("name=\"userName\"", page.Body, StringComparison.Ordinal);
            Assert.Contains("name=\"__RequestVerificationToken\"", page.Body, StringComparison.Ordinal);
            Assert.Contains("value=\"/hello\"", page.Body, StringComparison.Ordinal);
            var token = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var csrfCookie = ApiClient.Cookie(page, "np_csrf");

            // 没带防伪字段 400；密码错 200 带提示；成功 302 到 returnUrl 并发登录 cookie
            Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, "/account/login", new Dictionary<string, string> { ["userName"] = "editor", ["password"] = TestUsers.Password }, cancellationToken: Ct)).StatusCode);
            var wrong = await ApiClient.FormAsync(site, "/account/login", new Dictionary<string, string> { ["userName"] = "editor", ["password"] = "nope", ["__RequestVerificationToken"] = token }, ApiClient.Headers(("Cookie", csrfCookie)), Ct);
            Assert.Equal(StatusCodes.Status200OK, wrong.StatusCode);
            Assert.Contains("登录名或密码不对", wrong.Body, StringComparison.Ordinal);
            var ok = await ApiClient.FormAsync(site, "/account/login", new Dictionary<string, string> { ["userName"] = "editor", ["password"] = TestUsers.Password, ["returnUrl"] = "/hello", ["__RequestVerificationToken"] = token }, ApiClient.Headers(("Cookie", csrfCookie)), Ct);
            Assert.Equal(StatusCodes.Status302Found, ok.StatusCode);
            Assert.Equal("/hello", ok.Headers.Location.ToString());
            var editorAuth = ApiClient.Cookie(ok, "np_auth");
            Assert.Equal(StatusCodes.Status302Found, (await ApiClient.GetAsync(site, "/account/login", headers: ApiClient.Headers(("Cookie", editorAuth)), cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/account/denied", cancellationToken: Ct)).StatusCode);

            // 模板里的 user 反映 cookie 身份与库里的角色
            var home = await ApiClient.GetAsync(site, "/", headers: ApiClient.Headers(("Cookie", editorAuth)), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, home.StatusCode);

            // 表单登录记录 LastLoginAt；IUserSignInService 写入 ::ffff: IPv4 映射地址与失败不阻断正常登录及 SignedIn 钩子
            await using (var signInScope = site.CreateScope())
            {
                var dir = signInScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                var editorUser = await dir.FindByNameAsync("editor", Ct);
                Assert.NotNull(editorUser?.LastLoginAt);

                var subscriberUser = (await dir.FindByNameAsync("subscriber", Ct))!;
                var hooks = signInScope.ServiceProvider.GetRequiredService<NetPress.Hooks.IHooks>();
                var probe = signInScope.ServiceProvider.GetRequiredService<SignedInProbe>();
                probe.Last = null;

                var signInService = signInScope.ServiceProvider.GetRequiredService<IUserSignInService>();
                var ipContext = new DefaultHttpContext { RequestServices = signInScope.ServiceProvider };
                ipContext.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("::ffff:203.0.113.42");
                await signInService.SignInAsync(ipContext, subscriberUser, persistent: false, SignInMethods.Cookie, Ct);
                Assert.NotNull(probe.Last);
                Assert.Equal(subscriberUser.Id, probe.Last.UserId);
                Assert.Equal("203.0.113.42", probe.Last.Ip);
                var subscriberAfter = await dir.GetAsync(subscriberUser.Id, Ct);
                Assert.NotNull(subscriberAfter?.LastLoginAt);
                Assert.Equal("203.0.113.42", subscriberAfter.LastLoginIp);

                // 模拟底层数据库写入失败：只记告警日志，不阻断 Cookie 签发与 SignedIn 钩子
                probe.Last = null;
                var warnLogger = new RecordingSignInLogger();
                var authRecorder = new RecordingAuthService();
                var resilientService = new NetPress.Identity.UserSignInService(
                    new ThrowingScopeFactory(),
                    hooks,
                    TimeProvider.System,
                    warnLogger);
                await using var authProvider = new ServiceCollection()
                    .AddSingleton<Microsoft.AspNetCore.Authentication.IAuthenticationService>(authRecorder)
                    .BuildServiceProvider();
                var fallbackContext = new DefaultHttpContext { RequestServices = authProvider };
                fallbackContext.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("198.51.100.77");
                await resilientService.SignInAsync(fallbackContext, editorUser, persistent: true, SignInMethods.Cookie, Ct);
                Assert.Equal(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme, authRecorder.LastScheme);
                Assert.Equal(editorUser.Id.ToString(CultureInfo.InvariantCulture), authRecorder.LastPrincipal?.FindFirst(NetPressClaims.UserId)?.Value);
                Assert.True(authRecorder.LastProperties?.IsPersistent);
                Assert.NotNull(probe.Last);
                Assert.Equal(editorUser.Id, probe.Last.UserId);
                Assert.Equal("198.51.100.77", probe.Last.Ip);
                Assert.Contains(warnLogger.Entries, static entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.EventId == 414);
            }

            // —— 步骤：OAuth 2.0 协议闭环、分级同意、刷新轮换、RFC 8252、即时撤销与性能基线 ——
            await 验证OAuth2协议闭环分级同意刷新轮换与撤销契约Async(factory, site, users, sharedKeysDir, coldStart.Elapsed, Ct);
        }
        finally
        {
            if (Directory.Exists(sharedKeysDir))
            {
                try
                {
                    Directory.Delete(sharedKeysDir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static async Task 验证OAuth2协议闭环分级同意刷新轮换与撤销契约Async(
        SiteFactory factory,
        TestSite site,
        TestUsers users,
        string sharedKeysDir,
        TimeSpan initialColdStart,
        CancellationToken cancellationToken)
    {
        var clock = factory.Fixture.Clock;

        async Task<(string AuthCookie, string Cookies, string CsrfToken)> LoginWithCsrfAsync(string userName, string password)
        {
            var loginRes = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName, password }, cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status200OK, loginRes.StatusCode);
            var authCookie = ApiClient.Cookie(loginRes, "np_auth");
            var csrfRes = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: ApiClient.Headers(("Cookie", authCookie)), cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status200OK, csrfRes.StatusCode);
            var csrfToken = ApiClient.Json(csrfRes).GetProperty("token").GetString()!;
            var csrfCookie = ApiClient.Cookie(csrfRes, "np_csrf");
            return (authCookie, $"{authCookie}; {csrfCookie}", csrfToken);
        }

        async Task<(string? Code, string Verifier, TestResponse AuthorizeResponse, string? Error)> AuthorizeAsync(
            string clientId,
            string redirectUri,
            string scope,
            string authCookie,
            bool expectConsentPage,
            string? prompt = null,
            string? resource = null)
        {
            var verifier = "verifier-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
            var queryParts = new List<string>
            {
                "response_type=code",
                $"client_id={Uri.EscapeDataString(clientId)}",
                $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
                $"code_challenge={Uri.EscapeDataString(challenge)}",
                "code_challenge_method=S256",
            };
            if (!string.IsNullOrEmpty(scope))
            {
                queryParts.Add($"scope={Uri.EscapeDataString(scope)}");
            }

            if (!string.IsNullOrEmpty(prompt))
            {
                queryParts.Add($"prompt={Uri.EscapeDataString(prompt)}");
            }

            if (!string.IsNullOrEmpty(resource))
            {
                queryParts.Add($"resource={Uri.EscapeDataString(resource)}");
            }

            var authorizeUrl = "/connect/authorize?" + string.Join('&', queryParts);
            var getRes = await ApiClient.GetAsync(site, authorizeUrl, headers: ApiClient.Headers(("Cookie", authCookie)), cancellationToken: cancellationToken);

            if (!expectConsentPage)
            {
                if (getRes.StatusCode == StatusCodes.Status302Found)
                {
                    var redirect = getRes.Headers.Location.ToString();
                    var parsed = QueryHelpers.ParseQuery(new Uri(redirect).Query);
                    var error = parsed.TryGetValue("error", out var err) ? err.ToString() : null;
                    var code = parsed.TryGetValue("code", out var c) ? c.ToString() : null;
                    return (string.IsNullOrEmpty(code) ? null : code, verifier, getRes, string.IsNullOrEmpty(error) ? null : error);
                }

                if (getRes.StatusCode == StatusCodes.Status400BadRequest && !string.IsNullOrWhiteSpace(getRes.Body))
                {
                    if (getRes.Body.TrimStart().StartsWith('{'))
                    {
                        using var doc = JsonDocument.Parse(getRes.Body);
                        if (doc.RootElement.TryGetProperty("error", out var errProp))
                        {
                            return (null, verifier, getRes, errProp.GetString());
                        }
                    }

                    foreach (var line in getRes.Body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
                        {
                            return (null, verifier, getRes, line["error:".Length..].Trim());
                        }
                    }
                }

                return (null, verifier, getRes, $"http:{getRes.StatusCode}:{getRes.Body[..Math.Min(200, getRes.Body.Length)]}");
            }

            Assert.Equal(StatusCodes.Status200OK, getRes.StatusCode);
            var consentToken = System.Text.RegularExpressions.Regex.Match(getRes.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var consentCsrfCookie = ApiClient.Cookie(getRes, "np_csrf");
            var form = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = consentToken,
                ["response_type"] = "code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["decision"] = "allow",
            };
            if (!string.IsNullOrEmpty(scope))
            {
                form["scope"] = scope;
            }

            if (!string.IsNullOrEmpty(prompt))
            {
                form["prompt"] = prompt;
            }

            if (!string.IsNullOrEmpty(resource))
            {
                form["resource"] = resource;
            }

            var postRes = await ApiClient.FormAsync(site, "/connect/authorize", form, ApiClient.Headers(("Cookie", $"{authCookie}; {consentCsrfCookie}")), cancellationToken);
            Assert.Equal(StatusCodes.Status302Found, postRes.StatusCode);
            var location = postRes.Headers.Location.ToString();
            var locationQuery = QueryHelpers.ParseQuery(new Uri(location).Query);
            return (locationQuery["code"].ToString(), verifier, getRes, locationQuery.TryGetValue("error", out var postErr) ? postErr.ToString() : null);
        }

        async Task<TestResponse> ExchangeCodeAsync(TestSite targetSite, string clientId, string redirectUri, string code, string verifier, string? resource = null)
        {
            var body = $"grant_type=authorization_code&client_id={Uri.EscapeDataString(clientId)}&code={Uri.EscapeDataString(code)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&code_verifier={Uri.EscapeDataString(verifier)}";
            if (!string.IsNullOrEmpty(resource))
            {
                body += $"&resource={Uri.EscapeDataString(resource)}";
            }
            return await targetSite.SendAsync(new TestRequest("/connect/token")
            {
                Method = "POST",
                Body = body,
                ContentType = "application/x-www-form-urlencoded",
            }, cancellationToken);
        }

        async Task<TestResponse> RefreshTokenAsync(TestSite targetSite, string clientId, string refreshToken, string? scope = null)
        {
            var body = $"grant_type=refresh_token&client_id={Uri.EscapeDataString(clientId)}&refresh_token={Uri.EscapeDataString(refreshToken)}";
            if (!string.IsNullOrEmpty(scope))
            {
                body += $"&scope={Uri.EscapeDataString(scope)}";
            }

            return await targetSite.SendAsync(new TestRequest("/connect/token")
            {
                Method = "POST",
                Body = body,
                ContentType = "application/x-www-form-urlencoded",
            }, cancellationToken);
        }

        async Task<TestResponse> RevokeTokenAsync(string clientId, string token, string? tokenTypeHint = null)
        {
            var body = $"client_id={Uri.EscapeDataString(clientId)}&token={Uri.EscapeDataString(token)}";
            if (!string.IsNullOrEmpty(tokenTypeHint))
            {
                body += $"&token_type_hint={Uri.EscapeDataString(tokenTypeHint)}";
            }

            return await site.SendAsync(new TestRequest("/connect/revoke")
            {
                Method = "POST",
                Body = body,
                ContentType = "application/x-www-form-urlencoded",
            }, cancellationToken);
        }

        // 1. 双发现元数据分离与轻量临时密钥 JWKS（ECDSA P-256，不泄露对称密钥）
        var authServerMetaRes = await ApiClient.GetAsync(site, "/.well-known/oauth-authorization-server", cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, authServerMetaRes.StatusCode);
        var authServerMeta = ApiClient.Json(authServerMetaRes);
        var grantTypes = authServerMeta.GetProperty("grant_types_supported").EnumerateArray().Select(static x => x.GetString()).ToArray();
        Assert.Contains("authorization_code", grantTypes);
        Assert.Contains("refresh_token", grantTypes);
        var pkceMethods = authServerMeta.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(static x => x.GetString()).ToArray();
        Assert.Contains("S256", pkceMethods);
        Assert.DoesNotContain("plain", pkceMethods);
        var authScopes = authServerMeta.GetProperty("scopes_supported").EnumerateArray().Select(static x => x.GetString()).ToArray();
        Assert.Contains("offline_access", authScopes);
        Assert.EndsWith("/connect/authorize", authServerMeta.GetProperty("authorization_endpoint").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("/connect/token", authServerMeta.GetProperty("token_endpoint").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("/connect/revoke", authServerMeta.GetProperty("revocation_endpoint").GetString(), StringComparison.Ordinal);

        var jwksPath = new Uri(authServerMeta.GetProperty("jwks_uri").GetString()!).PathAndQuery;
        var jwksRes = await ApiClient.GetAsync(site, jwksPath, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, jwksRes.StatusCode);
        var jwksKeys = ApiClient.Json(jwksRes).GetProperty("keys").EnumerateArray().ToArray();
        var ecKey = Assert.Single(jwksKeys);
        Assert.Equal("EC", ecKey.GetProperty("kty").GetString());
        Assert.Equal("P-256", ecKey.GetProperty("crv").GetString());
        Assert.Equal("ES256", ecKey.GetProperty("alg").GetString());
        Assert.Equal("sig", ecKey.GetProperty("use").GetString());
        Assert.False(ecKey.TryGetProperty("d", out _), "JWKS 不得暴露私钥");
        Assert.False(ecKey.TryGetProperty("k", out _), "JWKS 不得暴露对称加密密钥");

        var protectedMetaRes = await ApiClient.GetAsync(site, "/.well-known/oauth-protected-resource", cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, protectedMetaRes.StatusCode);
        var resourceScopes = ApiClient.Json(protectedMetaRes).GetProperty("scopes_supported").EnumerateArray().Select(static x => x.GetString()).ToArray();
        Assert.DoesNotContain("offline_access", resourceScopes);
        Assert.Contains("content:post:create", resourceScopes);
        var unauthRes = await ApiClient.GetAsync(site, "/api/v1/oauth/applications", cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthRes.StatusCode);
        var wwwAuth = unauthRes.Headers.WWWAuthenticate.ToString();
        Assert.Contains(".well-known/oauth-protected-resource", wwwAuth, StringComparison.Ordinal);
        Assert.DoesNotContain("offline_access", wwwAuth, StringComparison.Ordinal);

        var invalidBearerRes = await ApiClient.GetAsync(site, "/api/v1/oauth/applications", headers: ApiClient.Headers(("Authorization", "Bearer invalid-oauth-token")), cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status401Unauthorized, invalidBearerRes.StatusCode);
        var bearerWwwAuth = invalidBearerRes.Headers.WWWAuthenticate.ToString();
        Assert.Contains(".well-known/oauth-protected-resource", bearerWwwAuth, StringComparison.Ordinal);
        Assert.DoesNotContain("offline_access", bearerWwwAuth, StringComparison.Ordinal);

        // 2. REST API 回调 URI 校验矩阵（RFC 8252 + 禁通配符/片段/用户信息/保留查询参数/Web与Native混合）
        var (adminAuthCookie, adminCookies, adminCsrf) = await LoginWithCsrfAsync("admin", TestUsers.Password);
        var adminCsrfHeaders = ApiClient.Headers(("Cookie", adminCookies), ("X-CSRF-Token", adminCsrf));
        foreach (var badUri in new[]
        {
            "com.example.app://callback",
            "javascript:alert(1)",
            "data:text/html,x",
            "file:///etc/passwd",
            "http://example.com/callback",
            "https://*.example.com/callback",
            "https://user:pass@example.com/callback",
            "https://@example.com/callback",
            "https://example.com/callback#frag",
            "https://example.com/callback?iss=https://evil.example",
            "https://example.com/callback?code=123",
            "http://localhost:8123/callback",
            "http://127.1:8123/callback",
            "http://127.0.0.1:8123/a/../callback",
        })
        {
            var invalidApp = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
            {
                name = "非法回调测试",
                redirectUris = new[] { badUri },
                scopes = Array.Empty<string>(),
            }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status400BadRequest, invalidApp.StatusCode);
        }

        // 严禁将 HTTPS Web 回调与原生回调（回环 HTTP / 私有 Scheme）混登于同一客户端
        foreach (var mixedUris in new[]
        {
            new[] { "https://app.example.com/callback", "http://127.0.0.1/callback" },
            new[] { "https://app.example.com/callback", "com.example.app:/callback" },
        })
        {
            var mixedRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
            {
                name = "混合回调测试",
                redirectUris = mixedUris,
                scopes = Array.Empty<string>(),
            }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status400BadRequest, mixedRes.StatusCode);
        }

        // 非公开可验证域名归属的 HTTPS 回调（含末尾点 localhost.、*.localhost、全角 IDN、127.0.0.1.）必须归类为 Systematic
        foreach (var localHttpsUri in new[]
        {
            "https://localhost./callback",
            "https://app.localhost/callback",
            "https://ＬＯＣＡＬＨＯＳＴ/callback",
            "https://127.0.0.1./callback",
        })
        {
            var localHttpsApp = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
            {
                name = "本机 HTTPS 回调分类测试",
                redirectUris = new[] { localHttpsUri },
                scopes = new[] { "content:post:create" },
            }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status201Created, localHttpsApp.StatusCode);
            var localClientId = ApiClient.Json(localHttpsApp).GetProperty("clientId").GetString()!;
            await using var localCheckScope = site.CreateScope();
            var appManager = localCheckScope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var entity = await appManager.FindByClientIdAsync(localClientId, cancellationToken);
            Assert.Equal(ApplicationTypes.Web, await appManager.GetApplicationTypeAsync(entity!, cancellationToken));
            Assert.Equal(ConsentTypes.Systematic, await appManager.GetConsentTypeAsync(entity!, cancellationToken));
            Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/oauth/applications/{localClientId}", null, headers: adminCsrfHeaders, cancellationToken: cancellationToken)).StatusCode);
        }

        // 2b. 生命周期配置绑定（BindOAuthLifetimes）：区分缺省、显式 JSON null、00:00:00 与非默认 TTL
        {
            var omittedOptions = new NetPressIdentityOptions();
            omittedOptions.BindOAuthLifetimes(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("""{"Identity":{}}"""))).Build());
            Assert.Equal(TimeSpan.FromMinutes(15), omittedOptions.OAuthAccessTokenLifetime);
            Assert.Equal(TimeSpan.FromDays(30), omittedOptions.OAuthRefreshTokenLifetime);
            Assert.Equal(TimeSpan.FromDays(180), omittedOptions.OAuthRefreshAbsoluteLifetime);

            var nullCapOptions = new NetPressIdentityOptions();
            nullCapOptions.BindOAuthLifetimes(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("""{"Identity":{"OAuthRefreshAbsoluteLifetime":null}}"""))).Build());
            Assert.Null(nullCapOptions.OAuthRefreshAbsoluteLifetime);

            var zeroCapOptions = new NetPressIdentityOptions();
            zeroCapOptions.BindOAuthLifetimes(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("""{"Identity":{"OAuthAccessTokenLifetime":"00:05:00","OAuthRefreshTokenLifetime":"7.00:00:00","OAuthRefreshAbsoluteLifetime":"00:00:00"}}"""))).Build());
            Assert.Equal(TimeSpan.FromMinutes(5), zeroCapOptions.OAuthAccessTokenLifetime);
            Assert.Equal(TimeSpan.FromDays(7), zeroCapOptions.OAuthRefreshTokenLifetime);
            Assert.Equal(TimeSpan.Zero, zeroCapOptions.OAuthRefreshAbsoluteLifetime);

            var customCapOptions = new NetPressIdentityOptions();
            customCapOptions.BindOAuthLifetimes(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("""{"Identity":{"OAuthRefreshAbsoluteLifetime":"15.00:00:00"}}"""))).Build());
            Assert.Equal(TimeSpan.FromDays(15), customCapOptions.OAuthRefreshAbsoluteLifetime);
        }

        // 3. 空业务 Scope 严格零能力（Fail-Closed）+ 同意页基础资料访问说明
        var zeroOfflineAppRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "零能力离线客户端",
            redirectUris = new[] { "https://zero.example/callback" },
            scopes = new[] { "offline_access" },
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, zeroOfflineAppRes.StatusCode);
        var zeroOfflineApp = ApiClient.Json(zeroOfflineAppRes);
        var zeroOfflineClientId = zeroOfflineApp.GetProperty("clientId").GetString()!;
        Assert.Equal(["offline_access"], zeroOfflineApp.GetProperty("scopes").EnumerateArray().Select(static s => s.GetString()));

        var zeroOnlyAppRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "纯零能力客户端",
            redirectUris = new[] { "https://zero-only.example/callback" },
            scopes = Array.Empty<string>(),
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, zeroOnlyAppRes.StatusCode);
        var zeroOnlyClientId = ApiClient.Json(zeroOnlyAppRes).GetProperty("clientId").GetString()!;

        // 管理员授予零业务能力 + offline_access：同意页必须显式展示基础账号资料与离线刷新提示
        var (zeroCode, zeroVerifier, zeroConsentPage, _) = await AuthorizeAsync(zeroOfflineClientId, "https://zero.example/callback", "offline_access", adminAuthCookie, expectConsentPage: true);
        Assert.Contains("读取你的基础账号资料", zeroConsentPage.Body, StringComparison.Ordinal);
        Assert.Contains("保持离线访问", zeroConsentPage.Body, StringComparison.Ordinal);
        var zeroTokenRes = await ExchangeCodeAsync(site, zeroOfflineClientId, "https://zero.example/callback", zeroCode!, zeroVerifier);
        Assert.Equal(StatusCodes.Status200OK, zeroTokenRes.StatusCode);
        var zeroTokenJson = ApiClient.Json(zeroTokenRes);
        var zeroAccessToken = zeroTokenJson.GetProperty("access_token").GetString()!;
        Assert.False(string.IsNullOrEmpty(zeroTokenJson.GetProperty("refresh_token").GetString()));
        var zeroBearer = ApiClient.Headers(("Authorization", "Bearer " + zeroAccessToken));
        var zeroMe = await ApiClient.GetAsync(site, "/api/v1/me", headers: zeroBearer, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, zeroMe.StatusCode);
        var zeroMeJson = ApiClient.Json(zeroMe);
        Assert.Equal("admin", zeroMeJson.GetProperty("userName").GetString());
        Assert.Empty(zeroMeJson.GetProperty("capabilities").EnumerateArray());
        var originalAdminDisplayName = zeroMeJson.GetProperty("displayName").GetString();
        var adminId = users.Admin.GetUserId()!.Value;
        // 准备一张管理员 PAT，确认零能力 OAuth 令牌既不能列举也不能撤销本人 PAT，更不能修改本人资料或密码
        var adminPatRes = await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "admin-zero-guard-pat" }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, adminPatRes.StatusCode);
        var adminPatId = ApiClient.Json(adminPatRes).GetProperty("token").GetProperty("id").GetInt64();
        var adminPatSecret = ApiClient.Json(adminPatRes).GetProperty("secret").GetString()!;

        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "零能力不得发帖" }, headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { displayName = "零能力越权改名" }, headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/users/{adminId}", new { displayName = "零能力越权改名" }, headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/me/password", new { currentPassword = TestUsers.Password, newPassword = "hijack-pass-9" }, headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/me/tokens", headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/me/tokens", new { name = "zero-pat" }, headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/me/tokens/{adminPatId}", null, headers: zeroBearer, cancellationToken: cancellationToken)).StatusCode);
        // 确认资料与 PAT 均未被改动
        Assert.Equal(originalAdminDisplayName, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: zeroBearer, cancellationToken: cancellationToken)).GetProperty("displayName").GetString());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + adminPatSecret)), cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/me/tokens/{adminPatId}", null, headers: adminCsrfHeaders, cancellationToken: cancellationToken)).StatusCode);

        // 纯零能力应用（不带任何 scope）：同意页仍展示基础账号资料说明，且换证后无 refresh_token、零业务能力
        var (zeroOnlyCode, zeroOnlyVerifier, zeroOnlyConsentPage, _) = await AuthorizeAsync(zeroOnlyClientId, "https://zero-only.example/callback", "", adminAuthCookie, expectConsentPage: true);
        Assert.Contains("读取你的基础账号资料", zeroOnlyConsentPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("保持离线访问", zeroOnlyConsentPage.Body, StringComparison.Ordinal);
        var zeroOnlyTokenRes = await ExchangeCodeAsync(site, zeroOnlyClientId, "https://zero-only.example/callback", zeroOnlyCode!, zeroOnlyVerifier);
        Assert.Equal(StatusCodes.Status200OK, zeroOnlyTokenRes.StatusCode);
        var zeroOnlyJson = ApiClient.Json(zeroOnlyTokenRes);
        Assert.False(zeroOnlyJson.TryGetProperty("refresh_token", out _));
        var zeroOnlyBearer = ApiClient.Headers(("Authorization", "Bearer " + zeroOnlyJson.GetProperty("access_token").GetString()!));
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: zeroOnlyBearer, cancellationToken: cancellationToken)).GetProperty("capabilities").EnumerateArray());

        // 直接校验 CapabilityChecker 闭式不变量：带 OAuthClientId 且缺省 TokenScopes 或仅含 offline_access 的管理员主体仍严格零能力
        await using (var capScope = site.CreateScope())
        {
            var checker = capScope.ServiceProvider.GetRequiredService<ICapabilityChecker>();
            var adminIdText = users.Admin.GetUserId()!.Value.ToString(CultureInfo.InvariantCulture);
            var missingScopesPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
                [new(NetPressClaims.UserId, adminIdText), new(NetPressClaims.UserName, "admin"), new(NetPressClaims.OAuthClientId, zeroOnlyClientId)],
                "OAuth"));
            var protocolOnlyPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
                [new(NetPressClaims.UserId, adminIdText), new(NetPressClaims.UserName, "admin"), new(NetPressClaims.OAuthClientId, zeroOfflineClientId), new(NetPressClaims.TokenScopes, "offline_access")],
                "OAuth"));
            Assert.Empty(await checker.CapabilitiesAsync(missingScopesPrincipal, cancellationToken));
            Assert.Empty(await checker.CapabilitiesAsync(protocolOnlyPrincipal, cancellationToken));
        }

        // 未声明 offline_access 的应用请求 offline_access 在授权端点即被 OpenIddict 拒绝（返回 invalid_request / invalid_scope）
        var (offlineDeniedCode, _, _, offlineDeniedErr) = await AuthorizeAsync(zeroOnlyClientId, "https://zero-only.example/callback", "offline_access", adminAuthCookie, expectConsentPage: false);
        Assert.Null(offlineDeniedCode);
        Assert.True(offlineDeniedErr is Errors.InvalidRequest or Errors.InvalidScope, $"预期拒绝 offline_access，实际为：{offlineDeniedErr}");

        // 4. 分级同意策略（HTTPS Explicit 复用/prompt=none/prompt=consent/扩 Scope 新建授权隔离 vs Native 私有 Scheme/Loopback 与存量 Systematic）
        var webAppRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "受信任 Web 客户端",
            redirectUris = new[] { "https://app.example.com/callback" },
            scopes = new[] { "content:post:create", "content:post:edit", "content:post:publish", "offline_access" },
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, webAppRes.StatusCode);
        var webClientId = ApiClient.Json(webAppRes).GetProperty("clientId").GetString()!;

        // 核对应用类型与同意类型落库值
        await using (var appCheckScope = site.CreateScope())
        {
            var appManager = appCheckScope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var webEntity = await appManager.FindByClientIdAsync(webClientId, cancellationToken);
            Assert.Equal(ApplicationTypes.Web, await appManager.GetApplicationTypeAsync(webEntity!, cancellationToken));
            Assert.Equal(ConsentTypes.Explicit, await appManager.GetConsentTypeAsync(webEntity!, cancellationToken));
        }

        // 创建独立测试账号 oauth_editor，用于完整验证分级同意、扩 Scope 隔离、改名同步、角色降权、改密/注销其他会话与 180 天绝对上限
        long oauthUserId;
        await using (var seedUserScope = site.CreateScope())
        {
            var saved = await seedUserScope.ServiceProvider.GetRequiredService<IUserDirectory>().SaveAsync(new UserDraft
            {
                UserName = "oauth_editor",
                Email = "oauth-editor@example.com",
                Roles = [CoreRoles.Editor],
            }, TestUsers.Password, cancellationToken);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            oauthUserId = saved.User!.Id;
        }

        var (oauthUserCookie, oauthUserCookies, oauthUserCsrf) = await LoginWithCsrfAsync("oauth_editor", TestUsers.Password);
        var oauthUserCsrfHeaders = ApiClient.Headers(("Cookie", oauthUserCookies), ("X-CSRF-Token", oauthUserCsrf));

        // 首次授权（create + edit）：弹出同意页，创建永久授权 #1
        var (webCode1, webVerifier1, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit", oauthUserCookie, expectConsentPage: true);
        var webToken1 = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", webCode1!, webVerifier1));
        Assert.False(webToken1.TryGetProperty("refresh_token", out _));
        var grantsAfter1 = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/oauth/grants", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken)).GetProperty("items");
        var grant1Id = Assert.Single(grantsAfter1.EnumerateArray()).GetProperty("id").GetString()!;

        // 相同 Scope 再次授权：跳过同意页直接 302 签发授权码，复用授权 #1（不新增授权行）
        var (webCodeSame, webVerifierSame, webSameRes, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit", oauthUserCookie, expectConsentPage: false);
        Assert.Equal(StatusCodes.Status302Found, webSameRes.StatusCode);
        Assert.False(string.IsNullOrEmpty(webCodeSame));
        Assert.Equal(StatusCodes.Status200OK, (await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", webCodeSame!, webVerifierSame)).StatusCode);
        Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/oauth/grants", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken)).GetProperty("items").EnumerateArray());

        // 更窄 Scope（仅 create）+ prompt=none：静默成功且签发的令牌仅包含 create
        var (webCodeNarrow, webVerifierNarrow, webNarrowRes, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create", oauthUserCookie, expectConsentPage: false, prompt: "none");
        Assert.Equal(StatusCodes.Status302Found, webNarrowRes.StatusCode);
        var narrowTokenRes = await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", webCodeNarrow!, webVerifierNarrow);
        Assert.Equal(StatusCodes.Status200OK, narrowTokenRes.StatusCode);
        var narrowBearer = ApiClient.Headers(("Authorization", "Bearer " + ApiClient.Json(narrowTokenRes).GetProperty("access_token").GetString()!));
        Assert.Equal(["content:post:create"], ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowBearer, cancellationToken: cancellationToken)).GetProperty("capabilities").EnumerateArray().Select(static c => c.GetString()));

        // prompt=consent：强制重弹同意页（200）；冲突 prompt=none consent 被拒绝；同意页拒绝与错误防伪令牌均被正确拦截
        var (_, _, promptConsentRes, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create", oauthUserCookie, expectConsentPage: false, prompt: "consent");
        Assert.Equal(StatusCodes.Status200OK, promptConsentRes.StatusCode);
        var (_, _, _, conflictingPromptErr) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create", oauthUserCookie, expectConsentPage: false, prompt: "none consent");
        Assert.Equal(Errors.InvalidRequest, conflictingPromptErr);
        {
            var denyChallenge = WebEncoders.Base64UrlEncode(SHA256.HashData("verifier-deny-consent-case-1234567890"u8));
            var denyGet = await ApiClient.GetAsync(site, $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(webClientId)}&redirect_uri={Uri.EscapeDataString("https://app.example.com/callback")}&scope={Uri.EscapeDataString("content:post:create")}&code_challenge={Uri.EscapeDataString(denyChallenge)}&code_challenge_method=S256&prompt=consent", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status200OK, denyGet.StatusCode);
            var denyToken = System.Text.RegularExpressions.Regex.Match(denyGet.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var denyCsrfCookie = ApiClient.Cookie(denyGet, "np_csrf");
            // 错误防伪令牌返回 400
            var badCsrfPost = await ApiClient.FormAsync(site, "/connect/authorize", new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = "invalid-antiforgery-token",
                ["response_type"] = "code",
                ["client_id"] = webClientId,
                ["redirect_uri"] = "https://app.example.com/callback",
                ["scope"] = "content:post:create",
                ["code_challenge"] = denyChallenge,
                ["code_challenge_method"] = "S256",
                ["decision"] = "allow",
            }, ApiClient.Headers(("Cookie", $"{oauthUserCookie}; {denyCsrfCookie}")), cancellationToken);
            Assert.Equal(StatusCodes.Status400BadRequest, badCsrfPost.StatusCode);

            // decision=deny 返回 access_denied
            var denyPost = await ApiClient.FormAsync(site, "/connect/authorize", new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = denyToken,
                ["response_type"] = "code",
                ["client_id"] = webClientId,
                ["redirect_uri"] = "https://app.example.com/callback",
                ["scope"] = "content:post:create",
                ["code_challenge"] = denyChallenge,
                ["code_challenge_method"] = "S256",
                ["decision"] = "deny",
            }, ApiClient.Headers(("Cookie", $"{oauthUserCookie}; {denyCsrfCookie}")), cancellationToken);
            Assert.Equal(StatusCodes.Status302Found, denyPost.StatusCode);
            Assert.Equal(Errors.AccessDenied, QueryHelpers.ParseQuery(new Uri(denyPost.Headers.Location.ToString()).Query)["error"].ToString());
        }

        // 首次申请 offline_access：未覆盖，prompt=none 返回 consent_required；正常请求弹同意页并创建新授权 #2（不原地修改 #1）
        var (_, _, _, addOfflineNoneErr) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit offline_access", oauthUserCookie, expectConsentPage: false, prompt: "none");
        Assert.Equal("consent_required", addOfflineNoneErr);
        var (webOfflineCode, webOfflineVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit offline_access", oauthUserCookie, expectConsentPage: true);
        var webOfflineTokenJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", webOfflineCode!, webOfflineVerifier));
        var oldGrantAt = webOfflineTokenJson.GetProperty("access_token").GetString()!;
        var oldGrantRt = webOfflineTokenJson.GetProperty("refresh_token").GetString()!;
        var grantsAfter2 = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/oauth/grants", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, grantsAfter2.Length);
        var grant2Id = grantsAfter2.Single(g => g.GetProperty("id").GetString() != grant1Id).GetProperty("id").GetString()!;

        // 扩大 Scope（新增 content:post:publish）：必须重新弹同意页并创建新授权 #3；旧授权 #2 的 Refresh Token 刷新后绝不继承 publish
        var (_, _, _, widenNoneErr) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit content:post:publish offline_access", oauthUserCookie, expectConsentPage: false, prompt: "none");
        Assert.Equal("consent_required", widenNoneErr);
        var (widerCode, widerVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit content:post:publish offline_access", oauthUserCookie, expectConsentPage: true);
        var widerTokenJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", widerCode!, widerVerifier));
        var widerAt = widerTokenJson.GetProperty("access_token").GetString()!;
        var widerRt = widerTokenJson.GetProperty("refresh_token").GetString()!;
        var grantsAfter3 = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/oauth/grants", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, grantsAfter3.Length);
        var grant3Id = grantsAfter3.Single(g => g.GetProperty("id").GetString() is var gid && gid != grant1Id && gid != grant2Id).GetProperty("id").GetString()!;

        // 刷新旧授权 #2 的 RT：不得获得新增的 content:post:publish
        var refreshedOldRes = await RefreshTokenAsync(site, webClientId, oldGrantRt);
        Assert.Equal(StatusCodes.Status200OK, refreshedOldRes.StatusCode);
        var refreshedOldJson = ApiClient.Json(refreshedOldRes);
        var oldGrantAt2 = refreshedOldJson.GetProperty("access_token").GetString()!;
        var oldGrantRt2 = refreshedOldJson.GetProperty("refresh_token").GetString()!;
        Assert.NotEqual(oldGrantRt, oldGrantRt2);
        var oldCaps = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + oldGrantAt2)), cancellationToken: cancellationToken))
            .GetProperty("capabilities").EnumerateArray().Select(static c => c.GetString()).ToArray();
        Assert.Equal(["content:post:create", "content:post:edit"], oldCaps);
        Assert.DoesNotContain("content:post:publish", oldCaps);

        // 5. 严格刷新轮换重放检测：重放已兑换的 oldGrantRt -> invalid_grant，且 oldGrantAt2 / oldGrantRt2 立即失效，但授权 #2 保持 Valid
        var replayRes = await RefreshTokenAsync(site, webClientId, oldGrantRt);
        Assert.Equal(StatusCodes.Status400BadRequest, replayRes.StatusCode);
        Assert.Equal("invalid_grant", ApiClient.Json(replayRes).GetProperty("error").GetString());
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + oldGrantAt2)), cancellationToken: cancellationToken)).StatusCode);
        var postReplayRefresh = await RefreshTokenAsync(site, webClientId, oldGrantRt2);
        Assert.Equal(StatusCodes.Status400BadRequest, postReplayRefresh.StatusCode);
        Assert.Equal("invalid_grant", ApiClient.Json(postReplayRefresh).GetProperty("error").GetString());
        await using (var replayAuthCheck = site.CreateScope())
        {
            var authMgr = replayAuthCheck.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var grant2Entity = await authMgr.FindByIdAsync(grant2Id, cancellationToken);
            Assert.NotNull(grant2Entity);
            Assert.True(await authMgr.HasStatusAsync(grant2Entity!, Statuses.Valid, cancellationToken));
        }

        // 多设备/多授权隔离：撤销授权 #2 不影响授权 #3；同时验证旧 AT 仍保持失效
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + oldGrantAt)), cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/oauth/grants/{grant2Id}", null, headers: oauthUserCsrfHeaders, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + widerAt)), cancellationToken: cancellationToken)).StatusCode);

        // 5b. 真正并发刷新与撤销竞态（P0-01）：同一旧 RT 并发 4 次刷新绝不得产生 2 个独立可用的后继 RT
        {
            var (raceAuthCode, raceAuthVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit offline_access", oauthUserCookie, expectConsentPage: true, prompt: "consent");
            var raceInitJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", raceAuthCode!, raceAuthVerifier));
            var raceRt = raceInitJson.GetProperty("refresh_token").GetString()!;

            var concurrentResults = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RefreshTokenAsync(site, webClientId, raceRt)));
            var successes = concurrentResults.Where(static r => r.StatusCode == StatusCodes.Status200OK).ToArray();
            var failures = concurrentResults.Where(static r => r.StatusCode == StatusCodes.Status400BadRequest).ToArray();
            Assert.True(successes.Length <= 1, $"同一旧刷新令牌并发刷新绝不得签发多个后继凭据，实际成功数={successes.Length}");
            Assert.Equal(4 - successes.Length, failures.Length);
            if (successes.Length == 1)
            {
                // 其余 3 个并发重放请求已触发 RFC 9700 §4.14.2 链撤销，唯一胜出的后继 AT 与 RT 均立即失效
                var winJson = ApiClient.Json(successes[0]);
                var winAt = winJson.GetProperty("access_token").GetString()!;
                var winRt = winJson.GetProperty("refresh_token").GetString()!;
                Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + winAt)), cancellationToken: cancellationToken)).StatusCode);
                Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshTokenAsync(site, webClientId, winRt)).StatusCode);
            }

            // 并发撤销整条授权与刷新竞争：一旦撤销完成，绝不可留下可用令牌
            var grantsBeforeRace = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/oauth/grants", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken))
                .GetProperty("items").EnumerateArray().Select(static g => g.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal);
            var (revRaceCode, revRaceVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: true, prompt: "consent");
            var revRaceInit = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", revRaceCode!, revRaceVerifier));
            var revRaceAt = revRaceInit.GetProperty("access_token").GetString()!;
            var revRaceRt = revRaceInit.GetProperty("refresh_token").GetString()!;
            var revRaceGrantId = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/oauth/grants", headers: ApiClient.Headers(("Cookie", oauthUserCookie)), cancellationToken: cancellationToken))
                .GetProperty("items").EnumerateArray().Select(static g => g.GetProperty("id").GetString()!).Single(id => !grantsBeforeRace.Contains(id));

            var revokeTask = ApiClient.SendAsync(site, "DELETE", $"/api/v1/oauth/grants/{revRaceGrantId}", null, headers: oauthUserCsrfHeaders, cancellationToken: cancellationToken);
            var refreshTask = RefreshTokenAsync(site, webClientId, revRaceRt);
            await Task.WhenAll(revokeTask, refreshTask);
            Assert.Equal(StatusCodes.Status204NoContent, revokeTask.Result.StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + revRaceAt)), cancellationToken: cancellationToken)).StatusCode);
            if (refreshTask.Result.StatusCode == StatusCodes.Status200OK)
            {
                var racedJson = ApiClient.Json(refreshTask.Result);
                Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + racedJson.GetProperty("access_token").GetString()!)), cancellationToken: cancellationToken)).StatusCode);
                Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshTokenAsync(site, webClientId, racedJson.GetProperty("refresh_token").GetString()!)).StatusCode);
            }
        }

        // 多设备共享同一 Permanent Authorization：设备 B 静默复用授权 #3，撤销或重放时同授权下多设备凭据同步失效
        var (device2Code, device2Verifier, device2Res, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create content:post:edit content:post:publish offline_access", oauthUserCookie, expectConsentPage: false);
        Assert.Equal(StatusCodes.Status302Found, device2Res.StatusCode);
        var device2TokenJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", device2Code!, device2Verifier));
        var device2At = device2TokenJson.GetProperty("access_token").GetString()!;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + device2At)), cancellationToken: cancellationToken)).StatusCode);

        // 6. 刷新时请求更窄 Scope（RFC 6749 §6）与拒绝更宽/未登记 Scope，以及刷新同步最新用户名 + 实时 IsInRole 降权与恢复
        var widerRefreshBadScope = await RefreshTokenAsync(site, webClientId, widerRt, "site:settings offline_access");
        Assert.Equal(StatusCodes.Status400BadRequest, widerRefreshBadScope.StatusCode);
        Assert.Contains(ApiClient.Json(widerRefreshBadScope).GetProperty("error").GetString(), new[] { Errors.InvalidRequest, Errors.InvalidScope });

        // 改名后再用更窄范围刷新（故意不重复携带 offline_access）：
        // 按 RFC 6749 §6，本次 AT 仅含 content:post:create，但仍轮换签发后继 RT 且后继 RT 保留原授权完整范围。
        await using (var renameScope = site.CreateScope())
        {
            var db = renameScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await db.Users.Where(u => u.Id == oauthUserId)
                .ExecuteUpdateAsync(s => s.SetProperty(static u => u.UserName, "oauth_editor_v2").SetProperty(static u => u.NormalizedUserName, "OAUTH_EDITOR_V2"), cancellationToken);
        }

        var narrowedRefreshRes = await RefreshTokenAsync(site, webClientId, widerRt, "content:post:create");
        Assert.Equal(StatusCodes.Status200OK, narrowedRefreshRes.StatusCode);
        var narrowedRefreshJson = ApiClient.Json(narrowedRefreshRes);
        var narrowedAt = narrowedRefreshJson.GetProperty("access_token").GetString()!;
        var narrowedRt = narrowedRefreshJson.GetProperty("refresh_token").GetString()!;
        var narrowedBearer = ApiClient.Headers(("Authorization", "Bearer " + narrowedAt));
        var narrowedMeJson = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken));
        Assert.Equal("oauth_editor_v2", narrowedMeJson.GetProperty("userName").GetString());
        Assert.Equal(["content:post:create"], narrowedMeJson.GetProperty("capabilities").EnumerateArray().Select(static c => c.GetString()));

        // 后继 RT 保留原 RT 范围：可再次刷新申请原范围内的 content:post:publish，但仍拒绝超出原 RT 的范围（如 media:upload）
        var outOfGrantRes = await RefreshTokenAsync(site, webClientId, narrowedRt, "media:upload");
        Assert.Equal(StatusCodes.Status400BadRequest, outOfGrantRes.StatusCode);
        var restoreOriginalScopeRes = await RefreshTokenAsync(site, webClientId, narrowedRt, "content:post:create content:post:publish");
        Assert.Equal(StatusCodes.Status200OK, restoreOriginalScopeRes.StatusCode);
        var restoreOriginalJson = ApiClient.Json(restoreOriginalScopeRes);
        var restoredScopeAt = restoreOriginalJson.GetProperty("access_token").GetString()!;
        narrowedRt = restoreOriginalJson.GetProperty("refresh_token").GetString()!;
        var restoredCaps = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + restoredScopeAt)), cancellationToken: cancellationToken))
            .GetProperty("capabilities").EnumerateArray().Select(static c => c.GetString()).ToArray();
        Assert.Equal(["content:post:create", "content:post:publish"], restoredCaps);

        // 通过真实 HTTP 管线（UseAuthentication → OpenIddict Validation → RoleClaimsTransformation）检查 HttpContext.User：
        // 独立证明刷新已同步新用户名，且运行期 IsInRole 不受令牌固化角色或 np:roles-loaded 标记污染
        var apiPluginId = site.Shell.Plugins.Single(static p => p.Instance is ApiPlugin).Context.Id;
        async Task<JsonElement> GetWhoAmIAsync(IReadOnlyDictionary<string, string> bearerHeaders)
        {
            var res = await ApiClient.GetAsync(site, $"/api/{apiPluginId}/v1/whoami", headers: bearerHeaders, cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status200OK, res.StatusCode);
            return ApiClient.Json(res);
        }

        var whoBeforeDowngrade = await GetWhoAmIAsync(narrowedBearer);
        Assert.Equal("oauth_editor_v2", whoBeforeDowngrade.GetProperty("name").GetString());
        Assert.True(whoBeforeDowngrade.GetProperty("isEditor").GetBoolean());
        Assert.False(whoBeforeDowngrade.GetProperty("isSubscriber").GetBoolean());

        // 角色降权 → 能力与 IsInRole 即时收窄；恢复角色 → 能力与 IsInRole 即时恢复
        await using (var roleScope = site.CreateScope())
        {
            var dir = roleScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.False((await dir.SetRolesAsync(oauthUserId, [CoreRoles.Subscriber], cancellationToken)).Vetoed);
        }

        var whoAfterDowngrade = await GetWhoAmIAsync(narrowedBearer);
        Assert.False(whoAfterDowngrade.GetProperty("isEditor").GetBoolean());
        Assert.True(whoAfterDowngrade.GetProperty("isSubscriber").GetBoolean());
        Assert.Equal([CoreRoles.Subscriber], whoAfterDowngrade.GetProperty("roles").EnumerateArray().Select(static r => r.GetString()));
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken)).GetProperty("capabilities").EnumerateArray());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "降权后禁止发帖" }, headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);
        await using (var roleScope = site.CreateScope())
        {
            var dir = roleScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.False((await dir.SetRolesAsync(oauthUserId, [CoreRoles.Editor], cancellationToken)).Vetoed);
        }

        var whoAfterRestore = await GetWhoAmIAsync(narrowedBearer);
        Assert.True(whoAfterRestore.GetProperty("isEditor").GetBoolean());
        Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "恢复角色后可发帖" }, headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);

        // 7. 第二批决策基线实测：基于认证中间件边界（IHttpContextAccessor.User.IsAuthenticated）精确区分认证 SQL 与业务 SQL
        // 预热一次消除首次查询编译干扰
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);
        var (meBaseline, _) = await MeasureOAuthSqlAsync(
            site,
            () => ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken),
            expectedStatus: StatusCodes.Status200OK);
        Assert.True(meBaseline.AuthSqlCount >= 1);
        Assert.True(meBaseline.TotalSqlCount >= meBaseline.AuthSqlCount);

        // RFC 8707 / MCP 受众隔离：仅签发给 REST 根资源的 narrowedAt 访问 MCP 必须 401；
        // 已有 REST 永久授权不得静默复用于 MCP 资源，须重新显式授权签发目标受众为 MCP 端点的访问令牌。
        var restToMcpDenied = await site.SendAsync(new TestRequest("/api/netpress.mcp/v1/mcp")
        {
            Method = "POST",
            ContentType = "application/json",
            Body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""",
            Headers = ApiClient.Headers(
                ("Authorization", "Bearer " + narrowedAt),
                ("Accept", "application/json, text/event-stream")),
        }, cancellationToken);
        Assert.Equal(StatusCodes.Status401Unauthorized, restToMcpDenied.StatusCode);

        var mcpPrm = ApiClient.Json(await ApiClient.GetAsync(site, "/.well-known/oauth-protected-resource/api/netpress.mcp/v1/mcp", cancellationToken: cancellationToken));
        var mcpResourceUri = mcpPrm.GetProperty("resource").GetString()!;
        var (mcpCode, mcpVerifier, _, _) = await AuthorizeAsync(
            webClientId,
            "https://app.example.com/callback",
            "content:post:create",
            oauthUserCookie,
            expectConsentPage: true,
            resource: mcpResourceUri);
        var mcpTokenRes = await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", mcpCode!, mcpVerifier, resource: mcpResourceUri);
        Assert.Equal(StatusCodes.Status200OK, mcpTokenRes.StatusCode);
        var mcpAccessToken = ApiClient.Json(mcpTokenRes).GetProperty("access_token").GetString()!;
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + mcpAccessToken)), cancellationToken: cancellationToken)).StatusCode);

        var mcpHeaders = ApiClient.Headers(
            ("Authorization", "Bearer " + mcpAccessToken),
            ("Accept", "application/json, text/event-stream"));
        var mcpListPayload = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";
        var mcpWarm = await site.SendAsync(new TestRequest("/api/netpress.mcp/v1/mcp")
        {
            Method = "POST",
            ContentType = "application/json",
            Body = mcpListPayload,
            Headers = mcpHeaders,
        }, cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, mcpWarm.StatusCode);
        var (mcpListBaseline, mcpListRes) = await MeasureOAuthSqlAsync(
            site,
            () => site.SendAsync(new TestRequest("/api/netpress.mcp/v1/mcp")
            {
                Method = "POST",
                ContentType = "application/json",
                Body = mcpListPayload,
                Headers = mcpHeaders,
            }, cancellationToken),
            expectedStatus: StatusCodes.Status200OK);
        AssertMcpSucceeded(mcpListRes.Body, requireToolName: "core.post.create-draft");

        var mcpCallPayload = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"core.post.create-draft","arguments":{"title":"MCP基线测量草稿"}}}""";
        var (mcpCallBaseline, mcpCallRes) = await MeasureOAuthSqlAsync(
            site,
            () => site.SendAsync(new TestRequest("/api/netpress.mcp/v1/mcp")
            {
                Method = "POST",
                ContentType = "application/json",
                Body = mcpCallPayload,
                Headers = mcpHeaders,
            }, cancellationToken),
            expectedStatus: StatusCodes.Status200OK);
        AssertMcpSucceeded(mcpCallRes.Body);
        await using (var mcpVerifyScope = site.CreateScope())
        {
            var db = mcpVerifyScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.True(await db.Contents.AsNoTracking().AnyAsync(c => c.Title == "MCP基线测量草稿", cancellationToken), "MCP tools/call 必须实际落库创建草稿文章");
        }

        // 8. Shell 重建与跨宿主重启（共享 DataProtection keys 目录）兼容性 + 耗时基线
        var reloadWatch = Stopwatch.StartNew();
        var reloadResult = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1 }, cancellationToken);
        reloadWatch.Stop();
        Assert.True(reloadResult.Succeeded, reloadResult.Error?.Message);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);

        // 模拟宿主重启 / 第二节点（新 OAuthEphemeralKeys + 同一 SQLite 库 + 同一 DataProtection keys 目录）
        var restartColdWatch = Stopwatch.StartNew();
        await using (var restartedFactory = new SiteFactory(new NetPress.Data.Sqlite.SqliteDatabaseProvider(), $"Data Source={site.DatabasePath}"))
        {
            var delta = clock.GetUtcNow() - restartedFactory.Fixture.Clock.GetUtcNow();
            if (delta > TimeSpan.Zero)
            {
                restartedFactory.Fixture.Clock.Advance(delta);
            }

            var restartedConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Identity:AllowInsecureOAuth"] = "true",
                    ["Identity:KeysDirectory"] = sharedKeysDir,
                })
                .Build();
            await using var restartedSite = await restartedFactory.CreateAsync(
                [typeof(PostsPlugin), typeof(ApiPlugin), typeof(McpPlugin)],
                configure: null,
                theme: null,
                themesPath: null,
                install: true,
                cancellationToken: cancellationToken,
                configuration: restartedConfig);
            restartColdWatch.Stop();

            // 既有 DataProtection Access Token 与 Refresh Token 在新宿主上继续可用
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(restartedSite, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);
            var restartedRefresh = await RefreshTokenAsync(restartedSite, webClientId, narrowedRt);
            Assert.Equal(StatusCodes.Status200OK, restartedRefresh.StatusCode);
            var restartedJson = ApiClient.Json(restartedRefresh);
            narrowedAt = restartedJson.GetProperty("access_token").GetString()!;
            narrowedRt = restartedJson.GetProperty("refresh_token").GetString()!;
            narrowedBearer = ApiClient.Headers(("Authorization", "Bearer " + narrowedAt));
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[OAuth Baseline] /api/v1/me => AuthSQL={meBaseline.AuthSqlCount}, BizSQL={meBaseline.BusinessSqlCount}, TotalSQL={meBaseline.TotalSqlCount}, DbMs={meBaseline.TotalDbMs:F2}ms | Details: {meBaseline.Summary}");
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[OAuth Baseline] /api/netpress.mcp/v1/mcp (tools/list) => AuthSQL={mcpListBaseline.AuthSqlCount}, BizSQL={mcpListBaseline.BusinessSqlCount}, TotalSQL={mcpListBaseline.TotalSqlCount}, DbMs={mcpListBaseline.TotalDbMs:F2}ms | Details: {mcpListBaseline.Summary}");
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[OAuth Baseline] /api/netpress.mcp/v1/mcp (tools/call) => AuthSQL={mcpCallBaseline.AuthSqlCount}, BizSQL={mcpCallBaseline.BusinessSqlCount}, TotalSQL={mcpCallBaseline.TotalSqlCount}, DbMs={mcpCallBaseline.TotalDbMs:F2}ms | Details: {mcpCallBaseline.Summary}");
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[OAuth Baseline] InitialColdStart={initialColdStart.TotalMilliseconds:F1}ms, RestartColdStart={restartColdWatch.Elapsed.TotalMilliseconds:F1}ms, ShellRebuild={reloadWatch.Elapsed.TotalMilliseconds:F1}ms");

        // 9. RFC 8252 原生应用（私有 Scheme + 动态回环端口）与存量 Systematic 行为
        var nativePrivateRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "原生私有协议客户端",
            redirectUris = new[] { "com.example.app:/callback" },
            scopes = new[] { "content:post:create", "offline_access" },
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, nativePrivateRes.StatusCode);
        var nativePrivateClientId = ApiClient.Json(nativePrivateRes).GetProperty("clientId").GetString()!;

        var nativeLoopbackRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "原生回环动态端口客户端",
            redirectUris = new[] { "http://127.0.0.1/callback", "http://[::1]/callback" },
            scopes = new[] { "content:post:create", "offline_access" },
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, nativeLoopbackRes.StatusCode);
        var nativeLoopbackClientId = ApiClient.Json(nativeLoopbackRes).GetProperty("clientId").GetString()!;

        await using (var nativeCheckScope = site.CreateScope())
        {
            var appManager = nativeCheckScope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var privEntity = await appManager.FindByClientIdAsync(nativePrivateClientId, cancellationToken);
            Assert.Equal(ApplicationTypes.Native, await appManager.GetApplicationTypeAsync(privEntity!, cancellationToken));
            Assert.Equal(ConsentTypes.Systematic, await appManager.GetConsentTypeAsync(privEntity!, cancellationToken));
            var loopEntity = await appManager.FindByClientIdAsync(nativeLoopbackClientId, cancellationToken);
            Assert.Equal(ApplicationTypes.Native, await appManager.GetApplicationTypeAsync(loopEntity!, cancellationToken));
            Assert.Equal(ConsentTypes.Systematic, await appManager.GetConsentTypeAsync(loopEntity!, cancellationToken));
        }

        // 原生私有 Scheme 走通授权与换证；二次请求仍保持交互（Systematic），prompt=none 返回 consent_required
        var (privCode, privVerifier, _, _) = await AuthorizeAsync(nativePrivateClientId, "com.example.app:/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: true);
        var privTokenJson = ApiClient.Json(await ExchangeCodeAsync(site, nativePrivateClientId, "com.example.app:/callback", privCode!, privVerifier));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + privTokenJson.GetProperty("access_token").GetString()!)), cancellationToken: cancellationToken)).StatusCode);
        var (_, _, privSecondGet, _) = await AuthorizeAsync(nativePrivateClientId, "com.example.app:/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: false);
        Assert.Equal(StatusCodes.Status200OK, privSecondGet.StatusCode);
        var (_, _, _, privPromptNoneErr) = await AuthorizeAsync(nativePrivateClientId, "com.example.app:/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: false, prompt: "none");
        Assert.Equal("consent_required", privPromptNoneErr);

        // 原生回环动态端口（IPv4 127.0.0.1:{随机端口}/:80 与 IPv6 [::1]:{随机端口}/:80）均完整走通授权与换证，且保持 Systematic
        foreach (var dynamicLoopbackUri in new[] { "http://127.0.0.1:43219/callback", "http://127.0.0.1:80/callback", "http://[::1]:54321/callback", "http://[::1]:80/callback" })
        {
            var (loopCode, loopVerifier, _, _) = await AuthorizeAsync(nativeLoopbackClientId, dynamicLoopbackUri, "content:post:create", oauthUserCookie, expectConsentPage: true);
            var loopTokenRes = await ExchangeCodeAsync(site, nativeLoopbackClientId, dynamicLoopbackUri, loopCode!, loopVerifier);
            Assert.Equal(StatusCodes.Status200OK, loopTokenRes.StatusCode);
            var (_, _, loopSecondGet, _) = await AuthorizeAsync(nativeLoopbackClientId, dynamicLoopbackUri, "content:post:create", oauthUserCookie, expectConsentPage: false);
            Assert.Equal(StatusCodes.Status200OK, loopSecondGet.StatusCode);
        }

        // 严格动态回环匹配：拒绝非常规 IPv4 字面量、百分号编码差异与路径归一化绕过
        foreach (var bypassLoopbackUri in new[]
        {
            "http://127.1:43219/callback",
            "http://127.0.0.1:43219/%63allback",
            "http://127.0.0.1:43219/a/../callback",
            "http://127.0.0.1:080/callback",
        })
        {
            var (bypassCode, _, bypassRes, bypassErr) = await AuthorizeAsync(nativeLoopbackClientId, bypassLoopbackUri, "content:post:create", oauthUserCookie, expectConsentPage: false);
            Assert.Null(bypassCode);
            Assert.Equal(StatusCodes.Status400BadRequest, bypassRes.StatusCode);
            Assert.Equal(Errors.InvalidRequest, bypassErr);
        }

        // 登记带非默认端口的回环地址后，仍按 RFC 8252 §7.3 允许更换动态端口，且禁止跨 IPv4/IPv6 族匹配
        var fixedPortLoopbackRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "显式端口回环客户端",
            redirectUris = new[] { "http://127.0.0.1:8080/callback" },
            scopes = new[] { "content:post:create" },
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status201Created, fixedPortLoopbackRes.StatusCode);
        var fixedPortClientId = ApiClient.Json(fixedPortLoopbackRes).GetProperty("clientId").GetString()!;
        var (fixedDynCode, fixedDynVerifier, _, _) = await AuthorizeAsync(fixedPortClientId, "http://127.0.0.1:43220/callback", "content:post:create", oauthUserCookie, expectConsentPage: true);
        Assert.Equal(StatusCodes.Status200OK, (await ExchangeCodeAsync(site, fixedPortClientId, "http://127.0.0.1:43220/callback", fixedDynCode!, fixedDynVerifier)).StatusCode);
        var (_, _, crossFamilyRes, crossFamilyErr) = await AuthorizeAsync(fixedPortClientId, "http://[::1]:43220/callback", "content:post:create", oauthUserCookie, expectConsentPage: false);
        Assert.Equal(StatusCodes.Status400BadRequest, crossFamilyRes.StatusCode);
        Assert.Equal(Errors.InvalidRequest, crossFamilyErr);

        // 存量 Systematic HTTPS 应用保持原交互行为（不静默放宽）
        var legacyHttpsRes = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications", new
        {
            name = "存量 Systematic 客户端",
            redirectUris = new[] { "https://legacy.example/callback" },
            scopes = new[] { "content:post:create" },
        }, headers: adminCsrfHeaders, cancellationToken: cancellationToken);
        var legacyClientId = ApiClient.Json(legacyHttpsRes).GetProperty("clientId").GetString()!;
        await using (var legacyScope = site.CreateScope())
        {
            var db = legacyScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await db.Set<OpenIddictEntityFrameworkCoreApplication<long>>()
                .Where(a => a.ClientId == legacyClientId)
                .ExecuteUpdateAsync(s => s.SetProperty(static a => a.ConsentType, ConsentTypes.Systematic), cancellationToken);
        }

        var (legCode, legVerifier, _, _) = await AuthorizeAsync(legacyClientId, "https://legacy.example/callback", "content:post:create", oauthUserCookie, expectConsentPage: true);
        Assert.Equal(StatusCodes.Status200OK, (await ExchangeCodeAsync(site, legacyClientId, "https://legacy.example/callback", legCode!, legVerifier)).StatusCode);
        var (_, _, legSecondGet, _) = await AuthorizeAsync(legacyClientId, "https://legacy.example/callback", "content:post:create", oauthUserCookie, expectConsentPage: false);
        Assert.Equal(StatusCodes.Status200OK, legSecondGet.StatusCode);
        var (_, _, _, legPromptNoneErr) = await AuthorizeAsync(legacyClientId, "https://legacy.example/callback", "content:post:create", oauthUserCookie, expectConsentPage: false, prompt: "none");
        Assert.Equal("consent_required", legPromptNoneErr);

        // 10. 即时撤销契约零退化：单 Token 独立撤销 / Grant 级联撤销（含共享授权多设备同步失效）/ ValidateAuthorizationEntry 真实生效 / 应用删除 / 改密与注销其他会话
        // 10a. 单 Token 独立撤销：仅撤 AT 不撤销配对 RT；仅撤 RT 不立即撤销配对 AT（AT 可用至到期）
        var privAt = privTokenJson.GetProperty("access_token").GetString()!;
        var privRt = privTokenJson.GetProperty("refresh_token").GetString()!;
        Assert.Equal(StatusCodes.Status200OK, (await RevokeTokenAsync(nativePrivateClientId, privAt, "access_token")).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + privAt)), cancellationToken: cancellationToken)).StatusCode);
        var rtStillWorksRes = await RefreshTokenAsync(site, nativePrivateClientId, privRt);
        Assert.Equal(StatusCodes.Status200OK, rtStillWorksRes.StatusCode);
        var privPair2 = ApiClient.Json(rtStillWorksRes);
        var privAt2 = privPair2.GetProperty("access_token").GetString()!;
        var privRt2 = privPair2.GetProperty("refresh_token").GetString()!;
        Assert.Equal(StatusCodes.Status200OK, (await RevokeTokenAsync(nativePrivateClientId, privRt2, "refresh_token")).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshTokenAsync(site, nativePrivateClientId, privRt2)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + privAt2)), cancellationToken: cancellationToken)).StatusCode);

        // 10b. 验证 ValidateAuthorizationEntry 真实生效：保持 oauth_tokens 仍为 valid，仅把 oauth_authorizations 改为 revoked，AT 立即 401
        var (authCheckCode, authCheckVerifier, _, _) = await AuthorizeAsync(nativePrivateClientId, "com.example.app:/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: true);
        var authCheckJson = ApiClient.Json(await ExchangeCodeAsync(site, nativePrivateClientId, "com.example.app:/callback", authCheckCode!, authCheckVerifier));
        var authCheckAt = authCheckJson.GetProperty("access_token").GetString()!;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + authCheckAt)), cancellationToken: cancellationToken)).StatusCode);
        await using (var directAuthRevokeScope = site.CreateScope())
        {
            var db = directAuthRevokeScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var privAppRowId = await db.Set<OpenIddictEntityFrameworkCoreApplication<long>>()
                .Where(a => a.ClientId == nativePrivateClientId).Select(static a => a.Id).SingleAsync(cancellationToken);
            var latestAuthId = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>()
                .Where(a => a.Application!.Id == privAppRowId && a.Status == Statuses.Valid)
                .OrderByDescending(static a => a.Id).Select(static a => a.Id).FirstAsync(cancellationToken);
            await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>()
                .Where(a => a.Id == latestAuthId)
                .ExecuteUpdateAsync(s => s.SetProperty(static a => a.Status, Statuses.Revoked), cancellationToken);
        }

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + authCheckAt)), cancellationToken: cancellationToken)).StatusCode);

        // 10c. 整条 Grant 撤销（事务内级联撤销授权与全部关联令牌，含共享同一 Authorization 的设备 B 同步失效）
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + device2At)), cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/oauth/grants/{grant3Id}", null, headers: oauthUserCsrfHeaders, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: narrowedBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + device2At)), cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshTokenAsync(site, webClientId, narrowedRt)).StatusCode);
        await using (var grantTokensScope = site.CreateScope())
        {
            var db = grantTokensScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var g3Key = long.Parse(grant3Id, CultureInfo.InvariantCulture);
            var nonRevokedCount = await db.Set<OpenIddictEntityFrameworkCoreToken<long>>()
                .CountAsync(t => t.Authorization != null && t.Authorization.Id == g3Key && t.Status == Statuses.Valid, cancellationToken);
            Assert.Equal(0, nonRevokedCount);
        }

        // 10d. 应用删除：关联 AT 与 RT 立即失效
        var (delAppCode, delAppVerifier, _, _) = await AuthorizeAsync(nativePrivateClientId, "com.example.app:/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: true);
        var delAppJson = ApiClient.Json(await ExchangeCodeAsync(site, nativePrivateClientId, "com.example.app:/callback", delAppCode!, delAppVerifier));
        var delAppAt = delAppJson.GetProperty("access_token").GetString()!;
        var delAppRt = delAppJson.GetProperty("refresh_token").GetString()!;
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/oauth/applications/{nativePrivateClientId}", null, headers: adminCsrfHeaders, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + delAppAt)), cancellationToken: cancellationToken)).StatusCode);
        var delAppRefresh = await RefreshTokenAsync(site, nativePrivateClientId, delAppRt);
        Assert.Equal(StatusCodes.Status401Unauthorized, delAppRefresh.StatusCode);
        Assert.Equal(Errors.InvalidClient, ApiClient.Json(delAppRefresh).GetProperty("error").GetString());

        // 10e. 30 天滑动不活跃边界与 180 天绝对上限：
        // 先验证 20 天后刷新可顺延滑动期、累计 40 天仍有效，静置超过 30 天则触发滑动过期
        var (slideCode, slideVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create offline_access", oauthUserCookie, expectConsentPage: true, prompt: "consent");
        var slideJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", slideCode!, slideVerifier));
        var slideRt = slideJson.GetProperty("refresh_token").GetString()!;
        clock.Advance(TimeSpan.FromDays(20));
        var slideHop1 = await RefreshTokenAsync(site, webClientId, slideRt);
        Assert.Equal(StatusCodes.Status200OK, slideHop1.StatusCode);
        slideRt = ApiClient.Json(slideHop1).GetProperty("refresh_token").GetString()!;
        clock.Advance(TimeSpan.FromDays(20));
        var slideHop2 = await RefreshTokenAsync(site, webClientId, slideRt);
        Assert.Equal(StatusCodes.Status200OK, slideHop2.StatusCode);
        slideRt = ApiClient.Json(slideHop2).GetProperty("refresh_token").GetString()!;
        clock.Advance(TimeSpan.FromDays(31));
        var slideExpired = await RefreshTokenAsync(site, webClientId, slideRt);
        Assert.Equal(StatusCodes.Status400BadRequest, slideExpired.StatusCode);
        Assert.Equal(Errors.InvalidGrant, ApiClient.Json(slideExpired).GetProperty("error").GetString());

        // 再验证 180 天绝对上限：持续滑动刷新（每次间隔 25 天，不触发 30 天滑动过期），超过 180 天后刷新返回 invalid_grant
        var (oauthUserCookieForCap, _, _) = await LoginWithCsrfAsync("oauth_editor_v2", TestUsers.Password);
        var (capCode, capVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create offline_access", oauthUserCookieForCap, expectConsentPage: true, prompt: "consent");
        var capJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", capCode!, capVerifier));
        var rollingRt = capJson.GetProperty("refresh_token").GetString()!;
        for (var hop = 0; hop < 7; hop++)
        {
            clock.Advance(TimeSpan.FromDays(25));
            var hopRes = await RefreshTokenAsync(site, webClientId, rollingRt);
            Assert.Equal(StatusCodes.Status200OK, hopRes.StatusCode);
            rollingRt = ApiClient.Json(hopRes).GetProperty("refresh_token").GetString()!;
        }

        // 累计已过 175 天，再推进 6 天达到 181 天（仍小于本次 RT 的 30 天滑动期）→ 触发 180 天绝对上限返回 invalid_grant
        clock.Advance(TimeSpan.FromDays(6));
        var overCapRes = await RefreshTokenAsync(site, webClientId, rollingRt);
        Assert.Equal(StatusCodes.Status400BadRequest, overCapRes.StatusCode);
        Assert.Equal("invalid_grant", ApiClient.Json(overCapRes).GetProperty("error").GetString());

        // 10f. 改密与注销其他会话（SecurityStamp 轮换）：AT 与 RT 立即失效
        var (oauthUserCookie2, _, _) = await LoginWithCsrfAsync("oauth_editor_v2", TestUsers.Password);
        // 上一步授权已超过 180 天绝对上限，再次请求 offline_access 会跳过超龄授权并重新弹同意页签发全新授权
        var (stampCode, stampVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create offline_access", oauthUserCookie2, expectConsentPage: true);
        var stampJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", stampCode!, stampVerifier));
        var stampAt = stampJson.GetProperty("access_token").GetString()!;
        var stampRt = stampJson.GetProperty("refresh_token").GetString()!;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + stampAt)), cancellationToken: cancellationToken)).StatusCode);

        // 模拟“注销其他会话”（轮换 SecurityStamp）
        await using (var stampScope = site.CreateScope())
        {
            var userManager = stampScope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<UserRecord>>();
            var userEntity = await userManager.FindByIdAsync(oauthUserId.ToString(CultureInfo.InvariantCulture));
            Assert.NotNull(userEntity);
            Assert.True((await userManager.UpdateSecurityStampAsync(userEntity!)).Succeeded);
        }

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + stampAt)), cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshTokenAsync(site, webClientId, stampRt)).StatusCode);

        // 改密后新建的 AT 与 RT 也立即失效
        var (oauthUserCookie3, oauthUserCookies3, oauthUserCsrf3) = await LoginWithCsrfAsync("oauth_editor_v2", TestUsers.Password);
        var oauthUserCsrfHeaders3 = ApiClient.Headers(("Cookie", oauthUserCookies3), ("X-CSRF-Token", oauthUserCsrf3));
        var (pwCode, pwVerifier, _, _) = await AuthorizeAsync(webClientId, "https://app.example.com/callback", "content:post:create offline_access", oauthUserCookie3, expectConsentPage: false);
        var pwJson = ApiClient.Json(await ExchangeCodeAsync(site, webClientId, "https://app.example.com/callback", pwCode!, pwVerifier));
        var pwAt = pwJson.GetProperty("access_token").GetString()!;
        var pwRt = pwJson.GetProperty("refresh_token").GetString()!;
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", "/api/v1/me/password", new { currentPassword = TestUsers.Password, newPassword = "oauth-new-pass-2" }, headers: oauthUserCsrfHeaders3, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: ApiClient.Headers(("Authorization", "Bearer " + pwAt)), cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshTokenAsync(site, webClientId, pwRt)).StatusCode);
    }

    private static async Task<((int AuthSqlCount, int BusinessSqlCount, int TotalSqlCount, double TotalDbMs, string Summary) Metrics, TestResponse Response)> MeasureOAuthSqlAsync(
        TestSite site,
        Func<Task<TestResponse>> invoke,
        int expectedStatus)
    {
        var httpAccessor = site.Shell.Services.GetRequiredService<IHttpContextAccessor>();
        var commands = new List<(bool IsAuth, string Sql, TimeSpan Duration)>();
        TestResponse response;
        using (EfSqlMetricsRecorder.Begin((sql, duration) =>
        {
            // AuthenticationMiddleware 在 AuthenticateAsync 全部完成前不会为 HttpContext.User 赋已认证主体；
            // 因此 IsAuthenticated != true 精确对应认证阶段 SQL，IsAuthenticated == true 精确对应业务阶段 SQL。
            var isAuth = httpAccessor.HttpContext?.User.Identity?.IsAuthenticated != true;
            lock (commands)
            {
                commands.Add((isAuth, sql, duration));
            }
        }))
        {
            response = await invoke();
            Assert.Equal(expectedStatus, response.StatusCode);
        }

        var authCount = 0;
        var bizCount = 0;
        double totalMs = 0;
        var summaries = new List<string>(commands.Count);
        foreach (var (isAuth, sql, duration) in commands)
        {
            totalMs += duration.TotalMilliseconds;
            if (isAuth)
            {
                authCount++;
            }
            else
            {
                bizCount++;
            }

            var compact = string.Join(' ', sql.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
            if (compact.Length > 120)
            {
                compact = compact[..120] + "...";
            }

            summaries.Add($"[{(isAuth ? "AUTH" : "BIZ")} {duration.TotalMilliseconds:F2}ms] {compact}");
        }

        return ((authCount, bizCount, commands.Count, totalMs, string.Join(" || ", summaries)), response);
    }

    private static void AssertMcpSucceeded(string responseBody, string? requireToolName = null)
    {
        Assert.False(string.IsNullOrWhiteSpace(responseBody), "MCP 响应正文不应为空");
        string jsonPayload;
        var trimmed = responseBody.Trim();
        if (trimmed.StartsWith('{'))
        {
            jsonPayload = trimmed;
        }
        else
        {
            var dataLine = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(static line => line.StartsWith("data:", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(dataLine);
            jsonPayload = dataLine!["data:".Length..].Trim();
        }

        using var doc = JsonDocument.Parse(jsonPayload);
        Assert.False(doc.RootElement.TryGetProperty("error", out var errorProp), $"MCP 返回 JSON-RPC 错误：{errorProp}");
        Assert.True(doc.RootElement.TryGetProperty("result", out var resultProp), $"MCP 响应缺少 result：{jsonPayload}");
        if (resultProp.TryGetProperty("isError", out var isErrorProp))
        {
            Assert.False(isErrorProp.GetBoolean(), $"MCP 工具执行返回 isError=true：{jsonPayload}");
        }

        if (requireToolName is not null)
        {
            var tools = resultProp.GetProperty("tools").EnumerateArray().Select(static t => t.GetProperty("name").GetString()).ToArray();
            Assert.Contains(requireToolName, tools);
        }
    }

    private sealed class EfSqlMetricsRecorder : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<Action<string, TimeSpan>?> Current = new();
        private readonly Action<string, TimeSpan>? _previous;
        private readonly List<IDisposable> _subscriptions = [];

        private EfSqlMetricsRecorder(Action<string, TimeSpan> onExecuted)
        {
            _previous = Current.Value;
            Current.Value = onExecuted;
            _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }

        public static EfSqlMetricsRecorder Begin(Action<string, TimeSpan> onExecuted) => new(onExecuted);

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == Microsoft.EntityFrameworkCore.DbLoggerCategory.Name)
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (Current.Value is not { } callback)
            {
                return;
            }

            if (value.Key == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted.Name
                && value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData executed)
            {
                callback(executed.Command.CommandText, executed.Duration);
            }
            else if (value.Key == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandError.Name
                && value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandErrorEventData errored)
            {
                callback(errored.Command.CommandText, errored.Duration);
            }
        }

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }

        public void Dispose()
        {
            Current.Value = _previous;
            for (var i = _subscriptions.Count - 1; i >= 0; i--)
            {
                _subscriptions[i].Dispose();
            }
        }
    }

    private static async Task 验证账号锁定对Cookie_PAT_与OAuth的拦截Async(
        SiteFactory factory,
        TestSite site,
        TestUsers users,
        string authCookie,
        string patSecret,
        IReadOnlyDictionary<string, string> patBearer,
        CancellationToken cancellationToken)
    {
        var clock = factory.Fixture.Clock;
        var authorId = users.Author.GetUserId()!.Value;
        var cookieHeaders = ApiClient.Headers(("Cookie", authCookie));

        // 准备一张尚未在锁定期间触发注销的独立 Cookie（验证未注销会话在到期后自然恢复）
        var heldLogin = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, heldLogin.StatusCode);
        var heldCookieHeaders = ApiClient.Headers(("Cookie", ApiClient.Cookie(heldLogin, "np_auth")));

        // 注册真实 OAuth 公共客户端（含 offline_access）并完成一次授权码 + PKCE 兑换，再预签一个尚未兑换的授权码
        const string redirectUri = "http://127.0.0.1:8123/callback";
        string clientId;
        await using (var oauthSetupScope = site.CreateScope())
        {
            var oauthApps = oauthSetupScope.ServiceProvider.GetRequiredService<IOAuthApplicationService>();
            var created = await oauthApps.CreateAsync(new OAuthApplicationDraft
            {
                Name = "风控测试客户端",
                RedirectUris = [redirectUri],
                Scopes = ["content:post:create", "offline_access"],
            }, cancellationToken);
            clientId = created.ClientId;
        }

        async Task<(string Code, string Verifier)> IssueAuthCodeAsync()
        {
            var verifier = "verifier-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
            var authorizeQuery = $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope={Uri.EscapeDataString("content:post:create offline_access")}&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";
            var consentPage = await ApiClient.GetAsync(site, authorizeQuery, headers: cookieHeaders, cancellationToken: cancellationToken);
            Assert.Equal(StatusCodes.Status200OK, consentPage.StatusCode);

            var consentToken = System.Text.RegularExpressions.Regex.Match(consentPage.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var consentCsrfCookie = ApiClient.Cookie(consentPage, "np_csrf");
            var approveForm = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = consentToken,
                ["response_type"] = "code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["scope"] = "content:post:create offline_access",
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["decision"] = "allow",
            };
            var approved = await ApiClient.FormAsync(site, "/connect/authorize", approveForm, ApiClient.Headers(("Cookie", $"{authCookie}; {consentCsrfCookie}")), cancellationToken);
            Assert.Equal(StatusCodes.Status302Found, approved.StatusCode);
            var location = approved.Headers.Location.ToString();
            var query = QueryHelpers.ParseQuery(new Uri(location).Query);
            return (query["code"].ToString(), verifier);
        }

        async Task<TestResponse> ExchangeCodeAsync(string code, string verifier)
        {
            var body = $"grant_type=authorization_code&client_id={Uri.EscapeDataString(clientId)}&code={Uri.EscapeDataString(code)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&code_verifier={Uri.EscapeDataString(verifier)}";
            return await site.SendAsync(new TestRequest("/connect/token")
            {
                Method = "POST",
                Body = body,
                ContentType = "application/x-www-form-urlencoded",
            }, cancellationToken);
        }

        async Task<TestResponse> RefreshLockedTokenAsync(string refreshToken)
        {
            var body = $"grant_type=refresh_token&client_id={Uri.EscapeDataString(clientId)}&refresh_token={Uri.EscapeDataString(refreshToken)}";
            return await site.SendAsync(new TestRequest("/connect/token")
            {
                Method = "POST",
                Body = body,
                ContentType = "application/x-www-form-urlencoded",
            }, cancellationToken);
        }

        var (firstCode, firstVerifier) = await IssueAuthCodeAsync();
        var tokenResponse = await ExchangeCodeAsync(firstCode, firstVerifier);
        Assert.Equal(StatusCodes.Status200OK, tokenResponse.StatusCode);
        var tokenJson = ApiClient.Json(tokenResponse);
        var oauthAccessToken = tokenJson.GetProperty("access_token").GetString()!;
        var oauthRefreshToken = tokenJson.GetProperty("refresh_token").GetString()!;
        var oauthBearer = ApiClient.Headers(("Authorization", "Bearer " + oauthAccessToken));
        Assert.Equal("author", ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).GetProperty("userName").GetString());

        var (pendingCode, pendingVerifier) = await IssueAuthCodeAsync();

        // 记录锁定前最后登录时间，确保锁定期间拒绝登录不会改写登录记录或触发 SignedIn
        DateTimeOffset? lastLoginBeforeLock;
        SignedInProbe probe;
        await using (var preLockScope = site.CreateScope())
        {
            lastLoginBeforeLock = (await preLockScope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAsync(authorId, cancellationToken))!.LastLoginAt;
            probe = preLockScope.ServiceProvider.GetRequiredService<SignedInProbe>();
            probe.Last = null;

            Assert.True(await preLockScope.ServiceProvider.GetRequiredService<IUserDirectory>().LockAsync(authorId, clock.GetUtcNow().AddSeconds(30), cancellationToken));
        }

        // 1. Cookie：已有会话被拒并清除 Cookie；REST/表单登录拒绝；SignInAsync 直接签发入口也拒绝
        var rejectedCookie = await ApiClient.GetAsync(site, "/api/v1/me", headers: cookieHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status401Unauthorized, rejectedCookie.StatusCode);
        Assert.Contains("np_auth=;", string.Join("; ", rejectedCookie.Headers.SetCookie.ToArray()), StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: cancellationToken)).StatusCode);

        var loginPage = await ApiClient.GetAsync(site, "/account/login", cancellationToken: cancellationToken);
        var loginCsrf = System.Text.RegularExpressions.Regex.Match(loginPage.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var loginCsrfCookie = ApiClient.Cookie(loginPage, "np_csrf");
        var formDenied = await ApiClient.FormAsync(site, "/account/login", new Dictionary<string, string>
        {
            ["userName"] = "author",
            ["password"] = TestUsers.Password,
            ["__RequestVerificationToken"] = loginCsrf,
        }, ApiClient.Headers(("Cookie", loginCsrfCookie)), cancellationToken);
        Assert.Equal(StatusCodes.Status200OK, formDenied.StatusCode);
        Assert.Contains("登录名或密码不对", formDenied.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np_auth=", string.Join("; ", formDenied.Headers.SetCookie.ToArray()), StringComparison.Ordinal);

        await using (var signInCheckScope = site.CreateScope())
        {
            var signInService = signInCheckScope.ServiceProvider.GetRequiredService<IUserSignInService>();
            var lockedUser = (await signInCheckScope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAsync(authorId, cancellationToken))!;
            var http = new DefaultHttpContext { RequestServices = signInCheckScope.ServiceProvider };
            await Assert.ThrowsAsync<UserException>(() => signInService.SignInAsync(http, lockedUser, persistent: false, SignInMethods.Cookie, cancellationToken));
            Assert.Equal(lastLoginBeforeLock, (await signInCheckScope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAsync(authorId, cancellationToken))!.LastLoginAt);
        }
        Assert.Null(probe.Last);

        // 2. PAT：拒绝访问但不吊销历史记录，不刷新 LastUsedAt
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        await using (var patCheckScope = site.CreateScope())
        {
            var tokens = patCheckScope.ServiceProvider.GetRequiredService<IAccessTokenService>();
            var db = patCheckScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Null(await tokens.AuthenticateAsync(patSecret, cancellationToken));
            var patRows = await db.AccessTokens.AsNoTracking().Where(t => t.UserId == authorId).ToListAsync(cancellationToken);
            Assert.All(patRows, static row => Assert.Null(row.RevokedAt));
        }

        // 3. OAuth：访问令牌 401，刷新令牌返回 invalid_grant，未兑换授权码兑换返回 invalid_grant，新授权请求无法获批
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
        var lockedRefresh = await RefreshLockedTokenAsync(oauthRefreshToken);
        Assert.Equal(StatusCodes.Status400BadRequest, lockedRefresh.StatusCode);
        Assert.Equal("invalid_grant", ApiClient.Json(lockedRefresh).GetProperty("error").GetString());
        var lockedExchange = await ExchangeCodeAsync(pendingCode, pendingVerifier);
        Assert.Equal(StatusCodes.Status400BadRequest, lockedExchange.StatusCode);
        Assert.Equal("invalid_grant", ApiClient.Json(lockedExchange).GetProperty("error").GetString());

        var newChallenge = WebEncoders.Base64UrlEncode(SHA256.HashData("verifier-locked"u8));
        var lockedAuthorize = await ApiClient.GetAsync(site, $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope={Uri.EscapeDataString("content:post:create")}&code_challenge={Uri.EscapeDataString(newChallenge)}&code_challenge_method=S256", headers: cookieHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status302Found, lockedAuthorize.StatusCode);
        Assert.Contains("/account/login", lockedAuthorize.Headers.Location.ToString(), StringComparison.Ordinal);

        // 4. 推进 FakeTimeProvider 超过 30 秒锁定窗口：未触发注销的票据/PAT/OAuth 令牌（含刷新令牌）均在各自有效期内自动恢复
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: heldCookieHeaders, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
        var unlockedRefresh1 = await RefreshLockedTokenAsync(oauthRefreshToken);
        Assert.Equal(StatusCodes.Status200OK, unlockedRefresh1.StatusCode);
        oauthRefreshToken = ApiClient.Json(unlockedRefresh1).GetProperty("refresh_token").GetString()!;

        // 5. 显式 UnlockAsync 立即恢复（无需等待超时），锁定期间刷新失败、解锁后刷新恢复
        await using (var unlockScope = site.CreateScope())
        {
            var directory = unlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.True(await directory.LockAsync(authorId, clock.GetUtcNow().AddMinutes(10), cancellationToken));
        }
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await RefreshLockedTokenAsync(oauthRefreshToken)).StatusCode);
        await using (var unlockScope = site.CreateScope())
        {
            var directory = unlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.True(await directory.UnlockAsync(authorId, cancellationToken));
        }
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await RefreshLockedTokenAsync(oauthRefreshToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: cancellationToken)).StatusCode);
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("simulated db outage");
    }

    private sealed class RecordingAuthService : Microsoft.AspNetCore.Authentication.IAuthenticationService
    {
        public string? LastScheme { get; private set; }
        public ClaimsPrincipal? LastPrincipal { get; private set; }
        public Microsoft.AspNetCore.Authentication.AuthenticationProperties? LastProperties { get; private set; }

        public Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties)
        {
            LastScheme = scheme;
            LastPrincipal = principal;
            LastProperties = properties;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties) =>
            Task.CompletedTask;
    }

    private sealed class RecordingSignInLogger : Microsoft.Extensions.Logging.ILogger<NetPress.Identity.UserSignInService>
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Level, int EventId)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId.Id));
    }

    private sealed class EfAuthSqlCounter : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<Action<string>?> Current = new();
        private readonly Action<string>? _previous;
        private readonly List<IDisposable> _subscriptions = [];

        private EfAuthSqlCounter(Action<string> onCommand)
        {
            _previous = Current.Value;
            Current.Value = onCommand;
            _subscriptions.Add(System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(this));
        }

        public static EfAuthSqlCounter Begin(Action<string> onCommand) => new(onCommand);

        public void OnNext(System.Diagnostics.DiagnosticListener value)
        {
            if (value.Name == Microsoft.EntityFrameworkCore.DbLoggerCategory.Name)
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuting.Name
                && value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data
                && Current.Value is { } callback)
            {
                callback(data.Command.CommandText);
            }
        }

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }

        public void Dispose()
        {
            Current.Value = _previous;
            for (var i = _subscriptions.Count - 1; i >= 0; i--)
            {
                _subscriptions[i].Dispose();
            }
        }
    }
}

/// <summary>
/// 其余资源的 REST：术语、媒体、菜单（含位置与高级属性）、设置、区块、搜索、用户与管理端点，连同 OpenAPI 文档与插件端点，一个站点走完；
/// 评论端点与表单只在评论模块启用时存在（带评论模块的站点与一个没有的站点对照）。
/// </summary>
public sealed class ResourceApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 术语媒体菜单设置区块搜索管理端点与OpenAPI文档()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(ApiPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: static services =>
            {
                services.RemoveAll<NetPressIdentityOptions>();
                services.AddSingleton(new NetPressIdentityOptions { AllowInsecureOAuth = true });
            });
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：术语 ——
        // 匿名可读，写要 terms:category:manage（编辑有，订阅者没有）
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/terms/category", new { name = "技术" }, users.Subscriber, cancellationToken: Ct)).StatusCode);
        var term = await ApiClient.SendAsync(site, "POST", "/api/v1/terms/category", new { name = "技术", slug = "tech" }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, term.StatusCode);
        var termId = ApiClient.Json(term).GetProperty("id").GetInt64();
        Assert.Equal("/category/tech", ApiClient.Json(term).GetProperty("url").GetString());
        var childTerm = await ApiClient.SendAsync(site, "POST", "/api/v1/terms/category", new { name = ".NET", parentId = termId }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, childTerm.StatusCode);
        // 顶层：技术 + 默认分类「未分类」
        Assert.Equal(2, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/terms/category?topLevel=true", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/terms/category/{termId}", new { description = "技术文章" }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/terms/nope", cancellationToken: Ct)).StatusCode);

        var tag = await ApiClient.SendAsync(site, "POST", "/api/v1/terms/tag", new { name = "开发", slug = "development" }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, tag.StatusCode);
        foreach (var (taxonomy, created) in new[] { ("category", childTerm), ("tag", tag) })
        {
            var collectionPath = $"/api/v1/terms/{taxonomy}";
            var id = ApiClient.Json(created).GetProperty("id").GetInt64();
            var path = $"{collectionPath}/{id}";
            var before = await ApiClient.GetAsync(site, path, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, before.StatusCode);
            var listBefore = await ApiClient.GetAsync(site, collectionPath, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, listBefore.StatusCode);
            Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", collectionPath, new { name = "匿名创建" }, cancellationToken: Ct)).StatusCode);
            Assert.Equal(listBefore.Body, (await ApiClient.GetAsync(site, collectionPath, cancellationToken: Ct)).Body);

            // 作者能分配术语但不能管理；匿名与无管理能力的已登录用户均不能修改或删除。
            foreach (var (user, deniedStatus) in new[] { ((ClaimsPrincipal?)null, StatusCodes.Status401Unauthorized), (users.Author, StatusCodes.Status403Forbidden), (users.Subscriber, StatusCodes.Status403Forbidden) })
            {
                Assert.Equal(deniedStatus, (await ApiClient.SendAsync(site, "PUT", path, new { name = "偷改", description = "不应保存" }, user, cancellationToken: Ct)).StatusCode);
                var afterUpdateDenied = await ApiClient.GetAsync(site, path, cancellationToken: Ct);
                Assert.Equal(StatusCodes.Status200OK, afterUpdateDenied.StatusCode);
                Assert.Equal(before.Body, afterUpdateDenied.Body);
                Assert.Equal(deniedStatus, (await ApiClient.SendAsync(site, "DELETE", path, user: user, cancellationToken: Ct)).StatusCode);
                var afterDeleteDenied = await ApiClient.GetAsync(site, path, cancellationToken: Ct);
                Assert.Equal(StatusCodes.Status200OK, afterDeleteDenied.StatusCode);
                Assert.Equal(before.Body, afterDeleteDenied.Body);
            }

            var updated = await ApiClient.SendAsync(site, "PUT", path, new { description = "编辑已更新" }, users.Editor, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
            Assert.Equal("编辑已更新", ApiClient.Json(updated).GetProperty("description").GetString());
            var readBack = await ApiClient.GetAsync(site, path, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, readBack.StatusCode);
            Assert.Equal(updated.Body, readBack.Body);
            Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", path, user: users.Editor, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).StatusCode);
            var listAfter = await ApiClient.GetAsync(site, collectionPath, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, listAfter.StatusCode);
            Assert.DoesNotContain(ApiClient.Json(listAfter).GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == id);
        }

        // —— 步骤：媒体 ——
        // 上传要 media:upload（作者有、订阅者没有、匿名 401）；改元数据与删除按资源授权
        var (body, contentType) = ApiClient.Multipart("file", "pixel.png", ApiClient.Pixel, "image/png", ("alt", "像素"), ("title", "一个像素"));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType }, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType, User = users.Subscriber }, Ct)).StatusCode);
        var upload = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType, User = users.Author }, Ct);
        Assert.Equal(StatusCodes.Status201Created, upload.StatusCode);
        var media = ApiClient.Json(upload);
        var mediaId = media.GetProperty("id").GetInt64();
        Assert.Equal("像素", media.GetProperty("alt").GetString());
        Assert.Equal(1, media.GetProperty("width").GetInt32());
        Assert.StartsWith("/media/", media.GetProperty("url").GetString(), StringComparison.Ordinal);
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?mime=image/", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{mediaId}", new { alt = "偷改" }, users.Contributor, cancellationToken: Ct)).StatusCode);
        var illustrated = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "配图", status = "published", featuredMediaId = mediaId }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, illustrated.StatusCode);
        var illustratedPath = $"{illustrated.Headers.Location}?include=featured";
        var withMedia = await ApiClient.GetAsync(site, illustratedPath, cancellationToken: Ct);
        Assert.Equal(mediaId, ApiClient.Json(withMedia).GetProperty("featuredMedia").GetProperty("id").GetInt64());
        Assert.Equal("新说明", ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{mediaId}", new { caption = "新说明" }, users.Author, cancellationToken: Ct)).GetProperty("caption").GetString());
        var updatedIllustration = await ApiClient.GetAsync(site, illustratedPath, headers: ApiClient.Headers(("If-None-Match", withMedia.Headers.ETag.ToString())), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updatedIllustration.StatusCode);
        Assert.Equal("新说明", ApiClient.Json(updatedIllustration).GetProperty("featuredMedia").GetProperty("caption").GetString());
        var descriptionPath = $"/api/v1/media/{mediaId}/description";
        var description = new { description = "详细描述\n第二段 & <原文>" };
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "PUT", descriptionPath, description, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", descriptionPath, description, users.Contributor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "PUT", descriptionPath, description, users.Author, cancellationToken: Ct)).StatusCode);
        var updatedMedia = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{mediaId}", users.Author, cancellationToken: Ct));
        Assert.Equal(description.description, updatedMedia.GetProperty("description").GetString());
        Assert.Equal("新说明", updatedMedia.GetProperty("caption").GetString());
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "PUT", descriptionPath, new { description = "" }, users.Author, cancellationToken: Ct)).StatusCode);

        // 挂载在草稿父内容上的附件：/api/v1/content/media/{id} 与 /api/v1/media 列表均对匿名隐藏且分页 total 准确。
        var hiddenParent = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "草稿父文", status = "draft" }, users.Editor, cancellationToken: Ct)).GetProperty("id").GetInt64();
        var (hiddenBody, hiddenContentType) = ApiClient.Multipart("file", "draft-secret.png", ApiClient.Pixel, "image/png", ("title", "草稿附件"));
        var hiddenUpload = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = hiddenBody, ContentType = hiddenContentType, User = users.Editor }, Ct);
        Assert.Equal(StatusCodes.Status201Created, hiddenUpload.StatusCode);
        var hiddenMediaId = ApiClient.Json(hiddenUpload).GetProperty("id").GetInt64();
        await using (var attachScope = site.CreateScope())
        {
            Assert.Equal(hiddenParent, (await attachScope.ServiceProvider.GetRequiredService<NetPress.Media.IMediaLibrary>().AttachAsync(hiddenMediaId, hiddenParent, Ct))!.AttachedTo);
        }
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"/api/v1/content/media/{hiddenMediaId}", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, $"/api/v1/content/media/{hiddenMediaId}", users.Editor, cancellationToken: Ct)).StatusCode);
        var anonMediaPage = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?mime=image/&pageSize=1", cancellationToken: Ct));
        Assert.Equal(1, anonMediaPage.GetProperty("total").GetInt32());
        Assert.Equal(mediaId, anonMediaPage.GetProperty("items")[0].GetProperty("id").GetInt64());
        Assert.Equal(2, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?mime=image/", users.Editor, cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/media/{hiddenMediaId}", null, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{hiddenParent}", null, users.Editor, cancellationToken: Ct)).StatusCode);

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/media/{mediaId}", null, users.Author, cancellationToken: Ct)).StatusCode);

        // —— 步骤：菜单 ——
        // 写要 site:settings；位置解析
        var post = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "Hello", status = "published" }, users.Editor, cancellationToken: Ct));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/menus", new { name = "主导航" }, users.Editor, cancellationToken: Ct)).StatusCode);
        var menu = await ApiClient.SendAsync(site, "POST", "/api/v1/menus", new
        {
            name = "主导航",
            locations = new[] { "primary" },
            items = new object[]
            {
                new { kind = "content", targetId = post.GetProperty("id").GetInt64() },
                new
                {
                    kind = "url",
                    label = "外链",
                    url = "https://example.com/",
                    titleAttribute = "去看看",
                    openInNewTab = true,
                    cssClasses = "ext bad!",
                    rel = "nofollow",
                    description = "外部站点",
                    children = new object[] { new { kind = "term", targetId = termId } },
                },
            },
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, menu.StatusCode);
        var menuId = ApiClient.Json(menu).GetProperty("id").GetInt64();
        const string sharedMenus = "/api/v1/content/navigation";
        var importPath = $"/api/v1/navigation-menus/import-classic/{menuId}";
        var importedMenu = await ApiClient.SendAsync(site, "POST", importPath, user: users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, importedMenu.StatusCode);
        var draftMenu = ApiClient.Json(importedMenu);
        var menuPath = $"{sharedMenus}/{draftMenu.GetProperty("id").GetInt64()}";
        var copyPath = $"/api/v1/navigation-menus/{draftMenu.GetProperty("id").GetInt64()}/duplicate";
        Assert.Equal("draft", draftMenu.GetProperty("status").GetString());
        var menuBlocks = draftMenu.GetProperty("body").GetProperty("blocks");
        Assert.Equal("core/navigation-submenu", menuBlocks[1].GetProperty("type").GetString());
        Assert.Equal("custom", menuBlocks[1].GetProperty("attrs").GetProperty("entityType").GetString());
        Assert.Equal("taxonomy", menuBlocks[1].GetProperty("children")[0].GetProperty("attrs").GetProperty("kind").GetString());
        await using (var scope = site.CreateScope())
        {
            var owned = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft(NetPress.Blocks.NavigationContent.Type)
            {
                Title = "自己的草稿菜单",
                AuthorId = users.Subscriber.GetUserId(),
                Status = ContentStatus.Draft,
            }, Ct);
            var ownedPath = $"{sharedMenus}/{owned.Content!.Id}";
            Assert.Equal(200, (await ApiClient.GetAsync(site, ownedPath + "?context=view", users.Subscriber, cancellationToken: Ct)).StatusCode);
            Assert.Equal(200, (await ApiClient.GetAsync(site, ownedPath + "?context=embed", users.Subscriber, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.GetAsync(site, ownedPath + "?context=edit", users.Subscriber, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.GetAsync(site, ownedPath, users.Author, cancellationToken: Ct)).StatusCode);
            Assert.Equal(401, (await ApiClient.GetAsync(site, ownedPath, cancellationToken: Ct)).StatusCode);
        }
        foreach (var user in new[] { users.Subscriber, users.Author, users.Editor })
        {
            Assert.Equal(403, (await ApiClient.GetAsync(site, menuPath, user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.GetAsync(site, sharedMenus + "?context=edit", user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(400, (await ApiClient.GetAsync(site, sharedMenus + "?status=draft", user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.SendAsync(site, "POST", sharedMenus, new { title = "越权" }, user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.SendAsync(site, "POST", importPath, user: user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.SendAsync(site, "POST", copyPath, user: user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.SendAsync(site, "PUT", menuPath, new { title = "越权" }, user, cancellationToken: Ct)).StatusCode);
            Assert.Equal(403, (await ApiClient.SendAsync(site, "DELETE", menuPath, user: user, cancellationToken: Ct)).StatusCode);
        }
        var originalVersion = draftMenu.GetProperty("version").GetInt32();
        var publication = await ApiClient.SendAsync(site, "PUT", menuPath, new { status = "published", version = originalVersion }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, publication.StatusCode);
        Assert.Equal(200, (await ApiClient.GetAsync(site, menuPath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(403, (await ApiClient.GetAsync(site, menuPath + "?context=edit", users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(401, (await ApiClient.GetAsync(site, menuPath + "?context=edit", cancellationToken: Ct)).StatusCode);
        var staleVersion = ApiClient.Headers(("If-Match", $"W/\"{originalVersion}\""));
        Assert.Equal(412, (await ApiClient.SendAsync(site, "POST", copyPath, user: users.Admin, headers: staleVersion, cancellationToken: Ct)).StatusCode);
        Assert.Equal(412, (await ApiClient.SendAsync(site, "DELETE", menuPath, user: users.Admin, headers: staleVersion, cancellationToken: Ct)).StatusCode);
        var copiedMenu = ApiClient.Json(await ApiClient.SendAsync(site, "POST", copyPath, user: users.Admin, cancellationToken: Ct));
        Assert.Equal("published", copiedMenu.GetProperty("status").GetString());
        Assert.Equal("主导航（副本）", copiedMenu.GetProperty("title").GetString());
        Assert.Equal(menuBlocks.GetRawText(), copiedMenu.GetProperty("body").GetProperty("blocks").GetRawText());
        Assert.Equal(204, (await ApiClient.SendAsync(site, "DELETE", menuPath, user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(404, (await ApiClient.GetAsync(site, menuPath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(200, (await ApiClient.GetAsync(site, $"{sharedMenus}/{copiedMenu.GetProperty("id").GetInt64()}", cancellationToken: Ct)).StatusCode);
        var resolved = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/menus/location/primary", cancellationToken: Ct));
        Assert.Equal(["Hello", "外链"], resolved.EnumerateArray().Select(static i => i.GetProperty("label").GetString()));
        Assert.Equal("/category/tech", resolved[1].GetProperty("children")[0].GetProperty("url").GetString());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/menus/{menuId}", new { name = "顶部导航" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal("顶部导航", ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/menus", cancellationToken: Ct))[0].GetProperty("name").GetString());

        // 菜单位置：主题 aurora 声明 primary / footer，各自挂着谁；要 site:settings
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/menus/locations", users.Editor, cancellationToken: Ct)).StatusCode);
        var locations = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/menus/locations", users.Admin, cancellationToken: Ct));
        Assert.Equal(["primary", "footer"], locations.EnumerateArray().Select(static l => l.GetProperty("key").GetString()));
        Assert.True(locations[0].GetProperty("declared").GetBoolean());
        Assert.Equal("主导航", locations[0].GetProperty("label").GetString());
        Assert.Equal(menuId, locations[0].GetProperty("menuId").GetInt64());
        Assert.Equal("顶部导航", locations[0].GetProperty("menuName").GetString());
        Assert.Equal("页脚链接", locations[1].GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, locations[1].GetProperty("menuId").ValueKind);

        // 高级属性：写进去（清洗过）、读回来；解析出来的项另带 objectName
        var external = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/menus/{menuId}", cancellationToken: Ct)).GetProperty("items").EnumerateArray().Single(static i => i.GetProperty("kind").GetString() == "url");
        Assert.Equal("去看看", external.GetProperty("titleAttribute").GetString());
        Assert.True(external.GetProperty("openInNewTab").GetBoolean());
        Assert.Equal("ext bad", external.GetProperty("cssClasses").GetString());
        Assert.Equal("nofollow", external.GetProperty("rel").GetString());
        Assert.Equal("外部站点", external.GetProperty("description").GetString());
        Assert.Equal("", ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/menus/{menuId}", cancellationToken: Ct)).GetProperty("items")[0].GetProperty("titleAttribute").GetString());
        var resolvedAgain = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/menus/location/primary", cancellationToken: Ct));
        Assert.Equal("post", resolvedAgain[0].GetProperty("objectName").GetString());
        Assert.Equal(JsonValueKind.Null, resolvedAgain[1].GetProperty("objectName").ValueKind);
        Assert.Equal("category", resolvedAgain[1].GetProperty("children")[0].GetProperty("objectName").GetString());
        Assert.True(resolvedAgain[1].GetProperty("openInNewTab").GetBoolean());
        Assert.Equal("nofollow", resolvedAgain[1].GetProperty("rel").GetString());

        // 按位置改挂（「管理位置」）：合并语义，null / 0 摘下；菜单不存在 422；要 site:settings
        var footerMenu = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/menus", new { name = "页脚" }, users.Admin, cancellationToken: Ct)).GetProperty("id").GetInt64();
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", "/api/v1/menus/locations", new Dictionary<string, long?> { ["footer"] = footerMenu }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PUT", "/api/v1/menus/locations", new Dictionary<string, long?> { ["footer"] = 999_999 }, users.Admin, cancellationToken: Ct)).StatusCode);
        var assigned = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", "/api/v1/menus/locations", new Dictionary<string, long?> { ["footer"] = footerMenu }, users.Admin, cancellationToken: Ct));
        Assert.Equal(["primary", "footer"], assigned.EnumerateArray().Select(static l => l.GetProperty("key").GetString()));
        Assert.Equal(menuId, assigned[0].GetProperty("menuId").GetInt64());   // 没给的位置不动
        Assert.Equal(footerMenu, assigned[1].GetProperty("menuId").GetInt64());
        var detached = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", "/api/v1/menus/locations", new Dictionary<string, long?> { ["primary"] = null, ["footer"] = 0 }, users.Admin, cancellationToken: Ct));
        Assert.All(detached.EnumerateArray(), static l => Assert.Equal(JsonValueKind.Null, l.GetProperty("menuId").ValueKind));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/menus/locations", new Dictionary<string, long?> { ["primary"] = menuId }, users.Admin, cancellationToken: Ct)).StatusCode);

        // —— 步骤：设置 ——
        // 读公开；改要 site:settings；改完立即可读
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/site", new { name = "新名字" }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/site", new { url = "not-a-url" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/site", new { name = "新名字", url = "https://new.example.com", locale = "zh-CN", timeZone = "Asia/Shanghai" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var settings = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/settings/site", cancellationToken: Ct));
        Assert.Equal("新名字", settings.GetProperty("name").GetString());
        Assert.Equal("https://new.example.com", settings.GetProperty("primaryUrl").GetString());
        Assert.True(settings.GetProperty("urlFromRequest").GetBoolean());
        var mirrorSite = ApiClient.Json(await ApiClient.SendAsync(site, "GET", "/api/v1/settings/site", headers: ApiClient.Headers(("Host", "mirror.example.test")), cancellationToken: Ct));
        Assert.Equal("http://mirror.example.test", mirrorSite.GetProperty("url").GetString());
        Assert.Equal("https://new.example.com", mirrorSite.GetProperty("primaryUrl").GetString());

        var disabledHost = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general", new { urlFromRequest = false }, users.Admin, cancellationToken: Ct));
        Assert.False(disabledHost.GetProperty("urlFromRequest").GetBoolean());
        Assert.False(disabledHost.TryGetProperty("urlFromRequestLocked", out _));
        var fixedSite = ApiClient.Json(await ApiClient.SendAsync(site, "GET", "/api/v1/settings/site", headers: ApiClient.Headers(("Host", "mirror.example.test")), cancellationToken: Ct));
        Assert.Equal("https://new.example.com", fixedSite.GetProperty("url").GetString());
        Assert.False(fixedSite.GetProperty("urlFromRequest").GetBoolean());
        // 关闭 UrlFromRequest 后，文章嵌入文档必须坚持主域名，不采信伪造 Host。
        var fixedEmbed = await ApiClient.SendAsync(site, "GET", $"/api/v1/embeds/{post.GetProperty("id").GetInt64()}", headers: ApiClient.Headers(("Host", "evil.example.test")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, fixedEmbed.StatusCode);
        Assert.Contains("https://new.example.com/hello", fixedEmbed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example.test", fixedEmbed.Body, StringComparison.Ordinal);

        // 外部特色图 REST PUT 互斥矩阵、块预览草稿透传与 oEmbed 嵌入卡片（含相对路径主域名与密码保护隐藏）
        var postId = post.GetProperty("id").GetInt64();
        var currentPost = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}", users.Admin, cancellationToken: Ct));
        var ext1 = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new
        {
            featuredImageUrl = "/assets/cover-a.webp",
            featuredImageAlt = "外链A",
            version = currentPost.GetProperty("version").GetInt32(),
        }, users.Admin, cancellationToken: Ct));
        Assert.Equal(JsonValueKind.Null, ext1.GetProperty("featuredMediaId").ValueKind);
        Assert.Equal("/assets/cover-a.webp", ext1.GetProperty("featuredImageUrl").GetString());
        Assert.Equal("外链A", ext1.GetProperty("featuredImageAlt").GetString());
        var ext1Read = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}?include=featured", users.Admin, cancellationToken: Ct));
        Assert.Equal("/assets/cover-a.webp", ext1Read.GetProperty("featuredImageUrl").GetString());
        Assert.False(ext1Read.TryGetProperty("featuredMedia", out _));

        // 关闭 UrlFromRequest 时，oEmbed 卡片的站内相对路径外部特色图应坚持主域名而非伪造 Host
        var extEmbed = await ApiClient.SendAsync(site, "GET", $"/api/v1/embeds/{postId}", headers: ApiClient.Headers(("Host", "evil.example.test")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, extEmbed.StatusCode);
        Assert.Contains("https://new.example.com/assets/cover-a.webp", extEmbed.Body, StringComparison.Ordinal);
        Assert.Contains("alt=\"外链A\"", extEmbed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example.test", extEmbed.Body, StringComparison.Ordinal);

        // 旧客户端发送 featuredMediaId: 0 不误删外链；换新 URL 未传 Alt 时自动清空旧 Alt；只改 Alt 时保留 URL
        var keepExt = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new
        {
            featuredMediaId = 0,
            version = ext1.GetProperty("version").GetInt32(),
        }, users.Admin, cancellationToken: Ct));
        Assert.Equal("/assets/cover-a.webp", keepExt.GetProperty("featuredImageUrl").GetString());
        Assert.Equal("外链A", keepExt.GetProperty("featuredImageAlt").GetString());

        var ext2 = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new
        {
            featuredImageUrl = "https://cdn.example.com/cover-b.webp",
            version = keepExt.GetProperty("version").GetInt32(),
        }, users.Admin, cancellationToken: Ct));
        Assert.Equal("https://cdn.example.com/cover-b.webp", ext2.GetProperty("featuredImageUrl").GetString());
        Assert.Equal(JsonValueKind.Null, ext2.GetProperty("featuredImageAlt").ValueKind);

        var altOnly = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new
        {
            featuredImageAlt = "外链B描述",
            version = ext2.GetProperty("version").GetInt32(),
        }, users.Admin, cancellationToken: Ct));
        Assert.Equal("https://cdn.example.com/cover-b.webp", altOnly.GetProperty("featuredImageUrl").GetString());
        Assert.Equal("外链B描述", altOnly.GetProperty("featuredImageAlt").GetString());

        // 同时提交正媒体 ID 与非空外链 URL 拒绝
        var conflictSource = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new
        {
            featuredMediaId = 999_999,
            featuredImageUrl = "https://cdn.example.com/both.webp",
            version = altOnly.GetProperty("version").GetInt32(),
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, conflictSource.StatusCode);

        // 块预览草稿透传未保存外部特色图
        var previewExternal = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new
        {
            body = new { v = 1, blocks = new object[] { new { type = "core/post-featured-image" } } },
            context = new
            {
                contentId = postId,
                contentType = "post",
                draft = new
                {
                    title = "草稿",
                    featuredImageUrl = "https://cdn.example.com/draft-preview.webp",
                    featuredImageAlt = "草稿外链",
                },
            },
        }, users.Admin, cancellationToken: Ct));
        Assert.Contains("https://cdn.example.com/draft-preview.webp", previewExternal.GetProperty("html").GetString()!, StringComparison.Ordinal);
        Assert.Contains("alt=\"草稿外链\"", previewExternal.GetProperty("html").GetString()!, StringComparison.Ordinal);

        // 清空外部特色图（恢复该测试文章原状）
        var clearedExt = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new
        {
            featuredImageUrl = "",
            version = altOnly.GetProperty("version").GetInt32(),
        }, users.Admin, cancellationToken: Ct));
        Assert.Equal(JsonValueKind.Null, clearedExt.GetProperty("featuredImageUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, clearedExt.GetProperty("featuredImageAlt").ValueKind);

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general", new { urlFromRequest = true }, users.Admin, cancellationToken: Ct)).StatusCode);

        // 站点身份在多个区块间共用；只提交勾选字段，不会覆盖其它编辑器刚改过的副标题。
        const string identity = "/api/v1/settings/site/identity";
        var titleEdit = new { name = "共享标题", previousName = "新名字" };
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PATCH", identity, titleEdit, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PATCH", identity, new { name = "缺少原值" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var initialDescription = settings.TryGetProperty("description", out var siteDescription) ? siteDescription.GetString() ?? "" : "";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PATCH", identity,
            new { description = "共享副标题", previousDescription = initialDescription }, users.Admin, cancellationToken: Ct)).StatusCode);
        var identitySave = await ApiClient.SendAsync(site, "PATCH", identity, titleEdit, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, identitySave.StatusCode);
        Assert.Equal("共享副标题", ApiClient.Json(identitySave).GetProperty("description").GetString());
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PATCH", identity,
            new { name = "旧窗口", previousName = "新名字", description = "不能单独落库", previousDescription = "共享副标题" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var publicSite = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/settings/site", cancellationToken: Ct));
        Assert.Equal("共享标题", publicSite.GetProperty("name").GetString());
        Assert.Equal("共享副标题", publicSite.GetProperty("description").GetString());

        // —— 步骤：区块 ——
        // 定义要登录（细节在 BlocksApiTests）；渲染也要登录
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/blocks", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, cancellationToken: Ct)).StatusCode);
        var renderBody = new { body = new { v = 1, blocks = new object[] { new { type = "core/paragraph", attrs = new { text = "你好 <script>x</script>" } } } } };
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", renderBody, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", renderBody, users.Subscriber, cancellationToken: Ct)).StatusCode);
        var rendered = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", renderBody, users.Author, cancellationToken: Ct)).GetProperty("html").GetString()!;
        Assert.Contains("<p>", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", rendered, StringComparison.Ordinal);

        // 非公开内部类型（如 pattern）不得通过 core/query 暴露
        using (var internalScope = site.CreateScope())
        {
            var internalStore = internalScope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.False((await internalStore.SaveAsync(new ContentDraft(NetPress.Blocks.PatternContent.Type)
            {
                Title = "内部样板机密标题",
                Slug = "internal-secret-pattern",
                Status = ContentStatus.Published,
                Body = NetPress.Blocks.BlockTree.FromText("内部样板正文"),
            }, Ct)).Vetoed);
        }
        var internalQueryBody = new
        {
            body = new
            {
                v = 1,
                blocks = new object[]
                {
                    new
                    {
                        type = "core/query",
                        attrs = new { postType = NetPress.Blocks.PatternContent.Type, perPage = 10 },
                        children = new object[]
                        {
                            new
                            {
                                type = "core/post-template",
                                children = new object[] { new { type = "core/post-title" } },
                            },
                        },
                    },
                },
            },
        };
        var internalQueryHtml = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", internalQueryBody, users.Author, cancellationToken: Ct)).GetProperty("html").GetString()!;
        Assert.DoesNotContain("内部样板机密标题", internalQueryHtml, StringComparison.Ordinal);

        // 链接预览要求内容编辑能力，拒绝无效地址及回环连接。
        const string loopback = "http://127.0.0.1/";
        Task<TestResponse> PreviewAsync(string url, ClaimsPrincipal? user = null) =>
            ApiClient.SendAsync(site, "POST", "/api/v1/link-preview", new { url }, user, cancellationToken: Ct);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await PreviewAsync(loopback)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await PreviewAsync(loopback, users.Subscriber)).StatusCode);
        foreach (var url in new[] { "ftp://127.0.0.1/", "http://user:password@127.0.0.1/", "http://127.0.0.1:8080/" })
        {
            Assert.Equal(StatusCodes.Status400BadRequest, (await PreviewAsync(url, users.Author)).StatusCode);
        }

        foreach (var (url, user) in new[] { (loopback, users.Author), ("http://[::ffff:127.0.0.1]/", users.Contributor) })
        {
            var preview = await PreviewAsync(url, user);
            Assert.Equal(StatusCodes.Status404NotFound, preview.StatusCode);
            Assert.Equal("private, no-store", preview.Headers.CacheControl.ToString());
        }

        // —— 步骤：搜索 ——
        // q 必填；只搜已发布的公开类型
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.GetAsync(site, "/api/v1/search", cancellationToken: Ct)).StatusCode);
        var hits = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/search?q=Hello", cancellationToken: Ct));
        Assert.Equal(1, hits.GetProperty("total").GetInt32());
        Assert.Equal("/hello", hits.GetProperty("items")[0].GetProperty("url").GetString());
        using (var suggestionsScope = site.CreateScope())
        {
            var suggestionContents = suggestionsScope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var status in new[] { ContentStatus.Published, ContentStatus.Draft, ContentStatus.Private })
            {
                Assert.False((await suggestionContents.SaveAsync(new ContentDraft("post")
                {
                    Title = "链接建议-" + status,
                    Status = status,
                    Password = status == ContentStatus.Published ? "link-secret" : null,
                    Excerpt = "建议接口不能输出这段秘密摘要",
                    Body = NetPress.Blocks.BlockTree.FromText("建议接口不能输出这段秘密正文"),
                }, Ct)).Vetoed);
            }
        }
        var suggestions = await ApiClient.GetAsync(site, "/api/v1/search?suggestions=true&q=&page=99&pageSize=200", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, suggestions.StatusCode);
        var suggestionData = ApiClient.Json(suggestions);
        Assert.Equal(1, suggestionData.GetProperty("page").GetInt32());
        Assert.InRange(suggestionData.GetProperty("pageSize").GetInt32(), 1, 20);
        Assert.DoesNotContain("建议接口不能输出", suggestions.Body, StringComparison.Ordinal);
        Assert.Contains(suggestionData.GetProperty("items").EnumerateArray(), static hit => hit.GetProperty("title").GetString() == "链接建议-published");
        Assert.All(suggestionData.GetProperty("items").EnumerateArray(), static hit =>
        {
            Assert.NotEqual("media", hit.GetProperty("type").GetString());
            Assert.NotEqual("链接建议-draft", hit.GetProperty("title").GetString());
            Assert.NotEqual("链接建议-private", hit.GetProperty("title").GetString());
            Assert.True(!hit.TryGetProperty("excerpt", out var excerpt) || excerpt.ValueKind == JsonValueKind.Null);
        });
        var filteredSuggestions = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/search?suggestions=true&q=" + Uri.EscapeDataString("链接建议"), cancellationToken: Ct));
        Assert.Equal(1, filteredSuggestions.GetProperty("total").GetInt32());
        // 密码保护文章的摘要不得通过公开搜索或建议接口作为盲注探测 oracle 命中。
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/search?q=" + Uri.EscapeDataString("建议接口不能输出"), cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/search?suggestions=true&q=" + Uri.EscapeDataString("建议接口不能输出"), cancellationToken: Ct)).GetProperty("total").GetInt32());

        // —— 步骤：用户 ——
        // 列表要 users:list；自己读自己带邮箱、读别人不带；创建要 users:create，给角色要 users:promote
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/users", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(5, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/users", users.Admin, cancellationToken: Ct)).GetProperty("total").GetInt32());
        var authorId = users.Author.GetUserId()!.Value;
        Assert.True(ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/users/{authorId}", users.Author, cancellationToken: Ct)).TryGetProperty("email", out _));
        Assert.False(ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/users/{authorId}", users.Subscriber, cancellationToken: Ct)).TryGetProperty("email", out _));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/users", new { userName = "x", email = "x@example.com", password = "secret-pass-1" }, users.Editor, cancellationToken: Ct)).StatusCode);
        var newUser = await ApiClient.SendAsync(site, "POST", "/api/v1/users", new { userName = "新人", email = "new@example.com", password = "secret-pass-1", roles = new[] { "author" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, newUser.StatusCode);
        var newUserId = ApiClient.Json(newUser).GetProperty("id").GetInt64();
        Assert.Equal(["author"], ApiClient.Json(newUser).GetProperty("roles").EnumerateArray().Select(static r => r.GetString()));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/users/{authorId}", new { roles = new[] { "administrator" } }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal("作者本人", ApiClient.Json(await ApiClient.SendAsync(site, "PUT", "/api/v1/me", new { displayName = "作者本人" }, users.Author, cancellationToken: Ct)).GetProperty("displayName").GetString());

        // 并发撤销角色后，不含 roles 的资料保存不得将旧角色写回；仅 users:edit 不能改管理员邮箱或重置密码；仅 site:settings 不能改 defaultRole；无 read_private 不能列表读他人私密文章
        using (var secScope = site.CreateScope())
        {
            var secRoles = secScope.ServiceProvider.GetRequiredService<IRoleDirectory>();
            var secUsers = secScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var secContents = secScope.ServiceProvider.GetRequiredService<IContentStore>();
            await secUsers.SetRolesAsync(newUserId, [CoreRoles.Subscriber], Ct);
            var concurrentProfile = await ApiClient.SendAsync(site, "PUT", $"/api/v1/users/{newUserId}", new { displayName = "降权后改名" }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, concurrentProfile.StatusCode);
            Assert.Equal([CoreRoles.Subscriber], ApiClient.Json(concurrentProfile).GetProperty("roles").EnumerateArray().Select(static r => r.GetString()));

            await secRoles.CreateAsync("sec-limited", "受限运管",
                [Capabilities.UsersList, Capabilities.UsersEdit, Capabilities.SiteSettings, Capabilities.SiteDiagnostics, Capabilities.Content("post", Capabilities.EditOthers)], Ct);
            var limitedSaved = await secUsers.SaveAsync(new UserDraft { UserName = "limited_ops", Email = "limited@example.com", Roles = ["sec-limited"] }, TestUsers.Password, Ct);
            Assert.False(limitedSaved.Vetoed);
            var limitedPrincipal = NetPressClaims.ForUser(limitedSaved.User!.Id, limitedSaved.User.UserName);

            var adminId = users.Admin.GetUserId()!.Value;
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/users/{adminId}", new { email = "takeover@example.com" }, limitedPrincipal, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{adminId}/password", new { password = "new-admin-pass-1" }, limitedPrincipal, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general", new { defaultRole = CoreRoles.Administrator, membership = true }, limitedPrincipal, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general", new { dateFormat = "yyyy-MM-dd" }, limitedPrincipal, cancellationToken: Ct)).StatusCode);

            var adminPrivate = await secContents.SaveAsync(new ContentDraft("post")
            {
                Title = "管理员私密文章不泄漏",
                AuthorId = adminId,
                Status = ContentStatus.Private,
                Body = NetPress.Blocks.BlockTree.FromText("私密正文"),
            }, Ct);
            Assert.False(adminPrivate.Vetoed);
            var privList = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?status=private", limitedPrincipal, cancellationToken: Ct));
            Assert.DoesNotContain(privList.GetProperty("items").EnumerateArray(), static p => p.GetProperty("title").GetString() == "管理员私密文章不泄漏");
            var allList = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?status=all", limitedPrincipal, cancellationToken: Ct));
            Assert.DoesNotContain(allList.GetProperty("items").EnumerateArray(), static p => p.GetProperty("title").GetString() == "管理员私密文章不泄漏");

            // site:diagnostics 只读任务且响应不含 payload；写/执行/重试/删除任务要求 site:jobs
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/admin/jobs", limitedPrincipal, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/jobs", new { type = "content.reindex-fields" }, limitedPrincipal, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/jobs/run", null, limitedPrincipal, cancellationToken: Ct)).StatusCode);
        }

        // —— 步骤：管理 ——
        // 插件（site:plugins）、主题（site:themes）、任务只读（site:diagnostics）与任务操作（site:jobs）；订阅者 403
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/plugins", users.Subscriber, cancellationToken: Ct)).StatusCode);
        var plugins = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins", users.Admin, cancellationToken: Ct));
        Assert.Contains(plugins.GetProperty("plugins").EnumerateArray(), static p => p.GetProperty("id").GetString() == "netpress.posts" && p.GetProperty("enabled").GetBoolean());
        var themes = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes", users.Admin, cancellationToken: Ct));
        Assert.Contains(themes.EnumerateArray(), static t => t.GetProperty("id").GetString() == "aurora" && t.GetProperty("active").GetBoolean());
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/nope/activate", null, users.Admin, cancellationToken: Ct)).StatusCode);
        var enqueued = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/jobs", new { type = "content.reindex-fields", payload = new { type = "post" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, enqueued.StatusCode);
        Assert.False(ApiClient.Json(enqueued).TryGetProperty("payload", out _));
        var enqueuedJobId = ApiClient.Json(enqueued).GetProperty("id").GetInt64();
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/jobs", new { type = "acme.nope" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var run = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/admin/jobs/run", null, users.Admin, cancellationToken: Ct));
        Assert.True(run.GetProperty("executed").GetInt32() >= 1);
        var fetchedJob = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/admin/jobs/{enqueuedJobId}", users.Admin, cancellationToken: Ct));
        Assert.Equal("succeeded", fetchedJob.GetProperty("status").GetString());
        Assert.False(fetchedJob.TryGetProperty("payload", out _));
        var succeededJobs = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/jobs?status=succeeded", users.Admin, cancellationToken: Ct));
        Assert.True(succeededJobs.GetProperty("total").GetInt32() >= 1);
        Assert.All(succeededJobs.GetProperty("items").EnumerateArray(), static item => Assert.False(item.TryGetProperty("payload", out _)));

        // —— 步骤：OpenAPI 文档与插件端点 ——
        var document = await ApiClient.GetAsync(site, "/api/openapi/v1.json", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, document.StatusCode);
        var openApi = ApiClient.Json(document);
        Assert.Equal("NetPress API", openApi.GetProperty("info").GetProperty("title").GetString());
        var paths = openApi.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/content/{type}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/me/tokens", out _));
        var schemas = openApi.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("Content_post", out _));
        var eventFields = schemas.GetProperty("Content_event").GetProperty("properties").GetProperty("fields").GetProperty("properties");
        Assert.Equal("integer", eventFields.GetProperty("capacity").GetProperty("type").GetString());
        Assert.Equal("date-time", eventFields.GetProperty("starts_at").GetProperty("format").GetString());
        Assert.True(schemas.TryGetProperty("Term_category", out _));
        var docs = await ApiClient.GetAsync(site, "/api/docs/", cancellationToken: Ct);
        if (docs.StatusCode == StatusCodes.Status302Found)
        {
            docs = await ApiClient.GetAsync(site, new Uri(new Uri("http://localhost/api/docs/"), docs.Headers.Location.ToString()).PathAndQuery, cancellationToken: Ct);
        }

        Assert.Equal(StatusCodes.Status200OK, docs.StatusCode);
        Assert.Contains("v1.json", docs.Body, StringComparison.Ordinal);

        // 插件端点：/api/{pluginId}/v1/...，公开的与按能力的
        var pluginId = site.Shell.Plugins.Single(static p => p.Instance is ApiPlugin).Context.Id;
        var ping = await ApiClient.GetAsync(site, $"/api/{pluginId}/v1/ping", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, ping.StatusCode);
        Assert.True(ApiClient.Json(ping).GetProperty("pong").GetBoolean());
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, $"/api/{pluginId}/v1/secret", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, $"/api/{pluginId}/v1/secret", users.Subscriber, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, $"/api/{pluginId}/v1/secret", users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.True(paths.TryGetProperty($"/api/{pluginId}/v1/ping", out _));

        // 没匹配的路径照常进前端控制器
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/nope", cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 评论端点与表单只在评论模块启用时存在()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var post = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "评论文", status = "published" }, users.Editor, cancellationToken: Ct));
        var postId = post.GetProperty("id").GetInt64();

        // JSON：匿名访客要名字邮箱，进待审核；树只有已通过的；审核要 comments:moderate
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", "/api/v1/comments", new { contentId = postId, body = "没名字" }, cancellationToken: Ct)).StatusCode);
        var guest = await ApiClient.SendAsync(site, "POST", "/api/v1/comments", new { contentId = postId, authorName = "访客", authorEmail = "guest@example.com", body = "你好" }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, guest.StatusCode);
        var guestId = ApiClient.Json(guest).GetProperty("id").GetInt64();
        Assert.Equal("pending", ApiClient.Json(guest).GetProperty("status").GetString());
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/comments", cancellationToken: Ct)).EnumerateArray());
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/comments?status=pending", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PATCH", $"/api/v1/comments/{guestId}/status", new { status = "approved" }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal("approved", ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", $"/api/v1/comments/{guestId}/status", new { status = "approved" }, users.Editor, cancellationToken: Ct)).GetProperty("status").GetString());
        var reply = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/comments", new { contentId = postId, parentId = guestId, body = "回复" }, users.Editor, cancellationToken: Ct));
        Assert.Equal("approved", reply.GetProperty("status").GetString());
        var tree = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}/comments", cancellationToken: Ct));
        Assert.Equal("回复", tree[0].GetProperty("replies")[0].GetProperty("body").GetString());
        Assert.Equal(2, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/comments?contentId={postId}", cancellationToken: Ct)).GetProperty("total").GetInt32());

        // 前台：单页有评论表单（带防伪字段），表单端点要防伪，成功后跳回内容页
        var page = await ApiClient.GetAsync(site, "/评论文", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("action=\"/api/v1/comments/form\"", page.Body, StringComparison.Ordinal);
        var token = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var csrfCookie = ApiClient.Cookie(page, "np_csrf");
        var fields = new Dictionary<string, string> { ["contentId"] = postId.ToString(CultureInfo.InvariantCulture), ["authorName"] = "表单访客", ["authorEmail"] = "form@example.com", ["body"] = "表单评论", ["returnUrl"] = "/评论文" };
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.FormAsync(site, "/api/v1/comments/form", fields, cancellationToken: Ct)).StatusCode);
        fields["__RequestVerificationToken"] = token;
        var submitted = await ApiClient.FormAsync(site, "/api/v1/comments/form", fields, ApiClient.Headers(("Cookie", csrfCookie)), Ct);
        Assert.Equal(StatusCodes.Status302Found, submitted.StatusCode);
        // Location 头只能是 ASCII：中文别名要百分号编码（Kestrel 会拒绝带中文的头，内存管线不检查）。
        // 待审只给刚提交者短期读取凭据，普通地址仍不可见，并跳到该评论的实际锚点。
        Assert.StartsWith("/%E8%AF%84%E8%AE%BA%E6%96%87?unapproved=", submitted.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Contains("&moderation-hash=", submitted.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Matches("#comment-[0-9]+$", submitted.Headers.Location.ToString());
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/comments/{guestId}", null, users.Editor, cancellationToken: Ct)).StatusCode);

        // 没启用评论模块：端点 404，页面没有表单
        await using var bare = new SiteFactory();
        await using var noComments = await bare.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var others = await TestUsers.CreateAsync(noComments, Ct);
        var plain = ApiClient.Json(await ApiClient.SendAsync(noComments, "POST", "/api/v1/content/post", new { title = "无评论", status = "published" }, others.Editor, cancellationToken: Ct));
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(noComments, "POST", "/api/v1/comments", new { contentId = plain.GetProperty("id").GetInt64(), body = "x" }, others.Editor, cancellationToken: Ct)).StatusCode);
        Assert.DoesNotContain("/api/v1/comments/form", (await ApiClient.GetAsync(noComments, "/无评论", cancellationToken: Ct)).Body, StringComparison.Ordinal);
    }
}

/// <summary>
/// 主题预览的管理端点，一个站点走完：签发 / 撤销 cookie，带 cookie 的前台请求换主题渲染，预览中管理接口始终看真实站点（主题列表的 assembly / screenshot 字段）；
/// 截图地址来自截图文件（临时主题目录）。
/// </summary>
public sealed class ThemePreviewApiTests
{
    private const string PreviewCookie = "np_theme_preview";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 主题预览的开始与结束管理接口不走预览()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(ApiPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: static services =>
            {
                services.RemoveAll<NetPressIdentityOptions>();
                services.AddSingleton(new NetPressIdentityOptions { AllowInsecureOAuth = true });
            });
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：开始预览 ——
        // 预览要 site:themes：编辑 403；主题不存在 404
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/starter/preview", null, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/nope/preview", null, users.Admin, cancellationToken: Ct)).StatusCode);

        // 开始：200 带主题、未来的过期时间与前台地址；cookie 是 HttpOnly、整站有效
        var started = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/starter/preview", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, started.StatusCode);
        var body = ApiClient.Json(started);
        Assert.Equal("starter", body.GetProperty("theme").GetString());
        Assert.Equal("/", body.GetProperty("url").GetString());
        Assert.True(body.GetProperty("expiresAt").GetDateTimeOffset() > factory.Fixture.Clock.GetUtcNow(), "过期时间应在将来");
        var header = SetCookie(started, PreviewCookie);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
        var cookie = ApiClient.Cookie(started, PreviewCookie);

        // —— 步骤：带 cookie 的前台请求换主题渲染 ——
        // 由 starter 渲染（没有 aurora 的样式表与页头），不带的还是 aurora
        var previewed = await ApiClient.GetAsync(site, "/", users.Admin, ApiClient.Headers(("Cookie", cookie)), Ct);
        Assert.Equal(StatusCodes.Status200OK, previewed.StatusCode);
        Assert.DoesNotContain("id=\"aurora-css\"", previewed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"site-header\"", previewed.Body, StringComparison.Ordinal);
        var normal = await ApiClient.GetAsync(site, "/", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, normal.StatusCode);
        Assert.Contains("id=\"aurora-css\"", normal.Body, StringComparison.Ordinal);

        // cookie 是签给 admin 的：别人拿着也只看到当前主题
        Assert.Contains("id=\"aurora-css\"", (await ApiClient.GetAsync(site, "/", users.Editor, ApiClient.Headers(("Cookie", cookie)), Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：管理接口不走预览 ——
        // /api 不分发给预览 Shell，列表里 active 还是真实站点的主题
        var themes = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes", users.Admin, ApiClient.Headers(("Cookie", cookie)), Ct));
        Assert.Equal(["aurora"], themes.EnumerateArray().Where(static t => t.GetProperty("active").GetBoolean()).Select(static t => t.GetProperty("id").GetString()));

        // assembly 区分纯文件主题与程序集主题：两个内置主题都是纯文件的，字段在但为 null
        var aurora = themes.EnumerateArray().Single(static t => t.GetProperty("id").GetString() == "aurora");
        Assert.True(aurora.TryGetProperty("assembly", out var assembly), "主题列表应有 assembly 字段");
        Assert.Equal(JsonValueKind.Null, assembly.ValueKind);

        // screenshot：内置主题（aurora、starter）都没有 assets/screenshot.*，字段在但为 null
        Assert.True(aurora.TryGetProperty("screenshot", out var screenshot), "主题列表应有 screenshot 字段");
        Assert.Equal(JsonValueKind.Null, screenshot.ValueKind);

        // —— 步骤：结束预览 ——
        // 204，cookie 当场过期
        var stopped = await ApiClient.SendAsync(site, "DELETE", "/api/v1/admin/themes/preview", null, users.Admin, ApiClient.Headers(("Cookie", cookie)), Ct);
        Assert.Equal(StatusCodes.Status204NoContent, stopped.StatusCode);
        var cleared = SetCookie(stopped, PreviewCookie);
        Assert.True(
            cleared.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) || cleared.Contains("max-age=0", StringComparison.OrdinalIgnoreCase),
            $"结束预览应让 cookie 过期：{cleared}");
    }

    [Fact]
    public async Task 主题截图地址来自截图文件()
    {
        var themesDir = Path.Combine(Path.GetTempPath(), "netpress-tests", $"themes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(themesDir, "shiny", "assets"));
        await File.WriteAllTextAsync(Path.Combine(themesDir, "shiny", "theme.json"), """{ "id": "shiny", "name": "Shiny", "version": "1.2.0" }""", Ct);
        await File.WriteAllBytesAsync(Path.Combine(themesDir, "shiny", "assets", "screenshot.png"), [0x89, 0x50, 0x4E, 0x47], Ct);
        Directory.CreateDirectory(Path.Combine(themesDir, "plain"));
        await File.WriteAllTextAsync(Path.Combine(themesDir, "plain", "theme.json"), """{ "id": "plain", "name": "Plain", "version": "1.0.0" }""", Ct);
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], null, "shiny", themesDir, Ct);
            var users = await TestUsers.CreateAsync(site, Ct);
            var themes = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes", users.Admin, cancellationToken: Ct));

            // 有截图：地址按 /_themes/{id}/{version}/{文件名} 拼，与主题资源的静态映射一致
            var shiny = themes.EnumerateArray().Single(static t => t.GetProperty("id").GetString() == "shiny");
            Assert.Equal("/_themes/shiny/1.2.0/screenshot.png", shiny.GetProperty("screenshot").GetString());

            // 没有截图文件：字段为 null，不是占位地址
            var plain = themes.EnumerateArray().Single(static t => t.GetProperty("id").GetString() == "plain");
            Assert.Equal(JsonValueKind.Null, plain.GetProperty("screenshot").ValueKind);
        }
        finally
        {
            Directory.Delete(themesDir, recursive: true);
        }
    }

    private static string SetCookie(TestResponse response, string name)
    {
        foreach (var header in response.Headers.SetCookie)
        {
            if (header is not null && header.StartsWith(name + "=", StringComparison.Ordinal))
            {
                return header;
            }
        }

        throw new InvalidOperationException($"响应没有设 {name} cookie");
    }
}

/// <summary>
/// 插件包的管理 API。包用编译好的示例插件现场打成 nupkg：一个站点上走完校验失败、上传安装 / 启用 / 卸载、被依赖者的停用与删包时删数据；
/// 不可变部署模式与从插件源搜索安装各自另起站点。
/// </summary>
public sealed class PluginInstallApiTests
{
    private const string SampleId = "netpress.samples.hello-hooks";
    private const string PackageId = "NetPress.Samples.HelloHooks";
    private const string AssemblyFile = "NetPress.Samples.HelloHooks.dll";
    private const string InstallPath = "/api/v1/admin/plugins/install";

    /// <summary>依赖关系用例里的被依赖者（示例插件的程序集，换了个清单 ID）。</summary>
    private const string BaseId = "netpress.tests.dep-base";

    /// <summary>依赖关系用例里的依赖者。</summary>
    private const string DependentId = "netpress.tests.dep-user";

    /// <summary>
    /// 依赖者借的程序集：被依赖者用 HelloHooks，依赖者换另一个示例插件。
    /// 同一个入口类当两个插件同时启用会撞上全站唯一的登记（HelloHooks 的 JS 应用页地址 <c>/admin/hello</c>），
    /// 而依赖检查只看清单不看代码，所以换个程序集就行。
    /// </summary>
    private const string DependentProject = "NetPress.Samples.ReadingTime";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>示例插件的输出目录：与本测试程序集同一配置（artifacts/bin/{项目}/{debug|release}）。</summary>
    private static string SampleDirectory => SampleDirectoryOf("NetPress.Samples.HelloHooks");

    /// <summary>某个示例插件项目的输出目录。</summary>
    /// <param name="project">项目名。</param>
    /// <returns>绝对路径。</returns>
    private static string SampleDirectoryOf(string project)
    {
        var testDirectory = Path.GetDirectoryName(typeof(PluginInstallApiTests).Assembly.Location)!;
        var configuration = Path.GetFileName(testDirectory);
        return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", project, configuration));
    }

    [Fact]
    public async Task 安装包校验上传安装启用卸载与依赖()
    {
        var root = TempRoot();
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, root, null);
            var users = await TestUsers.CreateAsync(site, Ct);
            var version = SampleVersion();
            await using (var scope = site.CreateScope())
            {
                _ = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published }, Ct);
            }

            // —— 步骤：安装包的校验失败 ——
            // 哈希不符：422，体里带 hash 发现（签名与哈希的错误 force 也越不过）
            var (wrong, wrongType) = ApiClient.Multipart("file", "hello-hooks.nupkg", BuildPackage(), "application/octet-stream", ("sha256", new string('0', 64)), ("force", "true"));
            var mismatch = await UploadAsync(site, wrong, wrongType, users.Admin);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, mismatch.StatusCode);
            Assert.False(ApiClient.Json(mismatch).GetProperty("succeeded").GetBoolean());
            Assert.Contains("hash", Codes(mismatch));

            // 根目录里没有 plugin.json：422，体里带 layout 发现
            var (bare, bareType) = ApiClient.Multipart("file", "bare.nupkg", BuildPackage(withManifest: false), "application/octet-stream");
            var layout = await UploadAsync(site, bare, bareType, users.Admin);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, layout.StatusCode);
            Assert.Contains("layout", Codes(layout));

            // 两次都没落盘
            Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/installed", users.Admin, cancellationToken: Ct)).EnumerateArray());

            // —— 步骤：上传安装 ——
            var (body, contentType) = ApiClient.Multipart("file", "hello-hooks.nupkg", BuildPackage(), "application/octet-stream");

            // 装包要 site:plugins：编辑 403
            Assert.Equal(StatusCodes.Status403Forbidden, (await UploadAsync(site, body, contentType, users.Editor)).StatusCode);

            // 管理员上传：200 已落盘，来源是 upload；装了不等于启用，没有 descriptor，前台标题也还没加后缀
            var installed = await UploadAsync(site, body, contentType, users.Admin);
            Assert.Equal(StatusCodes.Status200OK, installed.StatusCode);
            var result = ApiClient.Json(installed);
            Assert.True(result.GetProperty("succeeded").GetBoolean());
            Assert.Equal(SampleId, result.GetProperty("id").GetString());
            Assert.Equal(version, result.GetProperty("version").GetString());
            Assert.False(result.GetProperty("replaced").GetBoolean());
            Assert.False(result.TryGetProperty("descriptor", out _), "没要求启用就不该带站点描述");
            var list = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/installed", users.Admin, cancellationToken: Ct));
            var entry = Assert.Single(list.EnumerateArray(), static p => p.GetProperty("id").GetString() == SampleId);
            Assert.Equal("upload", entry.GetProperty("source").GetString());
            Assert.Equal(version, entry.GetProperty("version").GetString());
            Assert.Equal(64, entry.GetProperty("sha256").GetString()!.Length);
            Assert.DoesNotContain("✦", (await ApiClient.GetAsync(site, "/hello-world", cancellationToken: Ct)).Body, StringComparison.Ordinal);

            // 没启用的包随时能删
            Assert.Equal(StatusCodes.Status204NoContent, (await DeletePackageAsync(site, version, users.Admin)).StatusCode);
            Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/installed", users.Admin, cancellationToken: Ct)).EnumerateArray());

            // —— 步骤：启用与卸载 ——
            // enable=true：装完写进站点描述并重建 Shell，钩子当场生效（文章标题加「✦」）
            var (enableBody, enableType) = ApiClient.Multipart("file", "hello-hooks.nupkg", BuildPackage(), "application/octet-stream", ("enable", "true"));
            var enabled = await UploadAsync(site, enableBody, enableType, users.Admin);
            Assert.Equal(StatusCodes.Status200OK, enabled.StatusCode);
            var descriptor = ApiClient.Json(enabled).GetProperty("descriptor");
            Assert.Contains(SampleId, descriptor.GetProperty("plugins").EnumerateArray().Select(static p => p.GetString()));
            Assert.Contains("Hello World ✦", (await ApiClient.GetAsync(site, "/hello-world", cancellationToken: Ct)).Body, StringComparison.Ordinal);
            Assert.Contains(
                ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins", users.Admin, cancellationToken: Ct)).GetProperty("plugins").EnumerateArray(),
                static p => p.GetProperty("id").GetString() == SampleId && p.GetProperty("origin").GetString() == "installed" && p.GetProperty("enabled").GetBoolean());

            // 启用着的不能删：409；停用后 204，插件列表里不再有安装来源的插件
            var conflict = await DeletePackageAsync(site, version, users.Admin);
            Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
            Assert.Contains("已启用", ApiClient.Json(conflict).GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{SampleId}/disable", null, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status204NoContent, (await DeletePackageAsync(site, version, users.Admin)).StatusCode);
            Assert.DoesNotContain("✦", (await ApiClient.GetAsync(site, "/hello-world", cancellationToken: Ct)).Body, StringComparison.Ordinal);
            Assert.DoesNotContain(
                ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins", users.Admin, cancellationToken: Ct)).GetProperty("plugins").EnumerateArray(),
                static p => p.GetProperty("origin").GetString() == "installed");

            // 删不存在的包：404
            Assert.Equal(StatusCodes.Status404NotFound, (await DeletePackageAsync(site, version, users.Admin)).StatusCode);

            // —— 步骤：停用被依赖的插件与删包时删数据 ——
            // 两个包：被依赖者先装，依赖者的清单里写 dependencies（审计要求被依赖者已安装）
            Assert.Equal(StatusCodes.Status200OK, (await UploadVariantAsync(site, users.Admin, BaseId, null)).StatusCode);
            Assert.Equal(StatusCodes.Status200OK, (await UploadVariantAsync(site, users.Admin, DependentId, BaseId)).StatusCode);

            // 插件列表提前给出依赖者：后台据此先提示再停用
            var listed = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins", users.Admin, cancellationToken: Ct)).GetProperty("plugins");
            var baseEntry = Assert.Single(listed.EnumerateArray(), static p => p.GetProperty("id").GetString() == BaseId);
            Assert.Equal([DependentId], Ids(baseEntry.GetProperty("dependents")));
            Assert.Empty(Assert.Single(listed.EnumerateArray(), static p => p.GetProperty("id").GetString() == DependentId).GetProperty("dependents").EnumerateArray());

            // 直接停用被依赖者：409，detail 与 extensions.dependents 都列出依赖者，描述不动
            var dependentConflict = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{BaseId}/disable", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status409Conflict, dependentConflict.StatusCode);
            var problem = ApiClient.Json(dependentConflict);
            Assert.Contains(DependentId, problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal([DependentId], Ids(problem.GetProperty("dependents")));
            Assert.Contains(
                ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins", users.Admin, cancellationToken: Ct)).GetProperty("plugins").EnumerateArray(),
                static p => p.GetProperty("id").GetString() == BaseId && p.GetProperty("enabled").GetBoolean());

            // withDependents=true：两个一起从描述里去掉
            var disabled = await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{BaseId}/disable?withDependents=true", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, disabled.StatusCode);
            var remaining = Ids(ApiClient.Json(disabled).GetProperty("plugins"));
            Assert.DoesNotContain(BaseId, remaining);
            Assert.DoesNotContain(DependentId, remaining);

            // deleteData=true：包删掉，插件名下的文档也删掉（插件自己的表由卸载回调负责）
            await using (var scope = site.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                db.Documents.Add(new DocumentRecord { PluginId = BaseId, Collection = "notes", Key = "k", Json = """{"a":1}""" });
                db.Documents.Add(new DocumentRecord { PluginId = DependentId, Collection = "notes", Key = "k", Json = """{"a":2}""" });
                _ = await db.SaveChangesAsync(Ct);
            }

            var removed = await ApiClient.SendAsync(site, "DELETE", $"/api/v1/admin/plugins/{BaseId}/package?version={version}&deleteData=true", null, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status204NoContent, removed.StatusCode);
            await using (var scope = site.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                Assert.Equal([DependentId], await db.Documents.Select(d => d.PluginId).ToArrayAsync(Ct));
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 不可变部署模式不能装包()
    {
        var root = TempRoot();
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, root, static o => o.AllowRuntimeInstall = false);
            var users = await TestUsers.CreateAsync(site, Ct);
            var (body, contentType) = ApiClient.Multipart("file", "hello-hooks.nupkg", BuildPackage(), "application/octet-stream");

            var denied = await UploadAsync(site, body, contentType, users.Admin);
            Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
            Assert.Equal("不可变部署模式", ApiClient.Json(denied).GetProperty("title").GetString());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 搜索与来源安装()
    {
        var root = TempRoot();
        var feed = Path.Combine(root, "feed");
        try
        {
            var version = SampleVersion();
            Directory.CreateDirectory(feed);
            await File.WriteAllBytesAsync(Path.Combine(feed, $"{PackageId}.{version}.nupkg"), BuildPackage(withNuspec: true), Ct);
            await using var factory = new SiteFactory();
            await using var site = await CreateSiteAsync(factory, root, o => o.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));
            var users = await TestUsers.CreateAsync(site, Ct);

            // 搜索：本地目录源也是插件源
            var found = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/search?q=hello", users.Admin, cancellationToken: Ct));
            Assert.Contains(found.EnumerateArray(), static p => p.GetProperty("id").GetString() == PackageId && p.GetProperty("source").GetString() == "local");

            // 按 ID 安装：版本省略取最新；已安装列表里的来源是源的名字
            var installed = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/install-from-source", new { id = PackageId }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, installed.StatusCode);
            Assert.Equal(SampleId, ApiClient.Json(installed).GetProperty("id").GetString());
            Assert.Equal(version, ApiClient.Json(installed).GetProperty("version").GetString());
            var entry = Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/installed", users.Admin, cancellationToken: Ct)).EnumerateArray());
            Assert.Equal("local", entry.GetProperty("source").GetString());

            // 源里没有这个包：404
            var missing = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/install-from-source", new { id = "Acme.Nope" }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
            Assert.Contains("Acme.Nope", ApiClient.Json(missing).GetProperty("detail").GetString(), StringComparison.Ordinal);

            // 从地址安装：本机地址缺省不下载（422，发现 private-address）；地址不合法 400（code url）
            var fromUrl = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/install-from-url", new { url = "http://127.0.0.1:9/hello-hooks.nupkg" }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, fromUrl.StatusCode);
            Assert.Contains(ApiClient.Json(fromUrl).GetProperty("findings").EnumerateArray(), static f => f.GetProperty("code").GetString() == "private-address");
            var badUrl = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/plugins/install-from-url", new { url = "ftp://example.com/hello-hooks.nupkg" }, users.Admin, cancellationToken: Ct);
            Assert.Equal((StatusCodes.Status400BadRequest, "url"), (badUrl.StatusCode, ApiClient.Json(badUrl).GetProperty("code").GetString()));
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static async Task<TestSite> CreateSiteAsync(SiteFactory factory, string root, Action<PluginOptions>? plugins)
    {
        var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(ApiPlugin)],
            configure: kernel => kernel.ConfigurePlugins(o =>
            {
                o.InstallDirectory = Path.Combine(root, "plugins");
                o.ShadowCopyDirectory = Path.Combine(root, "shadow");
                plugins?.Invoke(o);
            }),
            cancellationToken: Ct);

        // 夹具 BootAsync 只构建不落盘，启动描述得自己存一次，后面启停插件的乐观并发才对得上
        await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
        return site;
    }

    private static Task<TestResponse> UploadAsync(TestSite site, byte[] body, string contentType, ClaimsPrincipal user) =>
        site.SendAsync(new TestRequest(InstallPath) { Method = "POST", RawBody = body, ContentType = contentType, User = user }, Ct);

    /// <summary>删某个版本的包（不带 version 删全部版本的路径在命令行测试里）。</summary>
    private static Task<TestResponse> DeletePackageAsync(TestSite site, string version, ClaimsPrincipal user) =>
        ApiClient.SendAsync(site, "DELETE", $"/api/v1/admin/plugins/{SampleId}/package?version={version}", null, user, cancellationToken: Ct);

    /// <summary>上传并启用一个换了清单 ID 的示例插件包。</summary>
    /// <param name="site">站点。</param>
    /// <param name="user">调用者。</param>
    /// <param name="pluginId">清单里的插件 ID。</param>
    /// <param name="dependsOn">必需依赖的插件 ID；<see langword="null"/> 为不依赖别人。</param>
    /// <returns>响应。</returns>
    private static Task<TestResponse> UploadVariantAsync(TestSite site, ClaimsPrincipal user, string pluginId, string? dependsOn)
    {
        var (body, contentType) = ApiClient.Multipart("file", pluginId + ".nupkg", BuildVariantPackage(pluginId, dependsOn), "application/octet-stream", ("enable", "true"));
        return UploadAsync(site, body, contentType, user);
    }

    /// <summary>示例插件的程序集 + 改过 ID 与 dependencies 的清单：依赖检查只看清单，不看代码。</summary>
    private static byte[] BuildVariantPackage(string pluginId, string? dependsOn)
    {
        var directory = SampleDirectoryOf(dependsOn is null ? PackageId : DependentProject);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "plugin.json")))!.AsObject();
        manifest["id"] = pluginId;
        manifest["name"] = pluginId;
        if (dependsOn is not null)
        {
            manifest["dependencies"] = new JsonObject { [dependsOn] = ">=0.1.0" };
        }

        var assemblyFile = manifest["assembly"]!.GetValue<string>();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "plugin.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
            Add(zip, $"lib/net10.0/{assemblyFile}", File.ReadAllBytes(Path.Combine(directory, assemblyFile)));
        }

        return buffer.ToArray();
    }

    private static string?[] Ids(JsonElement array) => [.. array.EnumerateArray().Select(static p => p.GetString())];

    private static IReadOnlyList<string> Codes(TestResponse response) =>
        [.. ApiClient.Json(response).GetProperty("findings").EnumerateArray().Select(static f => f.GetProperty("code").GetString()!)];

    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "netpress-tests", $"install-{Guid.NewGuid():N}");

    /// <summary>示例插件清单里的版本（构建时会被改写，不能写死）。</summary>
    private static string SampleVersion()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(SampleDirectory, "plugin.json")));
        return document.RootElement.GetProperty("version").GetString()!;
    }

    /// <summary>把编译好的示例插件打成 nupkg：根上 plugin.json（与可选的 nuspec，本地目录源要），主程序集在 <c>lib/net10.0/</c>。</summary>
    private static byte[] BuildPackage(bool withManifest = true, bool withNuspec = false)
    {
        var manifestPath = Path.Combine(SampleDirectory, "plugin.json");
        Assert.True(File.Exists(manifestPath), $"示例插件尚未编译：{SampleDirectory}");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (withManifest)
            {
                Add(zip, "plugin.json", File.ReadAllBytes(manifestPath));
            }

            Add(zip, $"lib/net10.0/{AssemblyFile}", File.ReadAllBytes(Path.Combine(SampleDirectory, AssemblyFile)));
            if (withNuspec)
            {
                Add(zip, $"{PackageId}.nuspec", Encoding.UTF8.GetBytes($"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
                      <metadata>
                        <id>{PackageId}</id>
                        <version>{SampleVersion()}</version>
                        <description>HelloHooks 示例插件：给文章标题加后缀。</description>
                        <authors>NetPress</authors>
                      </metadata>
                    </package>
                    """));
            }
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string entryName, byte[] content)
    {
        using var target = zip.CreateEntry(entryName).Open();
        target.Write(content);
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Windows 上被加载的程序集文件处于锁定状态，留给系统临时目录清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }
}

/// <summary>插件详情端点（35 P21）：清单全文、依赖是否满足、依赖它的插件、已安装版本表。用两个内置模块（评论依赖文章）不用额外打包。</summary>
public sealed class PluginDetailApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件详情给出清单依赖与依赖它的插件()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 订阅者没有 site:plugins：403
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/plugins/netpress.posts", users.Subscriber, cancellationToken: Ct)).StatusCode);

        // 文章：没有依赖；评论依赖它，所以 dependents 里有评论；内置模块不是从包安装的，installed 为空
        var posts = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/netpress.posts", users.Admin, cancellationToken: Ct));
        Assert.Equal("文章与页面", posts.GetProperty("name").GetString());
        Assert.Equal("builtin", posts.GetProperty("origin").GetString());
        Assert.True(posts.GetProperty("enabled").GetBoolean());
        Assert.Contains("netpress.comments", posts.GetProperty("dependents").EnumerateArray().Select(static p => p.GetString()));
        Assert.Empty(posts.GetProperty("dependencies").EnumerateArray());
        Assert.Empty(posts.GetProperty("installed").EnumerateArray());

        // 评论：依赖文章，已启用且版本满足约束 → satisfied；没有声明权限
        var comments = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/plugins/netpress.comments", users.Admin, cancellationToken: Ct));
        var dependency = Assert.Single(comments.GetProperty("dependencies").EnumerateArray());
        Assert.Equal("netpress.posts", dependency.GetProperty("id").GetString());
        Assert.True(dependency.GetProperty("satisfied").GetBoolean());
        Assert.True(dependency.GetProperty("enabled").GetBoolean());
        Assert.Empty(comments.GetProperty("permissions").EnumerateArray());

        // 不存在：404
        var missing = await ApiClient.GetAsync(site, "/api/v1/admin/plugins/nope.nope", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        Assert.Equal("不存在", ApiClient.Json(missing).GetProperty("title").GetString());
    }
}
