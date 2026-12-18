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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Api;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Identity;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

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

        // 注册真实 OAuth 公共客户端并完成一次授权码 + PKCE 兑换，再预签一个尚未兑换的授权码
        const string redirectUri = "http://127.0.0.1:8123/callback";
        string clientId;
        await using (var oauthSetupScope = site.CreateScope())
        {
            var oauthApps = oauthSetupScope.ServiceProvider.GetRequiredService<IOAuthApplicationService>();
            var created = await oauthApps.CreateAsync(new OAuthApplicationDraft
            {
                Name = "风控测试客户端",
                RedirectUris = [redirectUri],
                Scopes = ["content:post:create"],
            }, cancellationToken);
            clientId = created.ClientId;
        }

        async Task<(string Code, string Verifier)> IssueAuthCodeAsync()
        {
            var verifier = "verifier-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
            var authorizeQuery = $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope={Uri.EscapeDataString("content:post:create")}&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";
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
                ["scope"] = "content:post:create",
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

        var (firstCode, firstVerifier) = await IssueAuthCodeAsync();
        var tokenResponse = await ExchangeCodeAsync(firstCode, firstVerifier);
        Assert.Equal(StatusCodes.Status200OK, tokenResponse.StatusCode);
        var oauthAccessToken = ApiClient.Json(tokenResponse).GetProperty("access_token").GetString()!;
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

        // 3. OAuth：访问令牌 401，未兑换授权码兑换返回 invalid_grant，新授权请求无法获批
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
        var lockedExchange = await ExchangeCodeAsync(pendingCode, pendingVerifier);
        Assert.Equal(StatusCodes.Status400BadRequest, lockedExchange.StatusCode);
        Assert.Equal("invalid_grant", ApiClient.Json(lockedExchange).GetProperty("error").GetString());

        var newChallenge = WebEncoders.Base64UrlEncode(SHA256.HashData("verifier-locked"u8));
        var lockedAuthorize = await ApiClient.GetAsync(site, $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope={Uri.EscapeDataString("content:post:create")}&code_challenge={Uri.EscapeDataString(newChallenge)}&code_challenge_method=S256", headers: cookieHeaders, cancellationToken: cancellationToken);
        Assert.Equal(StatusCodes.Status302Found, lockedAuthorize.StatusCode);
        Assert.Contains("/account/login", lockedAuthorize.Headers.Location.ToString(), StringComparison.Ordinal);

        // 4. 推进 FakeTimeProvider 超过 30 秒锁定窗口：未触发注销的票据/PAT/OAuth 令牌均在各自有效期内自动恢复
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: heldCookieHeaders, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);

        // 5. 显式 UnlockAsync 立即恢复（无需等待超时）
        await using (var unlockScope = site.CreateScope())
        {
            var directory = unlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.True(await directory.LockAsync(authorId, clock.GetUtcNow().AddMinutes(10), cancellationToken));
        }
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
        await using (var unlockScope = site.CreateScope())
        {
            var directory = unlockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.True(await directory.UnlockAsync(authorId, cancellationToken));
        }
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: patBearer, cancellationToken: cancellationToken)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: oauthBearer, cancellationToken: cancellationToken)).StatusCode);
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
