using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>真实宿主切换站点语言，验证编辑器和共享媒体窗口的文案，同时保留文章正文。</summary>
public sealed class LocalizationFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 英文编辑器和媒体窗口能保存中文内容并切回中文()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();
        try
        {
            await ChangeLocaleAsync(page, "en-US");
            await OpenBlockEditorAsync(page);
            await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("lang", "en-US");
            await Assertions.Expect(page.Locator(".npe-sidebar__tabs [role=tab]")).ToHaveTextAsync(["Post", "Block"]);
            await Assertions.Expect(page.Locator(".npe-header__publish")).ToHaveTextAsync("Publish");
            await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveAttributeAsync("data-placeholder", "Add title");

            // 共享媒体窗口来自 NP/UI，不能只翻编辑器组件。
            await page.GetByRole(AriaRole.Button, new() { Name = "Set featured image", Exact = true }).ClickAsync();
            var picker = page.Locator("dialog.np-picker");
            await ExpectVisibleAsync(picker);
            await Assertions.Expect(picker.GetByRole(AriaRole.Tab, new() { Name = "Media Library", Exact = true })).ToBeVisibleAsync();
            await picker.Locator(".np-picker__close").ClickAsync();

            await FillTitleAsync(page, "语言切换保留这篇文章");
            await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
            await page.Keyboard.TypeAsync("正文仍然是中文。");
            await page.ClickAsync(".npe-header__save-draft");
            await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("Saved");
            var id = ContentIdOf(page.Url);
            await page.ReloadAsync();
            await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveTextAsync("正文仍然是中文。");
            await page.ClickAsync(".npe-header__publish");
            await ExpectVisibleAsync(page.Locator(".npe-publish-panel.is-pre"));
            await Assertions.Expect(page.Locator(".npe-publish-panel__header-publish button")).ToHaveTextAsync("Publish");
            await Assertions.Expect(page.Locator(".npe-publish-panel__header-publish button")).ToBeInViewportAsync(new() { Ratio = 1 });

            var directory = Path.Combine(RepoPaths.Root, "artifacts", "i18n");
            Directory.CreateDirectory(directory);
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(directory, "editor-english.png"), Animations = ScreenshotAnimations.Disabled });

            await ChangeLocaleAsync(page, "zh-CN");
            await page.GotoAsync($"/admin/content/post/{id}");
            await Assertions.Expect(page.Locator(".npe-sidebar__tabs [role=tab]")).ToHaveTextAsync(["文章", "区块"]);
            await Assertions.Expect(page.Locator(".npe-header__publish")).ToHaveTextAsync("发布");
            await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveTextAsync("正文仍然是中文。");
            using var content = JsonDocument.Parse(await FetchContentAsync(page, id));
            Assert.Equal("draft", content.RootElement.GetProperty("status").GetString());
            Assert.Equal("语言切换保留这篇文章", content.RootElement.GetProperty("title").GetString());
        }
        finally
        {
            await ChangeLocaleAsync(page, "zh-CN");
        }
    }

    private static async Task ChangeLocaleAsync(IPage page, string locale)
    {
        await page.GotoAsync("/admin/settings");
        await page.Locator("#np-site-locale").SelectOptionAsync(locale);
        await page.Locator(".np-savebar button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("lang", locale);
    }
}
