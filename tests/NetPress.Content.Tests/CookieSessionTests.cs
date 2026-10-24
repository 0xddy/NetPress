using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Contents.Tests;

public sealed class CookieSessionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("password")]
    [InlineData("lockout")]
    [InlineData("delete")]
    public async Task 账户变更后旧票据立即失效且不影响其他账户(string change)
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var principals = await TestUsers.CreateAsync(site, Ct);
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        var headers = ApiClient.Headers(("Cookie", ApiClient.Cookie(login, "np_auth")));
        var otherLogin = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "author", password = TestUsers.Password }, cancellationToken: Ct);
        var otherHeaders = ApiClient.Headers(("Cookie", ApiClient.Cookie(otherLogin, "np_auth")));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/users", headers: headers, cancellationToken: Ct)).StatusCode);

        var id = principals.Admin.GetUserId()!.Value;
        await using (var scope = site.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            switch (change)
            {
                case "password":
                    Assert.False((await users.SetPasswordAsync(id, "changed-password-2", Ct)).Vetoed);
                    break;
                case "lockout":
                    var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                    var until = factory.Fixture.Clock.GetUtcNow().AddDays(1);
                    await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(static u => u.LockoutEnd, until), Ct);
                    break;
                case "delete":
                    Assert.True(await users.DeleteAsync(id, cancellationToken: Ct));
                    break;
            }
        }

        var rejected = await ApiClient.GetAsync(site, "/api/v1/users", headers: headers, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, rejected.StatusCode);
        Assert.StartsWith("np_auth=;", rejected.Headers.SetCookie.First(static c => c!.StartsWith("np_auth=", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/me", headers: headers, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/me", headers: otherHeaders, cancellationToken: Ct)).StatusCode);

        if (change == "password")
        {
            var fresh = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "admin", password = "changed-password-2" }, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, fresh.StatusCode);
            var freshHeaders = ApiClient.Headers(("Cookie", ApiClient.Cookie(fresh, "np_auth")));
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/api/v1/users", headers: freshHeaders, cancellationToken: Ct)).StatusCode);
        }
    }
}
