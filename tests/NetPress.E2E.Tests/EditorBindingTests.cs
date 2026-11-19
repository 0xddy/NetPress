using System.Globalization;
using System.Text.Json;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>同一站点验证文章标题与活动元数据绑定的草稿预览、原值恢复、持久化和前台动态输出。</summary>
public sealed class EditorBindingTests(HostFixture host) : E2EFlow(host)
{
    private const string FallbackText = "解除绑定后保留的手写正文。";
    private const string EditedFallbackText = "解除绑定后仍然可以编辑的正文。";
    private readonly List<string> _accessibilityFailures = [];

    /// <summary>从未保存的新文绑定标题，经撤销、解除与重置恢复原值，再保存重开并验证发布后的动态更新。</summary>
    [Fact]
    public async Task 属性绑定随草稿标题预览_撤销解除重置恢复原值_保存重开及前台动态更新()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[block-bindings 页面错误] " + error);
        var title = "动态绑定验收 " + Guid.NewGuid().ToString("N")[..8];
        var draftTitle = title + " 草稿修改";
        var publishedTitle = title + " 发布后修改";

        // 尚无内容 ID 时，来源字段和服务端预览也应使用当前草稿。
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, title);
        var paragraph = page.Locator(".npe-doc > p");
        await paragraph.FillAsync(FallbackText);
        await OpenBindingsAsync(page, paragraph);
        var field = await OpenTitleFieldAsync(page);
        await field.ClickAsync();
        await Assertions.Expect(field).ToBeCheckedAsync();
        var bound = page.Locator(".npe-doc > .npe-bound-block[data-block='core/paragraph']");
        await ExpectPreviewAsync(bound, title);
        await ScreenshotAsync(page, "01-title-binding-menu.png");
        await ScanAccessibilityAsync(page, "01-title-binding-menu");
        await CloseBindingMenuAsync(page);

        // 撤销的是绑定声明，不能把先前输入的原文一并撤销。
        await UndoAsync(page);
        await Assertions.Expect(paragraph).ToHaveTextAsync(FallbackText);
        await BindTitleAsync(page);
        await ExpectPreviewAsync(bound, title);
        await FillTitleAsync(page, draftTitle);
        await ExpectPreviewAsync(bound, draftTitle);

        // 预览只读，真实键盘输入不能污染后续解除绑定时恢复的原文。
        await bound.ClickAsync();
        await page.Keyboard.TypeAsync("这段文字不应写入绑定正文");
        await ExpectPreviewAsync(bound, draftTitle);
        await ScreenshotAsync(page, "02-unsaved-title-preview.png");
        await OpenBindingsAsync(page, bound);
        field = await OpenTitleFieldAsync(page);
        await Assertions.Expect(field).ToBeCheckedAsync();
        await field.ClickAsync();
        await Assertions.Expect(field).Not.ToBeCheckedAsync();
        await CloseBindingMenuAsync(page);
        await Assertions.Expect(paragraph).ToHaveTextAsync(FallbackText);
        await Assertions.Expect(paragraph).ToBeEditableAsync();
        await paragraph.FillAsync(EditedFallbackText);

        // 属性选项的重置全部同样恢复原值，其撤销应恢复绑定。
        await BindTitleAsync(page);
        await ExpectPreviewAsync(bound, draftTitle);
        await page.Locator(".npe-bindings").GetByRole(AriaRole.Button, new() { Name = "属性 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        await Assertions.Expect(paragraph).ToHaveTextAsync(EditedFallbackText);
        await Assertions.Expect(paragraph).ToBeEditableAsync();
        await ScreenshotAsync(page, "03-reset-fallback.png");
        await UndoAsync(page);
        await ExpectPreviewAsync(bound, draftTitle);

        await SaveDraftAsync(page);
        await Assertions.Expect(page).ToHaveURLAsync(EditUrl(), new() { Timeout = Timeout });
        var id = ContentIdOf(page.Url);
        AssertSavedBinding(await FetchBodyAsync(page, id));
        await page.ReloadAsync();
        await ExpectPreviewAsync(bound, draftTitle);
        await OpenBindingsAsync(page, bound);
        field = await OpenTitleFieldAsync(page);
        await Assertions.Expect(field).ToBeCheckedAsync();
        await CloseBindingMenuAsync(page);
        await ScreenshotAsync(page, "04-reopened-binding.png");
        await ScanAccessibilityAsync(page, "04-reopened-binding");

        await PublishAsync(page);
        await page.Locator(".npe-publish-panel.is-post").GetByRole(AriaRole.Button, new() { Name = "关闭面板", Exact = true }).ClickAsync();
        await using var guest = await VisitAsync();
        guest.Page.SetDefaultTimeout(Timeout);
        await guest.Page.GotoAsync(await PermalinkAsync(page, id));
        await ExpectPublishedTextAsync(guest.Page, draftTitle);

        // 再改标题验证前台重新解析来源，同时持久化正文仍保存独立的原值与绑定。
        await FillTitleAsync(page, publishedTitle);
        await ExpectPreviewAsync(bound, publishedTitle);
        await UpdateAsync(page);
        AssertSavedBinding(await FetchBodyAsync(page, id));
        await guest.Page.ReloadAsync();
        await ExpectPublishedTextAsync(guest.Page, publishedTitle);
        await ScreenshotAsync(guest.Page, "05-published-dynamic-content.png");
        await ScanAccessibilityAsync(guest.Page, "05-published-dynamic-content");
        await VerifyMetadataBindingAsync(page);
        await VerifyNavigationAsync(page);
        Assert.Empty(_accessibilityFailures);
    }

    /// <summary>复用当前站点，以真实插入器和侧栏创建内联菜单，核验 URL 绑定回退及渐进增强交互。</summary>
    private async Task VerifyNavigationAsync(IPage page)
    {
        const string fallbackUrl = "#navigation-fallback";
        await OpenBlockEditorAsync(page, "page");
        await FillTitleAsync(page, "内联导航绑定验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Locator(".npe-doc > p").FillAsync("导航链接目的页面。");
        await page.ClickAsync(".npe-header__inserter-toggle");
        var inserter = page.Locator(".npe-ins");
        await inserter.Locator(".npe-ins-search__input").FillAsync("导航");
        await inserter.GetByRole(AriaRole.Option, new() { Name = "导航", Exact = true }).ClickAsync();
        await inserter.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器", Exact = true }).ClickAsync();
        var navigation = page.Locator(".npe-doc .npe-navigation");
        await navigation.Locator("button.npe-navigation-appender").ClickAsync();
        await page.Locator(".npe-quick").GetByRole(AriaRole.Option, new() { Name = "自定义链接", Exact = true }).ClickAsync();
        var label = navigation.Locator(".npe-navigation-label").First;
        await label.FillAsync("栏目");
        await OpenBindingsAsync(page, label);
        var sidebar = page.Locator(".npe-app__sidebar");
        await sidebar.GetByRole(AriaRole.Textbox, new() { Name = "文本", Exact = true }).FillAsync("主<strong>栏目</strong>");
        await Assertions.Expect(label.Locator("strong")).ToHaveTextAsync("栏目");
        await EditNavigationUrlAsync(page, "#navigation-parent");
        await sidebar.GetByText("在新窗口打开", new() { Exact = true }).ClickAsync();
        await Assertions.Expect(sidebar.GetByRole(AriaRole.Checkbox, new() { Name = "在新窗口打开", Exact = true })).ToBeCheckedAsync();
        await sidebar.GetByRole(AriaRole.Textbox, new() { Name = "描述", Exact = true }).FillAsync("栏目说明");
        await sidebar.GetByRole(AriaRole.Textbox, new() { Name = "REL 属性", Exact = true }).FillAsync("external");
        await label.ClickAsync();
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "添加子菜单", Exact = true }).ClickAsync();
        var submenu = navigation.Locator(".npe-navigation-submenu");
        await Assertions.Expect(submenu.Locator(":scope > .npe-navigation-items > p > strong")).ToHaveTextAsync("栏目");
        var submenuToggle = submenu.Locator(".npe-region-submenu-toggle");
        if (await submenuToggle.GetAttributeAsync("aria-expanded") == "false")
            await submenuToggle.ClickAsync();
        var child = submenu.Locator(".npe-navigation-label");
        await child.FillAsync("当前页面");
        await OpenBindingsAsync(page, child);
        await EditNavigationUrlAsync(page, fallbackUrl);
        await SaveDraftAsync(page);
        await Assertions.Expect(page).ToHaveURLAsync(EditUrl());
        var id = ContentIdOf(page.Url);
        var permalink = await PermalinkAsync(page, id, "page");

        // 绑定当前页面链接后，解除一次观察作者 URL；再绑定并编辑标签，不得覆盖原地址或子树。
        var field = await OpenFieldAsync(page, "文章数据", "链接", "url");
        await field.ClickAsync();
        await NavigationUrlRow(page).ClickAsync();
        await Assertions.Expect(sidebar.Locator("button.npe-navigation-link")).ToHaveCountAsync(0);
        var bound = navigation.Locator(".npe-bound-block[data-block='core/navigation-link']");
        await Assertions.Expect(bound.Locator("a")).ToHaveAttributeAsync("href", permalink);
        field = await OpenFieldAsync(page, "文章数据", "链接", "url");
        await Assertions.Expect(field).ToBeCheckedAsync();
        await field.ClickAsync();
        await NavigationUrlRow(page).ClickAsync();
        await Assertions.Expect(sidebar.Locator("button.npe-navigation-link")).ToContainTextAsync(fallbackUrl);
        field = await OpenFieldAsync(page, "文章数据", "链接", "url");
        await field.ClickAsync();
        await NavigationUrlRow(page).ClickAsync();
        await sidebar.GetByRole(AriaRole.Textbox, new() { Name = "文本", Exact = true }).FillAsync("当前<em>页面</em>");
        await Assertions.Expect(bound.Locator("a em")).ToHaveTextAsync("页面");
        var visibility = await OpenNavigationOverlaySettingsAsync(page);
        await visibility.GetByRole(AriaRole.Radio, new() { Name = "移动端", Exact = true }).ClickAsync();
        await Assertions.Expect(visibility.GetByRole(AriaRole.Radio, new() { Name = "移动端", Exact = true })).ToBeCheckedAsync();
        await SaveDraftAsync(page);
        AssertNavigationBody(await FetchBodyAsync(page, id, "page"), fallbackUrl);
        await page.ReloadAsync();
        await Assertions.Expect(bound.Locator("a")).ToHaveAttributeAsync("href", permalink);
        await Assertions.Expect(submenu.Locator(":scope > .npe-navigation-items > p > strong")).ToHaveTextAsync("栏目");
        AssertNavigationBody(await FetchBodyAsync(page, id, "page"), fallbackUrl);
        visibility = await OpenNavigationOverlaySettingsAsync(page);
        await Assertions.Expect(visibility.GetByRole(AriaRole.Radio, new() { Name = "移动端", Exact = true })).ToBeCheckedAsync();
        await ScreenshotAsync(page, "10-reopened-bound-navigation.png");
        await PublishAsync(page);
        await page.Locator(".npe-publish-panel.is-post").GetByRole(AriaRole.Button, new() { Name = "关闭面板", Exact = true }).ClickAsync();

        await using var guest = await VisitAsync();
        guest.Page.SetDefaultTimeout(Timeout);
        await guest.Page.SetViewportSizeAsync(1000, 800);
        await guest.Page.GotoAsync(permalink + "#before-navigation");
        var menu = guest.Page.Locator("main .np-navigation");
        var toggle = menu.Locator(".np-navigation__toggle");
        var children = menu.Locator(".np-navigation__submenu-list");
        var publicChild = children.GetByRole(AriaRole.Link, new() { Name = "当前页面", Exact = true });
        var publicParent = menu.Locator(".np-navigation-submenu > .np-navigation-item__content");
        await Assertions.Expect(menu.Locator(".np-navigation__open")).ToBeHiddenAsync();
        await Assertions.Expect(publicParent).ToHaveAttributeAsync("target", "_blank");
        await Assertions.Expect(publicParent).ToHaveAttributeAsync("rel", "external noopener noreferrer");
        await Assertions.Expect(toggle).ToBeVisibleAsync();
        await Assertions.Expect(children).ToBeHiddenAsync();
        await publicParent.HoverAsync();
        await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(publicChild).ToBeVisibleAsync();
        await guest.Page.Locator("h1").First.HoverAsync();
        await Assertions.Expect(children).ToBeHiddenAsync();
        await toggle.ClickAsync();
        await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-expanded", "true");
        await toggle.ClickAsync();
        await Assertions.Expect(children).ToBeHiddenAsync();
        await guest.Page.Locator("h1").First.HoverAsync();
        await toggle.FocusAsync();
        await guest.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(children).ToBeVisibleAsync();
        await guest.Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(publicChild).ToBeFocusedAsync();
        await guest.Page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(children).ToBeHiddenAsync();
        await Assertions.Expect(toggle).ToBeFocusedAsync();
        await guest.Page.Keyboard.PressAsync("Enter");
        await publicChild.ClickAsync();
        await guest.Page.WaitForFunctionAsync("() => location.hash === ''");
        Assert.Equal(permalink, new Uri(guest.Page.Url).PathAndQuery);
        await ScreenshotAsync(guest.Page, "11-published-navigation.png");
        await ScanAccessibilityAsync(guest.Page, "11-published-navigation");

        // 同一已发布页面跨越真实移动端断点；模态中仍使用原来的链接和子列表。
        await guest.Page.SetViewportSizeAsync(599, 800);
        await Assertions.Expect(menu).ToHaveAttributeAsync("data-np-overlay", "mobile");
        await VerifyNavigationDialogAsync(guest.Page, "菜单");
        await guest.Page.SetViewportSizeAsync(600, 800);
        await Assertions.Expect(menu.Locator(".np-navigation__open")).ToBeHiddenAsync();
        await Assertions.Expect(publicParent).ToBeVisibleAsync();

        // 不运行脚本时子列表直接呈现，按钮保持隐藏，链接仍能真实导航。
        await using var noScript = await Host.NewContextAsync(new() { JavaScriptEnabled = false });
        var plainPage = await noScript.NewPageAsync();
        plainPage.SetDefaultTimeout(Timeout);
        await plainPage.SetViewportSizeAsync(599, 800);
        await plainPage.GotoAsync(permalink + "#before-navigation");
        var plainMenu = plainPage.Locator("main .np-navigation");
        await Assertions.Expect(plainMenu.Locator(".np-navigation__toggle")).ToBeHiddenAsync();
        await Assertions.Expect(plainMenu.Locator(".np-navigation__open")).ToBeHiddenAsync();
        await Assertions.Expect(plainMenu.GetByRole(AriaRole.Link)).ToHaveCountAsync(2);
        await Assertions.Expect(plainMenu.Locator(".np-navigation-submenu > .np-navigation-item__content")).ToBeVisibleAsync();
        var plainChild = plainMenu.GetByRole(AriaRole.Link, new() { Name = "当前页面", Exact = true });
        await Assertions.Expect(plainChild).ToBeVisibleAsync();
        await Assertions.Expect(plainChild).ToHaveAttributeAsync("href", permalink);
        await plainChild.ClickAsync();
        await plainPage.WaitForFunctionAsync("() => location.hash === ''");
        Assert.Equal(permalink, new Uri(plainPage.Url).PathAndQuery);

        // 切换总是在桌面打开，并让对话框使用作者的导航名称；保存重开仍保留原绑定和子树。
        visibility = await OpenNavigationOverlaySettingsAsync(page);
        await visibility.GetByRole(AriaRole.Radio, new() { Name = "总是", Exact = true }).ClickAsync();
        await sidebar.GetByRole(AriaRole.Textbox, new() { Name = "导航标签", Exact = true }).FillAsync("验收导航");
        await UpdateAsync(page);
        await page.ReloadAsync();
        visibility = await OpenNavigationOverlaySettingsAsync(page);
        await Assertions.Expect(visibility.GetByRole(AriaRole.Radio, new() { Name = "总是", Exact = true })).ToBeCheckedAsync();
        await Assertions.Expect(sidebar.GetByRole(AriaRole.Textbox, new() { Name = "导航标签", Exact = true })).ToHaveValueAsync("验收导航");
        AssertNavigationBody(await FetchBodyAsync(page, id, "page"), fallbackUrl);
        await guest.Page.SetViewportSizeAsync(1000, 800);
        await guest.Page.ReloadAsync();
        await Assertions.Expect(menu).ToHaveAttributeAsync("data-np-overlay", "always");
        await VerifyNavigationDialogAsync(guest.Page, "验收导航");
        await plainPage.ReloadAsync();
        await Assertions.Expect(plainMenu.Locator(".np-navigation__open")).ToBeHiddenAsync();
        await Assertions.Expect(plainMenu.GetByRole(AriaRole.Link)).ToHaveCountAsync(2);
        await Assertions.Expect(plainChild).ToBeVisibleAsync();

        visibility = await OpenNavigationOverlaySettingsAsync(page);
        await visibility.GetByRole(AriaRole.Radio, new() { Name = "禁用", Exact = true }).ClickAsync();
        await UpdateAsync(page);
        await page.ReloadAsync();
        visibility = await OpenNavigationOverlaySettingsAsync(page);
        await Assertions.Expect(visibility.GetByRole(AriaRole.Radio, new() { Name = "禁用", Exact = true })).ToBeCheckedAsync();
        AssertNavigationBody(await FetchBodyAsync(page, id, "page"), fallbackUrl);
        await guest.Page.SetViewportSizeAsync(599, 800);
        await guest.Page.ReloadAsync();
        await Assertions.Expect(menu).ToHaveAttributeAsync("data-np-overlay", "never");
        await Assertions.Expect(menu.Locator(".np-navigation__open")).ToHaveCountAsync(0);
        await Assertions.Expect(menu.Locator(".np-navigation__dialog")).ToHaveCountAsync(0);
        await Assertions.Expect(publicParent).ToBeVisibleAsync();
    }

    /// <summary>在文档列表中选中顶层导航，打开覆盖层可见性控件。</summary>
    private static async Task<ILocator> OpenNavigationOverlaySettingsAsync(IPage page)
    {
        await page.BringToFrontAsync();
        var group = page.Locator(".npe-app__sidebar").GetByRole(AriaRole.Radiogroup, new() { Name = "覆盖层可见性", Exact = true });
        if (await group.IsVisibleAsync())
            return group;
        var outline = page.Locator(".npe-header__overview-toggle");
        if (!await page.Locator(".npe-lv").IsVisibleAsync())
            await outline.ClickAsync();
        await SelectTopLevelBlockAsync(page, 1);
        await outline.ClickAsync();
        var settings = page.Locator(".npe-header__sidebar-toggle");
        if (await settings.GetAttributeAsync("aria-expanded") != "true")
            await settings.ClickAsync();
        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
        await Assertions.Expect(group).ToBeVisibleAsync();
        return group;
    }

    /// <summary>匿名访客真实打开、绕行与关闭对话框，检查原菜单、焦点回归及滚动状态恢复。</summary>
    private static async Task VerifyNavigationDialogAsync(IPage page, string name)
    {
        var menu = page.Locator("main .np-navigation");
        var opener = menu.Locator(".np-navigation__open");
        var dialog = menu.GetByRole(AriaRole.Dialog, new() { Name = name, Exact = true });
        var overflow = await NavigationOverflowAsync(page);
        await Assertions.Expect(opener).ToBeVisibleAsync();
        await Assertions.Expect(opener).ToHaveAttributeAsync("aria-label", "打开菜单");
        await opener.ClickAsync();
        await Assertions.Expect(dialog).ToBeVisibleAsync();
        await Assertions.Expect(dialog).ToHaveAttributeAsync("aria-modal", "true");
        await Assertions.Expect(opener).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(page.Locator("html")).ToHaveCSSAsync("overflow", "hidden");
        await Assertions.Expect(page.Locator("body")).ToHaveCSSAsync("overflow", "hidden");
        var links = dialog.GetByRole(AriaRole.Link);
        await Assertions.Expect(links).ToHaveCountAsync(2);
        await Assertions.Expect(links.First).ToBeFocusedAsync();
        await Assertions.Expect(links.Last).ToBeVisibleAsync();
        await Assertions.Expect(links.Last).ToHaveTextAsync("当前页面");
        var closer = dialog.GetByRole(AriaRole.Button, new() { Name = "关闭菜单", Exact = true });
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(closer).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(links.Last).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(closer).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(links.First).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog).ToBeHiddenAsync();
        await Assertions.Expect(opener).ToBeFocusedAsync();
        await Assertions.Expect(opener).ToHaveAttributeAsync("aria-expanded", "false");
        Assert.Equal(overflow, await NavigationOverflowAsync(page));
        await opener.ClickAsync();
        await Assertions.Expect(links.First).ToBeFocusedAsync();
        await closer.ClickAsync();
        await Assertions.Expect(dialog).ToBeHiddenAsync();
        await Assertions.Expect(opener).ToBeFocusedAsync();
        Assert.Equal(overflow, await NavigationOverflowAsync(page));
        await Assertions.Expect(menu.Locator(":scope > .np-navigation__list")).ToHaveCountAsync(1);
    }

    /// <summary>记录页面原有的内联滚动属性、优先级及实际样式，避免把恢复值假定为空。</summary>
    private static Task<string> NavigationOverflowAsync(IPage page) => page.EvaluateAsync<string>(
        "() => JSON.stringify([document.documentElement, document.body].map(el => [el.style.getPropertyValue('overflow'), el.style.getPropertyPriority('overflow'), getComputedStyle(el).overflow]))");

    /// <summary>只通过侧栏的真实链接编辑对话框设置作者地址。</summary>
    private static async Task EditNavigationUrlAsync(IPage page, string url)
    {
        await page.Locator(".npe-app__sidebar button.npe-navigation-link").ClickAsync();
        var dialog = page.Locator(".npe-navigation-search");
        await dialog.GetByRole(AriaRole.Combobox).FillAsync(url);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
    }

    /// <summary>导航 URL 的公开属性名与绑定声明一致。</summary>
    private static ILocator NavigationUrlRow(IPage page) => page.Locator(".npe-bindings__row")
        .Filter(new() { Has = page.GetByText("url", new() { Exact = true }) });

    /// <summary>有效树必须保存作者富文本、父项属性、完整子菜单和独立 URL 回退值。</summary>
    private static void AssertNavigationBody(string body, string fallbackUrl)
    {
        using var document = JsonDocument.Parse(body);
        var navigation = Assert.Single(document.RootElement.GetProperty("blocks").EnumerateArray(),
            static block => block.GetProperty("type").GetString() == "core/navigation");
        var submenu = Assert.Single(navigation.GetProperty("children").EnumerateArray());
        Assert.Equal("core/navigation-submenu", submenu.GetProperty("type").GetString());
        var attrs = submenu.GetProperty("attrs");
        Assert.Equal("主<strong>栏目</strong>", attrs.GetProperty("label").GetString());
        Assert.Equal("#navigation-parent", attrs.GetProperty("url").GetString());
        Assert.Equal("栏目说明", attrs.GetProperty("description").GetString());
        Assert.Equal("external", attrs.GetProperty("rel").GetString());
        Assert.True(attrs.GetProperty("opensInNewTab").GetBoolean());
        var child = Assert.Single(submenu.GetProperty("children").EnumerateArray());
        Assert.Equal("core/navigation-link", child.GetProperty("type").GetString());
        Assert.Equal("当前<em>页面</em>", child.GetProperty("attrs").GetProperty("label").GetString());
        Assert.Equal(fallbackUrl, child.GetProperty("attrs").GetProperty("url").GetString());
        Assert.Empty(child.GetProperty("children").EnumerateArray());
        var binding = child.GetProperty("bindings").GetProperty("url");
        Assert.Equal("core/content", binding.GetProperty("source").GetString());
        Assert.Equal("url", binding.GetProperty("args").GetProperty("key").GetString());
    }

    /// <summary>复用 Events 安装与清理流程，验证元框解析驱动未保存的地点预览及保存重开。</summary>
    private async Task VerifyMetadataBindingAsync(IPage page)
    {
        await InstallEventsAsync(page);
        try
        {
            const string venue = "活动初始地点";
            const string editedVenue = "实时修改后的活动地点";
            await OpenBlockEditorAsync(page, "event");
            await FillTitleAsync(page, "元数据绑定验收 " + Guid.NewGuid().ToString("N")[..8]);
            var paragraph = page.Locator(".npe-doc > p");
            await paragraph.FillAsync(FallbackText);

            var metaBoxes = page.Locator(".npe-meta-boxes");
            var toggle = metaBoxes.Locator(".npe-meta-boxes__toggle");
            if (await toggle.GetAttributeAsync("aria-expanded") != "true")
            {
                await toggle.ClickAsync();
            }

            // 开始时间必填，先让整份元框表单合法，随后地点输入即可实时解析。
            await metaBoxes.Locator("input[name='field.starts_at']").FillAsync(
                TimeProvider.System.GetUtcNow().AddDays(7).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture));
            var venueInput = metaBoxes.GetByRole(AriaRole.Textbox, new() { Name = "地点", Exact = true });
            await venueInput.FillAsync(venue);
            await OpenBindingsAsync(page, paragraph);
            var field = await OpenFieldAsync(page, "文章元数据", "地点");
            await field.ClickAsync();
            await Assertions.Expect(field).ToBeCheckedAsync();
            var bound = page.Locator(".npe-doc > .npe-bound-block[data-block='core/paragraph']");
            await ExpectPreviewAsync(bound, venue);
            await ScreenshotAsync(page, "06-metadata-binding-menu.png");
            await ScanAccessibilityAsync(page, "06-metadata-binding-menu");
            await CloseBindingMenuAsync(page);

            await venueInput.FillAsync(editedVenue);
            await ExpectPreviewAsync(bound, editedVenue);
            await ScreenshotAsync(page, "07-unsaved-metadata-preview.png");
            await SaveDraftAsync(page);
            await Assertions.Expect(page).ToHaveURLAsync(EditUrl(), new() { Timeout = Timeout });
            var id = ContentIdOf(page.Url);
            using var saved = JsonDocument.Parse(await FetchContentAsync(page, id, "event"));
            Assert.Equal(editedVenue, saved.RootElement.GetProperty("fields").GetProperty("venue").GetString());
            AssertSavedBinding(saved.RootElement.GetProperty("body").GetRawText(), "core/field", "venue", FallbackText);

            await page.ReloadAsync();
            await ExpectPreviewAsync(bound, editedVenue);
            await Assertions.Expect(venueInput).ToHaveValueAsync(editedVenue);
            await OpenBindingsAsync(page, bound);
            field = await OpenFieldAsync(page, "文章元数据", "地点");
            await Assertions.Expect(field).ToBeCheckedAsync();
            await CloseBindingMenuAsync(page);
            await ScreenshotAsync(page, "08-reopened-metadata.png");
            await ScanAccessibilityAsync(page, "08-reopened-metadata");
            await VerifyNestedListInputAsync(page);
        }
        finally
        {
            await UninstallEventsAsync(page);
        }
    }

    /// <summary>同一 Events 站点中，从绑定父项直接点击子项输入，核验嵌套结构和原文不会被节点选区吞掉。</summary>
    private static async Task VerifyNestedListInputAsync(IPage page)
    {
        const string venue = "动态父项";
        var id = await page.EvaluateAsync<long>(
            """
            async ({ title, startsAt, venue }) => {
              const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const response = await fetch(ctx.apiBase + '/content/event', {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                  'Content-Type': 'application/json', Accept: 'application/json',
                  [ctx.csrf.header]: ctx.csrf.token,
                },
                body: JSON.stringify({
                  title, status: 'draft', fields: { starts_at: startsAt, venue },
                  body: { v: 1, blocks: [{ id: 'list', type: 'core/list', children: [
                    { id: 'parent', type: 'core/list-item', attrs: { text: '作者 <em>原文</em>' }, children: [
                      { id: 'nested', type: 'core/list', children: [
                        { id: 'child', type: 'core/list-item', attrs: { text: '内层子项' } },
                      ] },
                    ] },
                    { id: 'neighbor', type: 'core/list-item', attrs: { text: '邻项' } },
                  ] }] },
                }),
              });
              const text = await response.text();
              if (!response.ok) throw new Error('POST event ' + response.status + ' ' + text);
              return JSON.parse(text).id;
            }
            """,
            new
            {
                title = "嵌套列表绑定输入验收 " + Guid.NewGuid().ToString("N")[..8],
                startsAt = TimeProvider.System.GetUtcNow().AddDays(7).ToString("O", CultureInfo.InvariantCulture),
                venue,
            });
        await page.GotoAsync($"/admin/content/event/{id.ToString(CultureInfo.InvariantCulture)}?editor=block");
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await OpenBindingsAsync(page, page.Locator(".npe-doc > ul > li:first-child > p"));
        var field = await OpenFieldAsync(page, "文章元数据", "地点");
        await field.ClickAsync();
        await Assertions.Expect(field).ToBeCheckedAsync();
        await CloseBindingMenuAsync(page);

        var parent = page.Locator(".npe-doc > ul > li[data-block='core/list-item']");
        await Assertions.Expect(parent.Locator(".npe-bound-list-text")).ToHaveTextAsync(venue);
        await Assertions.Expect(parent).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("ProseMirror-selectednode"));
        var child = parent.Locator(".npe-bound-list-children > ul > li > p");

        // 点击后的第一笔输入就是回归触发条件，不能先移光标、等待选区或插入延时。
        await child.ClickAsync();
        await page.Keyboard.TypeAsync("追加");

        await ExpectNestedListAsync(page, venue);
        await SaveDraftAsync(page);
        using var saved = JsonDocument.Parse(await FetchContentAsync(page, id, "event"));
        Assert.Equal(venue, saved.RootElement.GetProperty("fields").GetProperty("venue").GetString());
        var list = Assert.Single(saved.RootElement.GetProperty("body").GetProperty("blocks").EnumerateArray());
        Assert.Equal("core/list", list.GetProperty("type").GetString());
        var items = list.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal("core/list-item", items[0].GetProperty("type").GetString());
        Assert.Equal("作者 <em>原文</em>", items[0].GetProperty("attrs").GetProperty("text").GetString());
        var binding = items[0].GetProperty("bindings").GetProperty("text");
        Assert.Equal("core/field", binding.GetProperty("source").GetString());
        Assert.Equal("venue", binding.GetProperty("args").GetProperty("key").GetString());
        var nested = Assert.Single(items[0].GetProperty("children").EnumerateArray());
        Assert.Equal("core/list", nested.GetProperty("type").GetString());
        var nestedItem = Assert.Single(nested.GetProperty("children").EnumerateArray());
        Assert.Equal("core/list-item", nestedItem.GetProperty("type").GetString());
        Assert.Equal("内层子项追加", nestedItem.GetProperty("attrs").GetProperty("text").GetString());
        Assert.Empty(nestedItem.GetProperty("children").EnumerateArray());
        Assert.Equal("core/list-item", items[1].GetProperty("type").GetString());
        Assert.Equal("邻项", items[1].GetProperty("attrs").GetProperty("text").GetString());
        Assert.Empty(items[1].GetProperty("children").EnumerateArray());
        await page.ReloadAsync();
        await ExpectNestedListAsync(page, venue);
        await ScreenshotAsync(page, "09-reopened-nested-list-input.png");
    }

    /// <summary>分别核对绑定预览、作者富文本、完整子项与同级邻项，避免整段文本掩盖结构丢失。</summary>
    private static async Task ExpectNestedListAsync(IPage page, string venue)
    {
        var items = page.Locator(".npe-doc > ul > li");
        await Assertions.Expect(items).ToHaveCountAsync(2);
        var parent = items.First;
        await Assertions.Expect(parent.Locator(".npe-bound-list-text")).ToHaveTextAsync(venue);
        await Assertions.Expect(parent.Locator(".npe-bound-list-children > p")).ToHaveTextAsync("作者 原文");
        await Assertions.Expect(parent.Locator(".npe-bound-list-children > p > em")).ToHaveTextAsync("原文");
        await Assertions.Expect(parent.Locator(".npe-bound-list-children > ul > li")).ToHaveCountAsync(1);
        await Assertions.Expect(parent.Locator(".npe-bound-list-children > ul > li > p")).ToHaveTextAsync("内层子项追加");
        await Assertions.Expect(items.Nth(1).Locator(":scope > p")).ToHaveTextAsync("邻项");
    }

    /// <summary>沿用插件区块场景的上传安装流程；现有 helper 为另一测试类的私有方法。</summary>
    private static async Task InstallEventsAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await ExpectVisibleAsync(form);
        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{EventsPluginPackage.Id}.{EventsPluginPackage.Version}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = EventsPluginPackage.Build(),
        });
        await form.Locator("input[name=enable]").CheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();
        var done = page.Locator("#np-install-done");
        await ExpectVisibleAsync(done);
        await Assertions.Expect(done).ToContainTextAsync("已安装");
        await Assertions.Expect(done).ToContainTextAsync(EventsPluginPackage.Id);
        await Assertions.Expect(done).ToContainTextAsync("已生效");
    }

    /// <summary>沿用插件区块场景的清理流程，在 finally 中停用并卸载 Events。</summary>
    private static async Task UninstallEventsAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins");
        var row = page.Locator($"tbody tr[data-plugin='{EventsPluginPackage.Id}']").First;
        await ExpectVisibleAsync(row);
        var disable = row.Locator($"button[value='disable:{EventsPluginPackage.Id}']");
        if (await disable.CountAsync() > 0)
        {
            await disable.ClickAsync();
            await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效");
        }

        await page.GotoAsync($"/admin/plugins?uninstall={EventsPluginPackage.Id}");
        var dialog = page.Locator("#np-plugin-uninstall");
        await ExpectVisibleAsync(dialog);
        await dialog.Locator("input[name=deleteData]").CheckAsync();
        await dialog.Locator("input[name=confirm]").CheckAsync();
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator($"tbody tr[data-plugin='{EventsPluginPackage.Id}']")).ToHaveCountAsync(0);
    }

    /// <summary>选中画布区块并打开 WordPress 式设置栏的区块标签。</summary>
    private static async Task OpenBindingsAsync(IPage page, ILocator block)
    {
        await block.ClickAsync();
        var settings = page.Locator(".npe-header__sidebar-toggle");
        if (await settings.GetAttributeAsync("aria-expanded") != "true")
        {
            await settings.ClickAsync();
        }

        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-bindings"));
    }

    /// <summary>按 WordPress 段落的公开属性标签定位，区块树中仍使用 text。</summary>
    private static ILocator TextRow(IPage page) =>
        page.Locator(".npe-bindings .npe-bindings__row")
            .Filter(new() { Has = page.GetByText("content", new() { Exact = true }) });

    /// <summary>通过属性行、来源菜单和字段复选菜单打开文章标题，字段名称旁允许显示当前值。</summary>
    private static Task<ILocator> OpenTitleFieldAsync(IPage page) =>
        OpenFieldAsync(page, "文章数据", "标题");

    /// <summary>按来源和字段的可见标签选择两级菜单，保留字段当前值的附加说明。</summary>
    private static async Task<ILocator> OpenFieldAsync(IPage page, string sourceLabel, string fieldLabel, string attribute = "content")
    {
        var row = attribute == "content" ? TextRow(page) : NavigationUrlRow(page);
        if (!await row.IsVisibleAsync())
        {
            await page.Locator(".npe-bindings").GetByRole(AriaRole.Button, new() { Name = "属性 选项", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + attribute, Exact = true }).ClickAsync();
            await page.Keyboard.PressAsync("Escape");
        }
        await row.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = sourceLabel, Exact = true }).ClickAsync();
        var field = page.Locator(".npe-bindings__submenu").GetByRole(AriaRole.Menuitemcheckbox)
            .Filter(new() { Has = page.GetByText(fieldLabel, new() { Exact = true }) });
        await ExpectVisibleAsync(field);
        return field;
    }

    /// <summary>用真实字段菜单建立 text 到 core/content 的标题绑定。</summary>
    private static async Task BindTitleAsync(IPage page)
    {
        var field = await OpenTitleFieldAsync(page);
        await field.ClickAsync();
        await CloseBindingMenuAsync(page);
    }

    /// <summary>再次点击属性行关闭两级菜单，后续操作回到画布或顶栏。</summary>
    private static async Task CloseBindingMenuAsync(IPage page)
    {
        await TextRow(page).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-bindings__popover")).ToHaveCountAsync(0);
    }

    /// <summary>等待服务端预览呈现当前标题，并验证绑定内容处于只读状态。</summary>
    private static async Task ExpectPreviewAsync(ILocator bound, string title)
    {
        await Assertions.Expect(bound.Locator("p")).ToHaveTextAsync(title, new() { Timeout = Timeout });
        await Assertions.Expect(bound).ToHaveAttributeAsync("contenteditable", "false");
    }

    /// <summary>通过顶栏撤销绑定操作，沿用编辑器真实历史。</summary>
    private static Task UndoAsync(IPage page) =>
        page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    /// <summary>核对保存的原文与绑定声明，防止服务端预览被反写入 attrs。</summary>
    private static void AssertSavedBinding(string body, string source = "core/content", string key = "title", string fallback = EditedFallbackText)
    {
        using var document = JsonDocument.Parse(body);
        var paragraph = Assert.Single(document.RootElement.GetProperty("blocks").EnumerateArray());
        Assert.Equal("core/paragraph", paragraph.GetProperty("type").GetString());
        Assert.Equal(fallback, paragraph.GetProperty("attrs").GetProperty("text").GetString());
        var binding = paragraph.GetProperty("bindings").GetProperty("text");
        Assert.Equal(source, binding.GetProperty("source").GetString());
        Assert.Equal(key, binding.GetProperty("args").GetProperty("key").GetString());
    }

    /// <summary>只检查前台正文段落，防止页面自身的文章标题掩盖绑定渲染失败。</summary>
    private static Task ExpectPublishedTextAsync(IPage page, string title) =>
        Assertions.Expect(page.Locator("main p").Filter(new() { HasText = title }))
            .ToHaveTextAsync(title, new() { Timeout = Timeout });

    /// <summary>完整记录 axe 违例，场景结束时统一断言 critical 与 serious 为零。</summary>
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
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-bindings");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, stage + "-axe.txt"), summary + Environment.NewLine + report, TestContext.Current.CancellationToken);
        if (severe.Length > 0)
        {
            // 当前 NuGet 的结果模型省略 failureSummary，保留浏览器原始 axe 结果供定位。
            var raw = await page.EvaluateAsync<string>("async () => JSON.stringify((await axe.run()).violations, null, 2)");
            await File.WriteAllTextAsync(Path.Combine(directory, stage + "-axe-raw.json"), raw, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>预览与字体就绪、浮层定位稳定后禁用动画截图。</summary>
    private static async Task ScreenshotAsync(IPage page, string fileName)
    {
        await Assertions.Expect(page.Locator(".npe-bound-block[aria-busy=true]"))
            .ToHaveCountAsync(0, new() { Timeout = Timeout });
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var overlay = page.Locator("[role=menu]:visible").Last;
        var target = await overlay.CountAsync() > 0 ? overlay : page.Locator("body");
        var element = await target.ElementHandleAsync();
        Assert.NotNull(element);
        await element.WaitForElementStateAsync(ElementState.Stable);
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-bindings");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new PageScreenshotOptions
        {
            Path = Path.Combine(directory, fileName),
            Animations = ScreenshotAnimations.Disabled,
        });
        var metrics = await page.EvaluateAsync<string>(
            """
            () => {
              const measure = element => {
                const style = getComputedStyle(element);
                return {
                  tag: element.tagName, className: element.className,
                  text: element.textContent, rect: element.getBoundingClientRect().toJSON(),
                  color: style.color, backgroundColor: style.backgroundColor,
                  margin: style.margin, padding: style.padding, minHeight: style.minHeight,
                  height: style.height, lineHeight: style.lineHeight, display: style.display,
                  opacity: style.opacity, transition: style.transition,
                  hovered: element.matches(':hover'), focused: element.matches(':focus'),
                  disabled: element.matches(':disabled'), ariaDisabled: element.getAttribute('aria-disabled'),
                };
              };
              const values = [...document.querySelectorAll('.npe-bindings__value')].map(element => ({
                element: measure(element),
                parents: [element.parentElement, element.parentElement?.parentElement,
                  element.closest('.npe-bindings')].filter(Boolean).map(measure),
              }));
              const blocks = [...document.querySelectorAll('.npe-bound-block')].map(element => ({
                element: measure(element), paragraphs: [...element.querySelectorAll('p')].map(measure),
              }));
              return JSON.stringify({ values, blocks }, null, 2);
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(directory, Path.ChangeExtension(fileName, ".metrics.json")), metrics, TestContext.Current.CancellationToken);
    }
}
