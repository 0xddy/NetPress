using System.Text.Json;
using System.Text.Json.Nodes;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>一个真实 Chrome 场景贯通流式与受限布局、嵌套间距、预览和发布几何。</summary>
public sealed class EditorLayoutTests(HostFixture host) : E2EFlow(host)
{
    private const string Fixture = """
        {"v":1,"ignoredHookedBlocks":["future/layout"],"blocks":[
          {"id":"layout01","type":"core/group","name":"布局来源","v":3,"attrs":{"anchor":"layout-outer","customPaddingLeft":"16px","customPaddingRight":"16px","layout":{"future":{"keep":[42,true,null]}},"future":{"keep":"外层"}},"children":[
            {"id":"layout11","type":"core/paragraph","attrs":{"text":"第一子块无起始间距。","className":"layout-first"},"children":[]},
            {"id":"layout12","type":"core/paragraph","attrs":{"text":"第二子块使用外层间距。","className":"layout-second"},"children":[]},
            {"id":"layout13","type":"core/group","name":"嵌套间距","attrs":{"anchor":"layout-inner","customBlockGap":"8px","layout":{"type":"default","future":"内层"}},"children":[
              {"id":"layout21","type":"core/paragraph","attrs":{"text":"嵌套第一段。","className":"layout-inner-first"},"children":[]},
              {"id":"layout22","type":"core/paragraph","attrs":{"text":"嵌套第二段。","className":"layout-inner-second"},"children":[]}]},
            {"id":"layout14","type":"core/group","attrs":{"anchor":"layout-wide","align":"wide"},"children":[{"id":"layout24","type":"core/paragraph","attrs":{"text":"宽幅子组。"},"children":[]}]},
            {"id":"layout15","type":"core/group","attrs":{"anchor":"layout-full","align":"full"},"children":[{"id":"layout25","type":"core/paragraph","attrs":{"text":"全幅子组。"},"children":[]}]},
            {"id":"layout16","type":"core/paragraph","attrs":{"text":"明确外边距覆盖区块间距。","className":"layout-explicit","customMarginTop":"13px"},"children":[]}]},
          {"id":"layout02","type":"core/group","name":"绑定布局","bindings":{"layout":{"source":"future/layout","args":{"keep":true}},"blockGap":{"source":"future/gap","args":{"keep":42}}},"attrs":{"anchor":"layout-bound","layout":{"type":"constrained","contentSize":"200px","wideSize":"400px","justifyContent":"right","future":{"bound":true}},"blockGap":"20","future":{"bound":true}},"children":[{"id":"layout31","type":"core/paragraph","attrs":{"text":"绑定目标保留。"},"children":[]}]},
          {"id":"layout03","type":"core/paragraph","name":"未支持布局","attrs":{"text":"无布局能力仍保留未知数据。","className":"layout-unsupported","layout":{"type":"constrained","future":[1,2]},"customBlockGap":"77px","future":{"unsupported":true}},"children":[]}
        ]}
        """;

    [Fact]
    public async Task 流式和受限布局同步工具栏与间距_保存重开预览发布保持完整树和几何()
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
        });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        Console.WriteLine("[block-layout Chrome] " + browser.Version);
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

    /// <summary>可见控件负责正文写入，同源 API 只读取正文及生成预览。</summary>
    private async Task RunScenarioAsync(IPage page, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "布局验收 " + TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds());
        await page.Keyboard.PressAsync("Control+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var expected = JsonNode.Parse(Fixture)!;
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);

        // 原生 group 的 DOMSerializer contentDOM 就是组本身，没有额外内容包装层。
        var outer = page.Locator(".npe-doc #layout-outer");
        await Assertions.Expect(outer.Locator(":scope > *")).ToHaveCountAsync(6);
        await Assertions.Expect(outer.Locator(":scope > .layout-first")).ToHaveCountAsync(1);
        await Assertions.Expect(outer).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-layout-flow"));
        await Assertions.Expect(LayoutSwitch(page)).Not.ToBeCheckedAsync();
        await Assertions.Expect(LayoutNumber(page, "内容宽度")).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "更改项目对齐", Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(GapSlider(page)).ToBeVisibleAsync();

        // 流布局同样支持预设、明确的零、自定义间距；嵌套容器保持自己的 8px。
        await GapSlider(page).PressAsync("ArrowRight");
        Attrs(expected)["blockGap"] = "10";
        await SaveAndAssertAsync(page, id, expected);
        await AssertGapAsync(page, "8px");
        await GapSlider(page).PressAsync("Home");
        Attrs(expected).Remove("blockGap");
        Attrs(expected)["customBlockGap"] = "0";
        await SaveAndAssertAsync(page, id, expected);
        await AssertGapAsync(page, "0px");
        await GapRow(page).GetByRole(AriaRole.Button, new() { Name = "设置自定义值", Exact = true }).ClickAsync();
        await GapNumber(page).FillAsync("24");
        Attrs(expected)["customBlockGap"] = "24px";
        await SaveAndAssertAsync(page, id, expected);
        await AssertGapAsync(page, "24px");
        await ScreenshotAsync(page, "01-flow");
        await ScanAsync(page, "01-flow");

        await LayoutSwitch(page).CheckAsync();
        Layout(expected)["type"] = "constrained";
        foreach (var label in new[] { "内容宽度", "宽幅", "对齐" })
            await LayoutOptionAsync(page, "显示 " + label, AriaRole.Menuitemcheckbox);
        // 只展开选项不写入值，完整树中仍保留插件扩展字段。
        await SaveAndAssertAsync(page, id, expected);
        await LayoutNumber(page, "内容宽度").FillAsync("320");
        await LayoutNumber(page, "宽幅").FillAsync("480");
        Layout(expected)["contentSize"] = "320px";
        Layout(expected)["wideSize"] = "480px";
        await Assertions.Expect(Radio(page, "居中对齐项")).ToHaveAttributeAsync("aria-checked", "true");
        foreach (var (value, label) in new[] { ("left", "左对齐项"), ("center", "居中对齐项"), ("right", "右对齐项") })
        {
            await Radio(page, label).ClickAsync();
            Layout(expected)["justifyContent"] = value;
            await SaveAndAssertAsync(page, id, expected);
            await AssertGeometryAsync(page, value);
            await OpenAlignmentMenuAsync(page);
            await Assertions.Expect(page.GetByRole(AriaRole.Menuitem)).ToHaveTextAsync(["左对齐项", "居中对齐项", "右对齐项"]);
            // 图标随侧栏更新；菜单入口使用相同项目对齐值。
            Assert.Equal(await Radio(page, label).Locator("svg").InnerHTMLAsync(),
                await page.GetByRole(AriaRole.Button, new() { Name = "更改项目对齐", Exact = true }).Locator("svg").InnerHTMLAsync());
            await page.Keyboard.PressAsync("Escape");
        }
        foreach (var (value, label) in new[] { ("left", "左对齐项"), ("center", "居中对齐项"), ("right", "右对齐项") })
        {
            await OpenAlignmentMenuAsync(page);
            await page.GetByRole(AriaRole.Menuitem, new() { Name = label, Exact = true }).ClickAsync();
            Layout(expected)["justifyContent"] = value;
            await Assertions.Expect(Radio(page, label)).ToHaveAttributeAsync("aria-checked", "true");
            await SaveAndAssertAsync(page, id, expected);
            await AssertGeometryAsync(page, value);
        }
        await AssertGapAsync(page, "24px");
        await ScreenshotAsync(page, "02-constrained");
        await ScanAsync(page, "02-constrained");

        // 分别重置布局与间距，撤销必须恢复完整树，未知 layout 键从未被清除。
        await LayoutOptionAsync(page, "重置全部", AriaRole.Menuitem);
        var reset = expected.DeepClone();
        foreach (var name in new[] { "contentSize", "wideSize", "justifyContent" })
            Layout(reset).Remove(name);
        Layout(reset)["type"] = "default";
        await Assertions.Expect(LayoutSwitch(page)).Not.ToBeCheckedAsync();
        await SaveAndAssertAsync(page, id, reset);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);
        await page.Locator(".npe-dimensions").GetByRole(AriaRole.Button, new() { Name = "尺寸 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置 区块间距", Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        reset = expected.DeepClone();
        Attrs(reset).Remove("customBlockGap");
        await Assertions.Expect(GapSlider(page)).ToBeVisibleAsync();
        await SaveAndAssertAsync(page, id, reset);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);

        await SelectAsync(page, 1);
        await Assertions.Expect(LayoutSwitch(page)).ToBeDisabledAsync();
        await Assertions.Expect(LayoutNumber(page, "内容宽度")).ToBeDisabledAsync();
        await Assertions.Expect(LayoutNumber(page, "宽幅")).ToBeDisabledAsync();
        foreach (var label in new[] { "左对齐项", "居中对齐项", "右对齐项" })
            await Assertions.Expect(Radio(page, label)).ToBeDisabledAsync();
        await Assertions.Expect(GapSlider(page)).ToBeDisabledAsync();
        await Assertions.Expect(GapRow(page).GetByRole(AriaRole.Button, new() { Name = "设置自定义值", Exact = true })).ToBeDisabledAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "更改项目对齐", Exact = true })).ToBeDisabledAsync();
        await SelectAsync(page, 2);
        await Assertions.Expect(page.Locator(".npe-layout")).ToHaveCountAsync(0);
        await Assertions.Expect(GapSlider(page)).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc .layout-unsupported")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-layout-"));
        await SaveAndAssertAsync(page, id, expected);

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await SelectAsync(page, 0);
        await Assertions.Expect(LayoutNumber(page, "内容宽度")).ToHaveValueAsync("320");
        await Assertions.Expect(LayoutNumber(page, "宽幅")).ToHaveValueAsync("480");
        await Assertions.Expect(GapNumber(page)).ToHaveValueAsync("24");
        await Assertions.Expect(Radio(page, "右对齐项")).ToHaveAttributeAsync("aria-checked", "true");
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));
        await AssertGeometryAsync(page, "right");
        await AssertGapAsync(page, "24px");
        await AssertPreviewAsync(page, expected);
        await ScreenshotAsync(page, "03-reopened");
        await ScanAsync(page, "03-reopened");
        await PublishAsync(page);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));

        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1100 } });
        var front = await guest.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        await front.GotoAsync(await PermalinkAsync(page, id));
        await AssertGeometryAsync(front, "right");
        await AssertGapAsync(front, "24px");
        await ScreenshotAsync(front, "04-published");
        await ScanAsync(front, "04-published");
    }

    /// <summary>比较容器内相对几何，避免编辑器与前台各自的页面宽度影响断言。</summary>
    private static async Task AssertGeometryAsync(IPage page, string justify)
    {
        await Assertions.Expect(page.Locator("#layout-outer > .layout-first")).ToHaveCSSAsync("max-width", "320px");
        await Assertions.Expect(page.Locator("#layout-wide")).ToHaveCSSAsync("max-width", "480px");
        await Assertions.Expect(page.Locator("#layout-full")).ToHaveCSSAsync("margin-left", "-16px");
        await Assertions.Expect(page.Locator("#layout-full")).ToHaveCSSAsync("margin-right", "-16px");
        await Assertions.Expect(page.Locator("#layout-outer")).ToHaveCSSAsync("padding-left", "16px");
        await Assertions.Expect(page.Locator("#layout-outer")).ToHaveCSSAsync("padding-right", "16px");
        var geometry = await page.Locator("#layout-outer").EvaluateAsync<JsonElement>("""
            outer => {
              const rect = outer.getBoundingClientRect(), css = getComputedStyle(outer);
              const left = rect.left + parseFloat(css.borderLeftWidth);
              const right = rect.right - parseFloat(css.borderRightWidth);
              const contentLeft = left + parseFloat(css.paddingLeft);
              const contentRight = right - parseFloat(css.paddingRight);
              const blocks = ['.layout-first', '#layout-wide', '#layout-full'].map(selector => {
                const child = outer.querySelector(selector), box = child.getBoundingClientRect();
                return { left: box.left, right: box.right, width: box.width };
              });
              return { left, right, contentLeft, contentRight, blocks };
            }
            """);
        var blocks = geometry.GetProperty("blocks");
        for (var i = 0; i < 2; i++)
        {
            Near(i == 0 ? 320 : 480, blocks[i].GetProperty("width").GetDouble(), "普通/宽幅实际宽度");
            var left = blocks[i].GetProperty("left").GetDouble();
            var right = blocks[i].GetProperty("right").GetDouble();
            var contentLeft = geometry.GetProperty("contentLeft").GetDouble();
            var contentRight = geometry.GetProperty("contentRight").GetDouble();
            if (justify == "left")
                Near(contentLeft, left, "左对齐几何");
            else if (justify == "right")
                Near(contentRight, right, "右对齐几何");
            else
                Near(contentLeft + contentRight, left + right, "居中几何");
        }
        // 同时验证两边和宽度，能捕获 alignfull width:100% 与负 margin 的冲突。
        Near(geometry.GetProperty("left").GetDouble(), blocks[2].GetProperty("left").GetDouble(), "全幅左侧抵达 padding 外沿");
        Near(geometry.GetProperty("right").GetDouble(), blocks[2].GetProperty("right").GetDouble(), "全幅右侧抵达 padding 外沿");
        Near(geometry.GetProperty("right").GetDouble() - geometry.GetProperty("left").GetDouble(), blocks[2].GetProperty("width").GetDouble(), "全幅实际宽度");
    }

    private static void Near(double expected, double actual, string label) =>
        Assert.True(Math.Abs(expected - actual) <= 1, $"{label}：预期 {expected}，实际 {actual}");

    private static async Task AssertGapAsync(IPage page, string gap)
    {
        await Assertions.Expect(page.Locator("#layout-outer > .layout-first")).ToHaveCSSAsync("margin-top", "0px");
        await Assertions.Expect(page.Locator("#layout-outer > .layout-second")).ToHaveCSSAsync("margin-top", gap);
        await Assertions.Expect(page.Locator("#layout-inner")).ToHaveCSSAsync("margin-top", gap);
        await Assertions.Expect(page.Locator("#layout-inner > .layout-inner-first")).ToHaveCSSAsync("margin-top", "0px");
        await Assertions.Expect(page.Locator("#layout-inner > .layout-inner-second")).ToHaveCSSAsync("margin-top", "8px");
        await Assertions.Expect(page.Locator("#layout-outer > .layout-explicit")).ToHaveCSSAsync("margin-top", "13px");
        var distances = await page.Locator("#layout-outer").EvaluateAsync<JsonElement>("""
            outer => {
              const first = outer.querySelector('.layout-first');
              const second = outer.querySelector('.layout-second');
              const innerFirst = outer.querySelector('.layout-inner-first');
              const innerSecond = outer.querySelector('.layout-inner-second');
              return {
                outer: second.getBoundingClientRect().top - first.getBoundingClientRect().bottom,
                expected: parseFloat(getComputedStyle(second).marginTop),
                inner: innerSecond.getBoundingClientRect().top - innerFirst.getBoundingClientRect().bottom
              };
            }
            """);
        Near(distances.GetProperty("expected").GetDouble(), distances.GetProperty("outer").GetDouble(), "外层实际间距");
        Near(8, distances.GetProperty("inner").GetDouble(), "嵌套实际间距");
    }

    /// <summary>通过页面的同源请求上下文调用预览，逐项核对 HTML 类与动态 CSS 的配套关系。</summary>
    private static async Task AssertPreviewAsync(IPage page, JsonNode tree)
    {
        var context = await page.EvaluateAsync<JsonElement>("JSON.parse(document.querySelector('script[data-np-ctx]').textContent)");
        var csrf = context.GetProperty("csrf");
        var response = await page.APIRequest.PostAsync(context.GetProperty("apiBase").GetString() + "/blocks/render", new()
        {
            Data = new JsonObject { ["tree"] = tree.DeepClone() }.ToJsonString(),
            Headers = new Dictionary<string, string>
            {
                [csrf.GetProperty("header").GetString()!] = csrf.GetProperty("token").GetString()!,
                ["Content-Type"] = "application/json",
            },
        });
        Assert.True(response.Ok, await response.TextAsync());
        var result = JsonNode.Parse(await response.TextAsync())!;
        var html = result["html"]!.GetValue<string>();
        var styles = result["styles"]!.AsArray().Select(static item => item!.GetValue<string>()).ToArray();
        Assert.NotEmpty(styles);
        Assert.Equal(styles.Length, styles.Distinct(StringComparer.Ordinal).Count());
        var css = string.Join(Environment.NewLine, styles);
        var classes = await page.EvaluateAsync<string[]>("""
            html => {
              const doc = new DOMParser().parseFromString(html, 'text/html');
              return [...doc.querySelectorAll('.is-layout-flow,.is-layout-constrained')]
                .map(node => [...node.classList].find(name => name.startsWith('np-layout-')));
            }
            """, html);
        Assert.NotEmpty(classes);
        foreach (var name in classes.Distinct(StringComparer.Ordinal))
            Assert.Contains("." + name + ">*{", css, StringComparison.Ordinal);
        Assert.Contains("--np-parent-content:320px;", css, StringComparison.Ordinal);
        Assert.Contains("--np-parent-wide:480px;", css, StringComparison.Ordinal);
        Assert.Contains("--np-parent-block-gap:24px;", css, StringComparison.Ordinal);
        Assert.Contains("--np-parent-block-gap:8px;", css, StringComparison.Ordinal);
        Assert.Contains("--np-parent-padding-left:16px;--np-parent-padding-right:16px;", css, StringComparison.Ordinal);
        var editorClasses = await page.Locator(".npe-doc #layout-outer, .npe-doc #layout-inner, .npe-doc #layout-wide, .npe-doc #layout-full")
            .EvaluateAllAsync<string[]>("nodes => nodes.map(node => [...node.classList].find(name => name.startsWith('np-layout-')))");
        foreach (var name in editorClasses)
            Assert.Contains(name, classes);
    }

    private static JsonObject Attrs(JsonNode tree) => tree["blocks"]![0]!["attrs"]!.AsObject();
    private static JsonObject Layout(JsonNode tree) => Attrs(tree)["layout"]!.AsObject();
    private static ILocator LayoutSwitch(IPage page) => page.Locator(".npe-layout").GetByRole(AriaRole.Switch, new() { Name = "内部区块使用内容宽度", Exact = true });
    private static ILocator LayoutNumber(IPage page, string label) => page.Locator(".npe-layout").GetByRole(AriaRole.Spinbutton, new() { Name = label, Exact = true });
    private static ILocator Radio(IPage page, string label) => page.Locator(".npe-layout").GetByRole(AriaRole.Radio, new() { Name = label, Exact = true });
    private static ILocator GapSlider(IPage page) => page.Locator(".npe-dimensions").GetByRole(AriaRole.Slider, new() { Name = "区块间距", Exact = true });
    private static ILocator GapNumber(IPage page) => page.Locator(".npe-dimensions").GetByRole(AriaRole.Spinbutton, new() { Name = "区块间距", Exact = true });
    private static ILocator GapRow(IPage page) => page.Locator(".npe-dimensions .npe-spacing-row").Filter(new() { Has = page.GetByRole(AriaRole.Slider, new() { Name = "区块间距", Exact = true }) });
    private static Task SelectAsync(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index).Locator(".npe-lv__button").ClickAsync();
    private static Task UndoAsync(IPage page) => page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
    private static async Task OpenAlignmentMenuAsync(IPage page)
    {
        // 侧栏输入或保存后浮动工具栏收起；通过真实列表选择恢复根组工具栏。
        await SelectAsync(page, 0);
        await page.GetByRole(AriaRole.Button, new() { Name = "更改项目对齐", Exact = true }).ClickAsync();
    }

    private static async Task LayoutOptionAsync(IPage page, string name, AriaRole role)
    {
        await page.Locator(".npe-layout").GetByRole(AriaRole.Button, new() { Name = "布局 选项", Exact = true }).ClickAsync();
        await page.GetByRole(role, new() { Name = name, Exact = true }).ClickAsync();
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
        var directory = Path.Combine(RepoPaths.Artifacts, "block-layout");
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
