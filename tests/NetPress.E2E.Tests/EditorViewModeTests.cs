using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>按参考站串起视图模式、命令面板、拖放、列表高亮与站内链接。</summary>
public sealed class EditorViewModeTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 编辑器视图切换命令搜索拖放与列表操作()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.SetViewportSizeAsync(1440, 900);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var targetTitle = "关联文章" + suffix;
        var linkUrl = await PublishPostAsync(page, targetTitle, "站内链接目标");
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "界面对照" + suffix);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("第一段文字");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("第二段文字");

        // 命令面板按参考站显示搜索框与结果，执行后回到编辑器。
        await page.Locator(".npe-document-bar__command").ClickAsync();
        var command = page.GetByRole(AriaRole.Combobox, new PageGetByRoleOptions { Name = "搜索命令和设置" });
        await Assertions.Expect(command).ToBeFocusedAsync();
        await command.FillAsync("顶部工具栏");
        await Assertions.Expect(page.Locator(".npe-commands [role=option]")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-commands")).ToHaveCSSAsync("opacity", "1");
        var commandBox = (await page.Locator(".npe-commands").BoundingBoxAsync())!;
        Assert.InRange(commandBox.Y, 153, 155);
        Assert.InRange(commandBox.Width, 559, 561);
        await page.Keyboard.PressAsync("Enter");
        await ExpectVisibleAsync(page.Locator("#npe-toolbar-dock .npe-wbt"));
        await Assertions.Expect(page.Locator("#npe-toolbar-dock .npe-wbt")).ToHaveCSSAsync("height", "48px");
        await page.Keyboard.PressAsync("Control+k");
        await command.FillAsync("顶部工具栏");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#npe-toolbar-dock")).ToHaveCountAsync(0);

        await ToggleViewAsync(page, "焦点模式");
        await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveCSSAsync("opacity", "0.2");
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToHaveCSSAsync("opacity", "1");
        await ToggleViewAsync(page, "焦点模式");
        await page.Locator(".npe-doc > p").Last.ClickAsync();
        await page.Keyboard.PressAsync("Control+Shift+Backslash");
        await Assertions.Expect(page.Locator(".npe-app")).ToHaveClassAsync(new Regex("is-distraction-free"));
        await Assertions.Expect(page.Locator(".npe-app__sidebar")).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator("#np-adminbar")).ToBeHiddenAsync();
        await page.Mouse.MoveAsync(700, 400);
        await Assertions.Expect(page.Locator(".npe-app__header")).ToHaveCSSAsync("opacity", "0");
        await page.Mouse.MoveAsync(700, 30);
        await Assertions.Expect(page.Locator(".npe-app__header")).ToHaveCSSAsync("opacity", "1");
        await page.Keyboard.PressAsync("Control+Shift+Backslash");
        await ExpectVisibleAsync(page.Locator(".npe-app__sidebar"));

        // 从插入器拖一个新区块，保留原选区的文字，落下只插一次。
        await page.ClickAsync(".npe-header__inserter-toggle");
        await Assertions.Expect(page.Locator(".npe-ins-search__input")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".npe-app__secondary")).ToHaveCSSAsync("width", "350px");
        await page.Locator(".npe-ins-search__input").FillAsync("分隔");
        await Assertions.Expect(page.Locator(".npe-ins-item")).ToHaveCountAsync(1);
        var source = (await page.Locator(".npe-ins-item").BoundingBoxAsync())!;
        var target = (await page.Locator(".npe-doc > p").Last.BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(source.X + source.Width / 2, source.Y + source.Height / 2);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(source.X + source.Width + 10, source.Y, new MouseMoveOptions { Steps = 10 });
        await page.Mouse.MoveAsync(target.X + 20, target.Y + 2, new MouseMoveOptions { Steps = 12 });
        await page.Mouse.UpAsync();
        await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveCountAsync(1);
        await page.Locator(".npe-doc > hr").HoverAsync();
        await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveCSSAsync("border-top-width", "2px");
        Assert.NotEqual("rgba(0, 0, 0, 0)", await page.Locator(".npe-doc > hr").EvaluateAsync<string>("el => getComputedStyle(el).borderTopColor"));
        await Assertions.Expect(page.Locator(".npe-doc")).ToContainTextAsync("第一段文字");
        await Assertions.Expect(page.Locator(".npe-doc")).ToContainTextAsync("第二段文字");

        // 列表悬停高亮画布，末尾按钮打开快速插入器。
        await page.ClickAsync(".npe-header__overview-toggle");
        var firstRow = page.Locator(".npe-lv__leaf").First;
        await firstRow.HoverAsync();
        await Assertions.Expect(page.Locator(".npe-doc .npe-highlighted")).ToHaveCountAsync(1);
        var first = (await firstRow.BoundingBoxAsync())!;
        var last = (await page.Locator(".npe-lv__leaf").Last.BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(first.X + 70, first.Y + first.Height / 2);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(first.X + 80, first.Y + first.Height + 4, new MouseMoveOptions { Steps = 8 });
        await page.Mouse.MoveAsync(last.X + 70, last.Y + last.Height - 2, new MouseMoveOptions { Steps = 10 });
        await page.Mouse.UpAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToHaveTextAsync("第一段文字");
        await page.Locator(".npe-lv__append").ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-quick"));
        await page.Keyboard.PressAsync("Escape");
        await page.ClickAsync(".npe-header__overview-toggle");
        await Assertions.Expect(page.Locator(".npe-doc .npe-highlighted")).ToHaveCountAsync(0);

        // 站内链接建议由真实搜索接口返回，应用后保留选中的文字。
        var linkedParagraph = page.Locator(".npe-doc > p", new PageLocatorOptions { HasText = "第一段文字" });
        await linkedParagraph.ClickAsync();
        await page.Keyboard.PressAsync("Home");
        await page.Keyboard.PressAsync("Shift+End");
        await Assertions.Expect(page.Locator(".npe-wbt button[aria-label=链接]")).ToBeEnabledAsync();
        await page.Keyboard.PressAsync("Control+k");
        await page.Locator(".npe-wlink__input").FillAsync(targetTitle);
        await Assertions.Expect(page.Locator(".npe-wlink-search__item")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(linkedParagraph.Locator("a")).ToHaveAttributeAsync("href", linkUrl);

        await page.ClickAsync(".npe-header__overview-toggle");
        await page.Locator(".npe-lv__leaf").Last.HoverAsync();
        await page.Locator(".npe-lv__leaf").Last.Locator(".npe-lv__menu-cell button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "创建样板", Exact = true }).ClickAsync();
        var dialog = page.Locator("dialog.npe-pdlg[open]");
        await dialog.Locator("input[type=text]").FillAsync("列表样板" + suffix);
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-lv__leaf.is-synced")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-plugin__tag")).ToBeHiddenAsync();
        await SaveDraftAsync(page);
        var body = await FetchBodyAsync(page, ContentIdOf(page.Url));
        Assert.Contains("第二段文字", body, StringComparison.Ordinal);
        Assert.Contains("core/separator", body, StringComparison.Ordinal);
    }

    private static async Task ToggleViewAsync(IPage page, string label)
    {
        await page.Locator(".npe-more-menu > button").ClickAsync();
        await page.Locator("[role=menuitemcheckbox]", new PageLocatorOptions { HasText = label }).ClickAsync();
    }
}
