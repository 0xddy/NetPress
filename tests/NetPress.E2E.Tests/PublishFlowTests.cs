using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>流程 ②：新建文章 → 标题 + 区块编辑器里一段正文 → 发布 → toast「已发布。」→ 前台固定链接上看到标题与正文。</summary>
/// <param name="host">夹具。</param>
public sealed class PublishFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 发一篇文章并在前台看到()
    {
        Ready();
        var title = "E2E 发文 " + Guid.NewGuid().ToString("N")[..6];
        var body = "这是端到端测试写进区块编辑器的一段正文。";

        await using var session = await SignInAsync();
        var page = session.Page;

        await page.GotoAsync("/admin/content/post/new");
        await page.FillAsync("#np-edit-title", title);

        var insert = page.Locator("[data-np-blocks] [data-np-insert=paragraph]");
        await Assertions.Expect(insert).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await insert.ClickAsync();
        var paragraph = page.Locator("[data-np-blocks] [data-np-text][contenteditable=true]").First;
        await Assertions.Expect(paragraph).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await paragraph.ClickAsync();
        await paragraph.PressSequentiallyAsync(body);

        // 主按钮是「发布」（有 content:publish 能力时）
        var publish = page.Locator("button[name=action][value=publish]").First;
        await Assertions.Expect(publish).ToHaveTextAsync("发布", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await publish.ClickAsync();

        // 发布成功：闪存 cookie 弹 toast，地址换成 /admin/content/post/{id}，页头多出「查看」
        await Assertions.Expect(page.Locator(".np-toast")).ToContainTextAsync("已发布", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-edit-status")).ToHaveValueAsync("published", new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });
        Assert.Matches(@"/admin/content/post/\d+$", page.Url);

        var permalink = await page.Locator("a.np-btn:has-text('查看')").First.GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(permalink), "发布后页头没有「查看」链接。");

        // 前台：固定链接上标题与正文都在
        var front = await page.Context.NewPageAsync();
        await front.GotoAsync(permalink!);
        await Assertions.Expect(front.Locator("h1").First).ToContainTextAsync(title, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync(body, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }
}
