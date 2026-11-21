using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>在真实后台中核对区块编辑器第一次保存后的切换链接，以及经典保存对区块正文的保护。</summary>
public sealed class ClassicEditorSwitchFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 首次保存后切换经典编辑器_标题保存保留区块_确认转换后可编辑正文()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        // 在本用例的独立浏览器上下文中关闭起始样板，避免异步弹窗抢占空白文章的标题焦点。
        await page.EvaluateAsync("""() => localStorage.setItem('npe.preferences', JSON.stringify({ enableChoosePatternModal: false }))""");
        await using var classicEditor = await ClassicEditorScope.OpenAsync(page.Context, defaultToClassic: false, allowSwitching: true);
        var classicTitle = page.Locator("#np-edit-title");
        var classicBody = page.Locator("#np-edit-content");
        var codeTab = page.Locator("#np-classic [data-np-classic-mode=html]");
        var conversion = page.Locator(".pg-post__conversion");
        var convertBody = conversion.Locator("input[name=convertBody]");
        var saveClassic = page.Locator("[data-np-publish-save]");

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "仅含经典区块");
        await page.Locator(".npe-header__inserter-toggle").ClickAsync();
        var inserter = page.Locator(".npe-ins");
        await inserter.Locator(".npe-ins-search__input").FillAsync("经典");
        await inserter.Locator(".npe-ins-item", new() { HasText = "经典" }).First.ClickAsync();
        await inserter.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器", Exact = true }).ClickAsync();
        await page.Locator(".npe-doc > .npe-classic").GetByRole(AriaRole.Button, new() { Name = "编辑内容", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "经典编辑器", Exact = true });
        var dialogBody = dialog.Locator(".npc-content[contenteditable=true]");
        await dialogBody.ClickAsync();
        await page.Keyboard.TypeAsync("经典区块的正文");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToBeHiddenAsync();
        var classicId = await SaveAndSwitchAsync(page, "01-first-save-classic-block.png");
        using (var saved = JsonDocument.Parse(await FetchBodyAsync(page, classicId)))
        {
            var block = Assert.Single(saved.RootElement.GetProperty("blocks").EnumerateArray());
            Assert.Equal("core/freeform", block.GetProperty("type").GetString());
        }
        await Assertions.Expect(classicTitle).ToHaveValueAsync("仅含经典区块");
        await Assertions.Expect(conversion).ToHaveCountAsync(0);
        await codeTab.ClickAsync();
        Assert.Contains("经典区块的正文", await classicBody.InputValueAsync(), StringComparison.Ordinal);

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "区块正文保护");
        await page.Locator(".npe-doc").ClickAsync();
        await page.Keyboard.TypeAsync("应当保留的区块段落");
        var id = await SaveAndSwitchAsync(page, "02-first-save-paragraph.png");
        var savedBody = await FetchBodyAsync(page, id);
        using (var saved = JsonDocument.Parse(savedBody))
        {
            var block = Assert.Single(saved.RootElement.GetProperty("blocks").EnumerateArray());
            Assert.Equal("core/paragraph", block.GetProperty("type").GetString());
        }
        await Assertions.Expect(convertBody).ToBeVisibleAsync();
        await Assertions.Expect(convertBody).Not.ToBeCheckedAsync();
        await Assertions.Expect(classicBody).ToBeHiddenAsync();
        await conversion.Locator("summary").ClickAsync();
        await Assertions.Expect(conversion.Locator("pre")).ToContainTextAsync("应当保留的区块段落");
        await CaptureViewportAsync(page, "classic-editor-switch", "03-protected-body.png");

        await classicTitle.FillAsync("只改标题的区块文章");
        await saveClassic.ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已保存");
        using (var saved = JsonDocument.Parse(await FetchContentAsync(page, id)))
        {
            Assert.Equal("只改标题的区块文章", saved.RootElement.GetProperty("title").GetString());
            Assert.Equal(savedBody, saved.RootElement.GetProperty("body").GetRawText());
        }

        await convertBody.CheckAsync();
        await codeTab.ClickAsync();
        await Assertions.Expect(classicBody).ToBeVisibleAsync();
        Assert.Contains("应当保留的区块段落", await classicBody.InputValueAsync(), StringComparison.Ordinal);
        const string convertedHtml = "<p>确认转换后编辑的正文</p>";
        await classicBody.FillAsync(convertedHtml);
        await CaptureViewportAsync(page, "classic-editor-switch", "04-confirmed-conversion.png");
        await saveClassic.ClickAsync();
        await Assertions.Expect(conversion).ToHaveCountAsync(0);

        await page.GotoAsync($"/admin/content/post/{id}");
        await Assertions.Expect(classicTitle).ToHaveValueAsync("只改标题的区块文章");
        await codeTab.ClickAsync();
        await Assertions.Expect(classicBody).ToHaveValueAsync(convertedHtml);
        using var converted = JsonDocument.Parse(await FetchBodyAsync(page, id));
        var convertedBlock = Assert.Single(converted.RootElement.GetProperty("blocks").EnumerateArray());
        Assert.Equal("core/freeform", convertedBlock.GetProperty("type").GetString());
        Assert.Equal(convertedHtml, convertedBlock.GetProperty("attrs").GetProperty("html").GetString());
    }

    private static async Task<long> SaveAndSwitchAsync(IPage page, string screenshot)
    {
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        await page.Locator(".npe-more-menu > button").ClickAsync();
        var classic = page.GetByRole(AriaRole.Menuitem, new() { Name = "切换到经典编辑器", Exact = true });
        await Assertions.Expect(classic).ToHaveAttributeAsync("href", $"/admin/content/post/{id}?editor=classic");
        await CaptureViewportAsync(page, "classic-editor-switch", screenshot);
        await classic.ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(new Uri(page.Url), $"/admin/content/post/{id}?editor=classic").AbsoluteUri);
        return id;
    }
}
