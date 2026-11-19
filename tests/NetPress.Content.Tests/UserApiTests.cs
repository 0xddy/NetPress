using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data.Entities;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>在一个站点上走完用户解锁、管理员重置密码、删除与内容作者改派，并验证权限边界。</summary>
public sealed class UserApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 解锁清掉锁定与失败计数且管理员能重置密码和删除改派作者()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;
        var adminId = users.Admin.GetUserId()!.Value;

        // —— 步骤：解锁清掉锁定与失败计数 ——
        await LockAsync(site, authorId);
        Assert.True((await site.Users.GetAsync(authorId, Ct))!.IsLockedOut);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct)).StatusCode);

        // 要 users:edit（核心角色里只有管理员有）：本人与编辑都不行
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/unlock", null, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/unlock", null, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/unlock", null, cancellationToken: Ct)).StatusCode);

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/unlock", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.False((await site.Users.GetAsync(authorId, Ct))!.IsLockedOut);
        Assert.Equal(0, await FailedCountAsync(site, authorId));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct)).StatusCode);

        // 没锁定的再解一次也算成功；用户不存在是 404
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/unlock", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/users/987654/unlock", null, users.Admin, cancellationToken: Ct)).StatusCode);

        // 两个端点都进了 OpenAPI 文档
        var paths = ApiClient.Json(await ApiClient.GetAsync(site, "/api/openapi/v1.json", cancellationToken: Ct)).GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/users/{id}/unlock", out _));
        Assert.True(paths.TryGetProperty("/api/v1/users/{id}/password", out _));

        // —— 步骤：管理员重置别人的密码 ——
        const string fresh = "fresh-pass-9";

        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/password", new { password = fresh }, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/users/987654/password", new { password = fresh }, users.Admin, cancellationToken: Ct)).StatusCode);
        // 弱密码按 Identity 的密码规则 422，原因在 errors 里
        var weak = await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/password", new { password = "x" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, weak.StatusCode);
        Assert.NotEmpty(ApiClient.Json(weak).GetProperty("errors").EnumerateArray());
        // 不能用它改自己的（自己走 /me/password，要当前密码）
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{adminId}/password", new { password = fresh }, users.Admin, cancellationToken: Ct)).StatusCode);

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", $"/api/v1/users/{authorId}/password", new { password = fresh }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.NotNull(await site.Users.CheckPasswordAsync("author", fresh, Ct));
        Assert.Null(await site.Users.CheckPasswordAsync("author", TestUsers.Password, Ct));

        // —— 步骤：删除与作者改派 ——
        var temporaryName = "delete-author-" + Guid.NewGuid().ToString("N");
        var createdUser = await ApiClient.SendAsync(site, "POST", "/api/v1/users", new
        {
            userName = temporaryName,
            email = temporaryName + "@example.com",
            password = TestUsers.Password,
            roles = new[] { CoreRoles.Author },
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, createdUser.StatusCode);
        var temporaryId = ApiClient.Json(createdUser).GetProperty("id").GetInt64();
        var userPath = $"/api/v1/users/{temporaryId}";
        var deletePath = $"{userPath}?reassignTo={adminId}";
        long postId;
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
            {
                Title = "删除用户后保留的文章",
                Excerpt = "作者改派不能丢失摘要",
                Body = BlockTree.FromText("删除用户后仍需完整保留的正文"),
                AuthorId = temporaryId,
                Status = ContentStatus.Published,
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            postId = saved.Content!.Id;
        }

        var contentPath = $"/api/v1/content/post/{postId}";
        var originalResponse = await ApiClient.GetAsync(site, contentPath, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, originalResponse.StatusCode);
        var original = ApiClient.Json(originalResponse);
        Assert.Equal(temporaryId, original.GetProperty("authorId").GetInt64());

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "DELETE", deletePath, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, userPath, users.Admin, cancellationToken: Ct)).StatusCode);
        foreach (var deniedUser in new[] { users.Editor, users.Subscriber })
        {
            Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "DELETE", deletePath, user: deniedUser, cancellationToken: Ct)).StatusCode);
            var retainedUser = await ApiClient.GetAsync(site, userPath, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, retainedUser.StatusCode);
            Assert.Equal(temporaryId, ApiClient.Json(retainedUser).GetProperty("id").GetInt64());
        }

        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/users/{adminId}?reassignTo={temporaryId}", user: users.Admin, cancellationToken: Ct)).StatusCode);
        var retainedAdmin = await ApiClient.GetAsync(site, $"/api/v1/users/{adminId}", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, retainedAdmin.StatusCode);
        Assert.Equal(adminId, ApiClient.Json(retainedAdmin).GetProperty("id").GetInt64());
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/users/987654?reassignTo={adminId}", user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(temporaryId, ApiClient.Json(await ApiClient.GetAsync(site, contentPath, users.Admin, cancellationToken: Ct)).GetProperty("authorId").GetInt64());

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", deletePath, user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, userPath, users.Admin, cancellationToken: Ct)).StatusCode);
        var reassignedResponse = await ApiClient.GetAsync(site, contentPath, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, reassignedResponse.StatusCode);
        var reassigned = ApiClient.Json(reassignedResponse);
        Assert.Equal(adminId, reassigned.GetProperty("authorId").GetInt64());
        foreach (var property in new[] { "id", "uid", "type", "status", "slug", "title", "excerpt", "body" })
        {
            Assert.Equal(original.GetProperty(property).GetRawText(), reassigned.GetProperty(property).GetRawText());
        }
    }

    private static async Task LockAsync(TestSite site, long id)
    {
        await using var scope = site.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<UserRecord>>();
        // Identity UserManager 的锁定判定使用系统时钟，不能用站点夹具固定在 2026-01-01 的时钟设到期时间。
        var now = TimeProvider.System.GetUtcNow();
        var account = await manager.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        Assert.NotNull(account);
        Assert.True((await manager.AccessFailedAsync(account)).Succeeded);
        Assert.True((await manager.SetLockoutEndDateAsync(account, now.AddMinutes(15))).Succeeded);
    }

    private static async Task<int> FailedCountAsync(TestSite site, long id)
    {
        await using var scope = site.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<UserRecord>>();
        var account = await manager.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        Assert.NotNull(account);
        return await manager.GetAccessFailedCountAsync(account);
    }
}
