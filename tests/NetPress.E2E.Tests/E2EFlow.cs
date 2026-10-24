using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程用例的共同部分：门控（没设 <c>NETPRESS_E2E=1</c> 就跳过）、登录一个后台会话、发一篇文章。
/// 每条用例开一个独立的浏览器上下文，互不共享 cookie；集合内串行，所以站点状态在用例之间是干净的
/// （改了全局状态的用例——换主题、装插件——自己在结尾恢复）。
/// </summary>
[Collection(E2ESuite.Name)]
public abstract class E2EFlow(HostFixture host)
{
    /// <summary>断言的统一超时（毫秒）：宿主第一次编译 Razor、重建 Shell 会慢一点。</summary>
    protected const float Timeout = 30_000;

    /// <summary>夹具：站点与浏览器。</summary>
    protected HostFixture Host { get; } = host;

    /// <summary>门控 + 夹具就绪检查，每条用例第一句。</summary>
    protected void Ready()
    {
        Assert.SkipUnless(HostFixture.Enabled, HostFixture.GateMessage);
        Host.EnsureReady();
    }

    /// <summary>开一个新上下文并登录后台。</summary>
    /// <returns>会话（用完 <c>await using</c> 关掉）。</returns>
    protected async Task<AdminSession> SignInAsync()
    {
        var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/login");
        await page.FillAsync("#login-user", HostFixture.AdminUser);
        await page.FillAsync("#login-pass", HostFixture.AdminPassword);
        await page.ClickAsync(".pg-auth__form button[type=submit]");
        await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("仪表盘", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        return new AdminSession(context, page);
    }

    /// <summary>开一个新上下文当前台访客（没有后台 cookie，所以留的评论要审核）。</summary>
    /// <returns>访客上下文。</returns>
    protected async Task<GuestSession> VisitAsync()
    {
        var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        return new GuestSession(context, page);
    }

    /// <summary>在编辑页写一篇文章并发布：标题 + 区块编辑器里一段正文 → 发布。</summary>
    /// <param name="page">已登录的页面。</param>
    /// <param name="title">标题。</param>
    /// <param name="body">正文（一段）。</param>
    /// <returns>发布后前台的固定链接。</returns>
    protected static async Task<string> PublishPostAsync(IPage page, string title, string body)
    {
        await page.GotoAsync("/admin/content/post/new");
        await page.FillAsync("#np-edit-title", title);

        // 区块编辑器由 npui.js 画出来：工具条出现了才算挂上
        var insert = page.Locator("[data-np-blocks] [data-np-insert=paragraph]");
        await Assertions.Expect(insert).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await insert.ClickAsync();
        var paragraph = page.Locator("[data-np-blocks] [data-np-text][contenteditable=true]").First;
        await Assertions.Expect(paragraph).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await paragraph.ClickAsync();
        await paragraph.PressSequentiallyAsync(body);

        await page.ClickAsync("button[name=action][value=publish]");

        // 发布后 302 到编辑页（新建 → /{id}），页头多出「查看」链接
        var view = page.Locator("a.np-btn:has-text('查看')").First;
        await Assertions.Expect(view).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        var permalink = await view.GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(permalink), "发布后没有拿到固定链接。");
        return permalink!;
    }
}

/// <summary>一个登录了后台的浏览器上下文。</summary>
/// <param name="context">上下文。</param>
/// <param name="page">页面。</param>
public sealed class AdminSession(IBrowserContext context, IPage page) : IAsyncDisposable
{
    /// <summary>浏览器上下文。</summary>
    public IBrowserContext Context { get; } = context;

    /// <summary>页面。</summary>
    public IPage Page { get; } = page;

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await Context.CloseAsync();
}

/// <summary>一个没登录的前台浏览器上下文。</summary>
/// <param name="context">上下文。</param>
/// <param name="page">页面。</param>
public sealed class GuestSession(IBrowserContext context, IPage page) : IAsyncDisposable
{
    /// <summary>浏览器上下文。</summary>
    public IBrowserContext Context { get; } = context;

    /// <summary>页面。</summary>
    public IPage Page { get; } = page;

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await Context.CloseAsync();
}
