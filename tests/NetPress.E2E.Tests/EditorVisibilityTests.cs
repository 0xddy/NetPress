using System.Text.Json;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>同一站点、同一篇文章验证区块可见性的真实 Chrome 操作、历史、持久化与发布断点。</summary>
public sealed class EditorVisibilityTests(HostFixture host) : E2EFlow(host)
{
    private static readonly string[] Texts =
    [
        "可见性起始参照段落。",
        "仅桌面隐藏的正文。",
        "仅平板隐藏的正文。",
        "仅移动隐藏的正文。",
        "完全省略的独有正文。",
        "三设备隐藏仍保留的正文。",
        "可见性末尾参照段落。",
    ];
    private static readonly string[] Devices = ["桌面端", "平板电脑", "移动端"];
    private static readonly string[] DeviceKeys = ["desktop", "tablet", "mobile"];
    private readonly List<string> _accessibilityFailures = [];

    /// <summary>一条场景覆盖单选与批量菜单、快捷键、取消、撤销、列表恢复、REST、预览和前台真实断点。</summary>
    [Fact]
    public async Task 区块可见性取消批量及撤销_设备切换不改正文_保存重开与发布断点无占位()
    {
        Ready();
        await using var session = await SignInAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            ViewportSize = new() { Width = 1440, Height = 900 },
            Locale = "zh-CN",
            StorageState = await session.Context.StorageStateAsync(),
        });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[block-visibility 页面错误] " + error);
        Console.WriteLine("[block-visibility Chrome] " + browser.Version);

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "区块可见性验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Locator(".npe-doc > p").ClickAsync();
        for (var index = 0; index < Texts.Length; index++)
        {
            if (index > 0)
                await page.Keyboard.PressAsync("Enter");
            await page.Keyboard.TypeAsync(Texts[index]);
        }

        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveTextAsync(Texts);
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var pristine = await FetchBodyAsync(page, id);
        AssertBody(pristine, new string?[Texts.Length]);
        await OpenPanelsAsync(page);

        // 菜单取消后恢复菜单焦点，既不写正文也不进入脏状态。
        await Paragraph(page, 1).ClickAsync();
        // 正文输入态跨外壳操作保留；两次实际移动恢复浮动栏，不改当前选区。
        await Paragraph(page, 1).HoverAsync(new() { Position = new() { X = 4, Y = 4 } });
        await Paragraph(page, 1).HoverAsync(new() { Position = new() { X = 12, Y = 4 } });
        var menu = await OpenOptionsAsync(page);
        await Assertions.Expect(VisibilityItem(menu, false).Locator(".npe-c-menu__shortcut")).ToHaveTextAsync("Ctrl+Shift+H");
        await VisibilityItem(menu, false).ClickAsync();
        var dialog = await DialogAsync(page);
        await ExpectChoicesAsync(dialog, false);
        await Assertions.Expect(ApplyButton(dialog)).ToBeDisabledAsync();
        var metrics = await SaveShotAsync(page, "01-nochoice-dialog", dialog);
        AssertDialogSize(metrics, 350.203125);
        await ScanAccessibilityAsync(page, "01-modal");
        await DeviceChoice(dialog, 0).CheckAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(VisibilityItem(menu, false)).ToBeFocusedAsync();
        await CloseMenuAsync(page);
        await ExpectSavedAsync(page);
        Assert.Equal(pristine, await FetchBodyAsync(page, id));
        await ExpectCanvasAsync(page, []);

        // 多选末尾两段，一次应用隐藏两段，一次撤销恢复两段。
        await Row(page, 5).Locator(".npe-lv__button").ClickAsync();
        await Row(page, 6).Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+KeyH");
        dialog = await DialogAsync(page, multiple: true);
        await OmitChoice(dialog).CheckAsync();
        await ApplyAsync(dialog);
        await ExpectCanvasAsync(page, [5, 6]);
        await SaveShotAsync(page, "02-batch-hidden", page.Locator(".npe-lv"));
        await UndoAsync(page);
        await ExpectCanvasAsync(page, []);
        await ExpectSavedAsync(page);
        AssertBody(await FetchBodyAsync(page, id), new string?[Texts.Length]);

        // 快捷键的取消恢复列表行焦点，再从画布快捷键应用桌面限制。
        var rowButton = Row(page, 1).Locator(".npe-lv__button");
        await rowButton.ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+KeyH");
        dialog = await DialogAsync(page);
        await OmitChoice(dialog).CheckAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(rowButton).ToBeFocusedAsync();
        await ExpectSavedAsync(page);
        await Paragraph(page, 1).ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+KeyH");
        dialog = await DialogAsync(page);
        await DeviceChoice(dialog, 0).CheckAsync();
        await SaveShotAsync(page, "03-partial-dialog", dialog);
        await ApplyAsync(dialog);
        await ExpectCanvasAsync(page, [1]);
        await ExpectHiddenInfoAsync(page, 1, "区块在 桌面端 上已隐藏");
        await SaveDraftAsync(page);
        var partialBody = await FetchBodyAsync(page, id);
        AssertBody(partialBody, [null, "desktop", null, null, null, null, null]);
        await rowButton.ClickAsync();
        var hiddenToolbar = page.Locator(".npe-wbt[role=toolbar]");
        await Assertions.Expect(hiddenToolbar.GetByRole(AriaRole.Button)).ToHaveCountAsync(3);
        var hiddenButton = hiddenToolbar.GetByRole(AriaRole.Button, new() { Name = "隐藏", Exact = true });
        await hiddenButton.ClickAsync();
        dialog = await DialogAsync(page);
        await ExpectChoicesAsync(dialog, false, 0);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(hiddenButton).ToBeFocusedAsync();
        await SaveShotAsync(page, "04-partial-hidden", page.Locator(".npe-block-visibility-info"));
        await ScanAccessibilityAsync(page, "04-hiddenstate");

        // 顶栏设备只影响预览，不能产生保存按钮、正文变化或额外历史步骤。
        await SwitchDeviceAsync(page, 1);
        await ExpectCanvasAsync(page, []);
        await Assertions.Expect(page.Locator(".npe-block-visibility-info")).ToHaveCountAsync(0);
        await SwitchDeviceAsync(page, 2);
        await ExpectCanvasAsync(page, []);
        await SwitchDeviceAsync(page, 0);
        await ExpectCanvasAsync(page, [1]);
        await ExpectSavedAsync(page);
        Assert.Equal(partialBody, await FetchBodyAsync(page, id));

        // 清空设备限制，保存 REST 应省略 visibility；撤销只恢复该次可见性设置。
        await rowButton.ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+KeyH");
        dialog = await DialogAsync(page);
        await ExpectChoicesAsync(dialog, false, 0);
        await DeviceChoice(dialog, 0).UncheckAsync();
        await ApplyAsync(dialog);
        await ExpectCanvasAsync(page, []);
        await Assertions.Expect(Row(page, 1).Locator(".npe-lv__lock")).ToHaveCountAsync(0);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), new string?[Texts.Length]);
        await SwitchDeviceAsync(page, 1);
        await SwitchDeviceAsync(page, 0);
        await UndoAsync(page);
        await ExpectCanvasAsync(page, [1]);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), [null, "desktop", null, null, null, null, null]);

        // 完全省略会收起设备选择，菜单应用与取消均保留原菜单焦点。
        await Paragraph(page, 4).ClickAsync();
        menu = await OpenOptionsAsync(page);
        await VisibilityItem(menu, false).ClickAsync();
        dialog = await DialogAsync(page);
        await OmitChoice(dialog).CheckAsync();
        await ExpectChoicesAsync(dialog, true);
        metrics = await SaveShotAsync(page, "05-fullomit-dialog", dialog);
        AssertDialogSize(metrics, 270.203125);
        await ScanAccessibilityAsync(page, "05-fullomit-modal");
        await ApplyAsync(dialog);
        await Assertions.Expect(VisibilityItem(menu, true)).ToBeFocusedAsync();
        await VisibilityItem(menu, true).ClickAsync();
        dialog = await DialogAsync(page);
        await ExpectChoicesAsync(dialog, true);
        await Assertions.Expect(ApplyButton(dialog)).ToBeDisabledAsync();
        await OmitChoice(dialog).UncheckAsync();
        await ExpectChoicesAsync(dialog, false);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(VisibilityItem(menu, true)).ToBeFocusedAsync();
        await CloseMenuAsync(page);
        await ExpectCanvasAsync(page, [1, 4]);
        await ExpectHiddenInfoAsync(page, 4, "区块已隐藏。");

        // 隐藏后的区块仍可从列表「显示」恢复，再用一次撤销还原完全省略。
        await Row(page, 4).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        menu = page.GetByRole(AriaRole.Menu);
        await VisibilityItem(menu, true).ClickAsync();
        dialog = await DialogAsync(page);
        await OmitChoice(dialog).UncheckAsync();
        await ApplyAsync(dialog);
        await Assertions.Expect(VisibilityItem(menu, false)).ToBeFocusedAsync();
        await CloseMenuAsync(page);
        await ExpectCanvasAsync(page, [1]);
        await Assertions.Expect(Row(page, 4).Locator(".npe-lv__lock")).ToHaveCountAsync(0);
        await UndoAsync(page);
        await ExpectCanvasAsync(page, [1, 4]);

        await SetDevicesAsync(page, 2, [1]);
        await SetDevicesAsync(page, 3, [2]);
        await SetDevicesAsync(page, 5, [0, 1, 2]);
        await ExpectCanvasAsync(page, [1, 4, 5]);
        await SaveDraftAsync(page);
        string?[] finalVisibility = [null, "desktop", "tablet", "mobile", "omitted", "all", null];
        var finalBody = await FetchBodyAsync(page, id);
        AssertBody(finalBody, finalVisibility);
        await AssertServerPreviewAsync(page, finalBody);

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await ExpectCanvasAsync(page, [1, 4, 5]);
        await ExpectHiddenInfoAsync(page, 4, "区块已隐藏。");
        await SaveShotAsync(page, "06-reopened-hidden", page.Locator(".npe-lv"));
        await ScanAccessibilityAsync(page, "06-reopened-hiddenstate");
        Assert.Equal(finalBody, await FetchBodyAsync(page, id));
        await Row(page, 5).Locator(".npe-lv__button").ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+KeyH");
        dialog = await DialogAsync(page);
        await ExpectChoicesAsync(dialog, false, 0, 1, 2);
        await Assertions.Expect(ApplyButton(dialog)).ToBeDisabledAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        // 重载后的 savedAt 为空，先通过保存按钮建立可观察的已保存状态。
        await SaveDraftAsync(page);
        Assert.Equal(finalBody, await FetchBodyAsync(page, id));
        await SwitchDeviceAsync(page, 1);
        await ExpectCanvasAsync(page, [2, 4, 5]);
        await SaveShotAsync(page, "07-tablet-canvas", page.Locator(".npe-app__canvas"));
        await SwitchDeviceAsync(page, 2);
        await ExpectCanvasAsync(page, [3, 4, 5]);
        await SaveShotAsync(page, "08-mobile-canvas", page.Locator(".npe-app__canvas"));
        await SwitchDeviceAsync(page, 0);
        await ExpectCanvasAsync(page, [1, 4, 5]);
        Assert.Equal(finalBody, await FetchBodyAsync(page, id));

        await PublishAsync(page);
        AssertBody(await FetchBodyAsync(page, id), finalVisibility);
        await using var guest = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            ViewportSize = new() { Width = 480, Height = 900 },
            Locale = "zh-CN",
        });
        var front = await guest.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        var response = await front.GotoAsync(await PermalinkAsync(page, id));
        Assert.NotNull(response);
        Assert.True(response.Ok);
        var html = await response.TextAsync();
        Assert.DoesNotContain(Texts[4], html, StringComparison.Ordinal);
        Assert.Contains(Texts[5], html, StringComparison.Ordinal);
        await Assertions.Expect(front.Locator("body")).Not.ToContainTextAsync(Texts[4]);
        foreach (var width in new[] { 480, 481, 782, 783 })
        {
            await front.SetViewportSizeAsync(width, 900);
            var hiddenIndex = width <= 480 ? 3 : width <= 782 ? 2 : 1;
            await AssertFrontAsync(front, hiddenIndex);
            await SaveShotAsync(front, $"09-front-{width}", front.Locator("main"));
            await ScanAccessibilityAsync(front, $"09-front-{width}");
        }

        Assert.Empty(_accessibilityFailures);
    }

    /// <summary>定位唯一正文段落，不用 CSS 类代替正文身份。</summary>
    private static ILocator Paragraph(IPage page, int index) => page.Locator(".npe-doc > p").Filter(new() { HasText = Texts[index] });

    /// <summary>按正文顺序定位原列表行。</summary>
    private static ILocator Row(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);

    /// <summary>匹配附有快捷键文字的显示或隐藏菜单。</summary>
    private static ILocator VisibilityItem(ILocator menu, bool hidden) => menu.GetByRole(AriaRole.Menuitem,
        new() { NameRegex = new Regex("^" + (hidden ? "显示" : "隐藏") + "(?:\\s|$)") });

    /// <summary>完全省略复选框。</summary>
    private static ILocator OmitChoice(ILocator dialog) => dialog.GetByRole(AriaRole.Checkbox, new() { Name = "从已发布的内容中省略", Exact = true });

    /// <summary>设备限制复选框。</summary>
    private static ILocator DeviceChoice(ILocator dialog, int device) => dialog.GetByRole(AriaRole.Checkbox, new() { Name = "在 " + Devices[device] + " 上隐藏", Exact = true });

    /// <summary>应用按钮。</summary>
    private static ILocator ApplyButton(ILocator dialog) => dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true });

    /// <summary>显示文档列表和区块设置。</summary>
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

    /// <summary>打开当前画布区块菜单。</summary>
    private static async Task<ILocator> OpenOptionsAsync(IPage page)
    {
        await page.Locator(".npe-wbt[role=toolbar]").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        var menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        return menu;
    }

    /// <summary>验证可见性弹窗的模态语义与单选或多选文案。</summary>
    private static async Task<ILocator> DialogAsync(IPage page, bool multiple = false)
    {
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "隐藏区块", Exact = true });
        await ExpectVisibleAsync(dialog);
        await Assertions.Expect(dialog).ToHaveAttributeAsync("aria-modal", "true");
        await Assertions.Expect(dialog.Locator("legend")).ToHaveTextAsync(multiple
            ? "选择要隐藏所选区块的视口大小。" : "选择要隐藏该区块的视口大小。");
        return dialog;
    }

    /// <summary>验证省略和设备限制分别保存，省略时设备选择从弹窗中消失。</summary>
    private static async Task ExpectChoicesAsync(ILocator dialog, bool omitted, params int[] devices)
    {
        await Assertions.Expect(OmitChoice(dialog)).ToBeCheckedAsync(new() { Checked = omitted });
        await Assertions.Expect(dialog.GetByRole(AriaRole.Checkbox)).ToHaveCountAsync(omitted ? 1 : 4);
        if (omitted)
            return;
        for (var index = 0; index < Devices.Length; index++)
        {
            await Assertions.Expect(DeviceChoice(dialog, index)).ToBeCheckedAsync(new() { Checked = devices.Contains(index) });
        }
    }

    /// <summary>通过应用按钮提交一次设置。</summary>
    private static async Task ApplyAsync(ILocator dialog)
    {
        await Assertions.Expect(ApplyButton(dialog)).ToBeEnabledAsync();
        await ApplyButton(dialog).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
    }

    /// <summary>关闭保留的菜单。</summary>
    private static async Task CloseMenuAsync(IPage page)
    {
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.GetByRole(AriaRole.Menu)).ToHaveCountAsync(0);
    }

    /// <summary>一次真实工具栏撤销。</summary>
    private static Task UndoAsync(IPage page) => page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    /// <summary>已保存状态应持续存在，设备切换不得让保存草稿重新出现。</summary>
    private static async Task ExpectSavedAsync(IPage page)
    {
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        await Assertions.Expect(page.Locator(".npe-header__save-draft")).ToHaveCountAsync(0);
    }

    /// <summary>只通过顶栏查看菜单切换设备。</summary>
    private static async Task SwitchDeviceAsync(IPage page, int device)
    {
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "查看", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^" + Devices[device] + "(?:\\s|$)") }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-app__canvas")).ToHaveClassAsync(new Regex("is-device-" + DeviceKeys[device]));
        await Assertions.Expect(page.Locator(".npe-header__save-draft")).ToHaveCountAsync(0);
    }

    /// <summary>通过列表快捷键给指定正文设置设备限制。</summary>
    private static async Task SetDevicesAsync(IPage page, int paragraph, int[] devices)
    {
        await Row(page, paragraph).Locator(".npe-lv__button").ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+KeyH");
        var dialog = await DialogAsync(page);
        foreach (var device in devices)
            await DeviceChoice(dialog, device).CheckAsync();
        await ExpectChoicesAsync(dialog, false, devices);
        await ApplyAsync(dialog);
    }

    /// <summary>正文保留全部文字，隐藏段落高度、边距与内边距为零，可见段落仍可读且有高度。</summary>
    private static async Task ExpectCanvasAsync(IPage page, int[] hidden)
    {
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveTextAsync(Texts);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-block-hidden")).ToHaveCountAsync(hidden.Length);
        for (var index = 0; index < Texts.Length; index++)
        {
            var paragraph = Paragraph(page, index);
            if (hidden.Contains(index))
            {
                await Assertions.Expect(paragraph).ToHaveCSSAsync("height", "0px");
                await Assertions.Expect(paragraph).ToHaveCSSAsync("visibility", "hidden");
                await Assertions.Expect(paragraph).ToHaveCSSAsync("opacity", "0");
                await Assertions.Expect(paragraph).ToHaveCSSAsync("margin-top", "0px");
                await Assertions.Expect(paragraph).ToHaveCSSAsync("margin-bottom", "0px");
                await Assertions.Expect(paragraph).ToHaveCSSAsync("padding", "0px");
                Assert.Equal(0, await paragraph.EvaluateAsync<double>("element => element.getBoundingClientRect().height"));
            }
            else
            {
                await ExpectVisibleAsync(paragraph);
                Assert.True(await paragraph.EvaluateAsync<double>("element => element.getBoundingClientRect().height") > 0);
            }
        }

        await Assertions.Expect(page.Locator(".npe-doc > *")).ToHaveCountAsync(Texts.Length);
    }

    /// <summary>隐藏区块的原列表行、隐藏图标、读屏说明与侧栏通知都可访问。</summary>
    private static async Task ExpectHiddenInfoAsync(IPage page, int index, string notice)
    {
        var row = Row(page, index);
        await row.Locator(".npe-lv__button").ClickAsync();
        await Assertions.Expect(row.Locator(".npe-lv__lock svg")).ToHaveCountAsync(1);
        await Assertions.Expect(row.Locator(".npe-lv__button")).ToHaveAccessibleDescriptionAsync("区块已隐藏。");
        await Assertions.Expect(page.Locator(".npe-block-visibility-info")).ToHaveTextAsync(notice);
    }

    /// <summary>逐块核对 REST 的正文身份和顶层可见性，清空后必须省略可选字段。</summary>
    private static void AssertBody(string body, string?[] expected)
    {
        using var document = JsonDocument.Parse(body);
        var blocks = document.RootElement.GetProperty("blocks").EnumerateArray().ToArray();
        Assert.Equal(Texts.Length, blocks.Length);
        Assert.Equal(Texts.Length, blocks.Select(block => block.GetProperty("id").GetString()).Distinct().Count());
        for (var index = 0; index < Texts.Length; index++)
        {
            var block = blocks[index];
            Assert.Equal("core/paragraph", block.GetProperty("type").GetString());
            Assert.Equal(Texts[index], block.GetProperty("attrs").GetProperty("text").GetString());
            Assert.False(block.GetProperty("attrs").TryGetProperty("visibility", out _));
            if (expected[index] is null)
            {
                Assert.False(block.TryGetProperty("visibility", out _));
                continue;
            }

            var visibility = block.GetProperty("visibility");
            if (expected[index] == "omitted")
            {
                Assert.Equal(JsonValueKind.False, visibility.ValueKind);
                continue;
            }

            var viewport = visibility.GetProperty("viewport");
            Assert.Equal(expected[index] == "all" ? 3 : 1, viewport.EnumerateObject().Count());
            foreach (var device in DeviceKeys.Where(device => expected[index] == "all" || expected[index] == device))
            {
                Assert.Equal(JsonValueKind.False, viewport.GetProperty(device).ValueKind);
            }
        }
    }

    /// <summary>调用编辑器使用的服务端渲染预览，完全省略内容必须可供画布恢复。</summary>
    private static async Task AssertServerPreviewAsync(IPage page, string body)
    {
        var preview = await page.EvaluateAsync<string>(
            """
            async body => {
              const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const tree = JSON.parse(body);
              const response = await fetch(`${ctx.apiBase}/blocks/render`, {
                method: 'POST', headers: { 'Content-Type': 'application/json', [ctx.csrf.header]: ctx.csrf.token },
                body: JSON.stringify({ tree }),
              });
              if (!response.ok) throw new Error(`预览渲染失败 ${response.status}: ${await response.text()}`);
              return (await response.json()).html;
            }
            """, body);
        Assert.Contains(Texts[4], preview, StringComparison.Ordinal);
        var omittedText = await page.EvaluateAsync<string>(
            "html => new DOMParser().parseFromString(html, 'text/html').querySelector('.np-block-omitted')?.textContent ?? ''", preview);
        Assert.Equal(Texts[4], omittedText);
        await WriteArtifactAsync("previewserver.html", preview);
    }

    /// <summary>前台按真实断点计算显示状态，并核对正文直接子节点没有省略区块的空包装。</summary>
    private static async Task AssertFrontAsync(IPage front, int hiddenIndex)
    {
        var paragraphs = front.Locator("main p").Filter(new() { HasTextRegex = new Regex(string.Join("|", Texts.Select(Regex.Escape))) });
        await Assertions.Expect(paragraphs).ToHaveTextAsync(Texts.Where((_, index) => index != 4));
        for (var index = 0; index < Texts.Length; index++)
        {
            if (index == 4)
                continue;
            var paragraph = front.Locator("main p").Filter(new() { HasText = Texts[index] });
            if (index == hiddenIndex || index == 5)
            {
                await Assertions.Expect(paragraph).ToHaveCSSAsync("display", "none");
                Assert.Equal(0, await paragraph.EvaluateAsync<double>("element => element.getBoundingClientRect().height"));
            }
            else
            {
                await ExpectVisibleAsync(paragraph);
                Assert.True(await paragraph.EvaluateAsync<double>("element => element.getBoundingClientRect().height") > 0);
            }
        }

        var structure = await paragraphs.First.EvaluateAsync<string>(
            """
            (element, lastText) => {
              const siblings = [...element.parentElement.children];
              const first = siblings.indexOf(element);
              const last = siblings.findIndex(child => child.textContent === lastText);
              return JSON.stringify(siblings.slice(first, last + 1).map(child => ({ tag: child.tagName, text: child.textContent })));
            }
            """, Texts[^1]);
        using var document = JsonDocument.Parse(structure);
        var children = document.RootElement.EnumerateArray().ToArray();
        Assert.Equal(Texts.Length - 1, children.Length);
        Assert.All(children, child => Assert.Equal("P", child.GetProperty("tag").GetString()));
        Assert.Equal(Texts.Where((_, index) => index != 4), children.Select(child => child.GetProperty("text").GetString()));
    }

    /// <summary>与 WordPress 参考站实测尺寸比较，容忍半像素舍入。</summary>
    private static void AssertDialogSize(JsonElement metrics, double height)
    {
        var rect = metrics.GetProperty("dialog").GetProperty("rect");
        Assert.InRange(rect.GetProperty("width").GetDouble(), 399.5, 400.5);
        Assert.InRange(rect.GetProperty("height").GetDouble(), height - 0.5, height + 0.5);
    }

    /// <summary>字体与布局稳定后保存整页、局部截图和实际计算样式。</summary>
    private static async Task<JsonElement> SaveShotAsync(IPage page, string stage, ILocator target)
    {
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var element = await target.ElementHandleAsync();
        Assert.NotNull(element);
        await element.WaitForElementStateAsync(ElementState.Stable);
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-visibility");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, stage + ".png"), Animations = ScreenshotAnimations.Disabled });
        await target.ScreenshotAsync(new() { Path = Path.Combine(directory, stage + "-detail.png"), Animations = ScreenshotAnimations.Disabled });
        var json = await page.EvaluateAsync<string>(
            """
            () => {
              const measure = element => {
                if (!element) return null;
                const style = getComputedStyle(element);
                return {
                  text: element.textContent, rect: element.getBoundingClientRect().toJSON(),
                  display: style.display, visibility: style.visibility, opacity: style.opacity,
                  font: style.font, color: style.color, backgroundColor: style.backgroundColor,
                  height: style.height, padding: style.padding, margin: style.margin, gap: style.gap,
                  checked: element.checked ?? null, focused: element === document.activeElement,
                };
              };
              const one = selector => measure(document.querySelector(selector));
              const all = selector => [...document.querySelectorAll(selector)].map(measure);
              return JSON.stringify({
                userAgent: navigator.userAgent, viewport: { width: innerWidth, height: innerHeight },
                dialog: one('.npe-block-visibility[role=dialog]'),
                legend: one('.npe-block-visibility legend'), options: one('.npe-block-visibility__options'),
                checkboxes: all('.npe-block-visibility input'), deviceRows: all('.npe-block-visibility__device'),
                buttons: all('.npe-block-visibility__actions button'),
                info: one('.npe-block-visibility-info'), list: all('.npe-lv tr[role=row]'),
                paragraphs: all('.npe-doc > p, main p'),
              }, null, 2);
            }
            """);
        await WriteArtifactAsync(stage + ".metrics.json", json);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>记录模态、隐藏态和前台 axe，最终要求严重与致命违例为零。</summary>
    private async Task ScanAccessibilityAsync(IPage page, string stage)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        var summary = $"{stage} axe 违例 {result.Violations.Length} 项，critical/serious {severe.Length} 项。";
        Console.WriteLine(summary);
        _accessibilityFailures.AddRange(severe.Select(violation => $"{stage} [{violation.Impact}] {violation.Id}"));
        var raw = await page.EvaluateAsync<string>("async () => JSON.stringify((await axe.run()).violations, null, 2)");
        await WriteArtifactAsync(stage + "-axe.json", raw);
        await WriteArtifactAsync(stage + "-axe.txt", summary);
    }

    /// <summary>所有验收产物写入指定的可见性目录。</summary>
    private static Task WriteArtifactAsync(string name, string contents)
    {
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-visibility");
        Directory.CreateDirectory(directory);
        return File.WriteAllTextAsync(Path.Combine(directory, name), contents, TestContext.Current.CancellationToken);
    }
}
