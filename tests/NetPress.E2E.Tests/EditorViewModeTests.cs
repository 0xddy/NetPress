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
        // 同一视口下核对参考站排版，短文档不产生滚动，标题聚焦不带后台输入框阴影。
        await page.SetViewportSizeAsync(1777, 1028);
        await page.EvaluateAsync("() => document.fonts.ready");
        var title = page.Locator(".npe-post-title");
        await title.FocusAsync();
        // WP 画布独立于后台语言，中文回退与一般按钮、组件标签各自的字体栈分别核对。
        await Assertions.Expect(page.Locator(".npe-canvas")).ToHaveAttributeAsync("lang", "");
        var adminFont = new Regex("""^-apple-system, (?:BlinkMacSystemFont|"?system-ui"?), "Segoe UI", Roboto, Oxygen-Sans, Ubuntu, Cantarell, "Helvetica Neue", sans-serif$""");
        await Assertions.Expect(page.Locator(".npe-header__publish")).ToHaveCSSAsync("font-family", adminFont);
        await Assertions.Expect(page.Locator(".npe-header__publish")).ToHaveCSSAsync("color", "rgb(239, 240, 242)");
        await Assertions.Expect(page.Locator(".npe-header__publish")).ToHaveCSSAsync("background-color", "rgb(56, 88, 233)");
        await Assertions.Expect(page.Locator(".npe-post-row__label").First).ToHaveCSSAsync("font-family", adminFont);
        await Assertions.Expect(page.Locator(".npe-post-card__title")).ToHaveCSSAsync("font-family", new Regex("system-ui"));
        await Assertions.Expect(page.Locator(".npe-c-tabs__tab").First).ToHaveCSSAsync("font-family", new Regex("system-ui"));
        await Assertions.Expect(title).ToBeFocusedAsync();
        await Assertions.Expect(title).ToHaveCSSAsync("font-family", "Manrope, sans-serif");
        await Assertions.Expect(title).ToHaveCSSAsync("font-size", "48px");
        await Assertions.Expect(title).ToHaveCSSAsync("font-weight", "400");
        await Assertions.Expect(title).ToHaveCSSAsync("line-height", "54px");
        await Assertions.Expect(title).ToHaveCSSAsync("box-shadow", "none");
        await Assertions.Expect(title).ToHaveCSSAsync("color", "rgb(17, 17, 17)");
        var titleBox = (await title.BoundingBoxAsync())!;
        Assert.InRange(titleBox.X, 425, 427);
        Assert.InRange(titleBox.Y, 159, 161);
        Assert.InRange(titleBox.Width, 644, 646);
        var paragraph = page.Locator(".npe-doc > p");
        await Assertions.Expect(paragraph).ToHaveCSSAsync("font-size", "22px");
        await Assertions.Expect(paragraph).ToHaveCSSAsync("font-weight", "300");
        var paragraphBox = (await paragraph.BoundingBoxAsync())!;
        Assert.InRange(paragraphBox.Y, 246, 247);
        var canvas = page.Locator(".npe-app__canvas");
        Assert.True(await canvas.EvaluateAsync<bool>("el => el.scrollHeight === el.clientHeight && el.scrollWidth === el.clientWidth"));
        await Assertions.Expect(page.Locator(".npe-appender__btn")).ToBeHiddenAsync();
        await FillTitleAsync(page, "界面对照" + suffix);
        Assert.Equal(paragraphBox.Y, (await paragraph.BoundingBoxAsync())!.Y);
        await page.SetViewportSizeAsync(1440, 900);
        await page.Keyboard.PressAsync("Enter");
        var appender = page.Locator(".npe-appender__btn");
        await Assertions.Expect(appender).ToBeVisibleAsync();
        var appenderBox = (await appender.BoundingBoxAsync())!;
        paragraphBox = (await paragraph.BoundingBoxAsync())!;
        Assert.InRange(appenderBox.Y + appenderBox.Height / 2 - (paragraphBox.Y + paragraphBox.Height / 2), -1, 1);
        Assert.InRange(appenderBox.X + appenderBox.Width - (paragraphBox.X + paragraphBox.Width), -1, 1);
        await appender.ClickAsync();
        await Assertions.Expect(page.Locator(".npe-quick input")).ToBeFocusedAsync();
        Assert.Equal(appenderBox.Y, (await appender.BoundingBoxAsync())!.Y);
        await title.ClickAsync();
        await Assertions.Expect(title).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".npe-quick")).ToHaveCountAsync(0);
        await Assertions.Expect(appender).ToBeHiddenAsync();
        Assert.Equal("none", await paragraph.EvaluateAsync<string>("el => getComputedStyle(el, '::after').outlineStyle"));
        await paragraph.ClickAsync();
        await page.Keyboard.TypeAsync("第一段文字");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("第二段文字");

        await page.Keyboard.PressAsync("Shift+Alt+1");
        await Assertions.Expect(page.Locator(".npe-doc > h1")).ToHaveTextAsync("第二段文字");
        await page.Keyboard.PressAsync("Shift+Alt+0");
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveCountAsync(2);
        await MoveEditorCaretAsync(page, "Shift+Home");
        await Assertions.Expect(page.Locator(".npe-wbt button[aria-label=粗体]")).ToBeEnabledAsync();
        await page.Keyboard.PressAsync("Shift+Alt+d");
        await Assertions.Expect(page.Locator(".npe-doc :is(s,del)")).ToHaveTextAsync("第二段文字");
        await page.Keyboard.PressAsync("Shift+Alt+d");
        await Assertions.Expect(page.Locator(".npe-doc :is(s,del)")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Shift+Alt+x");
        await Assertions.Expect(page.Locator(".npe-doc code")).ToHaveTextAsync("第二段文字");
        await page.Keyboard.PressAsync("Shift+Alt+x");
        await Assertions.Expect(page.Locator(".npe-doc code")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("ArrowRight");

        await PressEditorAccessKeyAsync(page, "KeyH");
        var shortcuts = page.Locator(".npe-shortcuts[role=dialog]");
        await Assertions.Expect(shortcuts).ToHaveCSSAsync("opacity", "1");
        var shortcutsBox = (await shortcuts.BoundingBoxAsync())!;
        Assert.InRange(shortcutsBox.Width, 499, 501);
        Assert.InRange(shortcutsBox.Height, 629, 631);
        await Assertions.Expect(shortcuts).ToContainTextAsync("导航至最近的工具栏。");
        await Assertions.Expect(shortcuts).ToContainTextAsync("文字内容格式化");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(shortcuts).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-block-card__description")).ToHaveTextAsync("这是文字内容的基本要素，请以此为基础开始撰写。");
        var documentBar = (await page.Locator(".npe-document-bar").BoundingBoxAsync())!;
        Assert.InRange(documentBar.X, 478, 480);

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
        await Assertions.Expect(page.Locator("#npe-toolbar-dock .npe-wbt")).ToHaveCSSAsync("height", "64px");
        await Assertions.Expect(page.Locator("#npe-toolbar-dock .npe-wbt button[aria-label=粗体]")).ToHaveCSSAsync("height", "32px");
        await page.Keyboard.PressAsync("ControlOrMeta+k");
        await command.FillAsync("顶部工具栏");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#npe-toolbar-dock")).ToHaveCountAsync(0);

        await ToggleViewAsync(page, "焦点模式");
        await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveCSSAsync("opacity", "0.2");
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToHaveCSSAsync("opacity", "1");
        await ToggleViewAsync(page, "焦点模式");
        await page.Locator(".npe-doc > p").Last.ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+Backslash");
        await Assertions.Expect(page.Locator(".npe-app")).ToHaveClassAsync(new Regex("is-distraction-free"));
        await Assertions.Expect(page.Locator(".npe-app__sidebar")).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator("#np-adminbar")).ToBeHiddenAsync();
        await page.Mouse.MoveAsync(700, 400);
        await Assertions.Expect(page.Locator(".npe-app__header")).ToHaveCSSAsync("opacity", "0");
        await page.Mouse.MoveAsync(700, 30);
        await Assertions.Expect(page.Locator(".npe-app__header")).ToHaveCSSAsync("opacity", "1");
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+Backslash");
        await ExpectVisibleAsync(page.Locator(".npe-app__sidebar"));

        // 从插入器拖一个新区块，保留原选区的文字，落下只插一次。
        await page.ClickAsync(".npe-header__inserter-toggle");
        await Assertions.Expect(page.Locator(".npe-header__inserter-toggle")).ToHaveCSSAsync("background-color", "rgb(30, 30, 30)");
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
        await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveCSSAsync("border-bottom-width", "1px");
        Assert.NotEqual("rgba(0, 0, 0, 0)", await page.Locator(".npe-doc > hr").EvaluateAsync<string>("el => getComputedStyle(el).borderBottomColor"));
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
        // 点击首字进入文本编辑；段落中部的大片空白也可触发区块选择。
        await linkedParagraph.ClickAsync(new() { Position = new Position { X = 3, Y = 8 } });
        await Assertions.Expect(page.Locator(".npe-doc")).ToBeFocusedAsync();
        await MoveEditorCaretAsync(page, "Home");
        await MoveEditorCaretAsync(page, "Shift+End");
        await Assertions.Expect(page.Locator(".npe-wbt button[aria-label=链接]")).ToBeEnabledAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+k");
        await page.Locator(".npe-wlink__input").FillAsync(targetTitle);
        await Assertions.Expect(page.Locator(".npe-wlink-search__item")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(linkedParagraph.Locator("a")).ToHaveAttributeAsync("href", linkUrl);

        await page.ClickAsync(".npe-header__overview-toggle");
        await page.Locator(".npe-lv__leaf").Last.HoverAsync();
        await page.Locator(".npe-lv__leaf").Last.Locator(".npe-lv__menu-cell button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "创建新样板", Exact = true }).ClickAsync();
        var dialog = page.Locator(".npe-pdlg[role=dialog]");
        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "显示名称", Exact = true }).FillAsync("列表样板" + suffix);
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-lv__leaf.is-synced")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-plugin__tag")).ToBeHiddenAsync();
        await SaveDraftAsync(page);
        var body = await FetchBodyAsync(page, ContentIdOf(page.Url));
        Assert.Contains("第二段文字", body, StringComparison.Ordinal);
        Assert.Contains("core/separator", body, StringComparison.Ordinal);

        // 发布前检查与文章侧栏共用标签，添加后保存并重开仍显示同一名称。
        await page.Locator(".npe-header__publish").ClickAsync();
        var recommendation = page.Locator(".npe-publish-panel .npe-c-panel__toggle", new PageLocatorOptions { HasText = "推荐：添加标签" });
        await recommendation.ClickAsync();
        var tagName = "参考标签" + suffix;
        await page.Locator(".npe-publish-panel .npe-tokens__input").FillAsync(tagName);
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(recommendation).ToHaveCountAsync(0);
        await page.Locator(".npe-publish-panel__header-cancel button").ClickAsync();
        await page.GetByRole(AriaRole.Tab, new PageGetByRoleOptions { Name = "文章", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-tokens__token")).ToContainTextAsync(tagName);
        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Tab, new PageGetByRoleOptions { Name = "文章", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-tokens__token")).ToContainTextAsync(tagName);

        // 长文档仍可滚至末尾，页头和底部导航固定在视口内。
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "长文滚动" + suffix);
        await page.Keyboard.PressAsync("Enter");
        for (var i = 0; i < 45; i++)
        {
            await page.Keyboard.InsertTextAsync($"第 {i + 1} 段文字，用于核对长文档的滚动区域。");
            if (i < 44)
                await page.Keyboard.PressAsync("Enter");
        }
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveCountAsync(45);
        Assert.True(await canvas.EvaluateAsync<bool>("el => el.scrollHeight > el.clientHeight && el.scrollWidth === el.clientWidth"));
        await canvas.EvaluateAsync("el => el.scrollTop = el.scrollHeight");
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToBeInViewportAsync();
        await Assertions.Expect(page.Locator(".npe-app__header")).ToBeInViewportAsync();
    }

    private static async Task ToggleViewAsync(IPage page, string label)
    {
        await page.Locator(".npe-more-menu > button").ClickAsync();
        await page.Locator("[role=menuitemcheckbox]", new PageLocatorOptions { HasText = label }).ClickAsync();
    }
}
