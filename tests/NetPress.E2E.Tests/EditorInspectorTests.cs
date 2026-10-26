using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 检查器与画布套主题样式（38 第 6 周，按 E5），登录一次连着走：选中区块右栏显示它的设置、改 supports 属性画布立刻带上同样的类；
/// 分组的颜色与间距取主题预设、画布样式表来自当前主题；文档标签的统计与大纲、检查器开关。每一段新开一篇文章。
/// </summary>
public sealed class EditorInspectorTests(HostFixture host) : E2EFlow(host)
{
    private static async Task<IPage> OpenEditorAsync(AdminSession session)
    {
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await page.GotoAsync("/admin/content/post/new?editor=block");
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await canvas.ClickAsync();
        return page;
    }

    [Fact]
    public async Task 检查器跟着选中的区块走并能改属性_分组取主题预设画布立刻变_文档标签有统计与大纲()
    {
        Ready();
        await using var session = await SignInAsync();
        // 换页时放行离开确认（上一篇还有没保存的字）
        session.Page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // —— 步骤：空段落也是当前区块：头部是「段落 · 第 1 个区块」 ——
        var page = await OpenEditorAsync(session);
        var inspector = page.Locator("#np-edit-inspector .npe-insp");
        await Assertions.Expect(inspector).ToBeVisibleAsync();
        await Assertions.Expect(inspector.Locator("[role=tab]")).ToHaveTextAsync(["区块", "文档"]);
        await Assertions.Expect(inspector.Locator(".npe-insp__title strong")).ToHaveTextAsync("段落");
        await Assertions.Expect(inspector.Locator(".npe-insp__title span")).ToHaveTextAsync("第 1 个区块");

        // —— 步骤：变成标题：区块一组里出现「级别」，改成 3 画布变 h3 ——
        await page.Keyboard.TypeAsync("一节");
        await inspector.Locator("button:has-text('变换')").ClickAsync();
        await page.Locator("[role=menu] [role=menuitemradio]", new PageLocatorOptions { HasText = "标题" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("一节");
        await Assertions.Expect(inspector.Locator(".npe-insp__title strong")).ToHaveTextAsync("标题");
        var level = inspector.Locator("input[type=number]").First;
        await level.FillAsync("3");
        await level.DispatchEventAsync("input");
        await Assertions.Expect(page.Locator(".npe-doc > h3")).ToHaveTextAsync("一节");

        // —— 步骤：高级 → 锚点：画布节点拿到 id，隐藏字段里有 anchor ——
        await inspector.Locator("summary:has-text('高级')").ClickAsync();
        var anchor = inspector.Locator("input[id$='-anchor']");
        await anchor.FillAsync("intro");
        await anchor.DispatchEventAsync("input");
        await Assertions.Expect(page.Locator(".npe-doc > h3#intro")).ToHaveCountAsync(1);
        var body = await page.Locator("#np-edit-body").InputValueAsync();
        Assert.Contains("\"anchor\":\"intro\"", body, StringComparison.Ordinal);

        // —— 步骤：用斜杠菜单插一个分组，用列表视图选中它 ——
        page = await OpenEditorAsync(session);
        inspector = page.Locator("#np-edit-inspector .npe-insp");

        await page.Keyboard.TypeAsync("/分组");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Escape"); // 光标在分组里的段落：Esc 选中那个段落，再 Esc 回文字；这里按 Esc 后用列表视图选分组更稳
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Shift+Alt+o");
        var list = page.Locator(".npe-lv[role=dialog]");
        await list.Locator("[role=treeitem]").First.ClickAsync();
        await list.Locator("[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(inspector.Locator(".npe-insp__title strong")).ToHaveTextAsync("分组");

        // —— 步骤：颜色一组：调色板来自主题；点第二个圆点（第一个是「无」） ——
        var swatches = inspector.Locator("[aria-label=背景] [role=radio]");
        await Assertions.Expect(swatches.First).ToHaveAttributeAsync("aria-label", "无");
        var count = await swatches.CountAsync();
        Assert.True(count > 1, "主题应给出调色板");
        await swatches.Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("has-background has-[a-z0-9-]+-background-color"));

        // —— 步骤：间距：选一个内边距预设 ——
        var padding = inspector.Locator("select[id$='-padding']");
        var options = await padding.Locator("option").AllInnerTextsAsync();
        Assert.True(options.Count > 1, "主题应给出间距预设");
        await padding.SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("has-padding-[a-z0-9-]+"));

        // —— 步骤：画布样式表：来自当前主题，调色板的类在里面有定义 ——
        var styles = await page.EvaluateAsync<string>("() => fetch('/_np/editor/styles.css').then(r => r.text())");
        Assert.Contains(".npe-canvas .has-", styles, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas{", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("\nbody{", styles, StringComparison.Ordinal);
        var link = page.Locator("link[data-npe-canvas]");
        await Assertions.Expect(link).ToHaveAttributeAsync("href", "/_np/editor/styles.css");

        // —— 步骤：文档标签有统计与大纲，大纲点一下选中那个标题 ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("## 第一节");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("正文四个字");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("### 小节");

        inspector = page.Locator("#np-edit-inspector .npe-insp");
        await inspector.Locator("[role=tab]", new LocatorLocatorOptions { HasText = "文档" }).ClickAsync();
        await Assertions.Expect(inspector).ToContainTextAsync("区块数");
        await Assertions.Expect(inspector).ToContainTextAsync("3");
        var outline = inspector.Locator(".npe-doc-outline [aria-level]");
        await Assertions.Expect(outline).ToHaveCountAsync(2);
        await Assertions.Expect(outline.First).ToContainTextAsync("第一节");
        await outline.First.Locator("button").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("ProseMirror-selectednode"));

        // —— 步骤：开关：关掉检查器右栏就没有它，再开回来 ——
        await page.ClickAsync(".npe-bar [aria-label=检查器]");
        await Assertions.Expect(inspector).ToHaveCountAsync(0);
        await page.ClickAsync(".npe-bar [aria-label=检查器]");
        await Assertions.Expect(inspector).ToBeVisibleAsync();
    }
}
