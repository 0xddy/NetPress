using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>用户的两个管理端点（35 P13 里标「缺」的两处）：<c>POST /users/{id}/unlock</c> 解锁、<c>POST /users/{id}/password</c> 管理员重置别人的密码。</summary>
public sealed class UserApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 解锁清掉锁定与失败计数()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;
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
    }

    [Fact]
    public async Task 管理员重置别人的密码()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;
        var adminId = users.Admin.GetUserId()!.Value;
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
