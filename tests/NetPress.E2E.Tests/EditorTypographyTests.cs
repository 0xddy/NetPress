using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>在一个临时站点以真实浏览器验证排版控件、样式复制、持久化与访客页面。</summary>
public sealed class EditorTypographyTests(HostFixture host) : E2EFlow(host)
{
    private const string Fixture = """
        {"v":1,"blocks":[
          {"id":"typo0001","type":"core/paragraph","name":"排版来源段落","v":3,"ignoredHookedBlocks":["future/after"],"attrs":{"text":"Typography Alpha，保留<strong>强调正文</strong>。","align":"center","className":"typography-source","lock":{"move":true,"remove":true},"futureattr":{"value":42,"items":["保留",7]}}},
          {"id":"typo0002","type":"core/heading","name":"排版目标标题","attrs":{"text":"Heading Beta 保留标题","level":3,"align":"right","anchor":"typography-heading","className":"old-heading","lock":{"remove":true},"futureattr":{"heading":true}}},
          {"id":"typo0003","type":"core/list","name":"排版目标列表","attrs":{"ordered":true,"start":3,"className":"old-list","lock":{"move":true},"futureattr":{"list":"保留"}},"children":[
            {"id":"typo0004","type":"core/list-item","name":"保留列表项名称","attrs":{"text":"List Gamma <em>保留斜体正文</em>","futureattr":{"item":1}}},
            {"id":"typo0005","type":"core/list-item","attrs":{"text":"List Delta 保留第二项"}}
          ]},
          {"id":"typo0006","type":"core/separator","name":"不支持排版的分隔符","attrs":{"futureattr":{"separator":true}}}
        ]}
        """;

    private static readonly string[] TypographyAttributes =
    [
        "fontSize", "customFontSize", "fontFamily", "fontWeight", "fontStyle",
        "lineHeight", "letterSpacing", "textDecoration", "textTransform",
    ];
    private static readonly string[] OptionalLabels = ["字体", "外观", "行高", "字间距", "装饰", "字母实例", "首字下沉"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly List<string> _accessibilityFailures = [];

    /// <summary>单场景经 UI 完成排版、撤销与重置、跨类型复制、重开和发布，REST 与 DOM 仅用于读取。</summary>
    [Fact]
    public async Task 排版真实控件及样式复制_保留正文元数据_保存重开发布一致()
    {
        Ready();
        await using var session = await SignInAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            ViewportSize = new() { Width = 1440, Height = 1100 },
            Locale = "zh-CN",
            StorageState = await session.Context.StorageStateAsync(),
            Permissions = ["clipboard-read", "clipboard-write"],
        });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[block-typography 页面错误] " + error);
        Console.WriteLine("[block-typography Chrome] " + browser.Version);
        try
        {
            await RunScenarioAsync(page, browser);
        }
        catch
        {
            await ScreenshotAsync(page, "failure-editor");
            throw;
        }
    }

    /// <summary>用代码编辑器准备含未知属性和锁定信息的正文，所有后续变更都走可见控件。</summary>
    private async Task RunScenarioAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "区块排版验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Keyboard.PressAsync("Control+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p, .npe-doc > h3, .npe-doc > ol, .npe-doc > hr")).ToHaveCountAsync(4);
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var expected = JsonNode.Parse(Fixture)!;
        AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
        var palette = await ReadPaletteAsync(page);
        Assert.InRange(palette.FontSizes.Length, 1, 5);
        Assert.NotEmpty(palette.FontFamilies);
        var size = palette.FontSizes[^1];
        var family = palette.FontFamilies[^1];
        // 当前真实 Aurora 主题的深色文字与白色底色，名称与 CSS 值均取自临时站点。
        var foreground = Assert.Single(palette.Colors, item => item.Slug == "text");
        var background = Assert.Single(palette.Colors, item => item.Slug == "surface");
        await OpenPanelsAsync(page);
        await SelectRowAsync(page, 0);
        var panel = Typography(page);
        await Assertions.Expect(page.Locator(".npe-typography > .npe-typography__heading > h2")).ToHaveTextAsync(["排版", "背景"]);
        await Assertions.Expect(page.Locator(".npe-typography details, .npe-typography summary")).ToHaveCountAsync(0);
        await Assertions.Expect(panel.GetByRole(AriaRole.Button, new() { Name = "颜色", Exact = true })).ToHaveCountAsync(1);
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox)).ToHaveCountAsync(0);
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton)).ToHaveCountAsync(0);
        var sizes = panel.GetByRole(AriaRole.Radiogroup, new() { Name = "字号", Exact = true });
        await Assertions.Expect(sizes.GetByRole(AriaRole.Radio)).ToHaveTextAsync(new[] { "S", "M", "L", "XL", "XXL" }[..palette.FontSizes.Length]);
        for (var index = 0; index < palette.FontSizes.Length; index++)
            await Assertions.Expect(sizes.GetByRole(AriaRole.Radio).Nth(index)).ToHaveAttributeAsync("aria-label", palette.FontSizes[index].Name);
        await ScreenshotAsync(page, "01-default-sections");
        await ScanAccessibilityAsync(page, "01-default");

        // 字号预设、自定义模式与真实滑块键盘操作，模式切换本身保持保存值。
        await sizes.GetByRole(AriaRole.Radio, new() { Name = size.Name, Exact = true }).ClickAsync();
        Attrs(expected, 0)["fontSize"] = size.Slug;
        await SaveAndAssertAsync(page, id, expected);
        var presetPixels = await LengthPixelsAsync(page, size.Value);
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-size", CssPixels(presetPixels));
        await panel.GetByRole(AriaRole.Button, new() { Name = "设置自定义尺寸", Exact = true }).ClickAsync();
        await SaveAndAssertAsync(page, id, expected);
        await panel.GetByRole(AriaRole.Button, new() { Name = "使用预设尺寸", Exact = true }).ClickAsync();
        await Assertions.Expect(sizes.GetByRole(AriaRole.Radio, new() { Name = size.Name, Exact = true })).ToHaveAttributeAsync("aria-checked", "true");
        await SaveAndAssertAsync(page, id, expected);
        await panel.GetByRole(AriaRole.Button, new() { Name = "设置自定义尺寸", Exact = true }).ClickAsync();
        var sizeInput = panel.GetByRole(AriaRole.Spinbutton, new() { Name = "字号", Exact = true });
        var sizeUnit = panel.Locator(".npe-typography__length.has-slider")
            .GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true });
        await sizeUnit.SelectOptionAsync("px");
        await sizeInput.FillAsync("24");
        Attrs(expected, 0).Remove("fontSize");
        Attrs(expected, 0)["customFontSize"] = "24px";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-size", "24px");
        var slider = panel.GetByRole(AriaRole.Slider, new() { Name = "字号", Exact = true });
        await slider.FocusAsync();
        await slider.PressAsync("ArrowRight");
        await Assertions.Expect(sizeInput).ToHaveValueAsync("25");
        Attrs(expected, 0)["customFontSize"] = "25px";
        await SaveAndAssertAsync(page, id, expected);
        await sizeInput.FillAsync("1.5");
        await sizeUnit.SelectOptionAsync("rem");
        await slider.FocusAsync();
        await slider.PressAsync("ArrowRight");
        await Assertions.Expect(sizeInput).ToHaveValueAsync("1.6");
        Attrs(expected, 0)["customFontSize"] = "1.6rem";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-size", CssPixels(await LengthPixelsAsync(page, "1.6rem")));
        await panel.GetByRole(AriaRole.Button, new() { Name = "使用预设尺寸", Exact = true }).ClickAsync();
        await Assertions.Expect(sizes.Locator("[aria-checked=true]")).ToHaveCountAsync(0);
        await SaveAndAssertAsync(page, id, expected);
        await panel.GetByRole(AriaRole.Button, new() { Name = "设置自定义尺寸", Exact = true }).ClickAsync();
        await Assertions.Expect(sizeInput).ToHaveValueAsync("1.6");

        // 所有可选项由更多菜单展开；字体来自本站 palette，外观默认同时清除字重与字形。
        var menu = await OpenTypographyMenuAsync(page);
        foreach (var label in new[] { "颜色", "尺寸" })
        {
            var fixedItem = menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = label, Exact = true });
            await Assertions.Expect(fixedItem).ToBeDisabledAsync();
            await Assertions.Expect(fixedItem).ToHaveAttributeAsync("aria-checked", "true");
        }
        foreach (var label in OptionalLabels)
        {
            await menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true }).ClickAsync();
            await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "隐藏并重置 " + label, Exact = true }))
                .ToHaveAttributeAsync("aria-checked", "true");
        }
        await ScreenshotAsync(page, "02-optional-menu");
        await ScanAccessibilityAsync(page, "02-menu");
        await CloseMenuAsync(page);
        await SaveAndAssertAsync(page, id, expected);
        var familySelect = panel.GetByRole(AriaRole.Combobox, new() { Name = "字体", Exact = true });
        await familySelect.PressAsync("ArrowDown");
        var familyList = page.GetByRole(AriaRole.Listbox, new() { Name = "字体", Exact = true });
        await Assertions.Expect(familyList.GetByRole(AriaRole.Option)).ToHaveTextAsync(["默认", .. palette.FontFamilies.Select(item => item.Name)]);
        await ScreenshotAsync(page, "03-theme-fonts");
        await ScanAccessibilityAsync(page, "03-font-listbox");
        await familyList.GetByRole(AriaRole.Option, new() { Name = family.Name, Exact = true }).ClickAsync();
        Attrs(expected, 0)["fontFamily"] = family.Slug;
        await ChooseAsync(page, "外观", "粗体 斜体");
        Attrs(expected, 0)["fontWeight"] = "700";
        Attrs(expected, 0)["fontStyle"] = "italic";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-weight", "700");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-style", "italic");
        await ChooseAsync(page, "外观", "默认");
        Attrs(expected, 0).Remove("fontWeight");
        Attrs(expected, 0).Remove("fontStyle");
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox, new() { Name = "外观", Exact = true })).ToHaveTextAsync("默认");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-style", "normal");
        await ChooseAsync(page, "外观", "粗体 斜体");
        Attrs(expected, 0)["fontWeight"] = "700";
        Attrs(expected, 0)["fontStyle"] = "italic";
        await panel.GetByRole(AriaRole.Spinbutton, new() { Name = "行高", Exact = true }).FillAsync("1.8");
        await panel.GetByRole(AriaRole.Button, new() { Name = "递增", Exact = true }).ClickAsync();
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton, new() { Name = "行高", Exact = true })).ToHaveValueAsync("1.81");
        await panel.GetByRole(AriaRole.Button, new() { Name = "递减", Exact = true }).ClickAsync();
        Attrs(expected, 0)["lineHeight"] = "1.8";
        await panel.GetByRole(AriaRole.Spinbutton, new() { Name = "字间距", Exact = true }).FillAsync("0.05");
        await panel.Locator(".npe-typography__length:not(.has-slider)")
            .GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true }).SelectOptionAsync("em");
        Attrs(expected, 0)["letterSpacing"] = "0.05em";
        foreach (var (label, value) in new[] { ("无", "none"), ("删除线", "line-through"), ("下划线", "underline") })
        {
            await Choice(panel, "装饰", label).ClickAsync();
            await Assertions.Expect(Choice(panel, "装饰", label)).ToHaveAttributeAsync("aria-pressed", "true");
            await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-decoration-line", value);
        }
        Attrs(expected, 0)["textDecoration"] = "underline";
        foreach (var (label, value) in new[] { ("无", "none"), ("小写", "lowercase"), ("首字母大写", "capitalize"), ("大写", "uppercase") })
        {
            await Choice(panel, "字母实例", label).ClickAsync();
            await Assertions.Expect(Choice(panel, "字母实例", label)).ToHaveAttributeAsync("aria-pressed", "true");
            await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-transform", value);
        }
        Attrs(expected, 0)["textTransform"] = "uppercase";
        await SaveAndAssertAsync(page, id, expected);
        await Choice(panel, "装饰", "下划线").ClickAsync();
        await Choice(panel, "字母实例", "大写").ClickAsync();
        await Assertions.Expect(Choice(panel, "装饰", "下划线")).ToHaveAttributeAsync("aria-pressed", "false");
        await Assertions.Expect(Choice(panel, "字母实例", "大写")).ToHaveAttributeAsync("aria-pressed", "false");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-decoration-line", "none");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-transform", "none");
        Attrs(expected, 0).Remove("textDecoration");
        Attrs(expected, 0).Remove("textTransform");
        await SaveAndAssertAsync(page, id, expected);
        await Choice(panel, "装饰", "下划线").ClickAsync();
        await Choice(panel, "字母实例", "大写").ClickAsync();
        Attrs(expected, 0)["textDecoration"] = "underline";
        Attrs(expected, 0)["textTransform"] = "uppercase";
        await SetColorAsync(page, "排版", foreground.Name);
        Attrs(expected, 0)["textColor"] = foreground.Slug;
        await SetColorAsync(page, "背景", background.Name);
        Attrs(expected, 0)["backgroundColor"] = background.Slug;
        await panel.GetByRole(AriaRole.Switch, new() { Name = "首字下沉", Exact = true }).CheckAsync();
        Attrs(expected, 0)["dropCap"] = true;
        await SaveAndAssertAsync(page, id, expected);
        await AssertTypographyCssAsync(page, Paragraph(page), family, foreground, background);
        await AssertBackgroundPaddingAsync(Paragraph(page));
        await AssertDropCapAsync(Paragraph(page), active: true);
        await Paragraph(page).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc")).ToBeFocusedAsync();
        await AssertDropCapAsync(Paragraph(page), active: false);
        await panel.GetByRole(AriaRole.Heading, new() { Name = "排版", Exact = true }).ClickAsync();
        await AssertDropCapAsync(Paragraph(page), active: true);
        await AssertPanelMetricsAsync(page);
        await ScreenshotAsync(page, "04-all-controls");
        await ScanAccessibilityAsync(page, "04-all-controls");

        // 隐藏与重置均以整树核对；撤销必须恢复原值，背景单独归属背景面板。
        var styled = expected.DeepClone();
        menu = await OpenTypographyMenuAsync(page);
        await menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "隐藏并重置 字间距", Exact = true }).ClickAsync();
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 字间距", Exact = true })).ToHaveAttributeAsync("aria-checked", "false");
        await CloseMenuAsync(page);
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton, new() { Name = "字间距", Exact = true })).ToHaveCountAsync(0);
        Attrs(expected, 0).Remove("letterSpacing");
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        expected = styled.DeepClone();
        await SelectRowAsync(page, 1);
        await SelectRowAsync(page, 0);
        menu = await OpenTypographyMenuAsync(page);
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        foreach (var attribute in TypographyAttributes.Concat(["textColor", "dropCap"]))
            Attrs(expected, 0).Remove(attribute);
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(Paragraph(page)).Not.ToHaveClassAsync(new Regex(@"\bhas-drop-cap\b"));
        var resetStyles = await Paragraph(page).EvaluateAsync<string[]>(
            "element => ['font-size', 'font-family', 'font-weight', 'font-style', 'line-height', 'letter-spacing', 'text-decoration', 'text-transform'].map(property => element.style.getPropertyValue(property))");
        Assert.All(resetStyles, value => Assert.Equal("", value));
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("background-color", Rgb(background.Value));
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox, new() { Name = "字体", Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(panel.GetByRole(AriaRole.Switch)).ToHaveCountAsync(0);
        menu = await OpenTypographyMenuAsync(page);
        foreach (var label in OptionalLabels)
            await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true })).ToHaveAttributeAsync("aria-checked", "false");
        await ScreenshotAsync(page, "05-reset-all");
        await ScanAccessibilityAsync(page, "05-reset");
        await CloseMenuAsync(page);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        expected = styled.DeepClone();
        await page.GetByRole(AriaRole.Button, new() { Name = "背景 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        Attrs(expected, 0).Remove("backgroundColor");
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        expected = styled.DeepClone();

        // 段落样式经真实浏览器剪贴板广播到标题和列表，结构、正文、锁与未知字段保持。
        await SelectRowAsync(page, 0);
        await Row(page, 0).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "复制样式", Exact = true }).ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await CloseMenuAsync(page);
        await SelectRowAsync(page, 1);
        await Row(page, 2).Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await page.Keyboard.PressAsync("Control+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 2 区块。");
        foreach (var target in new[] { 1, 2 })
        {
            foreach (var attribute in TypographyAttributes.Concat(["textColor", "backgroundColor", "className"]))
            {
                if (Attrs(expected, 0)[attribute] is { } value)
                    Attrs(expected, target)[attribute] = value.DeepClone();
                else
                    Attrs(expected, target).Remove(attribute);
            }
        }
        Attrs(expected, 1)["align"] = "center";
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        await SelectRowAsync(page, 1);
        await Row(page, 2).Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await page.Keyboard.PressAsync("Control+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 2 区块。");
        await SaveAndAssertAsync(page, id, expected);
        foreach (var target in new[] { 1, 2 })
        {
            await SelectRowAsync(page, target);
            menu = await OpenTypographyMenuAsync(page);
            await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { NameRegex = new Regex("首字下沉") })).ToHaveCountAsync(0);
            await CloseMenuAsync(page);
        }
        await AssertTypographyCssAsync(page, page.Locator(".npe-doc > h3"), family, foreground, background);
        await AssertTypographyCssAsync(page, page.Locator(".npe-doc > ol"), family, foreground, background);
        await SelectRowAsync(page, 3);
        await Assertions.Expect(page.Locator(".npe-typography")).ToHaveCountAsync(0);
        await ScreenshotAsync(page, "06-unsupported-block");

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await SelectRowAsync(page, 0);
        await Assertions.Expect(Typography(page).GetByRole(AriaRole.Spinbutton, new() { Name = "字号", Exact = true })).ToHaveValueAsync("1.6");
        await Assertions.Expect(Typography(page).GetByRole(AriaRole.Combobox, new() { Name = "字体", Exact = true })).ToHaveTextAsync(family.Name);
        await Assertions.Expect(Typography(page).GetByRole(AriaRole.Switch, new() { Name = "首字下沉", Exact = true })).ToBeCheckedAsync();
        await SaveAndAssertAsync(page, id, expected);
        await AssertTypographyCssAsync(page, Paragraph(page), family, foreground, background);
        await ScreenshotAsync(page, "07-reopened");
        await ScanAccessibilityAsync(page, "07-reopened");
        await PublishAsync(page);
        AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
        var front = await guest.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        try
        {
            var response = await front.GotoAsync(await PermalinkAsync(page, id));
            Assert.NotNull(response);
            Assert.True(response.Ok);
            var paragraph = front.Locator("p.typography-source");
            var heading = front.Locator("#typography-heading");
            var list = front.Locator("ol.typography-source");
            foreach (var block in new[] { paragraph, heading, list })
                await AssertTypographyCssAsync(front, block, family, foreground, background);
            await Assertions.Expect(paragraph).ToHaveTextAsync("Typography Alpha，保留强调正文。");
            await Assertions.Expect(paragraph.Locator("strong")).ToHaveTextAsync("强调正文");
            await Assertions.Expect(heading).ToHaveTextAsync("Heading Beta 保留标题");
            await Assertions.Expect(list).ToHaveAttributeAsync("start", "3");
            await Assertions.Expect(list.Locator("li")).ToHaveTextAsync(["List Gamma 保留斜体正文", "List Delta 保留第二项"]);
            await Assertions.Expect(list.Locator("em")).ToHaveTextAsync("保留斜体正文");
            await AssertBackgroundPaddingAsync(paragraph);
            await AssertDropCapAsync(paragraph, active: true);
            await Assertions.Expect(front.Locator(".has-drop-cap")).ToHaveCountAsync(1);
            await ScreenshotAsync(front, "08-published");
            await ScanAccessibilityAsync(front, "08-published");
        }
        catch
        {
            await ScreenshotAsync(front, "failure-published");
            throw;
        }

        Assert.Empty(_accessibilityFailures);
    }

    /// <summary>取得当前区块的静态排版区域。</summary>
    private static ILocator Typography(IPage page) => page.GetByRole(AriaRole.Region, new() { Name = "排版", Exact = true });

    /// <summary>来源段落在正文中的唯一定位。</summary>
    private static ILocator Paragraph(IPage page) => page.Locator(".npe-doc > p");

    /// <summary>只按顶层行定位，列表项不影响根区块索引。</summary>
    private static ILocator Row(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);

    /// <summary>经文档列表选择区块，支持锁定区块及整个列表容器。</summary>
    private static Task SelectRowAsync(IPage page, int index) => Row(page, index).Locator(".npe-lv__button").ClickAsync();

    /// <summary>按控件名称限定分段按钮，避免两个「无」混淆。</summary>
    private static ILocator Choice(ILocator panel, string group, string label) => panel
        .GetByRole(AriaRole.Group, new() { Name = group, Exact = true })
        .GetByRole(AriaRole.Button, new() { Name = label, Exact = true });

    /// <summary>打开文档列表及区块设置，兼容外壳保存的面板偏好。</summary>
    private static async Task OpenPanelsAsync(IPage page)
    {
        foreach (var selector in new[] { ".npe-header__overview-toggle", ".npe-header__sidebar-toggle" })
        {
            var toggle = page.Locator(selector);
            if (await toggle.GetAttributeAsync("aria-expanded") != "true")
                await toggle.ClickAsync();
        }
        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-lv"));
    }

    /// <summary>从排版更多按钮打开菜单。</summary>
    private static async Task<ILocator> OpenTypographyMenuAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "排版 选项", Exact = true }).ClickAsync();
        var menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        return menu;
    }

    /// <summary>使用 Escape 关闭保留打开的菜单。</summary>
    private static async Task CloseMenuAsync(IPage page)
    {
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.GetByRole(AriaRole.Menu)).ToHaveCountAsync(0);
    }

    /// <summary>通过按钮式 combobox 和真实 listbox 选项改变字体外观。</summary>
    private static async Task ChooseAsync(IPage page, string label, string option)
    {
        await Typography(page).GetByRole(AriaRole.Combobox, new() { Name = label, Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Listbox, new() { Name = label, Exact = true })
            .GetByRole(AriaRole.Option, new() { Name = option, Exact = true }).ClickAsync();
    }

    /// <summary>从对应静态区域进入调色板，选择主题实际返回的颜色名称。</summary>
    private static async Task SetColorAsync(IPage page, string section, string name)
    {
        await page.GetByRole(AriaRole.Region, new() { Name = section, Exact = true })
            .GetByRole(AriaRole.Button, new() { Name = "颜色", Exact = true }).ClickAsync();
        var popup = page.GetByRole(AriaRole.Listbox, new() { Name = "自定义颜色选择器", Exact = true });
        await popup.GetByRole(AriaRole.Option, new() { Name = name, Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(popup).ToHaveCountAsync(0);
    }

    /// <summary>顶栏一步撤销，避免在输入框内触发浏览器原生撤销。</summary>
    private static Task UndoAsync(IPage page) => page.Locator(".npe-app__header")
        .GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    /// <summary>等待当前保存请求结束再只读获取 REST 正文，比较整树而非只比较排版属性。</summary>
    private static async Task SaveAndAssertAsync(IPage page, long id, JsonNode expected)
    {
        var response = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("Control+KeyS"),
            response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
        Assert.True(response.Ok, await response.TextAsync());
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
    }

    /// <summary>取预期树的顶层区块属性，只修改断言用的内存副本。</summary>
    private static JsonObject Attrs(JsonNode tree, int index) => tree["blocks"]![index]!["attrs"]!.AsObject();

    /// <summary>仅规范化服务端输出的空 children，所有正文、元数据和未知属性均参与比较。</summary>
    private static void AssertJson(JsonNode expected, JsonNode actual)
    {
        var left = expected.DeepClone();
        var right = actual.DeepClone();
        OmitEmptyChildren(left);
        OmitEmptyChildren(right);
        Assert.True(JsonNode.DeepEquals(left, right), $"预期 {left.ToJsonString()}{Environment.NewLine}实际 {right.ToJsonString()}");
    }

    /// <summary>递归清理仅用于比较的空子区块数组。</summary>
    private static void OmitEmptyChildren(JsonNode node)
    {
        if (node["blocks"] is JsonArray blocks)
        {
            foreach (var block in blocks)
                OmitEmptyChildren(block!);
            return;
        }
        if (node["children"] is not JsonArray children)
            return;
        foreach (var child in children)
            OmitEmptyChildren(child!);
        if (children.Count == 0)
            node.AsObject().Remove("children");
    }

    /// <summary>只读获取当前临时站点的主题预设，保持名称、槽名与真实 CSS 值关联。</summary>
    private static async Task<Palette> ReadPaletteAsync(IPage page)
    {
        var response = await page.Context.APIRequest.GetAsync("/api/v1/blocks/palette");
        Assert.True(response.Ok, await response.TextAsync());
        var palette = JsonSerializer.Deserialize<Palette>(await response.TextAsync(), JsonOptions);
        Assert.NotNull(palette);
        return palette;
    }

    /// <summary>当前主题的尺寸预设以 px 或 rem 表示，根字号从浏览器只读计算。</summary>
    private static async Task<double> LengthPixelsAsync(IPage page, string value)
    {
        var match = Regex.Match(value, @"^(\d+(?:\.\d+)?)(px|rem)$", RegexOptions.CultureInvariant);
        Assert.True(match.Success, "此场景需要可明确核对像素值的主题尺寸，实际为 " + value);
        var quantity = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var unit = match.Groups[2].Value;
        var rootSize = await page.EvaluateAsync<double>("() => parseFloat(getComputedStyle(document.documentElement).fontSize)");
        return unit == "px" ? quantity : quantity * rootSize;
    }

    /// <summary>生成与浏览器 computed style 一致的像素表示。</summary>
    private static string CssPixels(double value) => value.ToString("0.####", CultureInfo.InvariantCulture) + "px";

    /// <summary>把本站十六进制颜色预设转换为 computed style 的 RGB 表示。</summary>
    private static string Rgb(string value)
    {
        Assert.Matches("^#[0-9a-fA-F]{6}$", value);
        return $"rgb({int.Parse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)}, {int.Parse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)}, {int.Parse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)})";
    }

    /// <summary>核对渲染后的排版 CSS，画布与发布页使用同一断言。</summary>
    private static async Task AssertTypographyCssAsync(IPage page, ILocator block, Preset family, Preset foreground, Preset background)
    {
        var pixels = await LengthPixelsAsync(page, "1.6rem");
        await Assertions.Expect(block).ToHaveCSSAsync("font-size", CssPixels(pixels));
        await Assertions.Expect(block).ToHaveCSSAsync("font-family", family.Value);
        await Assertions.Expect(block).ToHaveCSSAsync("font-weight", "700");
        await Assertions.Expect(block).ToHaveCSSAsync("font-style", "italic");
        await Assertions.Expect(block).ToHaveCSSAsync("line-height", CssPixels(pixels * 1.8));
        await Assertions.Expect(block).ToHaveCSSAsync("letter-spacing", CssPixels(pixels * 0.05));
        await Assertions.Expect(block).ToHaveCSSAsync("text-decoration-line", "underline");
        await Assertions.Expect(block).ToHaveCSSAsync("text-transform", "uppercase");
        await Assertions.Expect(block).ToHaveCSSAsync("color", Rgb(foreground.Value));
        await Assertions.Expect(block).ToHaveCSSAsync("background-color", Rgb(background.Value));
    }

    /// <summary>只读比较首字母伪元素与正文的字号比例，编辑时等大，失焦时为 8.4 倍。</summary>
    private static async Task AssertDropCapAsync(ILocator paragraph, bool active)
    {
        await Assertions.Expect(paragraph).ToHaveClassAsync(new Regex(@"\bhas-drop-cap\b"));
        var ratio = await paragraph.EvaluateAsync<double>(
            "element => parseFloat(getComputedStyle(element, '::first-letter').fontSize) / parseFloat(getComputedStyle(element).fontSize)");
        var expected = active ? 8.4 : 1;
        Assert.InRange(ratio, expected - 0.01, expected + 0.01);
    }

    /// <summary>背景段落四边必须保留主题内边距，防止旧外壳的 padding 重置覆盖主题。</summary>
    private static async Task AssertBackgroundPaddingAsync(ILocator paragraph)
    {
        var padding = await paragraph.EvaluateAsync<double[]>(
            "element => { const style = getComputedStyle(element); return ['paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft'].map(property => parseFloat(style[property])); }");
        Assert.All(padding, value => Assert.True(value > 0, $"背景段落的内边距必须大于零，实际为 {value}px"));
    }

    /// <summary>实测 40 像素主控件、双列网格 16 像素间隙以及 11/600 标签。</summary>
    private static async Task AssertPanelMetricsAsync(IPage page)
    {
        var panel = Typography(page);
        await Assertions.Expect(panel.Locator(".npe-typography__grid")).ToHaveCSSAsync("display", "grid");
        await Assertions.Expect(panel.Locator(".npe-typography__grid")).ToHaveCSSAsync("gap", "16px");
        var controls = panel.Locator(".npe-typography__select, .npe-typography__unit-input, .npe-typography__number, .npe-typography__choices");
        Assert.Equal(7, await controls.CountAsync());
        foreach (var control in await controls.AllAsync())
        {
            var box = await control.BoundingBoxAsync();
            Assert.NotNull(box);
            Assert.InRange(box.Height, 39.9f, 40.1f);
        }
        foreach (var label in await panel.Locator(".npe-typography__label").AllAsync())
        {
            await Assertions.Expect(label).ToHaveCSSAsync("font-size", "11px");
            await Assertions.Expect(label).ToHaveCSSAsync("font-weight", "600");
        }
    }

    /// <summary>将实际浏览器截图保存在约定的排版验收目录。</summary>
    private static async Task ScreenshotAsync(IPage page, string name)
    {
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-typography");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, name + ".png"), Animations = ScreenshotAnimations.Disabled });
    }

    /// <summary>全页 axe 不排除任何节点，记录轻微问题并在场景结尾要求 serious/critical 为零。</summary>
    private async Task ScanAccessibilityAsync(IPage page, string stage)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        var report = $"{stage} axe critical/serious {severe.Length}" + Environment.NewLine
            + string.Join(Environment.NewLine, result.Violations.Select(violation =>
                $"[{violation.Impact}] {violation.Id} {violation.Help} "
                + string.Join(Environment.NewLine, violation.Nodes.Select(static node => node.Html))));
        Console.WriteLine(report);
        _accessibilityFailures.AddRange(severe.Select(violation => $"{stage} {violation.Id}"));
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-typography");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, stage + "-axe.txt"), report, TestContext.Current.CancellationToken);
    }

    /// <summary>当前站点调色板响应。</summary>
    private sealed class Palette
    {
        public Preset[] Colors { get; set; } = [];
        public Preset[] FontSizes { get; set; } = [];
        public Preset[] FontFamilies { get; set; } = [];
    }

    /// <summary>主题预设槽，DTO 使用 set 以兼容 JSON 反序列化。</summary>
    private sealed class Preset
    {
        public string Slug { get; set; } = "";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
    }
}
