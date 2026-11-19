using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>真实宿主和浏览器中，保存失败展示编号、保留输入，重试成功后清除错误并可重开验证。</summary>
public sealed class ErrorRecoveryFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 自动保存与正式保存失败后仍能重试_错误编号可见_重开内容不丢失()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "错误恢复验收");
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var savePath = $"**/api/v1/content/post/{id}";
        var autosavePath = savePath + "/autosave";
        await page.RouteAsync(autosavePath, static route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 503,
            ContentType = "application/problem+json",
            Body = """{"status":503,"code":"Errors.Unavailable","detail":"备份服务暂时不可用。","traceId":"e2e-autosave-reference"}""",
        }));

        const string edited = "故障期间保留的标题";
        await FillTitleAsync(page, edited);
        var notice = page.Locator(".npe-app .npe-notice--error");
        await Assertions.Expect(notice).ToContainTextAsync("错误编号: e2e-autosave-reference", new() { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync(edited);
        await CaptureViewportAsync(page, "error-recovery", "autosave-failed.png");
        await page.SetViewportSizeAsync(390, 900);
        await Assertions.Expect(notice.GetByRole(AriaRole.Button, new() { Name = "重试自动保存", Exact = true })).ToBeVisibleAsync();
        await CaptureViewportAsync(page, "error-recovery", "autosave-failed-mobile.png");
        await page.SetViewportSizeAsync(1440, 900);

        await page.UnrouteAsync(autosavePath);
        await notice.GetByRole(AriaRole.Button, new() { Name = "重试自动保存", Exact = true }).ClickAsync();
        await Assertions.Expect(notice).ToHaveCountAsync(0, new() { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync(edited);

        // 正式保存附带修订计数查询参数，拦截本内容的写请求并保留其他读取。
        await page.RouteAsync(savePath + "*", static route => route.Request.Method == "PUT"
            ? route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 500,
                ContentType = "application/problem+json",
                Body = """{"status":500,"code":"Errors.Unexpected","detail":"暂时无法完成保存，请重试。","traceId":"e2e-save-reference"}""",
            })
            : route.ContinueAsync());
        await page.ClickAsync(".npe-header__save-draft");
        var saveError = page.Locator(".npe-c-snackbar").Filter(new() { HasText = "e2e-save-reference" });
        await Assertions.Expect(saveError).ToContainTextAsync("错误编号: e2e-save-reference", new() { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync(edited);
        await CaptureViewportAsync(page, "error-recovery", "save-failed.png");

        await page.UnrouteAsync(savePath + "*");
        await SaveDraftAsync(page);
        await Assertions.Expect(saveError).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await PrepareBlockEditorAsync(page);
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync(edited);
        await CaptureViewportAsync(page, "error-recovery", "save-recovered.png");
    }
}
