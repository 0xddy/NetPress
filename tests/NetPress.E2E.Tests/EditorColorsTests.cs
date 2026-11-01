using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>真实浏览器串联主题颜色、自由取色、透明度、样式复制和发布。</summary>
public sealed class EditorColorsTests(HostFixture host) : E2EFlow(host)
{
    private const string Fixture = """
        {"v":1,"blocks":[
          {"id":"color001","type":"core/paragraph","name":"颜色来源","v":3,"attrs":{"text":"颜色正文与<strong>强调</strong>。","className":"colors-source","fontWeight":"600","future":{"keep":42}}},
          {"id":"color002","type":"core/heading","name":"颜色目标","attrs":{"text":"保留目标标题","level":2,"anchor":"colors-heading","textColor":"primary","customFontSize":"24px","future":{"heading":true}}},
          {"id":"color003","type":"core/paragraph","name":"未知预设","attrs":{"text":"未知预设保留","textColor":"future-ink","customTextColor":"#ff0000","future":{"unknown":true}}},
          {"id":"color004","type":"core/separator","attrs":{"customTextColor":"#123456","future":{"unsupported":true}}}
        ]}
        """;

    [Fact]
    public async Task 颜色取色器支持预设透明度键盘与复制_保存重开和前台一致()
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
        Console.WriteLine("[block-colors Chrome] " + browser.Version);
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

    /// <summary>只通过可见编辑器写入；REST 与 DOM 用于观察结果。</summary>
    private async Task RunScenarioAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "自定义颜色验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Keyboard.PressAsync("Control+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var expected = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);
        var paragraph = page.Locator(".npe-doc > p.colors-source");

        // 第一次打开默认显示白色，不把默认值写进文章。
        await OpenColorAsync(page, "排版");
        await Assertions.Expect(page.GetByText("未选择颜色", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "颜色", Exact = true }).GetByRole(AriaRole.Heading, new() { Name = "主题", Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(Palette(page).Locator("[aria-selected=true]")).ToHaveCountAsync(0);
        var paletteSize = await CustomButton(page).EvaluateAsync<JsonElement>("element => ({card:element.getBoundingClientRect().height,panel:element.closest('.npe-c-popover__content').getBoundingClientRect().width,headers:element.closest('.npe-c-popover__content').querySelectorAll('.npe-c-popover__header').length})");
        Assert.Equal(64d, paletteSize.GetProperty("card").GetDouble(), 2);
        Assert.Equal(260d, paletteSize.GetProperty("panel").GetDouble(), 2);
        Assert.Equal(0, paletteSize.GetProperty("headers").GetInt32());
        await ScreenshotAsync(page, "01-palette");
        await CustomButton(page).ClickAsync();
        await Assertions.Expect(Format(page)).ToHaveValueAsync("hex");
        await Assertions.Expect(Hex(page)).ToHaveValueAsync("FFFFFF");
        await Assertions.Expect(page.GetByRole(AriaRole.Slider, new() { Name = "Color", Exact = true })).ToBeFocusedAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Slider, new() { Name = "Color", Exact = true })).ToHaveCSSAsync("box-shadow", "none");
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(Hex(page)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(page.GetByRole(AriaRole.Slider, new() { Name = "Color", Exact = true })).ToBeFocusedAsync();
        var pickerWidth = await Format(page).EvaluateAsync<double>("element => element.closest('.npe-c-popover__content').getBoundingClientRect().width");
        Assert.Equal(216d, pickerWidth, 2);
        Assert.Equal("visible", await Format(page).EvaluateAsync<string>("element => getComputedStyle(element.closest('.npe-c-popover__content')).overflow"));
        await ScanAsync(page, "02-picker");
        await ScreenshotAsync(page, "02-picker");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Format(page)).ToHaveCountAsync(0);
        await Assertions.Expect(CustomButton(page)).ToBeFocusedAsync();
        await Assertions.Expect(Palette(page)).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await SaveAndAssertAsync(page, id, expected);

        // Hex、RGB、HSL 和 Alpha 编辑同一颜色；格式切换和复制不改变文章。
        await OpenPickerAsync(page, "排版");
        // 指针移出轨道仍被捕获；黑色保留潜在色相，随后向上键可以恢复该色相。
        var dragHue = page.GetByRole(AriaRole.Slider, new() { Name = "Hue", Exact = true });
        var hueBounds = await dragHue.BoundingBoxAsync();
        Assert.NotNull(hueBounds);
        await page.Mouse.MoveAsync(hueBounds.X + hueBounds.Width / 2, hueBounds.Y + hueBounds.Height / 2);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(hueBounds.X + hueBounds.Width + 30, hueBounds.Y + hueBounds.Height / 2);
        await page.Mouse.UpAsync();
        await Assertions.Expect(dragHue).ToHaveAttributeAsync("aria-valuenow", "360");
        await dragHue.PressAsync("ArrowLeft");
        var plane = page.GetByRole(AriaRole.Slider, new() { Name = "Color", Exact = true });
        var planeBounds = await plane.BoundingBoxAsync();
        Assert.NotNull(planeBounds);
        await page.Mouse.MoveAsync(planeBounds.X + planeBounds.Width / 2, planeBounds.Y + planeBounds.Height / 2);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(planeBounds.X + planeBounds.Width + 30, planeBounds.Y + planeBounds.Height + 30);
        await page.Mouse.UpAsync();
        await Assertions.Expect(plane).ToHaveAttributeAsync("aria-valuetext", "Saturation 100%, Brightness 0%");
        await plane.PressAsync("ArrowUp");
        await Assertions.Expect(Hex(page)).ToHaveValueAsync("0D0004");
        await Hex(page).FillAsync("204060");
        await Assertions.Expect(paragraph).ToHaveCSSAsync("color", "rgb(32, 64, 96)");
        await SetFormatAsync(page, "rgb");
        await Assertions.Expect(Number(page, "Red")).ToHaveValueAsync("32");
        await Number(page, "Green").FillAsync("255");
        await Number(page, "Blue").FillAsync("255");
        await Number(page, "Alpha").FillAsync("50");
        await SetFormatAsync(page, "hex");
        await Assertions.Expect(Hex(page)).ToHaveValueAsync("20FFFF80");
        await page.GetByRole(AriaRole.Button, new() { Name = "复制", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "已复制！", Exact = true })).ToBeVisibleAsync();
        Assert.Equal("#20ffff80", await page.EvaluateAsync<string>("() => navigator.clipboard.readText()"));
        var hue = page.GetByRole(AriaRole.Slider, new() { Name = "Hue", Exact = true });
        await hue.PressAsync("ArrowRight");
        await Assertions.Expect(hue).ToHaveAttributeAsync("aria-valuenow", "198");
        var alpha = page.GetByRole(AriaRole.Slider, new() { Name = "Alpha", Exact = true });
        await alpha.PressAsync("ArrowLeft");
        await Assertions.Expect(alpha).ToHaveAttributeAsync("aria-valuenow", "45");
        await SetFormatAsync(page, "hsl");
        await Number(page, "Hue").FillAsync("120");
        await Number(page, "Saturation").FillAsync("100");
        // 先以可读颜色扫描完整页面；后续透明浅色是用户主动选定的正文样式。
        await Number(page, "Lightness").FillAsync("10");
        await Number(page, "Alpha").FillAsync("100");
        await ScreenshotAsync(page, "03-hsl");
        await ScanAsync(page, "03-hsl");
        await Number(page, "Lightness").FillAsync("50");
        await Number(page, "Alpha").FillAsync("50");
        await SetFormatAsync(page, "hex");
        await Assertions.Expect(Hex(page)).ToHaveValueAsync("00FF0080");
        await CloseColorsAsync(page);
        Attrs(expected, 0)["customTextColor"] = "#00ff0080";
        await SaveAndAssertAsync(page, id, expected);

        // 完全透明仍是明确的颜色，保留颜色标记；再恢复可读的正文色。
        await OpenPickerAsync(page, "排版");
        await SetFormatAsync(page, "rgb");
        await Number(page, "Alpha").FillAsync("0");
        await Assertions.Expect(paragraph).ToHaveClassAsync(new Regex(@"\bhas-text-color\b"));
        await CloseColorsAsync(page);
        Attrs(expected, 0)["customTextColor"] = "#00ff0000";
        await SaveAndAssertAsync(page, id, expected);
        await SetHexAsync(page, "排版", "204060");
        Attrs(expected, 0)["customTextColor"] = "#204060";
        await SetHexAsync(page, "背景", "FFCC0080");
        Attrs(expected, 0)["customBackgroundColor"] = "#ffcc0080";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(paragraph).ToHaveClassAsync(new Regex(@"\bhas-background\b"));

        // 预设、自定义互斥；复点预设清除，行尾重置关闭面板并还原焦点。
        await OpenColorAsync(page, "背景");
        var preset = Palette(page).GetByRole(AriaRole.Option, new() { Name = "主色", Exact = true });
        await preset.ClickAsync();
        await Assertions.Expect(preset).ToHaveAttributeAsync("aria-selected", "true");
        await page.Keyboard.PressAsync("Escape");
        Attrs(expected, 0).Remove("customBackgroundColor");
        Attrs(expected, 0)["backgroundColor"] = "primary";
        await SaveAndAssertAsync(page, id, expected);
        await OpenColorAsync(page, "背景");
        await preset.ClickAsync();
        await Assertions.Expect(Palette(page).Locator("[aria-selected=true]")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Escape");
        Attrs(expected, 0).Remove("backgroundColor");
        await SaveAndAssertAsync(page, id, expected);
        await SetHexAsync(page, "背景", "FFCC0080");
        await Region(page, "背景").GetByRole(AriaRole.Button, new() { Name = "重置", Exact = true }).ClickAsync();
        await Assertions.Expect(Region(page, "背景").GetByRole(AriaRole.Button, new() { Name = "颜色", Exact = true })).ToBeFocusedAsync();
        await SaveAndAssertAsync(page, id, expected);
        await SetHexAsync(page, "背景", "FFCC0080");
        Attrs(expected, 0)["customBackgroundColor"] = "#ffcc0080";
        await SaveAndAssertAsync(page, id, expected);

        // 未知预设不因打开或关闭而丢失；不支持颜色的区块保留属性但没有空面板。
        await SelectAsync(page, 2);
        await OpenColorAsync(page, "排版");
        await Assertions.Expect(Palette(page).Locator("[aria-selected=true]")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Escape");
        await SelectAsync(page, 3);
        await Assertions.Expect(page.Locator(".npe-typography")).ToHaveCountAsync(0);
        await SaveAndAssertAsync(page, id, expected);

        // 复制样式携带两种自定义颜色，正文、名称和未知字段保持，整次粘贴一步撤销。
        await SelectAsync(page, 0);
        await Row(page, 0).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "复制样式", Exact = true }).ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await page.Keyboard.PressAsync("Escape");
        var beforePaste = expected.DeepClone();
        await SelectAsync(page, 1);
        await page.Keyboard.PressAsync("Control+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 标题。");
        Attrs(expected, 1).Remove("textColor");
        Attrs(expected, 1).Remove("customFontSize");
        foreach (var name in new[] { "customTextColor", "customBackgroundColor", "fontWeight", "className" })
            Attrs(expected, 1)[name] = Attrs(expected, 0)[name]!.DeepClone();
        await SaveAndAssertAsync(page, id, expected);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await SaveAndAssertAsync(page, id, beforePaste);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true }).ClickAsync();
        await SaveAndAssertAsync(page, id, expected);
        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);
        await OpenPickerAsync(page, "背景");
        await Assertions.Expect(Hex(page)).ToHaveValueAsync("FFCC0080");
        await ScreenshotAsync(page, "04-reopened");
        await ScanAsync(page, "04-reopened");
        await CloseColorsAsync(page);
        await PublishAsync(page);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));

        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
        var front = await guest.NewPageAsync();
        await front.GotoAsync(await PermalinkAsync(page, id));
        foreach (var block in new[] { front.Locator("p.colors-source"), front.Locator("#colors-heading") })
        {
            await Assertions.Expect(block).ToHaveCSSAsync("color", "rgb(32, 64, 96)");
            await Assertions.Expect(block).ToHaveCSSAsync("font-weight", "600");
            await Assertions.Expect(block).ToHaveAttributeAsync("style", new Regex("background-color:#ffcc0080"));
            await Assertions.Expect(block).ToHaveClassAsync(new Regex(@"\bhas-background\b"));
        }
        await Assertions.Expect(front.Locator("p.colors-source strong")).ToHaveTextAsync("强调");
        await Assertions.Expect(front.Locator("#colors-heading")).ToHaveTextAsync("保留目标标题");
        await ScreenshotAsync(front, "05-published");
        await ScanAsync(front, "05-published");
    }

    private static ILocator Region(IPage page, string name) => page.GetByRole(AriaRole.Region, new() { Name = name, Exact = true });
    private static ILocator Row(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);
    private static Task SelectAsync(IPage page, int index) => Row(page, index).Locator(".npe-lv__button").ClickAsync();
    private static ILocator Palette(IPage page) => page.GetByRole(AriaRole.Listbox, new() { Name = "自定义颜色选择器", Exact = true });
    private static ILocator CustomButton(IPage page) => page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^自定义颜色选择器") });
    private static ILocator Format(IPage page) => page.GetByRole(AriaRole.Combobox, new() { Name = "颜色格式", Exact = true });
    private static ILocator Hex(IPage page) => page.GetByRole(AriaRole.Textbox, new() { Name = "十六进制颜色", Exact = true });
    private static ILocator Number(IPage page, string name) => page.GetByRole(AriaRole.Spinbutton, new() { Name = name, Exact = true });
    private static JsonObject Attrs(JsonNode tree, int index) => tree["blocks"]![index]!["attrs"]!.AsObject();
    private static Task OpenColorAsync(IPage page, string section) => Region(page, section).GetByRole(AriaRole.Button, new() { Name = "颜色", Exact = true }).ClickAsync();

    /// <summary>先聚焦真实格式选择框，避免自动化直接触发 change 后焦点留在已卸载的输入框。</summary>
    private static async Task SetFormatAsync(IPage page, string format)
    {
        await Format(page).FocusAsync();
        await Format(page).SelectOptionAsync(format);
    }

    private static async Task OpenPickerAsync(IPage page, string section)
    {
        await OpenColorAsync(page, section);
        await CustomButton(page).ClickAsync();
    }

    private static async Task CloseColorsAsync(IPage page)
    {
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Format(page)).ToHaveCountAsync(0);
        await Assertions.Expect(CustomButton(page)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Palette(page)).ToHaveCountAsync(0);
    }

    private static async Task SetHexAsync(IPage page, string section, string value)
    {
        await OpenPickerAsync(page, section);
        await Hex(page).FillAsync(value);
        await CloseColorsAsync(page);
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
        var directory = Path.Combine(RepoPaths.Artifacts, "block-colors");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, name + ".png"), Animations = ScreenshotAnimations.Disabled });
    }

    private static async Task ScanAsync(IPage page, string name)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        var report = string.Join(Environment.NewLine, result.Violations.Select(violation => $"[{violation.Impact}] {violation.Id}: " + string.Join("; ", violation.Nodes.Select(static node => node.Html))));
        Console.WriteLine($"{name} axe serious/critical {severe.Length}{Environment.NewLine}{report}");
        Assert.Empty(severe);
    }
}
