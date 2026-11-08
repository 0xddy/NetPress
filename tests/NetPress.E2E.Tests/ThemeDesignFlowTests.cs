using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>主题设计草稿在真实画布里渲染，离开或撤销时访客页仍使用已保存样式。</summary>
/// <param name="host">夹具。</param>
public sealed class ThemeDesignFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 主题设计画布独立预览同一份草稿()
    {
        Ready();
        await using var admin = await SignInAsync();
        await using var guest = await VisitAsync();
        var page = admin.Page;
        await guest.Page.GotoAsync("/");
        var publicCss = guest.Page.Locator("link#np-styles");
        var href = await publicCss.GetAttributeAsync("href");
        Assert.NotNull(href);

        await page.GotoAsync("/admin/themes/current/settings?tab=variation");
        var frame = page.FrameLocator("iframe[data-np-theme-frame]");
        await frame.Locator("style#np-styles").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        var body = frame.Locator("body");
        await Assertions.Expect(body).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");
        await page.Locator("input[name=variation][value='global-01-evening']").CheckAsync();
        await Assertions.Expect(body).ToHaveCSSAsync("background-color", "rgb(27, 27, 27)");
        await page.Locator("#np-theme-design-tab-styles").ClickAsync();
        var width = page.Locator("[name='token.layout.contentSize']");
        await width.Locator("xpath=ancestor::details[1]/summary").ClickAsync();
        await width.FillAsync("570px");
        await width.PressAsync("Tab");
        await Assertions.Expect(body).ToHaveCSSAsync("--np-layout-content", "570px");
        await Assertions.Expect(body).ToHaveCSSAsync("background-color", "rgb(27, 27, 27)");
        await page.Locator("[data-np-theme-undo]").ClickAsync();
        await Assertions.Expect(body).ToHaveCSSAsync("--np-layout-content", "645px");
        await page.Locator("[data-np-theme-redo]").ClickAsync();
        await Assertions.Expect(body).ToHaveCSSAsync("--np-layout-content", "570px");

        await page.GetByRole(AriaRole.Button, new() { Name = "保存更改", Exact = true }).ClickAsync();
        var review = page.Locator("dialog[data-np-theme-review]");
        await Assertions.Expect(review).ToBeVisibleAsync();
        await review.Locator("[data-np-theme-review-cancel]").ClickAsync();
        await Assertions.Expect(review).ToBeHiddenAsync();
        await guest.Page.ReloadAsync();
        await Assertions.Expect(publicCss).ToHaveAttributeAsync("href", href);
        await page.Locator("[data-np-theme-discard]").ClickAsync();
        await Assertions.Expect(body).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");

        await page.Locator("[data-np-theme-target=book]").ClickAsync();
        var book = frame.Locator("[data-np-style-book]");
        await Assertions.Expect(book).ToHaveAttributeAsync("data-np-style-book-position", "book:overview");
        await Assertions.Expect(book.Locator(".np-style-book__swatches li").First).ToBeVisibleAsync();
        await Assertions.Expect(book.Locator("[data-np-style-book-group=blocks]")).ToBeHiddenAsync();
        await book.Locator("[data-np-style-book-view=color]").ClickAsync();
        await Assertions.Expect(book.Locator("[data-np-style-book-group=fontFamily]")).ToBeHiddenAsync();
        await book.Locator("[data-np-style-book-view=fontFamily]").ClickAsync();
        await Assertions.Expect(book.Locator("[data-np-style-book-group=color]")).ToBeHiddenAsync();
        var typography = book.Locator("[data-np-style-book-group=typography-samples]");
        await Assertions.Expect(typography.Locator("[data-np-style-book-type-sample]")).ToHaveCountAsync(14);
        var headings = typography.Locator("[data-np-style-book-type-sample='core/heading'] .np-style-book__example");
        await Assertions.Expect(headings.Locator("h1,h2,h3,h4,h5,h6")).ToHaveCountAsync(6);
        await typography.Locator("[data-np-style-book-block='core/paragraph']").PressAsync("Enter");
        await Assertions.Expect(page.Locator("[data-np-block-title]")).ToBeFocusedAsync();
        await Assertions.Expect(book).ToHaveAttributeAsync("data-np-style-book-position", "book:blocks:core/paragraph");
        await book.Locator("[data-np-style-book-view=blocks]").ClickAsync();
        var directory = page.Locator("[data-np-block-directory]");
        var search = directory.Locator("[data-np-block-search]");
        await search.FillAsync("unfindable style");
        await Assertions.Expect(directory.Locator("[data-np-block-empty]")).ToBeVisibleAsync();
        await directory.Locator("[data-np-block-clear]").ClickAsync();
        await Assertions.Expect(search).ToBeFocusedAsync();
        await Assertions.Expect(search).ToHaveValueAsync("");
        var sample = book.Locator("[data-np-style-book-sample='core/paragraph']");
        var example = sample.Locator("[data-np-style-book-block='core/paragraph']");
        await example.PressAsync("Enter");
        await Assertions.Expect(page.Locator("[data-np-block-title]")).ToBeFocusedAsync();
        await Assertions.Expect(book.Locator("[data-np-style-book-sample]:visible")).ToHaveCountAsync(1);
        var color = page.Locator("[data-np-block-property=color] input[data-np-block-color]");
        await color.FillAsync("#173c9e");
        await Assertions.Expect(sample.Locator(".np-block-paragraph").First).ToHaveCSSAsync("color", "rgb(23, 60, 158)");
        await Assertions.Expect(book.Locator("[data-np-style-book-sample]:visible")).ToHaveCountAsync(1);
        await page.Locator("[data-np-theme-undo]").ClickAsync();
        await Assertions.Expect(sample.Locator(".np-style-book__example p").First).Not.ToHaveCSSAsync("color", "rgb(23, 60, 158)");
        await page.Locator("[data-np-block-back]").ClickAsync();
        await Assertions.Expect(directory.Locator("[data-np-block-type='core/paragraph']")).ToBeFocusedAsync();
        await Assertions.Expect(book.Locator("[data-np-style-book-sample='core/heading']")).ToBeVisibleAsync();
    }
}
