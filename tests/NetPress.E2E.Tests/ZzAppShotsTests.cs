using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>临时：区块编辑器外壳的截图（对照 WordPress），不提交。</summary>
public sealed class ZzAppShotsTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 截图()
    {
        Ready();
        var dir = Path.Combine(RepoPaths.Root, "artifacts", "wp-study", "np2");
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.Console += (_, m) => log.Add($"[{m.Type}] {m.Text}");
        page.FrameNavigated += (_, f) => log.Add("[nav] " + f.Url);
        page.Request += (_, r) => { if (r.Method != "GET") log.Add($"[req] {r.Method} {r.Url}"); };
        page.PageError += (_, e) => log.Add("[pageerror] " + e);
        await page.SetViewportSizeAsync(1440, 900);
        async Task Shot(string name) => await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(dir, name + ".png") });
        try
        {
            await page.GotoAsync("/admin/content/post/new?editor=block");
            await page.Locator(".npe-app").WaitForAsync(new LocatorWaitForOptions { Timeout = Timeout });
            await page.Locator(".npe-doc").WaitForAsync(new LocatorWaitForOptions { Timeout = Timeout });
            await page.WaitForTimeoutAsync(600);
            await Shot("01-empty");
            await page.Locator(".npe-post-title").ClickAsync();
            await page.Keyboard.TypeAsync("研究用标题");
            await page.Keyboard.PressAsync("Enter");
            await page.Keyboard.TypeAsync("第一段文字，正在输入。");
            await page.WaitForTimeoutAsync(300);
            await Shot("02-typing");
            await page.Mouse.MoveAsync(700, 300);
            await page.WaitForTimeoutAsync(300);
            await Shot("03-block-toolbar");
            await page.ClickAsync(".npe-header__inserter-toggle");
            await page.WaitForTimeoutAsync(500);
            await Shot("06-inserter");
            await page.ClickAsync(".npe-header__overview-toggle");
            await page.WaitForTimeoutAsync(500);
            await Shot("10-list-view");
            await page.ClickAsync(".npe-header__overview-toggle");
            await page.WaitForTimeoutAsync(400);
            await page.ClickAsync(".npe-more-menu button");
            await page.WaitForTimeoutAsync(300);
            await Shot("15-more-menu");
            await page.Keyboard.PressAsync("Escape");
            await page.ClickAsync(".npe-preview-dropdown button");
            await page.WaitForTimeoutAsync(300);
            await Shot("16-preview-menu");
            await page.Keyboard.PressAsync("Escape");
            await page.ClickAsync(".npe-header__save-draft");
            await page.Locator(".npe-c-snackbar").WaitForAsync(new LocatorWaitForOptions { Timeout = Timeout });
            await page.WaitForTimeoutAsync(400);
            await Shot("18-saved");
            log.Add("url after save: " + page.Url);
            await page.ClickAsync(".npe-header__publish");
            await page.WaitForTimeoutAsync(400);
            await Shot("17-prepublish");
            await page.ClickAsync(".npe-publish-panel__header-publish button");
            await page.Locator(".npe-publish-panel.is-post").WaitForAsync(new LocatorWaitForOptions { Timeout = Timeout });
            await page.WaitForTimeoutAsync(400);
            await Shot("19-published");
            await page.ReloadAsync();
            await page.Locator(".npe-doc").WaitForAsync(new LocatorWaitForOptions { Timeout = Timeout });
            await page.WaitForTimeoutAsync(600);
            await Shot("20-reopened");
            log.Add("title after reload: " + await page.Locator(".npe-post-title").TextContentAsync());
            log.Add("doc after reload: " + await page.Locator(".npe-doc").TextContentAsync());
        }
        catch (Exception e)
        {
            log.Add("[failure] " + e.Message);
            await Shot("99-failure");
            log.Add("[url] " + page.Url);
            log.Add("[dom] " + await page.EvaluateAsync<string>("() => document.querySelector('.np-main')?.innerHTML.slice(0, 4000) ?? document.body.innerHTML.slice(0, 4000)"));
        }
        finally
        {
            await File.WriteAllLinesAsync(Path.Combine(dir, "log.txt"), log, TestContext.Current.CancellationToken);
        }
    }
}
