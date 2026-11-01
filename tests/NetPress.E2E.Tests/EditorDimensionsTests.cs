using System.Text.Json.Nodes;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>一个真实浏览器场景贯通最小尺寸、单位、重置、绑定、样式复制与发布。</summary>
public sealed class EditorDimensionsTests(HostFixture host) : E2EFlow(host)
{
    private const string Fixture = """
        {"v":1,"blocks":[
          {"id":"dim00001","type":"core/group","name":"尺寸来源","v":3,"attrs":{"anchor":"minimum-source","future":{"keep":42}},"children":[{"id":"dim00011","type":"core/paragraph","attrs":{"text":"最小尺寸来源正文。"},"children":[]}]},
          {"id":"dim00002","type":"core/group","name":"尺寸目标","attrs":{"anchor":"minimum-target","minHeight":"20px","minWidth":"25%","future":{"target":true}},"children":[{"id":"dim00012","type":"core/paragraph","attrs":{"text":"目标正文保持。"},"children":[]}]},
          {"id":"dim00003","type":"core/paragraph","name":"未支持尺寸","attrs":{"text":"未支持尺寸的正文。","minHeight":"700px","minWidth":"30vw","future":{"unsupported":true}},"children":[]},
          {"id":"dim00004","type":"core/group","name":"绑定宽度","bindings":{"minWidth":{"source":"future/size","args":{"keep":true}}},"attrs":{"anchor":"minimum-bound","minHeight":"15px","minWidth":"40px","lock":{"move":true},"future":{"bound":true}},"children":[{"id":"dim00014","type":"core/paragraph","attrs":{"text":"绑定宽度的正文。"},"children":[]}]},
          {"id":"dim00005","type":"core/group","name":"未知尺寸","attrs":{"anchor":"minimum-unknown","minHeight":"calc(100% - 1px)","future":{"unknown":true}},"children":[{"id":"dim00015","type":"core/paragraph","attrs":{"text":"未知尺寸原样保存。"},"children":[]}]}
        ]}
        """;

    [Fact]
    public async Task 最小尺寸的单位重置和复制遵守能力与绑定_保存重开发布一致()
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
        Console.WriteLine("[block-minimum-dimensions Chrome] " + browser.Version);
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

    private async Task RunScenarioAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "最小尺寸验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Keyboard.PressAsync("Control+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var expected = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Fixture), expected), $"初次保存的正文：{expected}");
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);

        // 可选尺寸初始隐藏；展开与空值切单位不写正文。
        await Assertions.Expect(Number(page, "最小高度")).ToHaveCountAsync(0);
        await ToggleAsync(page, "显示 最小高度");
        await ToggleAsync(page, "显示 最小宽度");
        await Assertions.Expect(Slider(page, "最小高度")).ToHaveAttributeAsync("max", "1000");
        Assert.True(string.IsNullOrEmpty(await Number(page, "最小高度").GetAttributeAsync("max")));
        await Unit(page, "最小高度").SelectOptionAsync("em");
        await Assertions.Expect(Slider(page, "最小高度")).ToHaveAttributeAsync("max", "50");
        await Assertions.Expect(Number(page, "最小高度")).ToHaveAttributeAsync("step", "0.01");
        await SaveAndAssertAsync(page, id, expected);

        // 输入可超过滑块上限，切单位保留数字，明确的零也保留在正文中。
        await Number(page, "最小高度").FillAsync("60");
        await Unit(page, "最小高度").SelectOptionAsync("px");
        await Assertions.Expect(Number(page, "最小高度")).ToHaveValueAsync("60");
        await Number(page, "最小高度").FillAsync("0");
        Attrs(expected, 0)["minHeight"] = "0px";
        await SaveAndAssertAsync(page, id, expected);
        await Number(page, "最小高度").FillAsync("320");
        await Unit(page, "最小宽度").SelectOptionAsync("%");
        await Number(page, "最小宽度").FillAsync("75");
        Attrs(expected, 0)["minHeight"] = "320px";
        Attrs(expected, 0)["minWidth"] = "75%";
        await Assertions.Expect(page.Locator(".npe-doc #minimum-source")).ToHaveCSSAsync("min-height", "320px");
        await Assertions.Expect(page.Locator(".npe-doc #minimum-source")).ToHaveCSSAsync("min-width", "75%");
        await SaveAndAssertAsync(page, id, expected);
        await ScreenshotAsync(page, "01-controls");
        await ScanAsync(page, "01-controls");

        // 重置是单独一步撤销；组默认的间距控件仍可见。
        await ToggleAsync(page, "隐藏并重置 最小高度");
        var reset = expected.DeepClone();
        Attrs(reset, 0).Remove("minHeight");
        await SaveAndAssertAsync(page, id, reset);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        Attrs(reset, 0).Remove("minWidth");
        await Assertions.Expect(Number(page, "最小高度")).ToHaveCountAsync(0);
        await Assertions.Expect(Number(page, "最小宽度")).ToHaveCountAsync(0);
        await Assertions.Expect(Panel(page).GetByRole(AriaRole.Group, new() { Name = "内边距", Exact = true })).ToBeVisibleAsync();
        await SaveAndAssertAsync(page, id, reset);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);

        await Row(page, 0).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "复制样式", Exact = true }).ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await page.Keyboard.PressAsync("Escape");
        await SelectAsync(page, 1);
        await page.Keyboard.PressAsync("Control+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 组。");
        Attrs(expected, 1)["minHeight"] = "320px";
        Attrs(expected, 1)["minWidth"] = "75%";
        await SaveAndAssertAsync(page, id, expected);

        await SelectAsync(page, 3);
        await Assertions.Expect(Number(page, "最小宽度")).ToBeDisabledAsync();
        await page.Keyboard.PressAsync("Control+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 组。");
        Attrs(expected, 3)["minHeight"] = "320px";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(Number(page, "最小宽度")).ToHaveValueAsync("40");

        // 不支持尺寸的区块不出现对应入口；未来表达式只保留，不当作 CSS 执行。
        await SelectAsync(page, 2);
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 最小高度", Exact = true })).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Escape");
        await SelectAsync(page, 4);
        Assert.DoesNotContain("min-height", await page.Locator(".npe-doc #minimum-unknown").GetAttributeAsync("style") ?? "", StringComparison.Ordinal);
        await SaveAndAssertAsync(page, id, expected);
        await page.ReloadAsync();
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);
        await Assertions.Expect(Number(page, "最小高度")).ToHaveValueAsync("320");
        await Assertions.Expect(Number(page, "最小宽度")).ToHaveValueAsync("75");
        await Assertions.Expect(Unit(page, "最小宽度")).ToHaveValueAsync("%");
        await SaveAndAssertAsync(page, id, expected);
        await ScreenshotAsync(page, "02-reopened");
        await ScanAsync(page, "02-reopened");
        await PublishAsync(page);
        await Assertions.Expect(page.Locator(".npe-c-snackbar__dismiss").Filter(new() { HasText = "草稿已保存。" })).ToHaveCountAsync(0);

        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
        var front = await guest.NewPageAsync();
        var response = await front.GotoAsync(await PermalinkAsync(page, id));
        Assert.NotNull(response);
        Assert.True(response.Ok);
        foreach (var selector in new[] { "#minimum-source", "#minimum-target", "#minimum-bound" })
            await Assertions.Expect(front.Locator(selector)).ToHaveCSSAsync("min-height", "320px");
        await Assertions.Expect(front.Locator("#minimum-target")).ToHaveCSSAsync("min-width", "75%");
        await Assertions.Expect(front.Locator("#minimum-bound")).ToHaveCSSAsync("min-width", "40px");
        await Assertions.Expect(front.Locator("#minimum-target")).ToHaveTextAsync("目标正文保持。");
        Assert.DoesNotContain("min-height", await front.Locator("#minimum-unknown").GetAttributeAsync("style") ?? "", StringComparison.Ordinal);
        await ScreenshotAsync(front, "03-published");
        await ScanAsync(front, "03-published");
    }

    private static ILocator Panel(IPage page) => page.Locator(".npe-dimensions");
    private static ILocator Number(IPage page, string name) => Panel(page).GetByRole(AriaRole.Spinbutton, new() { Name = name, Exact = true });
    private static ILocator Slider(IPage page, string name) => Panel(page).GetByRole(AriaRole.Slider, new() { Name = name, Exact = true });
    private static ILocator Unit(IPage page, string name) => Panel(page).GetByRole(AriaRole.Group, new() { Name = name, Exact = true }).GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true });
    private static ILocator Row(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);
    private static Task SelectAsync(IPage page, int index) => Row(page, index).Locator(".npe-lv__button").ClickAsync();
    private static JsonObject Attrs(JsonNode tree, int index) => tree["blocks"]![index]!["attrs"]!.AsObject();
    private static Task UndoAsync(IPage page) => page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    private static async Task ToggleAsync(IPage page, string name)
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
        await Assertions.Expect(page.Locator(".npe-c-snackbar__dismiss").Filter(new() { HasText = "草稿已保存。" })).ToHaveCountAsync(1);
        var actual = JsonNode.Parse(await FetchBodyAsync(page, id));
        Assert.True(JsonNode.DeepEquals(expected, actual), $"预期 {expected.ToJsonString()}{Environment.NewLine}实际 {actual}");
    }

    private static async Task ScreenshotAsync(IPage page, string name)
    {
        var directory = Path.Combine(RepoPaths.Artifacts, "block-minimum-dimensions");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, name + ".png"), Animations = ScreenshotAnimations.Disabled });
    }

    private static async Task ScanAsync(IPage page, string name)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        Console.WriteLine($"{name} axe serious/critical {severe.Length}");
        Assert.Empty(severe);
    }
}
