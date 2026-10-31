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

        // —— 步骤：展开面板的箭头贴右居中，标题与首个控件留白，面板外框保留分隔线 ——
        var paragraphPanel = block.Locator("details.npe-insp__box").First;
        var summary = paragraphPanel.Locator("summary");
        await Assertions.Expect(paragraphPanel).ToHaveAttributeAsync("open", "");
        await Assertions.Expect(summary).ToHaveTextAsync("排版");
        await ExpectVisibleAsync(paragraphPanel.Locator(".np-box__body > .np-field").First);
        await Assertions.Expect(summary).ToHaveCSSAsync("border-bottom-color", "rgba(0, 0, 0, 0)");
        await Assertions.Expect(summary).ToHaveCSSAsync("padding-bottom", "16px");
        await Assertions.Expect(paragraphPanel).ToHaveCSSAsync("border-top-width", "1px");
        var layout = await paragraphPanel.EvaluateAsync<JsonElement>("""
            panel => {
                const summary = panel.querySelector('summary');
                const summaryRect = summary.getBoundingClientRect();
                const chevronRect = summary.querySelector('.np-box__chev').getBoundingClientRect();
                const titleRange = document.createRange();
                titleRange.selectNodeContents(summary.firstChild);
                const titleRect = titleRange.getBoundingClientRect();
                const controlRect = panel.querySelector('.np-box__body > .np-field').getBoundingClientRect();
                return {
                    chevronRightInset: summaryRect.right - chevronRect.right,
                    chevronCenterOffset: chevronRect.top + chevronRect.height / 2 - (summaryRect.top + summaryRect.height / 2),
                    titleLeftInset: titleRect.left - summaryRect.left,
                    titleToControlGap: controlRect.top - titleRect.bottom,
                    chevronToControlGap: controlRect.top - chevronRect.bottom,
                    controlLeftInset: controlRect.left - summaryRect.left,
                    controlRightInset: summaryRect.right - controlRect.right
                };
            }
            """);
        // WP 标题按钮包含 1px 透明边框，内容在 16px 内边距以内。
        Assert.InRange(layout.GetProperty("chevronRightInset").GetDouble(), 16.5, 17.5);
        Assert.InRange(layout.GetProperty("chevronCenterOffset").GetDouble(), -0.5, 0.5);
        Assert.InRange(layout.GetProperty("titleLeftInset").GetDouble(), 16.5, 17.5);
        // 文本矩形受字体度量影响，允许行框内的少量差异。
        Assert.InRange(layout.GetProperty("titleToControlGap").GetDouble(), 15, 24);
        Assert.InRange(layout.GetProperty("chevronToControlGap").GetDouble(), 15, 24);
        Assert.InRange(layout.GetProperty("controlLeftInset").GetDouble(), 15.5, 16.5);
        Assert.InRange(layout.GetProperty("controlRightInset").GetDouble(), 15.5, 16.5);

        // —— 步骤：变成标题（区块工具栏的切换器）：区块一组里出现「级别」，改成 3 画布变 h3 ——
        await page.Keyboard.TypeAsync("一节");
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".npe-wbt__switcher button").ClickAsync();
        await page.Locator("[role=menu] [role=menuitemradio]", new PageLocatorOptions { HasText = "标题" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("一节");
        await Assertions.Expect(block.Locator(".npe-block-card__title")).ToHaveTextAsync("标题");
        var level = block.Locator("input[type=number]").First;
        await level.FillAsync("3");
        await level.DispatchEventAsync("input");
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
        await page.Keyboard.PressAsync("Shift+Alt+o");
        var list = page.Locator(".npe-lv");
        await ExpectVisibleAsync(list);
        await list.Locator(".npe-lv__button").First.ClickAsync();
        await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(list).ToHaveCountAsync(0);
        block = await OpenBlockTabAsync(page);
        await Assertions.Expect(block.Locator(".npe-block-card__title")).ToHaveTextAsync("组");

        // —— 步骤：颜色一组：调色板来自主题；点第二个圆点（第一个是「无」） ——
        var swatches = block.Locator("[aria-label=背景] [role=radio]");
        await Assertions.Expect(swatches.First).ToHaveAttributeAsync("aria-label", "无");
        var count = await swatches.CountAsync();
        Assert.True(count > 1, "主题应给出调色板");
        await swatches.Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveClassAsync(new Regex("has-background has-[a-z0-9-]+-background-color"));

        // —— 步骤：间距：选一个内边距预设 ——
        var padding = block.Locator("select[id$='-padding']");
        var options = await padding.Locator("option").AllInnerTextsAsync();
        Assert.True(options.Count > 1, "主题应给出间距预设");
        await padding.SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveClassAsync(new Regex("has-padding-[a-z0-9-]+"));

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
