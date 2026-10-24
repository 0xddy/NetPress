using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 画布交互（38 第 5 周，按 E1–E4 / E7）：斜杠菜单、区块工具栏（变换 / 移动）、插入器、列表视图、
/// 行内格式与链接、多选、快捷键面板——键盘全流程。
/// </summary>
public sealed class EditorInteractionTests(HostFixture host) : E2EFlow(host)
{
    private static async Task<IPage> OpenEditorAsync(AdminSession session)
    {
        var page = session.Page;
        // 点击 / 输入默认不限时：元素不可点就会永远等；统一给个上限，让卡住变成带原因的失败
        page.SetDefaultTimeout(Timeout);
        await page.GotoAsync("/admin/content/post/new");
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await canvas.ClickAsync();
        return page;
    }

    [Fact]
    public async Task 斜杠菜单筛选回车插入区块()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);

        await page.Keyboard.TypeAsync("/");
        var menu = page.Locator(".npe-slash[role=listbox]");
        await Assertions.Expect(menu).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(menu.Locator("[role=option]")).ToHaveCountAsync(8);
        await page.Keyboard.TypeAsync("引");
        await Assertions.Expect(menu.Locator("[role=option]")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(menu).ToHaveCountAsync(0);
        await page.Keyboard.TypeAsync("引文");
        await Assertions.Expect(page.Locator(".npe-doc > blockquote")).ToHaveTextAsync("引文");

        // Esc 关掉菜单并留下输入的字
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("/x");
        await Assertions.Expect(menu).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(menu).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToHaveTextAsync("/x");
    }

    [Fact]
    public async Task 区块工具栏变换与移动()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("第一段");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("第二段");
        await page.Keyboard.PressAsync("ArrowUp");

        var toolbar = page.Locator(".npe-bt[role=toolbar]");
        await Assertions.Expect(toolbar).ToHaveAttributeAsync("aria-label", "段落");
        await toolbar.Locator("[aria-label='段落，变换为']").ClickAsync();
        var items = page.Locator("[role=menu] [role=menuitemradio]");
        await Assertions.Expect(items).ToHaveTextAsync(["段落", "标题", "列表", "引用", "代码"]);
        await items.Filter(new LocatorFilterOptions { HasText = "标题" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("第一段");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已变成标题");

        await Assertions.Expect(toolbar).ToHaveAttributeAsync("aria-label", "标题");
        await toolbar.Locator("[aria-label=下移]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > *").First).ToHaveTextAsync("第二段");
        await Assertions.Expect(toolbar.Locator("[aria-label=下移]")).ToBeDisabledAsync();

        // 键盘：Ctrl Alt ↑ 上移回去，Ctrl Shift D 重复一份
        await page.Keyboard.PressAsync("Control+Alt+ArrowUp");
        await Assertions.Expect(page.Locator(".npe-doc > *").First).ToHaveTextAsync("第一段");
        await page.Keyboard.PressAsync("Control+Shift+d");
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task 插入器搜索并插入()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("一段");

        await page.ClickAsync(".npe-bar button:has-text('插入')");
        var panel = page.Locator(".npe-ins[role=dialog]");
        await Assertions.Expect(panel).ToBeVisibleAsync();
        await Assertions.Expect(panel.Locator("input[aria-label=搜索区块]")).ToBeFocusedAsync();
        await Assertions.Expect(panel.Locator(".npe-ins__gt")).ToContainTextAsync(["文本", "媒体", "设计"]);
        await page.Keyboard.TypeAsync("分隔");
        await Assertions.Expect(panel.Locator(".npe-tile")).ToHaveCountAsync(1);
        await panel.Locator(".npe-tile").ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已插入分隔线");

        // 再开一次：最近使用排最前；搜不到给「找插件」
        await page.ClickAsync(".npe-bar button:has-text('插入')");
        await Assertions.Expect(panel.Locator(".npe-ins__gt").First).ToHaveTextAsync("最近使用");
        await page.Keyboard.TypeAsync("轮播");
        await Assertions.Expect(panel).ToContainTextAsync("没有叫「轮播」的区块");
        await Assertions.Expect(panel.Locator("a[href='/admin/plugins/add']")).ToHaveTextAsync("找插件");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(panel).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task 列表视图点行选中键盘走()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("## 标题一");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("正文");

        await page.Keyboard.PressAsync("Shift+Alt+o");
        var list = page.Locator(".npe-lv[role=dialog]");
        await Assertions.Expect(list).ToBeVisibleAsync();
        var rows = list.Locator("[role=treeitem]");
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(rows.First).ToContainTextAsync("标题 2");
        await Assertions.Expect(rows.First).ToContainTextAsync("标题一");
        await Assertions.Expect(rows.Nth(1)).ToContainTextAsync("段落");
        await Assertions.Expect(list.Locator(".np-badge")).ToHaveCountAsync(0);

        await rows.First.ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("ProseMirror-selectednode"));
        await Assertions.Expect(page.Locator(".npe-bt[role=toolbar]")).ToHaveAttributeAsync("aria-label", "标题");

        await list.Locator("[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(list).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task 行内格式与链接()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("加粗这段");
        await page.Keyboard.PressAsync("Shift+Home");

        var bar = page.Locator(".npe-it[role=toolbar]");
        await Assertions.Expect(bar).ToBeVisibleAsync();
        await bar.Locator("[aria-label=加粗]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc strong")).ToHaveTextAsync("加粗这段");
        await Assertions.Expect(bar.Locator("[aria-label=加粗]")).ToHaveAttributeAsync("aria-pressed", "true");

        await page.Keyboard.PressAsync("Control+k");
        var popover = page.Locator(".npe-link[role=dialog]");
        await Assertions.Expect(popover).ToBeVisibleAsync();
        // 后台的命令面板不该被同一个 Ctrl K 打开；地址框拿到焦点再打字
        await Assertions.Expect(page.Locator(".np-cmdk-q")).ToHaveCountAsync(0);
        await Assertions.Expect(popover.Locator("input.np-input")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("example.com/a");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(popover).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc a")).ToHaveAttributeAsync("href", "https://example.com/a");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已加链接");

        var body = await page.Locator("#np-edit-body").InputValueAsync();
        Assert.Contains("https://example.com/a", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 多选与快捷键面板()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("一");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("二");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("三");

        // Esc 选中整块，Shift ↑ 向上多选
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Shift+ArrowUp");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-multi")).ToHaveCountAsync(2);
        var multi = page.Locator(".npe-bt--multi[role=toolbar]");
        await Assertions.Expect(multi).ToHaveAttributeAsync("aria-label", "已选 2 个区块");
        await multi.Locator("[aria-label=包进分组]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > p")).ToHaveCountAsync(2);

        await page.Keyboard.PressAsync("Shift+Alt+h");
        var dialog = page.Locator("dialog.npe-sc");
        await Assertions.Expect(dialog).ToBeVisibleAsync();
        await Assertions.Expect(dialog.Locator(".np-dialog__title")).ToHaveTextAsync("快捷键");
        await Assertions.Expect(dialog).ToContainTextAsync("列表视图里");
        await dialog.Locator("button:has-text('知道了')").ClickAsync();
        await Assertions.Expect(dialog).Not.ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".npe-doc")).ToBeFocusedAsync();
    }
}
