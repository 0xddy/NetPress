using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑤：主题页启用另一个主题（Starter）→ 提交时弹过「正在重建站点运行时…」的长操作对话框 →
/// toast「已生效」→ 前台 HTML 变了（Twenty Twenty-Five 的样式表标记没了）→ 再切回 Twenty Twenty-Five。
/// 为了稳定看见长操作对话框，先把动作端点的请求压住一会儿再放过去。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class ThemeFlowTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>Twenty Twenty-Five 在前台页面里的标记：它的约定样式表 <c>assets/main.css</c> 排进了 <c>{% head %}</c>。</summary>
    private const string DefaultThemeMarker = "link#twentytwentyfive-css";

    [Fact]
    public async Task 换主题会重建运行时并改变前台()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;

        // 长操作对话框是脚本现场插进 body 的，提交完成后整页换掉就没了：
        // 用 MutationObserver 把「见过它」记进 sessionStorage（同源导航不会丢），导航之后再断言。
        await page.AddInitScriptAsync("""
            document.addEventListener('DOMContentLoaded', () => {
              const look = () => {
                if (document.querySelector('dialog.np-dialog--busy') !== null) {
                  try { sessionStorage.setItem('np-long-seen', '1'); } catch { /* 存储不可用就算了 */ }
                }
              };
              new MutationObserver(look).observe(document.documentElement, { childList: true, subtree: true });
            });
            """);

        // 起点：Twenty Twenty-Five 是当前主题
        await page.GotoAsync("/admin/themes");
        await Assertions.Expect(page.Locator(".pg-theme.is-active #pg-theme-twentytwentyfive")).ToContainTextAsync("已启用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        var front = await page.Context.NewPageAsync();
        await front.GotoAsync("/");
        await Assertions.Expect(front.Locator(DefaultThemeMarker)).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        // 启用 Starter：把动作端点压住一秒，提交那一刻的长操作对话框一定来得及被观察到
        await page.RouteAsync("**/admin/_actions/themes", async route =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await route.ContinueAsync();
        });
        await page.ClickAsync("button[name=action][value='activate:starter']");
        // 撤路由要等这一跳整页加载完：Playwright 一有路由就全局拦网络，提交还在飞的时候撤掉会把这一页
        // 没发完的子资源（阻塞解析的 blazor.web.js）丢在半路，解析器就停在它前面，npui.js 不会执行，也就没有 toast
        await page.WaitForLoadStateAsync(LoadState.Load, new PageWaitForLoadStateOptions { Timeout = Timeout });
        await page.UnrouteAsync("**/admin/_actions/themes");

        // 长操作对话框出现过
        Assert.Equal("1", await page.EvaluateAsync<string?>("sessionStorage.getItem('np-long-seen')"));
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-theme.is-active #pg-theme-starter")).ToContainTextAsync("已启用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 前台换了主题：Twenty Twenty-Five 的标记没了，Starter 的首页模板在
        await front.GotoAsync("/");
        await Assertions.Expect(front.Locator(DefaultThemeMarker)).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator("body > header > a[href='/']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 切回 Twenty Twenty-Five，别影响后面的用例
        await page.GotoAsync("/admin/themes");
        await page.ClickAsync("button[name=action][value='activate:twentytwentyfive']");
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-theme.is-active #pg-theme-twentytwentyfive")).ToContainTextAsync("已启用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await front.GotoAsync("/");
        await Assertions.Expect(front.Locator(DefaultThemeMarker)).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        // 普通设置页未修改也可提交；脚本初始化和提交成功后，保存按钮都保留原文案及可用状态。
        foreach (var tab in new[] { "options", "variation", "styles" })
        {
            await page.GotoAsync("/admin/themes/current/settings?tab=" + tab);
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            var save = page.GetByRole(AriaRole.Button, new() { Name = "保存更改", Exact = true });
            await Assertions.Expect(save).ToBeVisibleAsync();
            await Assertions.Expect(save).ToBeEnabledAsync();
            await save.ClickAsync();
            await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已保存");
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await Assertions.Expect(save).ToBeVisibleAsync();
            await Assertions.Expect(save).ToBeEnabledAsync();
        }
    }
}
