using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>在同一个站点编辑会话核对设计侧栏、模板回焦和共享草稿。</summary>
public sealed class SiteDesignWorkspaceTests(HostFixture host) : E2EFlow(host)
{
    private const string Design = "/admin/site-editor";

    /// <summary>桌面键盘与手机触屏进入模板，从顶部返回后继续编写和审阅跨页草稿。</summary>
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task 设计入口往返回焦且模板页可审阅站点标识与样式草稿(int width)
    {
        Ready();
        var mobile = width <= 782;
        await using var session = await SignInAsync(new()
        {
            ViewportSize = new() { Width = width, Height = 900 },
            HasTouch = mobile,
            ReducedMotion = mobile ? ReducedMotion.Reduce : ReducedMotion.NoPreference,
        });
        var page = session.Page;
        await page.AddInitScriptAsync("window.designTestDocument = Math.random();");
        await page.GotoAsync(Design);
        await page.Locator("html.np-js").WaitForAsync();
        var document = await page.EvaluateAsync<double>("window.designTestDocument");
        var templates = Destination("templates");

        async Task ActivateAsync(ILocator link)
        {
            if (mobile)
                await link.TapAsync();
            else
                await link.PressAsync("Enter");
        }

        await ActivateAsync(templates);
        await Assertions.Expect(page).ToHaveURLAsync(Host.Url(Design + "/templates"));
        var back = page.Locator(mobile ? "[data-site-directory-back]" : "[data-site-directory] aside header a");
        await ActivateAsync(back);
        await Assertions.Expect(page).ToHaveURLAsync(Host.Url(Design));
        await Assertions.Expect(templates).ToBeFocusedAsync();
        await page.GoBackAsync();
        await Assertions.Expect(page).ToHaveURLAsync(Host.Url(Design + "/templates"));
        await Assertions.Expect(back).ToBeVisibleAsync();
        await page.GoForwardAsync();
        await Assertions.Expect(page).ToHaveURLAsync(Host.Url(Design));
        await Assertions.Expect(templates).ToBeFocusedAsync();

        await ActivateAsync(Destination("styles"));
        await Assertions.Expect(page).ToHaveURLAsync(Host.Url(Design + "/styles"));
        await ActivateAsync(page.Locator("[data-site-style-link='variations']:visible"));
        var preset = page.Locator("[data-np-style-preset-kind='full'][data-np-style-preset='global-01-evening']");
        // 点击等样卡的入场动画稳定；侧栏的键盘往返已在上面独立覆盖。
        if (mobile)
            await preset.TapAsync();
        else
            await preset.ClickAsync();
        await Assertions.Expect(preset).ToHaveAttributeAsync("aria-pressed", "true");
        if (mobile)
            await ActivateAsync(page.Locator(".pg-style__mobile-back"));
        await ActivateAsync(Destination("identity"));
        var title = page.Locator("[data-identity-field='name']");
        const string draft = "设计审阅测试的未发布标题";
        await title.FillAsync(draft);
        await page.Locator("[data-identity-field='description']").FillAsync("设计审阅测试的未发布标语");
        if (!mobile)
            await ExpectPreviewAsync("iframe[data-identity-preview-frame]");
        if (mobile)
            await ActivateAsync(page.Locator(".pg-site-editor__identity-back"));
        await ActivateAsync(Destination("styles"));
        await ActivateAsync(page.Locator("[data-site-style-link='variations']:visible"));
        await Assertions.Expect(preset).ToHaveAttributeAsync("aria-pressed", "true");
        if (mobile)
            await ActivateAsync(page.Locator("[data-site-style-preview]"));
        await ExpectPreviewAsync("iframe[data-np-theme-frame]");
        if (mobile)
            await ActivateAsync(page.Locator("[data-site-style-controls]"));
        if (mobile)
            await ActivateAsync(page.Locator(".pg-style__mobile-back"));
        await ActivateAsync(Destination("identity"));
        await Assertions.Expect(title).ToHaveValueAsync(draft);

        if (mobile)
            await ActivateAsync(page.Locator(".pg-site-editor__identity-back"));
        await ActivateAsync(Destination("templates"));
        var templateReview = page.Locator("[data-site-directory] [data-site-workspace-review]:visible");
        await Assertions.Expect(templateReview).ToBeEnabledAsync(new() { Timeout = Timeout });
        await ActivateAsync(templateReview);
        var review = page.Locator("[data-site-workspace-dialog]");
        await Assertions.Expect(review.GetByRole(AriaRole.Checkbox)).ToHaveCountAsync(3);
        await Assertions.Expect(review).ToContainTextAsync(draft);
        Assert.Equal(document, await page.EvaluateAsync<double>("window.designTestDocument"));

        await using var guest = await VisitAsync();
        await guest.Page.GotoAsync("/");
        Assert.DoesNotContain(draft, await guest.Page.TitleAsync(), StringComparison.Ordinal);

        ILocator Destination(string section) => page.Locator($"[data-site-design-destination='{section}']:visible");

        async Task ExpectPreviewAsync(string frame)
        {
            await Assertions.Expect(page.Locator(frame)).ToBeVisibleAsync();
            await page.WaitForFunctionAsync("""
                ([selector, title]) => {
                    const doc = document.querySelector(selector)?.contentDocument;
                    return doc?.title.includes(title) &&
                        doc.defaultView.getComputedStyle(doc.body).backgroundColor === "rgb(27, 27, 27)";
                }
                """, new[] { frame, draft });
        }
    }
}
