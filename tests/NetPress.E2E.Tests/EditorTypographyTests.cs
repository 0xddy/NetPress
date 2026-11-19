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
    private static readonly string[] OptionalLabels = ["字体", "外观", "行高", "字间距", "装饰", "字母实例", "行缩进", "栏目", "方向", "适应文本", "首字下沉"];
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
        var failures = new List<Exception>();
        var scenarios = new (string Name, Func<Task> Run)[]
        {
            ("original", () => RunScenarioAsync(page, browser)),
            ("paragraph-native", () => CheckNativeTypographyAsync(page, browser)),
            ("theme-blocks", () => CheckThemeBlockStylesAsync(page, browser)),
        };
        // 默认跑完整场景；返修只复跑失败子流程，避免重复已通过的宿主操作。
        var sections = (Environment.GetEnvironmentVariable("NETPRESS_E2E_TYPOGRAPHY_SECTION") ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var section in sections)
            Assert.Contains(scenarios, scenario => scenario.Name == section);
        foreach (var (name, run) in scenarios)
        {
            if (sections.Length > 0 && !sections.Contains(name, StringComparer.Ordinal))
                continue;
            try
            {
                await run();
                Console.WriteLine("[block-typography " + name + "] 通过");
            }
            catch (Exception exception)
            {
                failures.Add(new InvalidOperationException(name, exception));
                try
                {
                    await ScreenshotAsync(page, "failure-" + name);
                }
                catch (Exception screenshotException)
                {
                    failures.Add(new InvalidOperationException(name + " 截图", screenshotException));
                }
            }
        }
        if (failures.Count > 0)
            throw new AggregateException("排版子流程集中检查失败", failures);
    }

    /// <summary>用代码编辑器准备含未知属性和锁定信息的正文，所有后续变更都走可见控件。</summary>
    private async Task RunScenarioAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "区块排版验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p, .npe-doc > h3, .npe-doc > ol, .npe-doc > hr")).ToHaveCountAsync(4);
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var expected = JsonNode.Parse(Fixture)!;
        AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
        var palette = await ReadPaletteAsync(page);
        Assert.Equal(["small", "medium", "large", "x-large", "xx-large"], palette.FontSizes.Select(item => item.Slug));
        Assert.NotEmpty(palette.FontFamilies);
        var size = palette.FontSizes[^1];
        var family = palette.FontFamilies[^1];
        // 当前真实 Twenty Twenty-Five 主题的深色文字与白色底色，名称与 CSS 值均取自临时站点。
        var foreground = Assert.Single(palette.Colors, item => item.Slug == "contrast");
        var background = Assert.Single(palette.Colors, item => item.Slug == "base");
        await OpenPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 0);
        var panel = Typography(page);
        await Assertions.Expect(page.Locator(".npe-typography > .npe-typography__heading > h2")).ToHaveTextAsync(["样式", "排版", "背景", "边框", "元素"]);
        await Assertions.Expect(page.Locator(".npe-typography details, .npe-typography summary")).ToHaveCountAsync(0);
        await Assertions.Expect(panel.GetByRole(AriaRole.Button, new() { Name = "颜色", Exact = true })).ToHaveCountAsync(1);
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox)).ToHaveCountAsync(0);
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton)).ToHaveCountAsync(0);
        var sizes = panel.GetByRole(AriaRole.Radiogroup, new() { Name = "字号", Exact = true });
        var radios = sizes.GetByRole(AriaRole.Radio);
        await Assertions.Expect(radios).ToHaveTextAsync(["S", "M", "L", "XL", "XXL"]);
        await Assertions.Expect(sizes.Locator("[aria-checked=true]")).ToHaveCountAsync(0);
        await ScreenshotAsync(page, "01-default-sections");
        await ScanAccessibilityAsync(page, "01-default");

        // 字号预设、自定义模式与真实滑块键盘操作，模式切换本身保持保存值。
        await radios.First.PressAsync("ArrowRight");
        await Assertions.Expect(radios.Nth(1)).ToBeFocusedAsync();
        await Assertions.Expect(radios.Nth(1)).ToHaveAttributeAsync("aria-checked", "true");
        var selectedSize = sizes.GetByRole(AriaRole.Radio, new() { Name = size.Name, Exact = true });
        await selectedSize.ClickAsync();
        BlockAttrs(expected, 0)["fontSize"] = size.Slug;
        await SaveAndAssertAsync(page, id, expected);
        var presetPixels = await LengthPixelsAsync(page, size.Value, canvasViewport: true);
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-size", CssPixels(presetPixels));
        await panel.GetByRole(AriaRole.Button, new() { Name = "设置自定义尺寸", Exact = true }).ClickAsync();
        await SaveAndAssertAsync(page, id, expected);
        await panel.GetByRole(AriaRole.Button, new() { Name = "使用预设尺寸", Exact = true }).ClickAsync();
        await Assertions.Expect(selectedSize).ToHaveAttributeAsync("aria-checked", "true");
        await SaveAndAssertAsync(page, id, expected);
        await panel.GetByRole(AriaRole.Button, new() { Name = "设置自定义尺寸", Exact = true }).ClickAsync();
        var sizeInput = panel.GetByRole(AriaRole.Spinbutton, new() { Name = "字号", Exact = true });
        var sizeUnit = panel.Locator(".npe-typography__length.has-slider")
            .GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true });
        await sizeUnit.SelectOptionAsync("px");
        await sizeInput.FillAsync("24");
        BlockAttrs(expected, 0).Remove("fontSize");
        BlockAttrs(expected, 0)["customFontSize"] = "24px";
        await SaveAndAssertAsync(page, id, expected);
        var custom = await ProbeCustomTypographyAsync(Paragraph(page), "24px");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-size", custom[0]);
        var slider = panel.GetByRole(AriaRole.Slider, new() { Name = "字号", Exact = true });
        await slider.FocusAsync();
        await slider.PressAsync("ArrowRight");
        await Assertions.Expect(sizeInput).ToHaveValueAsync("25");
        BlockAttrs(expected, 0)["customFontSize"] = "25px";
        await SaveAndAssertAsync(page, id, expected);
        await sizeInput.FillAsync("1.5");
        await sizeUnit.SelectOptionAsync("rem");
        await slider.FocusAsync();
        await slider.PressAsync("ArrowRight");
        await Assertions.Expect(sizeInput).ToHaveValueAsync("1.6");
        BlockAttrs(expected, 0)["customFontSize"] = "1.6rem";
        await SaveAndAssertAsync(page, id, expected);
        custom = await ProbeCustomTypographyAsync(Paragraph(page), "1.6rem");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-size", custom[0]);
        await panel.GetByRole(AriaRole.Button, new() { Name = "使用预设尺寸", Exact = true }).ClickAsync();
        await Assertions.Expect(sizes.Locator("[aria-checked=true]")).ToHaveCountAsync(0);
        await SaveAndAssertAsync(page, id, expected);
        await panel.GetByRole(AriaRole.Button, new() { Name = "设置自定义尺寸", Exact = true }).ClickAsync();
        await Assertions.Expect(sizeInput).ToHaveValueAsync("1.6");

        // 所有可选项由更多菜单展开；字体来自本站 palette，外观默认同时清除字重与字形。
        var menu = await OpenTypographyMenuAsync(page);
        var fixedColor = menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "颜色", Exact = true });
        await Assertions.Expect(fixedColor).ToBeDisabledAsync();
        await Assertions.Expect(fixedColor).ToHaveAttributeAsync("aria-checked", "true");
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { Name = "尺寸 重置", Exact = true })).ToBeEnabledAsync();
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox)).ToHaveCountAsync(OptionalLabels.Length + 1);
        foreach (var label in OptionalLabels)
        {
            await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true }))
                .ToHaveAttributeAsync("aria-checked", "false");
        }
        // 原八项场景继续保持原有可见控件，新增四项在独立流程覆盖。
        foreach (var label in OptionalLabels.Where(label => label is not ("行缩进" or "栏目" or "方向" or "适应文本")))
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
        BlockAttrs(expected, 0)["fontFamily"] = family.Slug;
        await ChooseAsync(page, "外观", "粗体 斜体");
        BlockAttrs(expected, 0)["fontWeight"] = "700";
        BlockAttrs(expected, 0)["fontStyle"] = "italic";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-weight", "700");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-style", "italic");
        await ChooseAsync(page, "外观", "默认");
        BlockAttrs(expected, 0).Remove("fontWeight");
        BlockAttrs(expected, 0).Remove("fontStyle");
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox, new() { Name = "外观", Exact = true })).ToHaveTextAsync("默认");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("font-style", "normal");
        await ChooseAsync(page, "外观", "粗体 斜体");
        BlockAttrs(expected, 0)["fontWeight"] = "700";
        BlockAttrs(expected, 0)["fontStyle"] = "italic";
        await panel.GetByRole(AriaRole.Spinbutton, new() { Name = "行高", Exact = true }).FillAsync("1.8");
        await panel.GetByRole(AriaRole.Button, new() { Name = "递增", Exact = true }).ClickAsync();
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton, new() { Name = "行高", Exact = true })).ToHaveValueAsync("1.81");
        await panel.GetByRole(AriaRole.Button, new() { Name = "递减", Exact = true }).ClickAsync();
        BlockAttrs(expected, 0)["lineHeight"] = "1.8";
        await panel.GetByRole(AriaRole.Spinbutton, new() { Name = "字间距", Exact = true }).FillAsync("0.05");
        await panel.Locator(".npe-typography__length:not(.has-slider)")
            .GetByRole(AriaRole.Combobox, new() { Name = "选择单位", Exact = true }).SelectOptionAsync("em");
        BlockAttrs(expected, 0)["letterSpacing"] = "0.05em";
        foreach (var (label, value) in new[] { ("无", "none"), ("删除线", "line-through"), ("下划线", "underline") })
        {
            await Choice(panel, "装饰", label).ClickAsync();
            await Assertions.Expect(Choice(panel, "装饰", label)).ToHaveAttributeAsync("aria-pressed", "true");
            await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-decoration-line", value);
        }
        BlockAttrs(expected, 0)["textDecoration"] = "underline";
        foreach (var (label, value) in new[] { ("无", "none"), ("小写", "lowercase"), ("首字母大写", "capitalize"), ("大写", "uppercase") })
        {
            await Choice(panel, "字母实例", label).ClickAsync();
            await Assertions.Expect(Choice(panel, "字母实例", label)).ToHaveAttributeAsync("aria-pressed", "true");
            await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-transform", value);
        }
        BlockAttrs(expected, 0)["textTransform"] = "uppercase";
        await SaveAndAssertAsync(page, id, expected);
        await Choice(panel, "装饰", "下划线").ClickAsync();
        await Choice(panel, "字母实例", "大写").ClickAsync();
        await Assertions.Expect(Choice(panel, "装饰", "下划线")).ToHaveAttributeAsync("aria-pressed", "false");
        await Assertions.Expect(Choice(panel, "字母实例", "大写")).ToHaveAttributeAsync("aria-pressed", "false");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-decoration-line", "none");
        await Assertions.Expect(Paragraph(page)).ToHaveCSSAsync("text-transform", "none");
        BlockAttrs(expected, 0).Remove("textDecoration");
        BlockAttrs(expected, 0).Remove("textTransform");
        await SaveAndAssertAsync(page, id, expected);
        await Choice(panel, "装饰", "下划线").ClickAsync();
        await Choice(panel, "字母实例", "大写").ClickAsync();
        BlockAttrs(expected, 0)["textDecoration"] = "underline";
        BlockAttrs(expected, 0)["textTransform"] = "uppercase";
        await SetColorAsync(page, "排版", foreground.Name);
        BlockAttrs(expected, 0)["textColor"] = foreground.Slug;
        await SetColorAsync(page, "背景", background.Name);
        BlockAttrs(expected, 0)["backgroundColor"] = background.Slug;
        await panel.GetByRole(AriaRole.Switch, new() { Name = "首字下沉", Exact = true }).CheckAsync();
        BlockAttrs(expected, 0)["dropCap"] = true;
        await SaveAndAssertAsync(page, id, expected);
        await AssertTypographyCssAsync(Paragraph(page), family, foreground, background);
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
        BlockAttrs(expected, 0).Remove("letterSpacing");
        await SaveAndAssertAsync(page, id, expected);
        await UndoEditorAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        expected = styled.DeepClone();
        await SelectTopLevelBlockAsync(page, 1);
        await SelectTopLevelBlockAsync(page, 0);
        menu = await OpenTypographyMenuAsync(page);
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        foreach (var attribute in TypographyAttributes.Concat(["textColor", "dropCap"]))
            BlockAttrs(expected, 0).Remove(attribute);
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
        await UndoEditorAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        expected = styled.DeepClone();
        await page.GetByRole(AriaRole.Button, new() { Name = "背景 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        BlockAttrs(expected, 0).Remove("backgroundColor");
        await SaveAndAssertAsync(page, id, expected);
        await UndoEditorAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        expected = styled.DeepClone();

        // 段落样式经真实浏览器剪贴板广播到标题和列表，结构、正文、锁与未知字段保持。
        await SelectTopLevelBlockAsync(page, 0);
        await TopLevelBlockRow(page, 0).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "复制样式", Exact = true }).ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await CloseMenuAsync(page);
        await SelectTopLevelBlockAsync(page, 1);
        await TopLevelBlockRow(page, 2).Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 2 区块。");
        foreach (var target in new[] { 1, 2 })
        {
            foreach (var attribute in TypographyAttributes.Concat(["textColor", "backgroundColor", "className"]))
            {
                if (BlockAttrs(expected, 0)[attribute] is { } value)
                    BlockAttrs(expected, target)[attribute] = value.DeepClone();
                else
                    BlockAttrs(expected, target).Remove(attribute);
            }
        }
        BlockAttrs(expected, 1)["align"] = "center";
        await SaveAndAssertAsync(page, id, expected);
        await UndoEditorAsync(page);
        await SaveAndAssertAsync(page, id, styled);
        await SelectTopLevelBlockAsync(page, 1);
        await TopLevelBlockRow(page, 2).Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 2 区块。");
        await SaveAndAssertAsync(page, id, expected);
        foreach (var target in new[] { 1, 2 })
        {
            await SelectTopLevelBlockAsync(page, target);
            if (target == 2)
                await page.Locator(".npe-list-inspector").GetByRole(AriaRole.Tab, new() { Name = "样式", Exact = true }).ClickAsync();
            menu = await OpenTypographyMenuAsync(page);
            await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { NameRegex = new Regex("首字下沉") })).ToHaveCountAsync(0);
            await CloseMenuAsync(page);
        }
        await AssertTypographyCssAsync(page.Locator(".npe-doc > h3"), family, foreground, background);
        await AssertTypographyCssAsync(page.Locator(".npe-doc > ol"), family, foreground, background);
        await SelectTopLevelBlockAsync(page, 3);
        await Assertions.Expect(Typography(page)).ToHaveCountAsync(0);
        await ScreenshotAsync(page, "06-unsupported-block");

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 0);
        await Assertions.Expect(Typography(page).GetByRole(AriaRole.Spinbutton, new() { Name = "字号", Exact = true })).ToHaveValueAsync("1.6");
        await Assertions.Expect(Typography(page).GetByRole(AriaRole.Combobox, new() { Name = "字体", Exact = true })).ToHaveTextAsync(family.Name);
        await Assertions.Expect(Typography(page).GetByRole(AriaRole.Switch, new() { Name = "首字下沉", Exact = true })).ToBeCheckedAsync();
        await SaveAndAssertAsync(page, id, expected);
        await AssertTypographyCssAsync(Paragraph(page), family, foreground, background);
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
                await AssertTypographyCssAsync(block, family, foreground, background);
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

    /// <summary>只在准备阶段创建文章；此后的属性修改均来自可见作者控件。</summary>
    /// <param name="page">作者页面。</param>
    /// <param name="body">初始正文 JSON。</param>
    /// <param name="mediaId">真实特色图媒体编号。</param>
    private static async Task<long> PrepareRemainingAsync(IPage page, string body, long? mediaId = null)
    {
        await OpenBlockEditorAsync(page);
        var id = await page.EvaluateAsync<long>("""
            async ({body,mediaId}) => {
              const ctx=JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const response=await fetch(ctx.apiBase+'/content/post',{method:'POST',
                headers:{'Content-Type':'application/json',[ctx.csrf.header]:ctx.csrf.token},
                body:JSON.stringify({title:'B5 作者控件 '+crypto.randomUUID(),status:'draft',featuredMediaId:mediaId,body:JSON.parse(body)})});
              if(!response.ok) throw Error(await response.text());
              return (await response.json()).id;
            }
            """, new { body, mediaId });
        await page.GotoAsync($"/admin/content/post/{id}?editor=block");
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        return id;
    }

    /// <summary>主题设置夹具整体保存并严格检查响应，供 finally 恢复原设置使用。</summary>
    /// <param name="page">已认证的作者页面。</param>
    /// <param name="url">当前站点主题设置接口。</param>
    /// <param name="body">完整主题设置 JSON。</param>
    private static async Task WriteTypographyThemeAsync(IPage page, string url, string body) =>
        Assert.True(await page.EvaluateAsync<bool>("""
            async ({url,body}) => {
              const ctx=JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const response=await fetch(url,{method:'PUT',headers:{'Content-Type':'application/json',[ctx.csrf.header]:ctx.csrf.token},body});
              if(!response.ok) throw Error(await response.text());
              return true;
            }
            """, new { url, body }));

    /// <summary>原生主题排版、作者覆盖和隐藏重置，以及真实字体下的自适应测量。</summary>
    /// <param name="page">作者页面。</param>
    /// <param name="browser">用于访客验证的浏览器。</param>
    private async Task CheckNativeTypographyAsync(IPage page, IBrowser browser)
    {
        const string body = """
            {"v":1,"blocks":[
              {"id":"native01","type":"core/paragraph","attrs":{"text":"Native typography 保留<strong>正文</strong>","anchor":"native-type","futureattr":{"keep":7}}},
              {"id":"native02","type":"core/paragraph","attrs":{"text":"Fit typography text","anchor":"native-fit","textColumns":1,"textIndent":"0px"}},
              {"id":"native03","type":"core/heading","attrs":{"text":"Global typography inheritance","anchor":"native-global"}}
            ]}
            """;
        var id = await PrepareRemainingAsync(page, body);
        var expected = JsonNode.Parse(body)!;
        var baseline = JsonNode.Parse(await (await page.APIRequest.GetAsync("/api/v1/admin/themes/active/block-styles")).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{baseline["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        var theme = JsonNode.Parse(previous)!;
        theme["styles"] ??= new JsonObject();
        theme["styles"]!["styles"] = JsonNode.Parse("""
            {"typography":{"textIndent":"9px","writingMode":"horizontal-tb"},
             "blocks":{"core/paragraph":{"typography":{"textIndent":"13px","textColumns":2,"writingMode":"horizontal-tb"}}}}
            """);
        try
        {
            // 同一块的显式平面值及 null 必须优先于旧嵌套 typography。
            theme["styles"]!["styles"]!["blocks"]!["core/paragraph"]!["textIndent"] = "17px";
            await WriteTypographyThemeAsync(page, themeUrl, theme.ToJsonString());
            await page.ReloadAsync();
            await Assertions.Expect(page.Locator("#native-type")).ToHaveCSSAsync("text-indent", "17px");
            theme["styles"]!["styles"]!["blocks"]!["core/paragraph"]!["textIndent"] = null;
            await WriteTypographyThemeAsync(page, themeUrl, theme.ToJsonString());
            await page.ReloadAsync();
            await Assertions.Expect(page.Locator("#native-type")).ToHaveCSSAsync("text-indent", "9px");
            theme["styles"]!["styles"]!["blocks"]!["core/paragraph"]!.AsObject().Remove("textIndent");
            await WriteTypographyThemeAsync(page, themeUrl, theme.ToJsonString());
            await page.ReloadAsync();
            await OpenPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 0);
            var paragraph = page.Locator("#native-type");
            await AssertNativeCssAsync(paragraph, "13px", "2", "horizontal-tb");
            await Assertions.Expect(page.Locator("h2#native-global")).ToHaveCSSAsync("text-indent", "9px");
            foreach (var label in new[] { "行缩进", "栏目", "方向", "适应文本" })
            {
                var menu = await OpenTypographyMenuAsync(page);
                await menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true }).ClickAsync();
                await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "隐藏并重置 " + label, Exact = true }))
                    .ToHaveAttributeAsync("aria-checked", "true");
                await CloseMenuAsync(page);
            }
            await SaveAndAssertAsync(page, id, expected);
            await Typography(page).GetByRole(AriaRole.Spinbutton, new() { Name = "行缩进", Exact = true }).FillAsync("24");
            BlockAttrs(expected, 0)["textIndent"] = "24px";
            await SaveAndAssertAsync(page, id, expected);
            await UndoEditorAsync(page);
            await Assertions.Expect(paragraph).ToHaveCSSAsync("text-indent", "13px");
            await RedoTypographyAsync(page);
            await Assertions.Expect(paragraph).ToHaveCSSAsync("text-indent", "24px");
            await Typography(page).GetByRole(AriaRole.Spinbutton, new() { Name = "栏目", Exact = true }).FillAsync("3");
            BlockAttrs(expected, 0)["textColumns"] = 3;
            await SaveAndAssertAsync(page, id, expected);
            await UndoEditorAsync(page);
            await Assertions.Expect(paragraph).ToHaveCSSAsync("column-count", "2");
            await RedoTypographyAsync(page);
            await Choice(Typography(page), "方向", "垂直").ClickAsync();
            BlockAttrs(expected, 0)["writingMode"] = "vertical-rl";
            await SaveAndAssertAsync(page, id, expected);
            await UndoEditorAsync(page);
            await Assertions.Expect(paragraph).ToHaveCSSAsync("writing-mode", "horizontal-tb");
            await RedoTypographyAsync(page);
            await AssertNativeCssAsync(paragraph, "24px", "3", "vertical-rl");
            var styled = expected.DeepClone();
            foreach (var (label, attribute) in new[] { ("行缩进", "textIndent"), ("栏目", "textColumns"), ("方向", "writingMode"), ("适应文本", "fitText") })
            {
                var menu = await OpenTypographyMenuAsync(page);
                await menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "隐藏并重置 " + label, Exact = true }).ClickAsync();
                await Assertions.Expect(menu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true }))
                    .ToHaveAttributeAsync("aria-checked", "false");
                await CloseMenuAsync(page);
                BlockAttrs(expected, 0).Remove(attribute);
            }
            await SaveAndAssertAsync(page, id, expected);
            await AssertNativeCssAsync(paragraph, "13px", "2", "horizontal-tb");
            // 重新选择使本地显隐状态按恢复的作者属性重建。
            await SelectTopLevelBlockAsync(page, 1);
            await SelectTopLevelBlockAsync(page, 0);
            var resetMenu = await OpenTypographyMenuAsync(page);
            await resetMenu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 行缩进", Exact = true }).ClickAsync();
            await CloseMenuAsync(page);
            await Typography(page).GetByRole(AriaRole.Spinbutton, new() { Name = "行缩进", Exact = true }).FillAsync("24");
            BlockAttrs(expected, 0)["textIndent"] = styled["blocks"]![0]!["attrs"]!["textIndent"]!.DeepClone();
            var restoreMenu = await OpenTypographyMenuAsync(page);
            foreach (var label in new[] { "栏目", "方向" })
                await restoreMenu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true }).ClickAsync();
            await CloseMenuAsync(page);
            await Typography(page).GetByRole(AriaRole.Spinbutton, new() { Name = "栏目", Exact = true }).FillAsync("3");
            await Choice(Typography(page), "方向", "垂直").ClickAsync();
            BlockAttrs(expected, 0)["textColumns"] = 3;
            BlockAttrs(expected, 0)["writingMode"] = "vertical-rl";
            await SaveAndAssertAsync(page, id, expected);
            await SelectTopLevelBlockAsync(page, 1);
            var fitMenu = await OpenTypographyMenuAsync(page);
            await fitMenu.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 适应文本", Exact = true }).ClickAsync();
            await CloseMenuAsync(page);
            var fit = Typography(page).GetByRole(AriaRole.Switch, new() { Name = "适应文本", Exact = true });
            await fit.CheckAsync();
            BlockAttrs(expected, 1)["fitText"] = true;
            await SaveAndAssertAsync(page, id, expected);
            await UndoEditorAsync(page);
            await Assertions.Expect(fit).Not.ToBeCheckedAsync();
            await RedoTypographyAsync(page);
            await Assertions.Expect(fit).ToBeCheckedAsync();
            await AssertResponsiveFitAsync(page, "#native-fit");
            var hideFit = await OpenTypographyMenuAsync(page);
            await hideFit.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "隐藏并重置 适应文本", Exact = true }).ClickAsync();
            await CloseMenuAsync(page);
            BlockAttrs(expected, 1).Remove("fitText");
            await SaveAndAssertAsync(page, id, expected);
            await UndoEditorAsync(page);
            BlockAttrs(expected, 1)["fitText"] = true;
            await SaveAndAssertAsync(page, id, expected);
            await page.ReloadAsync();
            await OpenPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 0);
            await AssertNativeCssAsync(page.Locator("#native-type"), "24px", "3", "vertical-rl");
            await SelectTopLevelBlockAsync(page, 1);
            await Assertions.Expect(Typography(page).GetByRole(AriaRole.Switch, new() { Name = "适应文本", Exact = true })).ToBeCheckedAsync();
            await page.Locator("#native-fit").ScrollIntoViewIfNeededAsync();
            await ScreenshotAsync(page, "09-native-authored");
            await PublishAsync(page);
            await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
            var front = await guest.NewPageAsync();
            await front.GotoAsync(await PermalinkAsync(page, id));
            await AssertNativeCssAsync(front.Locator("#native-type"), "24px", "3", "vertical-rl");
            await Assertions.Expect(front.Locator("h2#native-global")).ToHaveCSSAsync("text-indent", "9px");
            await AssertResponsiveFitAsync(front, "#native-fit", 640);
            await Assertions.Expect(front.Locator("#native-type strong")).ToHaveTextAsync("正文");
            await front.Locator("#native-fit").ScrollIntoViewIfNeededAsync();
            await ScreenshotAsync(front, "09-native-published");
            AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
        }
        finally
        {
            await WriteTypographyThemeAsync(page, themeUrl, previous);
            await page.SetViewportSizeAsync(1440, 1100);
        }
    }

    /// <summary>对画布和访客共用原生排版计算样式断言。</summary>
    /// <param name="block">实际渲染的区块根。</param>
    /// <param name="indent">预期缩进。</param>
    /// <param name="columns">预期栏目数。</param>
    /// <param name="mode">预期书写方向。</param>
    private static async Task AssertNativeCssAsync(ILocator block, string indent, string columns, string mode)
    {
        await Assertions.Expect(block).ToHaveCSSAsync("text-indent", indent);
        await Assertions.Expect(block).ToHaveCSSAsync("column-count", columns);
        await Assertions.Expect(block).ToHaveCSSAsync("writing-mode", mode);
    }

    /// <summary>顶栏一步重做，避开输入框自身的历史栈。</summary>
    /// <param name="page">作者页面。</param>
    private static Task RedoTypographyAsync(IPage page) => page.Locator(".npe-app__header")
        .GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true }).ClickAsync();

    /// <summary>等待真实字体和响应式布局，比较两种容器宽度下的字号及实际文字边界。</summary>
    /// <param name="page">作者或访客页面。</param>
    /// <param name="selector">自适应文字根元素的选择器。</param>
    /// <param name="narrowWidth">使当前页面的真实内容容器缩小的视口宽度。</param>
    private static async Task AssertResponsiveFitAsync(IPage page, string selector, int narrowWidth = 1000)
    {
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var measurements = new List<double[]>();
        foreach (var width in new[] { 1440, narrowWidth })
        {
            await page.SetViewportSizeAsync(width, 1100);
            await page.WaitForFunctionAsync("""
                selector => {
                  const e=document.querySelector(selector); if(!e) return false;
                  const s=getComputedStyle(e); const r=document.createRange(); r.selectNodeContents(e);
                  const b=r.getBoundingClientRect();
                  return document.fonts.status==='loaded' && parseFloat(s.fontSize)>0 && b.width>0 && b.width<=e.clientWidth+2;
                }
                """, selector);
            var values = await page.Locator(selector).EvaluateAsync<double[]>("""
                async e => {
                  let previous='', stable=0, result;
                  for(let frame=0;frame<180;frame++){
                    await new Promise(requestAnimationFrame);
                    const s=getComputedStyle(e),r=document.createRange();r.selectNodeContents(e);
                    result=[parseFloat(s.fontSize),e.clientWidth,r.getBoundingClientRect().width,e.getBoundingClientRect().width];
                    const current=JSON.stringify(result);stable=current===previous?stable+1:0;previous=current;
                    if(stable>=3) return result;
                  }
                  throw Error('适应文本的真实几何未稳定');
                }
                """);
            Assert.InRange(values[2], 1, values[1] + 2);
            measurements.Add(values);
            Console.WriteLine($"[fit-text {width}] {JsonSerializer.Serialize(values)}");
        }
        Assert.True(measurements[0][1] > measurements[1][1], "缩小视口必须缩小真实容器");
        Assert.True(measurements[0][0] > measurements[1][0], "适应文本必须按真实容器宽度调整字号：" + JsonSerializer.Serialize(measurements));
        await page.SetViewportSizeAsync(1440, 1100);
    }

    /// <summary>日期、特色图与内联导航通过作者控件修改，重开和访客核对真实根元素。</summary>
    /// <param name="page">作者页面。</param>
    /// <param name="browser">用于访客验证的浏览器。</param>
    private async Task CheckThemeBlockStylesAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        var media = await UploadEditorImageAsync(page, "b5-featured", alt: "B5 真实特色图");
        const string body = """
            {"v":1,"blocks":[
              {"id":"themed01","type":"core/post-date","attrs":{"wpDateFormat":"Y/m/d","datetime":"2026-10-08T08:00:00Z","className":"b5-date","futureattr":{"keep":"date"}}},
              {"id":"themed02","type":"core/post-featured-image","attrs":{"className":"b5-featured","border":{"width":"2px","style":"solid","color":"#123456"},"shadow":"2px 3px 4px #123456","futureattr":{"keep":"image"}}},
              {"id":"themed03","type":"core/navigation","attrs":{"ariaLabel":"B5 作者导航","overlayMenu":"never","className":"b5-navigation","layout":{"type":"flex"},"futureattr":{"keep":"navigation"}},"children":[
                {"id":"themed04","type":"core/navigation-link","attrs":{"label":"首页保留","url":"/","kind":"custom"}},
                {"id":"themed05","type":"core/navigation-link","attrs":{"label":"文章保留","url":"/archives","kind":"custom"}}
              ]}
            ]}
            """;
        var id = await PrepareRemainingAsync(page, body, media.GetProperty("id").GetInt64());
        var expected = JsonNode.Parse(body)!;
        var date = page.Locator(".npe-doc .np-post-date.b5-date");
        var image = page.Locator(".npe-doc .np-post-featured-image.b5-featured");
        var navigation = page.Locator(".npe-doc nav.b5-navigation");
        await Assertions.Expect(date).ToHaveTextAsync("2026/10/08");
        await Assertions.Expect(date.Locator("a")).ToHaveCountAsync(0);
        await Assertions.Expect(image.Locator("img")).ToHaveAttributeAsync("alt", "B5 真实特色图");
        await SelectThemeBlockStylesAsync(page, 0);
        var border = page.GetByRole(AriaRole.Region, new() { Name = "边框", Exact = true });
        await ExpectVisibleAsync(border);
        if (await border.GetByRole(AriaRole.Spinbutton, new() { Name = "边框宽度", Exact = true }).CountAsync() == 0)
        {
            await border.GetByRole(AriaRole.Button, new() { Name = "边框 选项", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 边框", Exact = true }).ClickAsync();
            await CloseMenuAsync(page);
        }
        await border.GetByRole(AriaRole.Spinbutton, new() { Name = "边框宽度", Exact = true }).FillAsync("3");
        BlockAttrs(expected, 0)["border"] = new JsonObject { ["width"] = "3px" };
        await SaveAndAssertAsync(page, id, expected);
        await border.Locator(".npe-border__color").ClickAsync();
        await page.GetByRole(AriaRole.Group, new() { Name = "样式", Exact = true })
            .GetByRole(AriaRole.Button, new() { Name = "虚线", Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        BlockAttrs(expected, 0)["border"]!["style"] = "dashed";
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(date).ToHaveCSSAsync("border-top-width", "3px");
        await Assertions.Expect(date).ToHaveCSSAsync("border-top-style", "dashed");
        await UndoEditorAsync(page);
        BlockAttrs(expected, 0)["border"]!.AsObject().Remove("style");
        await SaveAndAssertAsync(page, id, expected);
        await RedoTypographyAsync(page);
        BlockAttrs(expected, 0)["border"]!["style"] = "dashed";
        await page.GetByRole(AriaRole.Region, new() { Name = "背景", Exact = true })
            .GetByRole(AriaRole.Button, new() { Name = "梯度", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Dialog, new() { Name = "梯度", Exact = true })
            .Locator(".npe-gradient__angle input[type=number]").FillAsync("90");
        await page.Keyboard.PressAsync("Escape");
        BlockAttrs(expected, 0)["customGradient"] = "linear-gradient(90deg,rgb(6,147,227) 0%,rgb(155,81,224) 100%)";
        await SaveAndAssertAsync(page, id, expected);
        var dateStyled = expected.DeepClone();
        await page.GetByRole(AriaRole.Button, new() { Name = "背景 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        BlockAttrs(expected, 0).Remove("customGradient");
        await SaveAndAssertAsync(page, id, expected);
        await Assertions.Expect(date).ToHaveCSSAsync("background-image", "none");
        await UndoEditorAsync(page);
        expected = dateStyled.DeepClone();
        await SaveAndAssertAsync(page, id, expected);
        await page.GetByRole(AriaRole.Button, new() { Name = "边框 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        BlockAttrs(expected, 0).Remove("border");
        await SaveAndAssertAsync(page, id, expected);
        await UndoEditorAsync(page);
        expected = dateStyled.DeepClone();
        await SaveAndAssertAsync(page, id, expected);

        await SelectThemeBlockStylesAsync(page, 1);
        foreach (var (label, kind, value) in new[] { ("内边距", "Padding", "16"), ("外边距", "Margin", "20") })
        {
            await ShowDimensionsAsync(page, label);
            var group = page.GetByRole(AriaRole.Group, new() { Name = label, Exact = true });
            foreach (var (axis, sides) in new[] { ("垂直", new[] { "Top", "Bottom" }), ("水平", new[] { "Left", "Right" }) })
            {
                var row = group.Locator(".npe-spacing-row").Filter(new() { Has = page.GetByLabel(axis + " " + label, new() { Exact = true }) });
                await row.GetByRole(AriaRole.Button, new() { Name = "设置自定义值", Exact = true }).ClickAsync();
                await row.GetByRole(AriaRole.Spinbutton, new() { Name = axis + " " + label, Exact = true }).FillAsync(value);
                foreach (var side in sides)
                    BlockAttrs(expected, 1)["custom" + kind + side] = value + "px";
            }
            await SaveAndAssertAsync(page, id, expected);
        }
        var imageStyled = expected.DeepClone();
        await page.GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        await CloseMenuAsync(page);
        foreach (var kind in new[] { "Padding", "Margin" })
        {
            foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
                BlockAttrs(expected, 1).Remove("custom" + kind + side);
        }
        await SaveAndAssertAsync(page, id, expected);
        await UndoEditorAsync(page);
        expected = imageStyled.DeepClone();
        await SaveAndAssertAsync(page, id, expected);
        await SelectThemeBlockStylesAsync(page, 2);
        await ShowDimensionsAsync(page, "区块间距");
        var gapRow = page.Locator(".npe-dimensions .npe-spacing-row").Filter(new() { Has = page.GetByRole(AriaRole.Slider, new() { Name = "区块间距", Exact = true }) });
        await gapRow.GetByRole(AriaRole.Button, new() { Name = "设置自定义值", Exact = true }).ClickAsync();
        await gapRow.GetByRole(AriaRole.Spinbutton, new() { Name = "区块间距", Exact = true }).FillAsync("28");
        BlockAttrs(expected, 2)["customBlockGap"] = "28px";
        await SaveAndAssertAsync(page, id, expected);
        var list = navigation.Locator(".np-navigation__list");
        await Assertions.Expect(list).ToHaveCSSAsync("display", "flex");
        await Assertions.Expect(list).ToHaveCSSAsync("flex-direction", "row");
        await Assertions.Expect(list).ToHaveCSSAsync("gap", "28px");
        var items = list.Locator(":scope > .npe-navigation-link, :scope > .np-navigation-item");
        await Assertions.Expect(items).ToHaveCountAsync(2);
        var first = (await items.Nth(0).BoundingBoxAsync())!;
        var second = (await items.Nth(1).BoundingBoxAsync())!;
        Assert.InRange(Math.Abs(second.Y - first.Y), 0f, 1f);
        Assert.InRange(second.X - first.X - first.Width, 27f, 29f);
        await UndoEditorAsync(page);
        BlockAttrs(expected, 2).Remove("customBlockGap");
        await SaveAndAssertAsync(page, id, expected);
        await RedoTypographyAsync(page);
        BlockAttrs(expected, 2)["customBlockGap"] = "28px";
        await SaveAndAssertAsync(page, id, expected);
        var gapStyled = expected.DeepClone();
        await page.GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        await CloseMenuAsync(page);
        BlockAttrs(expected, 2).Remove("customBlockGap");
        await SaveAndAssertAsync(page, id, expected);
        await UndoEditorAsync(page);
        expected = gapStyled.DeepClone();
        await SaveAndAssertAsync(page, id, expected);
        var widths = new List<float>();
        foreach (var (label, align) in new[] { ("宽幅", "wide"), ("全宽", "full") })
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "更改对齐方式", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^" + label) }).ClickAsync();
            BlockAttrs(expected, 2)["align"] = align;
            await SaveAndAssertAsync(page, id, expected);
            await Assertions.Expect(navigation).ToHaveClassAsync(new Regex(@"\balign" + align + @"\b"));
            widths.Add((await navigation.BoundingBoxAsync())!.Width);
        }
        Assert.True(widths[1] >= widths[0], "全宽导航必须至少与宽幅导航等宽");
        await AssertThemeBlocksCssAsync(date, image, navigation);
        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await AssertThemeBlocksCssAsync(date, image, navigation);
        await ScreenshotAsync(page, "10-theme-blocks-authored");
        await PublishAsync(page);
        AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
        var front = await guest.NewPageAsync();
        await front.GotoAsync(await PermalinkAsync(page, id));
        await AssertThemeBlocksCssAsync(front.Locator(".np-post-date.b5-date"), front.Locator("figure.b5-featured"), front.Locator("nav.b5-navigation"));
        await ScreenshotAsync(front, "10-theme-blocks-published");
    }

    /// <summary>选中主题区块并打开其检查器的样式标签。</summary>
    private static async Task SelectThemeBlockStylesAsync(IPage page, int index)
    {
        await SelectTopLevelBlockAsync(page, index);
        var styles = page.Locator(".npe-block-tab").GetByRole(AriaRole.Tab, new() { Name = "样式", Exact = true });
        await styles.ClickAsync();
        await Assertions.Expect(styles).ToHaveAttributeAsync("aria-selected", "true");
    }

    /// <summary>只在隐藏时展开尺寸入口，显示操作本身不写入属性。</summary>
    /// <param name="page">作者页面。</param>
    /// <param name="label">尺寸入口的可见名称。</param>
    private static async Task ShowDimensionsAsync(IPage page, string label)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        var show = page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + label, Exact = true });
        if (await show.CountAsync() > 0)
            await show.ClickAsync();
        await CloseMenuAsync(page);
    }

    /// <summary>样式分别落在日期根、特色图 figure 与导航内部 flex，保留图片效果和正文。</summary>
    /// <param name="date">日期区块根。</param>
    /// <param name="image">特色图 figure。</param>
    /// <param name="navigation">导航根。</param>
    private static async Task AssertThemeBlocksCssAsync(ILocator date, ILocator image, ILocator navigation)
    {
        await Assertions.Expect(date).ToHaveTextAsync("2026/10/08");
        await Assertions.Expect(date.Locator("a")).ToHaveCountAsync(0);
        await Assertions.Expect(date).ToHaveCSSAsync("border-top-width", "3px");
        await Assertions.Expect(date).ToHaveCSSAsync("border-top-style", "dashed");
        await Assertions.Expect(date).ToHaveCSSAsync("background-image", "linear-gradient(90deg, rgb(6, 147, 227) 0%, rgb(155, 81, 224) 100%)");
        foreach (var side in new[] { "top", "right", "bottom", "left" })
        {
            await Assertions.Expect(image).ToHaveCSSAsync("padding-" + side, "16px");
            if (side is "top" or "bottom")
            {
                await Assertions.Expect(image).ToHaveCSSAsync("margin-" + side, "20px");
            }
            else
            {
                // 受限画布的水平 auto 外边距负责居中；作者声明仍须落在外壳并持久化。
                Assert.Equal("20px", await image.EvaluateAsync<string>("(element,side) => element.style.getPropertyValue('margin-'+side)", side));
            }
        }
        await Assertions.Expect(image).ToHaveCSSAsync("border-top-width", "0px");
        await Assertions.Expect(image).ToHaveCSSAsync("box-shadow", "none");
        await Assertions.Expect(image.Locator("img")).ToHaveCSSAsync("border-top-width", "2px");
        await Assertions.Expect(image.Locator("img")).ToHaveCSSAsync("box-shadow", "rgb(18, 52, 86) 2px 3px 4px 0px");
        await Assertions.Expect(image.Locator("img")).ToHaveAttributeAsync("alt", "B5 真实特色图");
        await Assertions.Expect(navigation).ToHaveClassAsync(new Regex(@"\balignfull\b"));
        await Assertions.Expect(navigation.Locator(".np-navigation__list")).ToHaveCSSAsync("display", "flex");
        await Assertions.Expect(navigation.Locator(".np-navigation__list")).ToHaveCSSAsync("gap", "28px");
        // 画布保留可编辑标签，访客输出真实链接；正文整树另行验证 URL 与内联子项不变。
        await Assertions.Expect(navigation.Locator(".npe-navigation-label, a")).ToHaveTextAsync(["首页保留", "文章保留"]);
        if (await navigation.Locator("a").CountAsync() > 0)
        {
            await Assertions.Expect(navigation.Locator("a").Nth(0)).ToHaveAttributeAsync("href", "/");
            await Assertions.Expect(navigation.Locator("a").Nth(1)).ToHaveAttributeAsync("href", "/archives");
        }
    }

    /// <summary>取得当前区块的静态排版区域。</summary>
    private static ILocator Typography(IPage page) => page.GetByRole(AriaRole.Region, new() { Name = "排版", Exact = true });

    /// <summary>来源段落在正文中的唯一定位。</summary>
    private static ILocator Paragraph(IPage page) => page.Locator(".npe-doc > p");

    /// <summary>按控件名称限定分段按钮，避免两个「无」混淆。</summary>
    private static ILocator Choice(ILocator panel, string group, string label) => panel
        .GetByRole(AriaRole.Group, new() { Name = group, Exact = true })
        .GetByRole(AriaRole.Button, new() { Name = label, Exact = true });

    /// <summary>打开文档列表及区块设置，兼容外壳保存的面板偏好。</summary>
    private static async Task OpenPanelsAsync(IPage page)
    {
        await OpenBlockPanelsAsync(page);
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

    /// <summary>等待当前保存请求结束再只读获取 REST 正文，比较整树而非只比较排版属性。</summary>
    private static async Task SaveAndAssertAsync(IPage page, long id, JsonNode expected)
    {
        var response = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("ControlOrMeta+KeyS"),
            response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
        Assert.True(response.Ok, await response.TextAsync());
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        AssertJson(expected, JsonNode.Parse(await FetchBodyAsync(page, id))!);
    }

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

    /// <summary>用独立元素解析主题尺寸。画布预设以编辑器视口宽度计算流体字号。</summary>
    private static async Task<double> LengthPixelsAsync(IPage page, string value, bool canvasViewport = false)
    {
        Assert.True(await page.EvaluateAsync<bool>("value => CSS.supports('font-size', value)", value), "主题字号应为合法 CSS 尺寸：" + value);
        return await page.EvaluateAsync<double>("""
            ({value, canvasViewport}) => {
              const root = canvasViewport ? document.querySelector('.npe-canvas') : document.body;
              const probe = document.createElement('span');
              probe.style.cssText = 'position:absolute;visibility:hidden;pointer-events:none';
              probe.style.fontSize = canvasViewport ? value.replace(/vw\b/gi, 'cqw') : value;
              root.append(probe);
              try { return parseFloat(getComputedStyle(probe).fontSize); }
              finally { probe.remove(); }
            }
            """, new { value, canvasViewport });
    }

    /// <summary>生成与浏览器 computed style 一致的像素表示。</summary>
    private static string CssPixels(double value) => value.ToString("0.####", CultureInfo.InvariantCulture) + "px";

    /// <summary>把本站十六进制颜色预设转换为 computed style 的 RGB 表示。</summary>
    private static string Rgb(string value)
    {
        Assert.Matches("^#[0-9a-fA-F]{6}$", value);
        return $"rgb({int.Parse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)}, {int.Parse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)}, {int.Parse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)})";
    }

    /// <summary>以作者字号与主题的流体规则为输入，在相同视口求取实际排版尺寸。</summary>
    private static async Task<string[]> ProbeCustomTypographyAsync(ILocator block, string size)
    {
        var declaration = await block.EvaluateAsync<string>("block => block.style.fontSize");
        Assert.Contains(size, declaration, StringComparison.Ordinal);
        return await block.EvaluateAsync<string[]>("""
            (block, { size, declaration }) => {
              const root = block.closest('.npe-canvas') ?? document.body;
              const property = '--npe-font-size-' + size.replaceAll('.', '_');
              const probe = document.createElement('span');
              probe.style.cssText = 'position:absolute;visibility:hidden;font-size:' + declaration
                + ';line-height:1.8;letter-spacing:.05em';
              probe.style.setProperty(property, getComputedStyle(block).getPropertyValue(property));
              root.append(probe);
              try {
                const style = getComputedStyle(probe);
                return [style.fontSize, style.lineHeight, style.letterSpacing];
              } finally { probe.remove(); }
            }
            """, new { size, declaration });
    }

    /// <summary>核对渲染后的排版 CSS，画布与发布页使用同一断言。</summary>
    private static async Task AssertTypographyCssAsync(ILocator block, Preset family, Preset foreground, Preset background)
    {
        var metrics = await ProbeCustomTypographyAsync(block, "1.6rem");
        await Assertions.Expect(block).ToHaveCSSAsync("font-size", metrics[0]);
        await Assertions.Expect(block).ToHaveCSSAsync("font-family", family.Value);
        await Assertions.Expect(block).ToHaveCSSAsync("font-weight", "700");
        await Assertions.Expect(block).ToHaveCSSAsync("font-style", "italic");
        await Assertions.Expect(block).ToHaveCSSAsync("line-height", metrics[1]);
        await Assertions.Expect(block).ToHaveCSSAsync("letter-spacing", metrics[2]);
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
        await CaptureEditorAsync(page, "block-typography", name);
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
