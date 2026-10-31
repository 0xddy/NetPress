using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 样板与同步样板（42 第 2 周）：插入器的「区块样板」页签插 Aurora 的主题样板（插进来是副本）；选中一段「创建新样板」存成同步样板，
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

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, title);
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync(contact);

        // —— 步骤：插入器的「区块样板」页签：搜索词直接列出结果，点一下插进来的是区块副本 ——
        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await ExpectVisibleAsync(panel);
        await panel.GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = "区块样板" }).ClickAsync();
        await panel.Locator(".npe-ins-search__input").FillAsync("欢迎横幅");
        var hero = panel.Locator(".npe-ins-pattern", new LocatorLocatorOptions { HasText = "欢迎横幅" });
        await ExpectVisibleAsync(hero);
        await hero.ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc")).ToContainTextAsync("欢迎来到 NetPress");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已插入样板「欢迎横幅」");
        await panel.Locator("button[aria-label='关闭区块插入器']").ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);

        // —— 步骤：选中第一段（从文档概览点，画布上那一段被浮着的区块工具栏盖住了），
        // 工具栏「选项 → 创建新样板」存成同步样板：那一段换成引用块，画布里是服务端预览 ——
        await page.ClickAsync(".npe-header__overview-toggle");
        await page.Locator(".npe-lv tr[role=row]").First.Locator(".npe-lv__button").ClickAsync();
        await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button")).ToHaveAttributeAsync(
            "aria-label", "段落：更改区块类型或样式", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        await page.Locator(".npe-wbt button[aria-label=选项]").ClickAsync();
        await page.Locator("[role=menu] [role^=menuitem]", new PageLocatorOptions { HasText = "创建新样板" }).ClickAsync();
        var dialog = page.Locator("dialog.npe-pdlg[open]");
        await ExpectVisibleAsync(dialog);
        await dialog.Locator("input[type=text]").FillAsync("联系方式 " + title);
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        var reference = page.Locator(".npe-plugin[data-block='core/pattern-ref']");
        await Assertions.Expect(reference).ToContainTextAsync(contact, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-doc > p", new PageLocatorOptions { HasText = contact })).ToHaveCountAsync(0);

        // —— 步骤：发布，前台引用展开成样板内容，主题样板的副本也在 ——
        await PublishAsync(page);
        await ExpectSnackbarAsync(page, "已发布");
        var permalink = await PermalinkAsync(page, ContentIdOf(page.Url));

        var front = await page.Context.NewPageAsync();
        await front.GotoAsync(permalink);
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync(contact, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync("欢迎来到 NetPress");
        await front.CloseAsync();
    }
}
