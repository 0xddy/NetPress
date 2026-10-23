using System.Text.Json;
using Microsoft.AspNetCore.Http;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary><c>/api/v1/types</c>、<c>/api/v1/taxonomies</c> 与 <c>/api/v1/me</c> 的能力列表：后台靠它们生成侧栏、表单与按钮。</summary>
public sealed class TypeApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 类型注册表端点给出类型字段分类法状态与字段类型()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 匿名 401；任何登录用户（订阅者）都能读
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/types", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/types/post", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/taxonomies", cancellationToken: Ct)).StatusCode);

        var response = await ApiClient.GetAsync(site, "/api/v1/types", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var body = ApiClient.Json(response);

        // 文章：特性位展开、挂接的分类法、能力组
        var post = Find(body.GetProperty("types"), "post");
        Assert.Equal("文章", post.GetProperty("label").GetString());
        Assert.Equal("写文章", post.GetProperty("newLabel").GetString());
        Assert.Equal("/{slug}", post.GetProperty("permalink").GetString());
        Assert.True(post.GetProperty("isPublic").GetBoolean());
        Assert.True(post.GetProperty("showOnFrontPage").GetBoolean());
        Assert.Equal("post", post.GetProperty("capabilityType").GetString());
        var supports = Strings(post.GetProperty("supports"));
        Assert.Contains("title", supports);
        Assert.Contains("revisions", supports);
        Assert.Contains("comments", supports);
        Assert.DoesNotContain("hierarchy", supports);
        Assert.Contains("content:post:edit_others", Strings(post.GetProperty("capabilities")));
        var category = Find(post.GetProperty("taxonomies"), "category");
        Assert.True(category.GetProperty("hierarchical").GetBoolean());
        Assert.Equal("category", category.GetProperty("archive").GetString());
        Assert.Contains("terms:category:manage", Strings(category.GetProperty("capabilities")));
        Assert.False(Find(post.GetProperty("taxonomies"), "tag").GetProperty("hierarchical").GetBoolean());

        // 活动：字段定义（可索引、类型相关的设置）
        var startsAt = Find(Find(body.GetProperty("types"), "event").GetProperty("fields"), "starts_at");
        Assert.Equal("datetime", startsAt.GetProperty("type").GetString());
        Assert.True(startsAt.GetProperty("indexed").GetBoolean());
        Assert.False(startsAt.GetProperty("required").GetBoolean());
        var tags = Find(Find(body.GetProperty("types"), "event").GetProperty("fields"), "tags");
        Assert.Equal("select", tags.GetProperty("type").GetString());
        Assert.True(tags.GetProperty("settings").GetProperty("multiple").GetBoolean());

        // 状态与字段类型只给一份
        var statuses = Strings(body.GetProperty("statuses"), "name");
        Assert.Equal(ContentStatus.All.Count, statuses.Count);
        foreach (var status in ContentStatus.All)
        {
            Assert.Contains(status, statuses);
        }

        Assert.True(Find(body.GetProperty("statuses"), "published").GetProperty("isPublic").GetBoolean());
        Assert.False(Find(body.GetProperty("statuses"), "draft").GetProperty("isPublic").GetBoolean());
        var fieldTypes = body.GetProperty("fieldTypes");
        Assert.True(Find(fieldTypes, "text").GetProperty("indexable").GetBoolean());
        Assert.True(Find(fieldTypes, "relation").GetProperty("indexable").GetBoolean());
        Assert.False(Find(fieldTypes, "color").GetProperty("indexable").GetBoolean());

        // 单个类型；没注册的 404 Problem Details
        var single = await ApiClient.GetAsync(site, "/api/v1/types/event", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, single.StatusCode);
        var definition = ApiClient.Json(single);
        Assert.Equal("event", definition.GetProperty("name").GetString());
        Assert.Equal("活动", definition.GetProperty("label").GetString());
        Assert.Equal(3, definition.GetProperty("fields").GetArrayLength());
        var missing = await ApiClient.GetAsync(site, "/api/v1/types/nope", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        Assert.Equal("不存在", ApiClient.Json(missing).GetProperty("title").GetString());

        // 分类法注册表：挂接的内容类型取两边声明的并集
        var taxonomies = await ApiClient.GetAsync(site, "/api/v1/taxonomies", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, taxonomies.StatusCode);
        var tax = ApiClient.Json(taxonomies);
        Assert.Contains("post", Strings(Find(tax, "category").GetProperty("contentTypes")));
        Assert.Contains("terms:tag:assign", Strings(Find(tax, "tag").GetProperty("capabilities")));

        // OpenAPI 文档里有这三个端点
        var openApi = ApiClient.Json(await ApiClient.GetAsync(site, "/api/openapi/v1.json", cancellationToken: Ct)).GetProperty("paths");
        Assert.True(openApi.TryGetProperty("/api/v1/types", out _));
        Assert.True(openApi.TryGetProperty("/api/v1/types/{type}", out _));
        Assert.True(openApi.TryGetProperty("/api/v1/taxonomies", out _));
    }

    [Fact]
    public async Task 当前用户响应带能力列表()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var admin = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", users.Admin, cancellationToken: Ct));
        Assert.Equal("admin", admin.GetProperty("userName").GetString());
        var adminCapabilities = Strings(admin.GetProperty("capabilities"));
        Assert.Contains("site:settings", adminCapabilities);
        Assert.Contains("content:post:edit_others", adminCapabilities);

        var author = Strings(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/me", users.Author, cancellationToken: Ct)).GetProperty("capabilities"));
        Assert.Contains("content:post:edit", author);
        Assert.DoesNotContain("content:post:edit_others", author);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 按状态计数端点含非公开状态并按能力限定范围()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 作者两篇（一篇已发布、一篇草稿），编辑一篇待审
        foreach (var (title, status, user) in new[] { ("作者的已发布", "published", users.Author), ("作者的草稿", "draft", users.Author), ("编辑的待审", "pending", users.Editor) })
        {
            var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title, status }, user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        }

        // 管理员：三个状态各一条，total 不含回收站
        var all = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post/counts", users.Admin, cancellationToken: Ct));
        var counts = all.GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("published").GetInt32());
        Assert.Equal(1, counts.GetProperty("draft").GetInt32());
        Assert.Equal(1, counts.GetProperty("pending").GetInt32());
        Assert.Equal(3, all.GetProperty("total").GetInt32());

        // 作者只能编辑自己的：只数自己的两条，看不到编辑的待审
        var own = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post/counts", users.Author, cancellationToken: Ct));
        Assert.Equal(2, own.GetProperty("total").GetInt32());
        Assert.False(own.GetProperty("counts").TryGetProperty("pending", out _));

        // 计数总是含非公开状态：匿名 401，没有编辑能力的订阅者 403
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/content/post/counts", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/content/post/counts", users.Subscriber, cancellationToken: Ct)).StatusCode);
    }

    private static JsonElement Find(JsonElement array, string name)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.GetProperty("name").GetString() == name)
            {
                return item;
            }
        }

        throw new InvalidOperationException($"没有名为 {name} 的项：{array}");
    }

    private static List<string> Strings(JsonElement array) =>
        [.. array.EnumerateArray().Select(static e => e.GetString()!)];

    private static List<string> Strings(JsonElement array, string property) =>
        [.. array.EnumerateArray().Select(e => e.GetProperty(property).GetString()!)];
}
