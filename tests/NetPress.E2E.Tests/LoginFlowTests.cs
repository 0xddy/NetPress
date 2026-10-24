using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>流程 ①：没登录访问后台会被送到登录页，登录名 + 密码进去后落在仪表盘。</summary>
/// <param name="host">夹具。</param>
public sealed class LoginFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 登录后落在仪表盘()
    {
        Ready();
        await using var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();

        // 没登录：授权中间件把 /admin 送到登录页，带上回跳地址
        await page.GotoAsync("/admin");
        Assert.Contains("/admin/login", page.Url, StringComparison.Ordinal);
        await Assertions.Expect(page.Locator("#login-title")).ToHaveTextAsync("登录", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });

        await page.FillAsync("#login-user", HostFixture.AdminUser);
        await page.FillAsync("#login-pass", HostFixture.AdminPassword);
        await page.ClickAsync(".pg-auth__form button[type=submit]");

        // 登录成功：回到 /admin，页头是仪表盘，侧栏菜单在
        await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("仪表盘", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        Assert.StartsWith(Host.Url("/admin"), page.Url, StringComparison.Ordinal);
        await Assertions.Expect(page.Locator("nav.np-side a[href='/admin/content/post']").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
    }

    [Fact]
    public async Task 密码不对回到登录页并提示()
    {
        Ready();
        await using var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync("/admin/login");
        await page.FillAsync("#login-user", HostFixture.AdminUser);
        await page.FillAsync("#login-pass", "这不是密码");
        await page.ClickAsync(".pg-auth__form button[type=submit]");

        await Assertions.Expect(page.Locator("#login-title")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.GetByText("登录名或密码不对。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
    }
}
