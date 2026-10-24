using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary><c>/api/v1/roles</c> 与 <c>/api/v1/capabilities</c>（35 P14）：列表与用户数、能力分组、新建 / 复制 / 改 / 删、管理员锁死保护、按能力的 403。</summary>
public sealed class RoleApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 角色列表给出能力与用户数()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/roles", cancellationToken: Ct)).StatusCode);
        var response = await ApiClient.GetAsync(site, "/api/v1/roles", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var roles = ApiClient.Json(response);

        // 五个核心角色，管理员在前，都标 isCore；每个角色各建了一位用户
        Assert.Equal(5, roles.GetArrayLength());
        Assert.Equal(CoreRoles.Administrator, roles[0].GetProperty("name").GetString());
        Assert.Equal("管理员", roles[0].GetProperty("label").GetString());
        foreach (var role in roles.EnumerateArray())
        {
            Assert.True(role.GetProperty("isCore").GetBoolean());
            Assert.Equal(1, role.GetProperty("userCount").GetInt32());
        }

        var admin = Role(roles, CoreRoles.Administrator);
        Assert.Contains("site:settings", Strings(admin.GetProperty("capabilities")));
        Assert.Contains("content:post:edit_others", Strings(admin.GetProperty("capabilities")));
        var author = Strings(Role(roles, CoreRoles.Author).GetProperty("capabilities"));
        Assert.Contains("content:post:publish", author);
        Assert.DoesNotContain("content:post:edit_others", author);
        // 插件在启用时给编辑授予的能力也在列表里
        Assert.Contains(EventsCapabilityPlugin.ExportCapability, Strings(Role(roles, CoreRoles.Editor).GetProperty("capabilities")));

        // OpenAPI 文档里有这几个端点
        var paths = ApiClient.Json(await ApiClient.GetAsync(site, "/api/openapi/v1.json", cancellationToken: Ct)).GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/roles", out _));
        Assert.True(paths.TryGetProperty("/api/v1/roles/{name}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/capabilities", out _));
    }

    [Fact]
    public async Task 能力端点按内容类型分类法与插件分组()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var response = await ApiClient.GetAsync(site, "/api/v1/capabilities", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var groups = ApiClient.Json(response);

        // 内容类型一组一节，节名取类型的显示名、前缀取能力组；共用文章能力组的「产品」不另出一节
        var post = Group(groups, "content:post");
        Assert.Equal("文章", post.GetProperty("label").GetString());
        Assert.Equal("content:post:*", post.GetProperty("prefix").GetString());
        Assert.Equal(8, post.GetProperty("capabilities").GetArrayLength());
        Assert.Contains("content:post:read_private", Strings(post.GetProperty("capabilities"), "name"));
        Assert.DoesNotContain("content:product", Ids(groups));
        Assert.Contains("content:event", Ids(groups));

        // 每项带说明与默认授予
        var create = Find(post.GetProperty("capabilities"), "content:post:create");
        Assert.Equal("新建文章", create.GetProperty("description").GetString());
        Assert.Contains(CoreRoles.Author, Strings(create.GetProperty("defaultRoles")));

        // 分类法、媒体与评论、用户、站点
        Assert.Contains("terms:category:manage", Strings(Group(groups, "taxonomy").GetProperty("capabilities"), "name"));
        var safety = Strings(Group(groups, "content-safety").GetProperty("capabilities"), "name");
        Assert.Equal(["media:upload", "comments:moderate", "html:unfiltered"], safety);
        Assert.Equal(5, Group(groups, "users").GetProperty("capabilities").GetArrayLength());
        Assert.Equal("site:*", Group(groups, "site").GetProperty("prefix").GetString());
        Assert.Equal(4, Group(groups, "site").GetProperty("capabilities").GetArrayLength());

        // 插件登记的能力按插件分组并标来源
        var plugin = groups.EnumerateArray().Single(static g => Strings(g.GetProperty("capabilities"), "name").Contains(EventsCapabilityPlugin.ExportCapability, StringComparer.Ordinal));
        Assert.StartsWith("plugin:", plugin.GetProperty("id").GetString(), StringComparison.Ordinal);
        Assert.NotEqual("netpress", plugin.GetProperty("pluginId").GetString());
        Assert.Equal(plugin.GetProperty("pluginId").GetString(), plugin.GetProperty("label").GetString());

        // 每个能力只出现一次
        var names = groups.EnumerateArray().SelectMany(static g => Strings(g.GetProperty("capabilities"), "name")).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task 新建角色可以复制别的角色的能力()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "lead", label = "主编", copyFrom = CoreRoles.Editor }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        Assert.Equal("/api/v1/roles/lead", created.Headers.Location.ToString());
        var lead = ApiClient.Json(created);
        Assert.False(lead.GetProperty("isCore").GetBoolean());
        Assert.Equal(0, lead.GetProperty("userCount").GetInt32());
        Assert.Contains("content:post:edit_others", Strings(lead.GetProperty("capabilities")));

        // 显式给能力；只收注册表里有的
        var custom = await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "guest-writer", label = "特约", capabilities = new[] { "content:post:create", "acme:ghost" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, custom.StatusCode);
        Assert.Equal(["content:post:create"], Strings(ApiClient.Json(custom).GetProperty("capabilities")));

        // 名字不合法、重复、没有显示名、复制不存在的角色都是 422
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "Lead", label = "主编" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "lead", label = "另一个主编" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "nolabel", label = " " }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "copycat", label = "抄", copyFrom = "nope" }, users.Admin, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 改能力按差集授予收回且不动没注册的能力()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsCapabilityPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 停用插件留下的能力：直接写进角色，注册表里没有
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleDirectory>().GrantAsync(CoreRoles.Author, ["acme:ghost"], Ct);
        }

        var updated = await ApiClient.SendAsync(
            site,
            "PUT",
            $"/api/v1/roles/{CoreRoles.Author}",
            new { capabilities = new[] { "content:post:create", "content:post:edit", "media:upload", EventsCapabilityPlugin.ExportCapability } },
            users.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        var capabilities = Strings(ApiClient.Json(updated).GetProperty("capabilities"));
        Assert.Contains("content:post:create", capabilities);
        Assert.Contains(EventsCapabilityPlugin.ExportCapability, capabilities);
        Assert.DoesNotContain("content:post:publish", capabilities);
        Assert.Contains("acme:ghost", capabilities);   // 没注册的保持不动
        Assert.Equal(1, ApiClient.Json(updated).GetProperty("userCount").GetInt32());

        // 作者现在不能发布了（能力判定立刻生效）
        var post = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "试发布", status = "published" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, post.StatusCode);

        // 不存在的角色 404
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "PUT", "/api/v1/roles/nope", new { capabilities = Array.Empty<string>() }, users.Admin, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 管理员的站点与改角色能力去不掉()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var response = await ApiClient.SendAsync(site, "PUT", $"/api/v1/roles/{CoreRoles.Administrator}", new { capabilities = new[] { "content:post:create" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, response.StatusCode);
        Assert.Contains("site:settings", ApiClient.Json(response).GetProperty("detail").GetString(), StringComparison.Ordinal);

        // 一项没少就能保存
        var all = Strings(Role(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/roles", users.Admin, cancellationToken: Ct)), CoreRoles.Administrator).GetProperty("capabilities"));
        var kept = await ApiClient.SendAsync(site, "PUT", $"/api/v1/roles/{CoreRoles.Administrator}", new { capabilities = all }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, kept.StatusCode);
        Assert.Contains("users:promote", Strings(ApiClient.Json(kept).GetProperty("capabilities")));
    }

    [Fact]
    public async Task 删除角色时必须把里面的用户转到别的角色()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;

        Assert.Equal(StatusCodes.Status201Created, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "lead", label = "主编", copyFrom = CoreRoles.Editor }, users.Admin, cancellationToken: Ct)).StatusCode);
        await using (var scope = site.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            Assert.False((await directory.SetRolesAsync(authorId, ["lead"], Ct)).Vetoed);
        }

        // 核心角色 403；空角色直接删；有用户时要 reassignTo
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/roles/{CoreRoles.Editor}", user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/roles/nope", user: users.Admin, cancellationToken: Ct)).StatusCode);
        var missing = await ApiClient.SendAsync(site, "DELETE", "/api/v1/roles/lead", user: users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, missing.StatusCode);
        Assert.Contains("reassignTo", ApiClient.Json(missing).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/roles/lead?reassignTo=nope", user: users.Admin, cancellationToken: Ct)).StatusCode);

        var deleted = await ApiClient.SendAsync(site, "DELETE", $"/api/v1/roles/lead?reassignTo={CoreRoles.Subscriber}", user: users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status204NoContent, deleted.StatusCode);
        await using (var scope = site.CreateScope())
        {
            var user = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAsync(authorId, Ct);
            Assert.NotNull(user);
            Assert.Equal([CoreRoles.Subscriber], user.Roles);
        }

        var roles = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/roles", users.Admin, cancellationToken: Ct));
        Assert.DoesNotContain("lead", roles.EnumerateArray().Select(static r => r.GetProperty("name").GetString()!));
    }

    [Fact]
    public async Task 没有改角色能力的人读不到也改不了()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        foreach (var path in new[] { "/api/v1/roles", "/api/v1/capabilities" })
        {
            var response = await ApiClient.GetAsync(site, path, users.Editor, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
            Assert.Contains("users:promote", ApiClient.Json(response).GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/roles", new { name = "lead", label = "主编" }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/roles/{CoreRoles.Author}", new { capabilities = Array.Empty<string>() }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/roles/{CoreRoles.Author}", user: users.Editor, cancellationToken: Ct)).StatusCode);
    }

    private static JsonElement Role(JsonElement roles, string name) =>
        roles.EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    private static JsonElement Group(JsonElement groups, string id) =>
        groups.EnumerateArray().Single(g => g.GetProperty("id").GetString() == id);

    private static JsonElement Find(JsonElement items, string name) =>
        items.EnumerateArray().Single(i => i.GetProperty("name").GetString() == name);

    private static List<string> Ids(JsonElement groups) =>
        [.. groups.EnumerateArray().Select(static g => g.GetProperty("id").GetString()!)];

    private static List<string> Strings(JsonElement array) =>
        [.. array.EnumerateArray().Select(static e => e.GetString()!)];

    private static List<string> Strings(JsonElement array, string property) =>
        [.. array.EnumerateArray().Select(e => e.GetProperty(property).GetString()!)];
}
