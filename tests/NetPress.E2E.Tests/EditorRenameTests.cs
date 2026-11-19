using System.Text.Json;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>同一站点、同一篇新草稿验证区块重命名的真实 Chrome 交互、历史与前后台往返。</summary>
public sealed class EditorRenameTests(HostFixture host) : E2EFlow(host)
{
    private const string ParagraphText = "重命名验收正文，内容保持不变。";
    private const string CancelledName = "取消后不应保存的名称";
    private const string CustomName = "  导语 · 编辑内部名称  ";
    private const string FinalName = "  重点摘要 · 内部区块标签  ";
    private readonly List<string> _accessibilityFailures = [];

    /// <summary>一条场景串起取消、保存、清空、撤销、菜单与快捷键、副本、持久化及匿名发布页面。</summary>
    [Fact]
    public async Task 区块重命名取消保存清空撤销_键盘及副本保留名称_保存重开与发布不泄漏名称()
    {
        Ready();
        await using var session = await SignInAsync();
        // 复用现有登录与临时站点，在本机 Chrome 中完成全部编辑及像素测量。
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Channel = "chrome",
            Headless = true,
        });
        await using var context = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            ViewportSize = new() { Width = 1440, Height = 900 },
            Locale = "zh-CN",
            StorageState = await session.Context.StorageStateAsync(),
        });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[block-rename 页面错误] " + error);
        Console.WriteLine("[block-rename Chrome] " + browser.Version);

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "区块重命名验收 " + Guid.NewGuid().ToString("N")[..8]);
        var paragraphs = page.Locator(".npe-doc > p");
        await paragraphs.FillAsync(ParagraphText);
        await OpenPanelsAsync(page);
        await paragraphs.ClickAsync();
        await ExpectLabelsAsync(page, "", 1);
        var description = await page.Locator(".npe-block-card__description").InnerTextAsync();

        // 未改动时不能保存，取消草稿名称不应改变列表、右卡、正文或存储。
        // 填写正文后折叠选区仍在输入态；两次不同坐标的真实移动恢复工具栏并保留光标。
        await paragraphs.HoverAsync(new() { Position = new() { X = 4, Y = 4 } });
        await paragraphs.HoverAsync(new() { Position = new() { X = 12, Y = 4 } });
        var menu = await OpenOptionsAsync(page);
        var rename = RenameItem(menu);
        await Assertions.Expect(rename.Locator(".npe-c-menu__shortcut")).ToHaveTextAsync("Ctrl+Alt+R");
        await rename.ClickAsync();
        var dialog = await RenameDialogAsync(page, "");
        var metrics = await SaveShotAsync(page, "01-empty-dialog", dialog);
        // 对照 artifacts/wp-rename-measurements.json，容忍亚像素舍入。
        Assert.InRange(metrics.GetProperty("dialog").GetProperty("rect").GetProperty("width").GetDouble(), 399.5, 400.5);
        Assert.InRange(metrics.GetProperty("input").GetProperty("rect").GetProperty("height").GetDouble(), 39.5, 40.5);
        await ScanAccessibilityAsync(page, "01-empty-dialog");
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true }).FillAsync(CancelledName);
        await Assertions.Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true })).ToBeEnabledAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await CloseMenuAsync(page);
        await paragraphs.ClickAsync();
        await ExpectLabelsAsync(page, "", 1);
        await Assertions.Expect(paragraphs).ToHaveTextAsync(ParagraphText);
        await SaveDraftAsync(page);
        await Assertions.Expect(page).ToHaveURLAsync(EditUrl(), new() { Timeout = Timeout });
        var id = ContentIdOf(page.Url);
        AssertBody(await FetchBodyAsync(page, id), [null]);

        // 从菜单首项用方向键经过锁定，再进入紧随其后的重命名，验证顺序与键盘入口。
        await paragraphs.ClickAsync();
        menu = await OpenOptionsAsync(page);
        var labels = await menu.Locator("[role=menuitem]:not(:disabled) .npe-c-menu__text > span:first-child").AllTextContentsAsync();
        var lockIndex = labels.ToList().IndexOf("锁定");
        Assert.InRange(lockIndex, 0, labels.Count - 2);
        Assert.Equal("重命名", labels[lockIndex + 1]);
        await page.Keyboard.PressAsync("Home");
        for (var index = 0; index < lockIndex; index++)
        {
            await page.Keyboard.PressAsync("ArrowDown");
        }

        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { Name = "锁定", Exact = true })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await Assertions.Expect(RenameItem(menu)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        dialog = await RenameDialogAsync(page, "");
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true }).FillAsync(CustomName);
        await SaveRenameAsync(dialog);
        await ExpectVisibleAsync(menu);
        await Assertions.Expect(RenameItem(menu)).ToBeFocusedAsync();
        await SaveShotAsync(page, "02-saved-menu-focus", menu);
        await ScanAccessibilityAsync(page, "02-saved-menu-focus");
        await CloseMenuAsync(page);
        await paragraphs.ClickAsync();
        await ExpectLabelsAsync(page, CustomName, 1);
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button"))
            .ToHaveAttributeAsync("aria-label", "段落：更改区块类型或样式");
        await Assertions.Expect(page.Locator(".npe-block-card__description")).ToHaveTextAsync(description);
        await Assertions.Expect(paragraphs).ToHaveTextAsync(ParagraphText);
        await SaveShotAsync(page, "03-custom-name-list-card", page.Locator(".npe-block-card"));
        await ScanAccessibilityAsync(page, "03-custom-name-list-card");
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), CustomName);

        // 画布单选快捷键打开弹窗，清空恢复默认名；保存后仍能独立撤销这一笔名称变更。
        await paragraphs.ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyR");
        dialog = await RenameDialogAsync(page, CustomName);
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true }).FillAsync("");
        await SaveRenameAsync(dialog);
        await paragraphs.ClickAsync();
        await ExpectLabelsAsync(page, "", 1);
        await Assertions.Expect(paragraphs).ToHaveTextAsync(ParagraphText);
        await SaveShotAsync(page, "04-cleared-name", page.Locator(".npe-block-card"));
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), [null]);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await paragraphs.ClickAsync();
        await ExpectLabelsAsync(page, CustomName, 1);
        await Assertions.Expect(paragraphs).ToHaveTextAsync(ParagraphText);

        // 列表单选快捷键使用当前名称，Escape 取消后焦点返回原行，再通过同一入口保存。
        var rows = page.Locator(".npe-lv tr[role=row][aria-level='1']");
        var rowButton = rows.First.Locator(".npe-lv__button");
        await rowButton.ClickAsync();
        await Assertions.Expect(rowButton).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyR");
        dialog = await RenameDialogAsync(page, CustomName);
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true }).FillAsync(CancelledName);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(rowButton).ToBeFocusedAsync();
        await ExpectLabelsAsync(page, CustomName, 1);
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyR");
        dialog = await RenameDialogAsync(page, CustomName);
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true }).FillAsync(FinalName);
        await SaveRenameAsync(dialog);
        await Assertions.Expect(rowButton).ToBeFocusedAsync();
        await ExpectLabelsAsync(page, FinalName, 1);

        // 列表菜单也要保留名称、未修改禁用保存；创建副本沿用名称并生成独立区块身份。
        await rows.First.GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        menu = page.GetByRole(AriaRole.Menu);
        await RenameItem(menu).ClickAsync();
        dialog = await RenameDialogAsync(page, FinalName);
        await SaveShotAsync(page, "05-list-rename-dialog", dialog);
        await ScanAccessibilityAsync(page, "05-list-rename-dialog");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(RenameItem(menu)).ToBeFocusedAsync();
        await menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^创建副本(?:\\s|$)") }).ClickAsync();
        await Assertions.Expect(paragraphs).ToHaveTextAsync([ParagraphText, ParagraphText]);
        await paragraphs.Last.ClickAsync();
        await ExpectLabelsAsync(page, FinalName, 2);

        // 键盘光标移到副本时，旧画布选区仍在原块；快捷键必须修改光标所在行。
        const string cursorName = "仅用于验证副本光标行";
        await rows.First.Locator(".npe-lv__button").ClickAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await Assertions.Expect(rows.Last.Locator(".npe-lv__button")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyR");
        dialog = await RenameDialogAsync(page, FinalName);
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true }).FillAsync(cursorName);
        await SaveRenameAsync(dialog);
        await Assertions.Expect(rows.Locator(".npe-lv__title")).ToHaveTextAsync([FinalName, cursorName]);
        await Assertions.Expect(paragraphs).ToHaveTextAsync([ParagraphText, ParagraphText]);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await paragraphs.Last.ClickAsync();
        await ExpectLabelsAsync(page, FinalName, 2);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), FinalName, FinalName);

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenPanelsAsync(page);
        await paragraphs.Last.ClickAsync();
        await Assertions.Expect(paragraphs).ToHaveTextAsync([ParagraphText, ParagraphText]);
        await ExpectLabelsAsync(page, FinalName, 2);
        await Assertions.Expect(page.Locator(".npe-block-card__description")).ToHaveTextAsync(description);
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button"))
            .ToHaveAttributeAsync("aria-label", "段落：更改区块类型或样式");
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyR");
        dialog = await RenameDialogAsync(page, FinalName);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await paragraphs.Last.ClickAsync();
        await SaveShotAsync(page, "06-reopened-list-card", page.Locator(".npe-block-card"));
        await ScanAccessibilityAsync(page, "06-reopened-list-card");
        AssertBody(await FetchBodyAsync(page, id), FinalName, FinalName);

        await PublishAsync(page);
        AssertBody(await FetchBodyAsync(page, id), FinalName, FinalName);
        await using var guest = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            ViewportSize = new() { Width = 1440, Height = 900 },
            Locale = "zh-CN",
        });
        var front = await guest.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        await front.GotoAsync(await PermalinkAsync(page, id));
        await Assertions.Expect(front.Locator("main p").Filter(new() { HasText = ParagraphText }))
            .ToHaveTextAsync([ParagraphText, ParagraphText]);
        foreach (var name in new[] { CancelledName, CustomName.Trim(), FinalName.Trim() })
        {
            await Assertions.Expect(front.Locator("body")).Not.ToContainTextAsync(name);
        }

        await SaveShotAsync(front, "07-published-content", front.Locator("main"));
        await ScanAccessibilityAsync(front, "07-published-content");
        Assert.Empty(_accessibilityFailures);
    }

    /// <summary>打开文档列表与区块设置，兼容重新载入后保留的外壳偏好。</summary>
    private static async Task OpenPanelsAsync(IPage page)
    {
        var overview = page.Locator(".npe-header__overview-toggle");
        if (await overview.GetAttributeAsync("aria-expanded") != "true")
        {
            await overview.ClickAsync();
        }

        var settings = page.Locator(".npe-header__sidebar-toggle");
        if (await settings.GetAttributeAsync("aria-expanded") != "true")
        {
            await settings.ClickAsync();
        }

        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-lv"));
    }

    /// <summary>打开画布单个区块的选项菜单。</summary>
    private static async Task<ILocator> OpenOptionsAsync(IPage page)
    {
        await page.Locator(".npe-wbt[role=toolbar]").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        var menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        return menu;
    }

    /// <summary>重命名菜单项的无障碍名允许包含右侧快捷键文本。</summary>
    private static ILocator RenameItem(ILocator menu) =>
        menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^重命名(?:\\s|$)") });

    /// <summary>验证模态标题、标签、占位文本、初始值、输入焦点与未改动保存禁用状态。</summary>
    private static async Task<ILocator> RenameDialogAsync(IPage page, string name)
    {
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "重命名", Exact = true });
        await ExpectVisibleAsync(dialog);
        await Assertions.Expect(dialog).ToHaveAttributeAsync("aria-modal", "true");
        await Assertions.Expect(dialog.GetByRole(AriaRole.Heading, new() { Name = "重命名", Exact = true })).ToBeVisibleAsync();
        var input = dialog.GetByRole(AriaRole.Textbox, new() { Name = "显示名称", Exact = true });
        await Assertions.Expect(input).ToHaveAttributeAsync("placeholder", "段落");
        await Assertions.Expect(input).ToHaveValueAsync(name);
        await Assertions.Expect(input).ToBeFocusedAsync();
        await Assertions.Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true })).ToBeDisabledAsync();
        return dialog;
    }

    /// <summary>以真实保存按钮提交名称，清空原有名称也必须可提交。</summary>
    private static async Task SaveRenameAsync(ILocator dialog)
    {
        var save = dialog.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true });
        await Assertions.Expect(save).ToBeEnabledAsync();
        await save.ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
    }

    /// <summary>关闭保留打开的菜单，后续键盘交互回到编辑器。</summary>
    private static async Task CloseMenuAsync(IPage page)
    {
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.GetByRole(AriaRole.Menu)).ToHaveCountAsync(0);
    }

    /// <summary>列表、面包屑、右卡同步显示名称，原类型仍显示在右卡徽标。</summary>
    private static async Task ExpectLabelsAsync(IPage page, string name, int count)
    {
        var label = name.Length == 0 ? "段落" : name;
        var labels = page.Locator(".npe-lv tr[role=row][aria-level='1'] .npe-lv__title");
        await Assertions.Expect(labels).ToHaveTextAsync(Enumerable.Repeat(label, count));
        // Playwright 文本断言会归一化空白，另核对 DOM 原文以防 trim 掩盖回归。
        Assert.All(await labels.AllTextContentsAsync(), text => Assert.Equal(label, text));
        await Assertions.Expect(page.Locator(".npe-breadcrumb__current")).ToHaveTextAsync(label);
        Assert.Equal(label, await page.Locator(".npe-breadcrumb__current").TextContentAsync());
        await Assertions.Expect(page.Locator(".npe-block-card__name")).ToHaveTextAsync(label);
        Assert.Equal(label, await page.Locator(".npe-block-card__name").TextContentAsync());
        var badge = page.Locator(".npe-block-card__badge-text");
        if (name.Length == 0)
        {
            await Assertions.Expect(badge).ToHaveCountAsync(0);
        }
        else
        {
            await Assertions.Expect(badge).ToHaveTextAsync("段落");
        }

        await Assertions.Expect(page.Locator(".npe-doc")).ToHaveAttributeAsync("aria-label", "正文");
    }

    /// <summary>REST 名称保留全部空白，清除后省略 name，复制保留正文与类型并生成唯一 ID。</summary>
    private static void AssertBody(string body, params string?[] names)
    {
        using var document = JsonDocument.Parse(body);
        var blocks = document.RootElement.GetProperty("blocks").EnumerateArray().ToArray();
        Assert.Equal(names.Length, blocks.Length);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < blocks.Length; index++)
        {
            var block = blocks[index];
            Assert.Equal("core/paragraph", block.GetProperty("type").GetString());
            var attrs = block.GetProperty("attrs");
            Assert.Equal(ParagraphText, attrs.GetProperty("text").GetString());
            Assert.False(attrs.TryGetProperty("name", out _));
            Assert.False(attrs.TryGetProperty("npName", out _));
            if (names[index] is { } name)
            {
                Assert.Equal(name, block.GetProperty("name").GetString());
            }
            else
            {
                Assert.False(block.TryGetProperty("name", out _), "清空名称后 REST 应省略可选 name。");
            }

            var id = block.GetProperty("id").GetString();
            Assert.False(string.IsNullOrEmpty(id));
            Assert.True(ids.Add(id!), "创建副本应分配独立区块 ID。");
        }
    }

    /// <summary>在 Chrome 字体及布局稳定后截图，并记录弹窗、输入框、列表与右卡的实际尺寸和样式。</summary>
    private static async Task<JsonElement> SaveShotAsync(IPage page, string stage, ILocator target)
    {
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var element = await target.ElementHandleAsync();
        Assert.NotNull(element);
        await element.WaitForElementStateAsync(ElementState.Stable);
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-rename");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new()
        {
            Path = Path.Combine(directory, stage + ".png"),
            Animations = ScreenshotAnimations.Disabled,
        });
        await target.ScreenshotAsync(new()
        {
            Path = Path.Combine(directory, stage + "-detail.png"),
            Animations = ScreenshotAnimations.Disabled,
        });
        var json = await page.EvaluateAsync<string>(
            """
            () => {
              const measure = element => {
                if (!element) return null;
                const style = getComputedStyle(element);
                return {
                  text: element.textContent, value: element.value ?? null,
                  rect: element.getBoundingClientRect().toJSON(),
                  font: style.font, color: style.color, backgroundColor: style.backgroundColor,
                  padding: style.padding, margin: style.margin, gap: style.gap,
                  focused: element === document.activeElement, disabled: element.matches(':disabled'),
                  ariaLabel: element.getAttribute('aria-label'),
                };
              };
              const one = selector => measure(document.querySelector(selector));
              const all = selector => [...document.querySelectorAll(selector)].map(measure);
              return JSON.stringify({
                userAgent: navigator.userAgent, viewport: { width: innerWidth, height: innerHeight },
                dialog: one('.npe-block-rename[role=dialog]'),
                input: one('.npe-block-rename__input'), label: one('.npe-block-rename__label'),
                header: one('.npe-block-rename .npe-c-modal__header'),
                actions: one('.npe-block-rename__actions'), buttons: all('.npe-block-rename__actions button'),
                listLabels: all('.npe-lv__title'), card: one('.npe-block-card'),
                cardName: one('.npe-block-card__name'), badge: one('.npe-block-card__badge-text'),
                description: one('.npe-block-card__description'), breadcrumb: one('.npe-breadcrumb__current'),
                toolbar: one('.npe-wbt__switcher button'), paragraphs: all('.npe-doc > p'),
              }, null, 2);
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(directory, stage + ".metrics.json"), json, TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>保存每个关键状态的 axe 报告，场景结束统一要求 critical 与 serious 均为零。</summary>
    private async Task ScanAccessibilityAsync(IPage page, string stage)
    {
        var result = await page.RunAxe();
        var report = string.Join(Environment.NewLine, result.Violations.Select(violation =>
            $"[{violation.Impact}] {violation.Id} {violation.Help}{Environment.NewLine}"
            + string.Join(Environment.NewLine, violation.Nodes.Select(node =>
                $"  {node.Target} {node.Html}{Environment.NewLine}"
                + string.Join(Environment.NewLine, node.Any.Concat(node.All).Concat(node.None)
                    .Select(check => $"    {check.Id} {check.Message} {check.Data}"))))));
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        var summary = $"{stage} axe 违例 {result.Violations.Length} 项，critical/serious {severe.Length} 项。";
        Console.WriteLine(summary + Environment.NewLine + report);
        _accessibilityFailures.AddRange(severe.Select(violation => $"{stage} [{violation.Impact}] {violation.Id}"));
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-rename");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, stage + "-axe.txt"), summary + Environment.NewLine + report, TestContext.Current.CancellationToken);
        if (severe.Length > 0)
        {
            var raw = await page.EvaluateAsync<string>("async () => JSON.stringify((await axe.run()).violations, null, 2)");
            await File.WriteAllTextAsync(Path.Combine(directory, stage + "-axe-raw.json"), raw, TestContext.Current.CancellationToken);
        }
    }
}
