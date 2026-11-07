using System.Text.Json;
using System.Text.Json.Nodes;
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
            var media = await UploadEditorImageAsync(page, "i18n-description-" + Guid.NewGuid().ToString("N")[..8],
                alt: "保留替代文字 &amp;", caption: "独立图注 &amp; 保留", description: "上传描述 &amp;\n上传第二行");
            Assert.Equal("独立图注 &amp; 保留", media.GetProperty("caption").GetString());
            Assert.Equal("上传描述 &amp;\r\n上传第二行", media.GetProperty("description").GetString());
            var mediaId = media.GetProperty("id").GetInt64();
            var baseline = await ReadPickerMediaAsync(page, mediaId);

            // 共享媒体窗口来自 NP/UI，不能只翻编辑器组件。
            await page.GetByRole(AriaRole.Button, new() { Name = "Set featured image", Exact = true }).ClickAsync();
            var picker = page.Locator("dialog.np-picker");
            await ExpectVisibleAsync(picker);
            var library = picker.GetByRole(AriaRole.Tab, new() { Name = "Media Library", Exact = true });
            var upload = picker.Locator("#np-picker-tab-upload");
            await library.FocusAsync();
            await page.Keyboard.PressAsync("ArrowLeft");
            await Assertions.Expect(upload).ToBeFocusedAsync();
            await Assertions.Expect(library).ToHaveAttributeAsync("aria-selected", "true");
            await page.Keyboard.PressAsync("Enter");
            await Assertions.Expect(picker.Locator("#np-picker-panel-upload")).ToBeVisibleAsync();
            await page.Keyboard.PressAsync("End");
            await Assertions.Expect(library).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Space");
            await Assertions.Expect(picker.Locator("#np-picker-panel-library")).ToBeVisibleAsync();

            // 描述独立保存；换行和实体字面量在真实窗口、API 与重新载入后都原样保留。
            var mediaTile = picker.GetByRole(AriaRole.Option, new() { Name = media.GetProperty("title").GetString(), Exact = true });
            var description = picker.GetByRole(AriaRole.Textbox, new() { Name = "Description", Exact = true });
            var caption = picker.GetByRole(AriaRole.Textbox, new() { Name = "Caption", Exact = true });
            await mediaTile.ClickAsync();
            // multipart 会把换行传为 CRLF，textarea 的可编辑值使用 LF。
            await Assertions.Expect(description).ToHaveValueAsync("上传描述 &amp;\n上传第二行");
            await Assertions.Expect(caption).ToHaveValueAsync(media.GetProperty("caption").GetString()!);
            foreach (var value in new[] { "独立描述第一行 &amp; <em>原样</em>\n第二行 &#65; & 中文", "" })
            {
                var saved = await page.RunAndWaitForResponseAsync(async () =>
                {
                    await description.FillAsync(value);
                    await description.PressAsync("Tab");
                }, response => response.Request.Method == "PUT"
                    && response.Url.EndsWith($"/api/v1/media/{mediaId}/description", StringComparison.Ordinal));
                Assert.Equal(204, saved.Status);
                await Assertions.Expect(picker.Locator(".np-picker__saved")).ToBeVisibleAsync();
                await AssertPickerMediaAsync(page, baseline, value);
                await Assertions.Expect(caption).ToHaveValueAsync(media.GetProperty("caption").GetString()!);

                // 完整重载排除窗口内缓存，再选择同一附件验证保存和清空。
                await picker.Locator(".np-picker__close").ClickAsync();
                await page.ReloadAsync();
                await PrepareBlockEditorAsync(page);
                await page.GetByRole(AriaRole.Button, new() { Name = "Set featured image", Exact = true }).ClickAsync();
                await mediaTile.ClickAsync();
                await Assertions.Expect(description).ToHaveValueAsync(value);
                await Assertions.Expect(caption).ToHaveValueAsync(media.GetProperty("caption").GetString()!);
            }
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

    private static async Task<JsonElement> ReadPickerMediaAsync(IPage page, long id)
    {
        var response = await page.APIRequest.GetAsync($"/api/v1/media/{id}");
        Assert.Equal(200, response.Status);
        using var document = JsonDocument.Parse(await response.TextAsync());
        return document.RootElement.Clone();
    }

    /// <summary>读取已保存附件，核对描述并逐项确认其余媒体字段没有变化。</summary>
    private static async Task AssertPickerMediaAsync(IPage page, JsonElement original, string description)
    {
        var saved = await ReadPickerMediaAsync(page, original.GetProperty("id").GetInt64());
        var actual = saved.TryGetProperty("description", out var value) ? value.GetString() : null;
        if (description.Length == 0)
        {
            Assert.True(string.IsNullOrEmpty(actual), "清空后的附件描述应为空。");
        }
        else
        {
            Assert.Equal(description, actual);
        }
        foreach (var property in original.EnumerateObject())
        {
            if (property.Name != "description")
            {
                Assert.True(saved.TryGetProperty(property.Name, out var field), $"描述更新后缺少媒体字段 {property.Name}。");
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(property.Value.GetRawText()), JsonNode.Parse(field.GetRawText())),
                    $"媒体字段 {property.Name} 不应随描述改变。");
            }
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
