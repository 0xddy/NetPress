using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 检查器与画布套主题样式（38 第 6 周，按 E5），登录一次连着走：选中区块右栏显示它的设置、改 supports 属性画布立刻带上同样的类；
/// 组区块的颜色与间距取主题预设、画布样式表来自当前主题；统计与大纲、设置栏开关。每一段新开一篇文章。
/// 43 起检查器搬进右侧设置栏的「区块」标签（<c>.npe-block-tab</c>），文档统计与大纲搬进左次栏「文档概览 → 大纲」。
/// </summary>
public sealed class EditorInspectorTests(HostFixture host) : E2EFlow(host)
{
    private static async Task<IPage> OpenEditorAsync(AdminSession session)
    {
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await OpenBlockEditorAsync(page);
        await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
        return page;
    }

    /// <summary>右侧设置栏的「区块」标签。</summary>
    private static async Task<ILocator> OpenBlockTabAsync(IPage page)
    {
        await page.Locator(".npe-sidebar__tabs [role=tab]", new PageLocatorOptions { HasText = "区块" }).ClickAsync();
        var panel = page.Locator(".npe-block-tab");
        await ExpectVisibleAsync(panel);
        return panel;
    }

    [Fact]
    public async Task 检查器跟着选中的区块走并能改属性_组取主题预设画布立刻变_大纲页签有统计与大纲()
    {
        Ready();
        await using var session = await SignInAsync();
        // 换页时放行离开确认（上一篇还有没保存的字）
        session.Page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // —— 步骤：空段落也是当前区块，卡片只显示区块信息 ——
        var page = await OpenEditorAsync(session);
        await Assertions.Expect(page.Locator(".npe-sidebar__tabs [role=tab]")).ToHaveTextAsync(["文章", "区块"]);
        var block = await OpenBlockTabAsync(page);
        await Assertions.Expect(block.Locator(".npe-block-card__title")).ToHaveTextAsync("段落");
        await Assertions.Expect(block.Locator(".npe-block-card__where")).ToHaveCountAsync(0);

        // —— 步骤：静态排版区的选项按钮贴右居中，标题与首行颜色控件留白，面板外框保留分隔线 ——
        var paragraphPanel = block.GetByRole(AriaRole.Region, new() { Name = "排版", Exact = true });
        var header = paragraphPanel.Locator(".npe-typography__heading");
        await Assertions.Expect(paragraphPanel.Locator("details, summary")).ToHaveCountAsync(0);
        await Assertions.Expect(header.GetByRole(AriaRole.Heading)).ToHaveTextAsync("排版");
        await ExpectVisibleAsync(header.GetByRole(AriaRole.Button, new() { Name = "排版 选项", Exact = true }));
        await ExpectVisibleAsync(paragraphPanel.Locator(".npe-typography__grid > :first-child"));
        await Assertions.Expect(header).ToHaveCSSAsync("border-bottom-width", "0px");
        await Assertions.Expect(header).ToHaveCSSAsync("margin-bottom", "16px");
        await Assertions.Expect(paragraphPanel).ToHaveCSSAsync("padding", "16px");
        await Assertions.Expect(paragraphPanel).ToHaveCSSAsync("border-top-width", "1px");
        var layout = await paragraphPanel.EvaluateAsync<JsonElement>("""
            panel => {
                const panelRect = panel.getBoundingClientRect();
                const header = panel.querySelector('.npe-typography__heading');
                const headerRect = header.getBoundingClientRect();
                const optionsRect = header.querySelector('button').getBoundingClientRect();
                const titleRange = document.createRange();
                titleRange.selectNodeContents(header.querySelector('h2'));
                const titleRect = titleRange.getBoundingClientRect();
                const controlRect = panel.querySelector('.npe-typography__grid > :first-child').getBoundingClientRect();
                return {
                    optionsRightInset: panelRect.right - optionsRect.right,
                    optionsCenterOffset: optionsRect.top + optionsRect.height / 2 - (headerRect.top + headerRect.height / 2),
                    optionsHeight: optionsRect.height,
                    headerHeight: headerRect.height,
                    titleLineHeight: header.querySelector('h2').getBoundingClientRect().height,
                    titleTextHeight: titleRect.height,
                    titleLeftInset: titleRect.left - panelRect.left,
                    titleToControlGap: controlRect.top - titleRect.bottom,
                    optionsToControlGap: controlRect.top - optionsRect.bottom,
                    controlLeftInset: controlRect.left - panelRect.left,
                    controlRightInset: panelRect.right - controlRect.right
                };
            }
            """);
        Assert.InRange(layout.GetProperty("optionsRightInset").GetDouble(), 15.5, 16.5);
        Assert.InRange(layout.GetProperty("optionsCenterOffset").GetDouble(), -0.5, 0.5);
        Assert.InRange(layout.GetProperty("titleLeftInset").GetDouble(), 15.5, 16.5);
        // WordPress 的 24px 按钮上下各负 4px，不撑高标题行；normal 行高随浏览器所用字体变化。
        // 本机 Chrome 中文标题行 19px，首项距文字底边 17px；测试 Chromium 按自身字形度量验同一关系。
        Assert.InRange(layout.GetProperty("optionsHeight").GetDouble(), 23.5, 24.5);
        var headerHeight = layout.GetProperty("headerHeight").GetDouble();
        Assert.Equal(layout.GetProperty("titleLineHeight").GetDouble(), headerHeight);
        var textGap = 16 + (headerHeight - layout.GetProperty("titleTextHeight").GetDouble()) / 2;
        Assert.InRange(layout.GetProperty("titleToControlGap").GetDouble(), textGap - 0.5, textGap + 0.5);
        var optionsGap = 16 + (headerHeight - 24) / 2;
        Assert.InRange(layout.GetProperty("optionsToControlGap").GetDouble(), optionsGap - 0.5, optionsGap + 0.5);
        Assert.InRange(layout.GetProperty("controlLeftInset").GetDouble(), 15.5, 16.5);
        Assert.InRange(layout.GetProperty("controlRightInset").GetDouble(), 15.5, 16.5);

        // —— 步骤：通过区块工具栏变换成二级标题，再改成三级标题 ——
        await page.Keyboard.TypeAsync("一节");
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".npe-wbt__switcher button").ClickAsync();
        await page.Locator("[role=menu] [role=menuitemradio]", new PageLocatorOptions { HasText = "标题" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("一节");
        await Assertions.Expect(block.Locator(".npe-block-card__title")).ToHaveTextAsync("二级标题");
        await page.Locator(".npe-wbt__switcher button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "三级标题", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h3")).ToHaveTextAsync("一节");

        // —— 步骤：高级 → 锚点：画布节点拿到 id，存下来的区块树里有 anchor ——
        await block.Locator("summary:has-text('高级')").ClickAsync();
        var anchor = block.Locator("input[id$='-anchor']");
        await anchor.FillAsync("intro");
        await anchor.DispatchEventAsync("input");
        await Assertions.Expect(page.Locator(".npe-doc > h3#intro")).ToHaveCountAsync(1);
        await SaveDraftAsync(page);
        Assert.Contains("\"anchor\":\"intro\"", await FetchBodyAsync(page, ContentIdOf(page.Url)), StringComparison.Ordinal);

        // —— 步骤：用斜杠菜单插一个组区块，用文档概览的列表视图选中它 ——
        page = await OpenEditorAsync(session);

        await page.Keyboard.TypeAsync("/组");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveCountAsync(1);
        await PressEditorAccessKeyAsync(page, "KeyO");
        var list = page.Locator(".npe-lv");
        await ExpectVisibleAsync(list);
        await list.Locator(".npe-lv__button").First.ClickAsync();
        await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(list).ToHaveCountAsync(0);
        block = await OpenBlockTabAsync(page);
        await Assertions.Expect(block.Locator(".npe-block-card__title")).ToHaveTextAsync("组");

        // —— 步骤：背景区域打开颜色弹层，主题预设使用 listbox 与 option ——
        await block.GetByRole(AriaRole.Region, new() { Name = "背景", Exact = true })
            .GetByRole(AriaRole.Button, new() { Name = "颜色", Exact = true }).ClickAsync();
        var colorPopup = page.GetByRole(AriaRole.Listbox, new() { Name = "自定义颜色选择器", Exact = true });
        var swatches = colorPopup.GetByRole(AriaRole.Option);
        await Assertions.Expect(colorPopup.Locator("[aria-selected=true]")).ToHaveCountAsync(0);
        var count = await swatches.CountAsync();
        Assert.True(count > 0, "主题应给出调色板");
        await swatches.First.ClickAsync();
        await Assertions.Expect(swatches.First).ToHaveAttributeAsync("aria-selected", "true");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveClassAsync(new Regex("has-background has-[a-z0-9-]+-background-color"));
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(colorPopup).ToHaveCountAsync(0);

        // —— 步骤：尺寸面板按轴向选择内边距预设 ——
        var padding = block.GetByRole(AriaRole.Slider, new() { Name = "垂直 内边距", Exact = true });
        await padding.PressAsync("ArrowRight");
        await Assertions.Expect(padding).ToHaveAttributeAsync("aria-valuetext", "最小");
        await padding.PressAsync("ArrowRight");
        await Assertions.Expect(padding).ToHaveAttributeAsync("aria-valuetext", "Tiny");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveClassAsync(new Regex("has-padding-top-20 has-padding-bottom-20"));

        // —— 步骤：画布样式表：来自当前主题，调色板的类在里面有定义 ——
        var styles = await page.EvaluateAsync<string>("() => fetch('/_np/editor/styles.css').then(r => r.text())");
        Assert.Contains(".npe-canvas .has-", styles, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas{", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("\nbody{", styles, StringComparison.Ordinal);
        var link = page.Locator("link[data-npe-canvas]");
        await Assertions.Expect(link).ToHaveAttributeAsync("href", "/_np/editor/styles.css");

        // —— 步骤：文档概览的「大纲」页签有统计与标题大纲，点一项选中那个标题 ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("## 第一节");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("正文四个字");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("### 小节");

        await page.ClickAsync(".npe-header__overview-toggle");
        await page.Locator(".npe-list-view-panel [role=tab]", new PageLocatorOptions { HasText = "大纲" }).ClickAsync();
        var outline = page.Locator(".npe-lvo");
        await ExpectVisibleAsync(outline);
        await Assertions.Expect(outline.Locator(".npe-lvo__stats")).ToContainTextAsync("字数");
        await Assertions.Expect(outline.Locator(".npe-lvo__stats")).ToContainTextAsync("阅读时间");
        var entries = outline.Locator(".npe-lvo__item");
        await Assertions.Expect(entries).ToHaveCountAsync(2);
        await Assertions.Expect(entries.First).ToContainTextAsync("第一节");
        await entries.First.Locator("button").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));

        // —— 步骤：开关：关掉设置栏右边就没有它，再开回来 ——
        await page.ClickAsync(".npe-header__sidebar-toggle");
        await Assertions.Expect(page.Locator(".npe-app__sidebar")).ToHaveCountAsync(0);
        await page.ClickAsync(".npe-header__sidebar-toggle");
        await ExpectVisibleAsync(page.Locator(".npe-app__sidebar"));
    }
}
