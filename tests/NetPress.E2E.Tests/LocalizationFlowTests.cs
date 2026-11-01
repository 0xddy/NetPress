using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>单站点切换语言，验证编辑器、共享媒体窗口和 API 错误，同时保留中文内容。</summary>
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
            await ChangeLocaleAsync(page, "zh-CN");
            var chineseProblem = await ReadMissingContentAsync(page);
            Assert.Equal("内容 9223372036854775807 不存在", chineseProblem.Detail);
            await ChangeLocaleAsync(page, "en-US");
            var englishProblem = await ReadMissingContentAsync(page);
            Assert.Equal(chineseProblem.Code, englishProblem.Code);
            Assert.Equal("BlockPreviewContext.ContentDoesNotExist", englishProblem.Code);
            Assert.Equal("Content 9223372036854775807 does not exist", englishProblem.Detail);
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
            Assert.Equal(chineseProblem, await ReadMissingContentAsync(page));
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

    /// <summary>使用当前登录会话和请求语言读取同一条不存在的内容。</summary>
    private static async Task<(string? Code, string? Detail)> ReadMissingContentAsync(IPage page)
    {
        var json = await page.EvaluateAsync<string>(
            """
            async () => {
              const response = await fetch('/api/v1/content/post/9223372036854775807', {
                headers: { Accept: 'application/json' }
              });
              if (response.status !== 404) throw new Error('Expected 404, got ' + response.status);
              if (!response.headers.get('content-type')?.includes('application/problem+json')) {
                throw new Error('Expected Problem Details');
              }
              return await response.text();
            }
            """);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(404, document.RootElement.GetProperty("status").GetInt32());
        return (document.RootElement.GetProperty("code").GetString(), document.RootElement.GetProperty("detail").GetString());
    }

    private static async Task ChangeLocaleAsync(IPage page, string locale)
    {
        await page.GotoAsync("/admin/settings");
        await page.Locator("#np-site-locale").SelectOptionAsync(locale);
        await page.Locator(".np-savebar button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("lang", locale);
    }
}
