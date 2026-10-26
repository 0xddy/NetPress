using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 样板与同步样板（42 第 2 周）：插入器的「样板」页签插 Aurora 的主题样板（插进来是副本）；选中一段「创建样板」存成同步样板，
/// 那一段换成引用块（画布里是服务端预览）；发布后前台两样都在。一条流程，走真服务端。
/// </summary>
public sealed class EditorPatternsTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 样板页签插主题样板_选中一段创建同步样板_发布后前台都在()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var title = "E2E 样板 " + Guid.NewGuid().ToString("N")[..6];
        var contact = "联系我们：电话 " + Guid.NewGuid().ToString("N")[..4];

        await page.GotoAsync("/admin/content/post/new?editor=block");
        await page.FillAsync("#np-edit-title", title);
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync(contact);

        // —— 步骤：插入器的「样板」页签：主题样板带标题列出来，点一下插进来的是区块副本 ——
        await page.ClickAsync(".npe-bar button:has-text('插入')");
        var panel = page.Locator(".npe-ins[role=dialog]");
        await panel.GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = "样板" }).ClickAsync();
        var hero = panel.Locator(".npe-pattern", new LocatorLocatorOptions { HasText = "欢迎横幅" });
        await Assertions.Expect(hero).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await hero.ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc")).ToContainTextAsync("欢迎来到 NetPress");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已插入样板「欢迎横幅」");

        // —— 步骤：选中第一段，「更多 → 创建样板」存成同步样板：那一段换成引用块，画布里是服务端预览 ——
        await page.Locator(".npe-doc > p", new PageLocatorOptions { HasText = contact }).ClickAsync();
        var toolbar = page.Locator(".npe-bt[role=toolbar]");
        await toolbar.Locator("button[aria-label=更多]").ClickAsync();
        await page.Locator("[role=menu] [role^=menuitem]", new PageLocatorOptions { HasText = "创建样板" }).ClickAsync();
        var dialog = page.Locator("dialog.npe-pdlg[open]");
        await Assertions.Expect(dialog).ToBeVisibleAsync();
        await dialog.Locator("input[type=text]").FillAsync("联系方式 " + title);
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        var reference = page.Locator(".npe-plugin[data-block='core/pattern-ref']");
        await Assertions.Expect(reference).ToContainTextAsync(contact, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-doc > p", new PageLocatorOptions { HasText = contact })).ToHaveCountAsync(0);

        // —— 步骤：发布，前台引用展开成样板内容，主题样板的副本也在 ——
        var publish = page.Locator("button[name=action][value=publish]").First;
        await publish.ClickAsync();
        await Assertions.Expect(page.Locator(".np-toast")).ToContainTextAsync("已发布", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        var permalink = await page.Locator("a.np-btn:has-text('查看')").First.GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(permalink), "发布后页头没有「查看」链接。");

        var front = await page.Context.NewPageAsync();
        await front.GotoAsync(permalink!);
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync(contact, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync("欢迎来到 NetPress");
        await front.CloseAsync();
    }
}
