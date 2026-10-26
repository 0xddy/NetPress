using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 仪表盘、登录、设置、站点健康的交互照 WordPress（docs/plan/40-admin-wp-interactions-site.html）：
/// 小工具跨列挪动与开合记在 cookie、「显示选项」当场显隐、快速草稿脚本提交；登录失败抖动并聚焦密码框；
/// 改站点标题时管理栏跟着变、保存后「设置已保存。」且地址栏去掉参数；站点健康圆环算完换上总评。
/// 排布与显隐都存在浏览器 cookie 里，每条用例一个新上下文，所以不影响别的用例。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class SiteInteractionTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 仪表盘小工具跨列挪动_开合与显隐都记住()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await Assertions.Expect(page.Locator("#np-dash-sortables-2 > #np-dash-quick-draft")).ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = Timeout });

        // 右列唯一的「快速草稿」上移：挪进左列末尾，焦点留在按钮上
        await page.ClickAsync("#np-dash-quick-draft [data-np-dash-up]");
        await Assertions.Expect(page.Locator("#np-dash-sortables-1 > #np-dash-quick-draft")).ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-dash-quick-draft [data-np-dash-up]")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#np-dash-sortables-2")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-empty"));

        // 点标题收起「概览」
        await page.ClickAsync("#np-dash-glance .pg-dash__handle");
        await Assertions.Expect(page.Locator("#np-dash-glance")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-closed"));

        // 「显示选项」里取消「动态」：当场藏起来
        await page.ClickAsync(".np-screen-meta-toggle");
        await page.Locator("input[data-np-screen-box='np-dash-activity']").UncheckAsync();
        await Assertions.Expect(page.Locator("#np-dash-activity")).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });

        // 刷新：服务端按 cookie 渲染出同样的排布
        await page.WaitForTimeoutAsync(500);
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("#np-dash-sortables-1 > #np-dash-quick-draft")).ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-dash-glance")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-closed"));
        await Assertions.Expect(page.Locator("#np-dash-activity")).ToBeHiddenAsync();

        // 拖回右列：拖标题到右边的空列
        var handle = page.Locator("#np-dash-quick-draft .pg-dash__handle");
        var from = await handle.BoundingBoxAsync();
        var to = await page.Locator("#np-dash-sortables-2").BoundingBoxAsync();
        Assert.NotNull(from);
        Assert.NotNull(to);
        await page.Mouse.MoveAsync(from.X + 40, from.Y + (from.Height / 2));
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(from.X + 44, from.Y + (from.Height / 2) + 3, new MouseMoveOptions { Steps = 2 });
        await page.Mouse.MoveAsync(to.X + 80, to.Y + 40, new MouseMoveOptions { Steps = 8 });
        await Assertions.Expect(page.Locator("#np-dash-sortables-2 > .pg-dash__placeholder")).ToBeAttachedAsync();
        await page.Mouse.UpAsync();
        await Assertions.Expect(page.Locator("#np-dash-sortables-2 > #np-dash-quick-draft")).ToBeAttachedAsync(new LocatorAssertionsToBeAttachedOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-dash__helper")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task 快速草稿就地保存并出现在最近的草稿顶上()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        var title = "E2E 快速草稿 " + Guid.NewGuid().ToString("N")[..6];
        var url = page.Url;
        await page.FillAsync("#np-quick-title", title);
        await page.FillAsync("#np-quick-content", "第一行\n第二行");
        await page.ClickAsync("#np-quick-press button[type=submit]");

        await Assertions.Expect(page.Locator(".pg-dash__quick-notice")).ToHaveTextAsync("草稿创建成功。", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-quick-drafts li").First).ToContainTextAsync(title);
        await Assertions.Expect(page.Locator("#np-quick-title")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#np-quick-title")).ToHaveValueAsync("");
        Assert.Equal(url, page.Url);
    }

    [Fact]
    public async Task 登录失败表单抖动并聚焦密码框()
    {
        Ready();
        await using var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/login");
        await Assertions.Expect(page.Locator("#login-user")).ToBeFocusedAsync(new LocatorAssertionsToBeFocusedOptions { Timeout = Timeout });

        // 显示 / 隐藏密码：换 type 与标签
        await page.FillAsync("#login-pass", "这不是密码");
        await page.ClickAsync("[data-np-reveal='login-pass']");
        await Assertions.Expect(page.Locator("#login-pass")).ToHaveAttributeAsync("type", "text");
        await Assertions.Expect(page.Locator("[data-np-reveal='login-pass']")).ToHaveAttributeAsync("aria-label", "隐藏密码");

        await page.FillAsync("#login-user", HostFixture.AdminUser);
        await page.ClickAsync(".pg-auth__form button[type=submit]");
        await Assertions.Expect(page.GetByText("登录名或密码不对。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-auth__form")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-shake"));
        Assert.Equal("pg-auth-shake", await page.Locator(".pg-auth__form").EvaluateAsync<string>("f => getComputedStyle(f).animationName"));
        await Assertions.Expect(page.Locator("#login-pass")).ToBeFocusedAsync(new LocatorAssertionsToBeFocusedOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#login-user")).ToHaveValueAsync(HostFixture.AdminUser);
    }

    [Fact]
    public async Task 改站点标题时管理栏跟着变_保存后出设置已保存()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.GotoAsync("/admin/settings");
        var name = await page.InputValueAsync("#np-site-name");
        await page.FillAsync("#np-site-name", "临时站点名");
        await Assertions.Expect(page.Locator(".np-ab__site")).ToHaveTextAsync("临时站点名");

        // 原样存回去：不改站点状态，只看保存后的提示与地址
        await page.FillAsync("#np-site-name", name);
        await page.ClickAsync(".np-savebar button[type=submit]");
        // 别的流程切过主题时标题下还会有「旧的站点运行时还没回收」那条 info 横幅，这里只认保存成功的那条
        var saved = page.Locator(".np-banner--success");
        await Assertions.Expect(saved).ToContainTextAsync("设置已保存。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await page.WaitForFunctionAsync("() => !location.search.includes('settings-updated')");
        await saved.Locator("[data-np-dismiss-button]").ClickAsync();
        await Assertions.Expect(saved).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
    }

    [Fact]
    public async Task 站点健康圆环算完换上总评()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.GotoAsync("/admin/diagnostics");
        var progress = page.Locator(".pg-health-head__progress");
        await Assertions.Expect(progress).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-loading"), new LocatorAssertionsToHaveClassOptions { Timeout = Timeout });
        await Assertions.Expect(progress.Locator(".pg-health-label")).Not.ToHaveTextAsync("结果载入中…");
        await Assertions.Expect(progress).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-(green|orange)"));
    }
}
