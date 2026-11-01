using System.Text.Json.Nodes;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>真实浏览器串联四边间距、主题预设、旧正文与发布。</summary>
public sealed class EditorSpacingTests(HostFixture host) : E2EFlow(host)
{
    private const string Fixture = """
        {"v":1,"blocks":[
          {"id":"space001","type":"core/paragraph","name":"间距来源","v":3,"attrs":{"text":"四边间距正文。","className":"spacing-source","future":{"keep":42}}},
          {"id":"space002","type":"core/heading","name":"间距目标","attrs":{"text":"保留目标标题","level":2,"anchor":"spacing-heading","padding":"40","future":{"heading":true}}},
          {"id":"space003","type":"core/group","name":"旧整体间距","attrs":{"padding":"40","paddingTop":"20","className":"spacing-group","future":{"group":true}},"children":[{"id":"space004","type":"core/paragraph","attrs":{"text":"组内正文保持。"}}]},
          {"id":"space005","type":"core/paragraph","name":"未知间距","attrs":{"text":"未知预设保留","paddingTop":"future-size","future":{"unknown":true}}},
          {"id":"space006","type":"core/separator","attrs":{"customPaddingTop":"17px","future":{"unsupported":true}}}
        ]}
        """;

    [Fact]
    public async Task 四边间距支持关联预设单位与复制_保存重开和前台一致()
    {
        Ready();
        await using var login = await SignInAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            StorageState = await login.Context.StorageStateAsync(),
            ViewportSize = new() { Width = 1440, Height = 1100 },
            Locale = "zh-CN",
            Permissions = ["clipboard-read", "clipboard-write"],
        });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        Console.WriteLine("[block-spacing Chrome] " + browser.Version);
        try
        {
            await RunScenarioAsync(page, browser);
        }
        catch
        {
            await ScreenshotAsync(page, "failure");
            throw;
        }
    }

    /// <summary>所有写入通过可见编辑器完成，REST 仅观察完整保存结果。</summary>
    private async Task RunScenarioAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "四边间距验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Keyboard.PressAsync("Control+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var expected = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);
        var paragraph = page.Locator(".npe-doc > p.spacing-source");

        // 展开、合并/拆开和模式切换只改变面板，不创建间距属性。
        await Assertions.Expect(Panel(page).GetByText("当前全部选项已隐藏", new() { Exact = true })).ToBeVisibleAsync();
        await ToggleOptionAsync(page, "显示 内边距");
        await ToggleOptionAsync(page, "显示 外边距");
        await Assertions.Expect(Slider(page, "垂直 内边距")).ToHaveAttributeAsync("aria-valuetext", "无");
        await Group(page, "内边距").GetByRole(AriaRole.Button, new() { Name = "各边分别调整", Exact = true }).ClickAsync();
        await Assertions.Expect(Slider(page, "顶部 内边距")).ToBeVisibleAsync();
        await Group(page, "内边距").GetByRole(AriaRole.Button, new() { Name = "各边统一调整", Exact = true }).ClickAsync();
        await SetCustomAsync(page, "垂直 内边距");
        await RowOf(page, "垂直 内边距").GetByRole(AriaRole.Button, new() { Name = "使用预设", Exact = true }).ClickAsync();
        await SaveAndAssertAsync(page, id, expected);
        await ScreenshotAsync(page, "01-axial");
        await ScanAsync(page, "01-axial");

        await SetCustomAsync(page, "垂直 内边距");
        await Number(page, "垂直 内边距").FillAsync("24");
        Attrs(expected, 0)["customPaddingTop"] = "24px";
        Attrs(expected, 0)["customPaddingBottom"] = "24px";
        await Assertions.Expect(paragraph).ToHaveCSSAsync("padding-top", "24px");
        await Assertions.Expect(paragraph).ToHaveCSSAsync("padding-bottom", "24px");
        await Group(page, "内边距").GetByRole(AriaRole.Button, new() { Name = "各边分别调整", Exact = true }).ClickAsync();
        await SetCustomAsync(page, "左 内边距");
        var leftUnit = RowOf(page, "左 内边距").GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true });
        await leftUnit.SelectOptionAsync("rem");
        await Number(page, "左 内边距").FillAsync("1.25");
        Attrs(expected, 0)["customPaddingLeft"] = "1.25rem";
        await Slider(page, "右 内边距").PressAsync("ArrowRight");
        Attrs(expected, 0)["paddingRight"] = "10";
        await SetCustomAsync(page, "垂直 外边距");
        await Number(page, "垂直 外边距").FillAsync("-12");
        Attrs(expected, 0)["customMarginTop"] = "-12px";
        Attrs(expected, 0)["customMarginBottom"] = "-12px";
        await Slider(page, "水平 外边距").PressAsync("ArrowRight");
        await Slider(page, "水平 外边距").PressAsync("Home");
        Attrs(expected, 0)["customMarginLeft"] = "0";
        Attrs(expected, 0)["customMarginRight"] = "0";
        await SaveAndAssertAsync(page, id, expected);
        await ScreenshotAsync(page, "02-separated");
        await ScanAsync(page, "02-separated");

        // 旧整体与独立边并存时，独立边优先，与主题预设的声明顺序无关。
        await SelectAsync(page, 2);
        var group = page.Locator(".npe-doc > .spacing-group");
        await Assertions.Expect(group).ToHaveCSSAsync("padding-top", "12px");
        await Assertions.Expect(group).ToHaveCSSAsync("padding-bottom", "24px");
        await SetCustomAsync(page, "顶部 内边距");
        await RowOf(page, "顶部 内边距").GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true }).SelectOptionAsync("px");
        await Number(page, "顶部 内边距").FillAsync("17");
        Attrs(expected, 2).Remove("padding");
        Attrs(expected, 2).Remove("paddingTop");
        Attrs(expected, 2)["customPaddingTop"] = "17px";
        foreach (var name in new[] { "paddingBottom", "paddingLeft", "paddingRight" })
            Attrs(expected, 2)[name] = "40";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(group).ToHaveCSSAsync("padding-top", "17px");
        await Assertions.Expect(group).ToHaveCSSAsync("padding-left", "24px");
        await Assertions.Expect(Slider(page, "垂直 外边距")).ToBeVisibleAsync();
        await Assertions.Expect(Slider(page, "水平 外边距")).ToHaveCountAsync(0);
        // WordPress 组的默认项不能隐藏；重置只清空数值，仍显示控件。
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "外边距", Exact = true })).ToBeDisabledAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置 内边距", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "内边距", Exact = true })).ToBeDisabledAsync();
        await Assertions.Expect(Group(page, "内边距")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        var resetGroup = expected.DeepClone();
        foreach (var name in new[] { "customPaddingTop", "paddingBottom", "paddingLeft", "paddingRight" })
            Attrs(resetGroup, 2).Remove(name);
        await SaveAndAssertAsync(page, id, resetGroup);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);

        await SelectAsync(page, 3);
        await Assertions.Expect(Panel(page)).ToBeVisibleAsync();
        await SelectAsync(page, 4);
        await Assertions.Expect(Panel(page)).ToHaveCountAsync(0);
        await SaveAndAssertAsync(page, id, expected);

        // 隐藏并重置与重置全部分别清理对应字段，撤销回到原值。
        await SelectAsync(page, 0);
        var beforeReset = expected.DeepClone();
        await ToggleOptionAsync(page, "隐藏并重置 外边距");
        foreach (var name in new[] { "customMarginTop", "customMarginBottom", "customMarginLeft", "customMarginRight" })
            Attrs(expected, 0).Remove(name);
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        expected = beforeReset;
        await SaveAndAssertAsync(page, id, expected);
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        var resetAll = expected.DeepClone();
        foreach (var name in Attrs(resetAll, 0).Select(static pair => pair.Key).Where(static name => name.Contains("Padding", StringComparison.Ordinal) || name.Contains("Margin", StringComparison.Ordinal) || name.StartsWith("padding", StringComparison.Ordinal) || name.StartsWith("margin", StringComparison.Ordinal)).ToArray())
            Attrs(resetAll, 0).Remove(name);
        await SaveAndAssertAsync(page, id, resetAll);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);

        await ListRow(page, 0).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "复制样式", Exact = true }).ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await page.Keyboard.PressAsync("Escape");
        var beforePaste = expected.DeepClone();
        await SelectAsync(page, 1);
        await page.Keyboard.PressAsync("Control+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 标题。");
        Attrs(expected, 1).Remove("padding");
        foreach (var name in new[] { "customPaddingTop", "customPaddingBottom", "customPaddingLeft", "paddingRight", "customMarginTop", "customMarginBottom", "customMarginLeft", "customMarginRight", "className" })
            Attrs(expected, 1)[name] = Attrs(expected, 0)[name]!.DeepClone();
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, beforePaste);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true }).ClickAsync();
        await SaveAndAssertAsync(page, id, expected);
        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);
        await Assertions.Expect(Number(page, "左 内边距")).ToHaveValueAsync("1.25");
        await Assertions.Expect(Number(page, "垂直 外边距")).ToHaveValueAsync("-12");
        await ScreenshotAsync(page, "03-reopened");
        await ScanAsync(page, "03-reopened");
        await PublishAsync(page);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));

        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
        var front = await guest.NewPageAsync();
        await front.GotoAsync(await PermalinkAsync(page, id));
        foreach (var block in new[] { front.Locator("p.spacing-source"), front.Locator("#spacing-heading") })
        {
            await Assertions.Expect(block).ToHaveCSSAsync("padding-top", "24px");
            await Assertions.Expect(block).ToHaveCSSAsync("padding-bottom", "24px");
            await Assertions.Expect(block).ToHaveCSSAsync("padding-left", "20px");
            await Assertions.Expect(block).ToHaveCSSAsync("padding-right", "8px");
            await Assertions.Expect(block).ToHaveCSSAsync("margin-top", "-12px");
            await Assertions.Expect(block).ToHaveCSSAsync("margin-left", "0px");
        }
        await Assertions.Expect(front.Locator(".spacing-group")).ToHaveCSSAsync("padding-top", "17px");
        await Assertions.Expect(front.Locator("#spacing-heading")).ToHaveTextAsync("保留目标标题");
        await ScreenshotAsync(front, "04-published");
        await ScanAsync(front, "04-published");
    }

    private static ILocator Panel(IPage page) => page.Locator(".npe-dimensions");
    private static ILocator Group(IPage page, string name) => Panel(page).GetByRole(AriaRole.Group, new() { Name = name, Exact = true });
    private static ILocator Slider(IPage page, string name) => Panel(page).GetByRole(AriaRole.Slider, new() { Name = name, Exact = true });
    private static ILocator Number(IPage page, string name) => Panel(page).GetByRole(AriaRole.Spinbutton, new() { Name = name, Exact = true });
    private static ILocator RowOf(IPage page, string name) => Panel(page).Locator(".npe-spacing-row").Filter(new() { Has = page.GetByRole(AriaRole.Slider, new() { Name = name, Exact = true }) });
    private static ILocator ListRow(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);
    private static Task SelectAsync(IPage page, int index) => ListRow(page, index).Locator(".npe-lv__button").ClickAsync();
    private static JsonObject Attrs(JsonNode tree, int index) => tree["blocks"]![index]!["attrs"]!.AsObject();
    private static Task SetCustomAsync(IPage page, string name) => RowOf(page, name).GetByRole(AriaRole.Button, new() { Name = "设置自定义值", Exact = true }).ClickAsync();
    private static Task UndoAsync(IPage page) => page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    private static async Task ToggleOptionAsync(IPage page, string name)
    {
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = name, Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
    }

    private static async Task OpenPanelsAsync(IPage page)
    {
        foreach (var selector in new[] { ".npe-header__overview-toggle", ".npe-header__sidebar-toggle" })
        {
            var toggle = page.Locator(selector);
            if (await toggle.GetAttributeAsync("aria-expanded") != "true")
                await toggle.ClickAsync();
        }
        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
    }

    private static async Task SaveAndAssertAsync(IPage page, long id, JsonNode expected)
    {
        var response = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("Control+KeyS"),
            response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
        Assert.True(response.Ok, await response.TextAsync());
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        var actual = JsonNode.Parse(await FetchBodyAsync(page, id));
        Assert.True(JsonNode.DeepEquals(expected, actual), $"预期 {expected.ToJsonString()}{Environment.NewLine}实际 {actual}");
    }

    private static async Task ScreenshotAsync(IPage page, string name)
    {
        var directory = Path.Combine(RepoPaths.Artifacts, "block-spacing");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, name + ".png"), Animations = ScreenshotAnimations.Disabled });
    }

    private static async Task ScanAsync(IPage page, string name)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        Console.WriteLine($"{name} axe serious/critical {severe.Length}" + Environment.NewLine + string.Join(Environment.NewLine, severe.Select(violation => violation.Id + ": " + string.Join("; ", violation.Nodes.Select(static node => node.Html)))));
        Assert.Empty(severe);
    }
}
