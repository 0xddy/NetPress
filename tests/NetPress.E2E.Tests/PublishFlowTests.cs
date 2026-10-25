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

        await page.GotoAsync("/admin/content/post/new?editor=block");
        await page.FillAsync("#np-edit-title", title);

        // 区块编辑器（@netpress/editor）由 npui.js 以 JS 应用页模块挂上：画布出现了才算挂好；新文档是一个带占位的空段落
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync(body);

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

    /// <summary>
    /// 经典编辑器（缺省）：代码视图写两段 → 「发布」→ 前台按自动分段出两个段落；再在「发布」框里把年份改到明年 →
    /// 时间行变「预定发布于」、主按钮变「定时发布」（照 WordPress post.js 的 updateText）→ 提交后状态「已计划」。
    /// </summary>
    [Fact]
    public async Task 经典编辑器发布后改成定时()
    {
        Ready();
        var title = "E2E 经典 " + Guid.NewGuid().ToString("N")[..8];
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);

        await page.GotoAsync("/admin/content/post/new");
        await page.FillAsync("#np-edit-title", title);
        await page.ClickAsync("[data-np-classic-mode=html]");
        await page.FillAsync("#np-edit-content", "第一段\n\n第二段");
        var primary = page.Locator("[data-np-publish-primary]");
        await Assertions.Expect(primary).ToHaveTextAsync("发布");
        await primary.ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已发布");
        Assert.Matches(@"/admin/content/post/\d+$", page.Url);

        // 已发布的「发布」框里是「预览更改」（同 WordPress）；前台地址取固定链接那一行
        await Assertions.Expect(page.Locator(".pg-publish [data-np-preview]")).ToHaveTextAsync("预览更改");
        var permalink = await page.Locator(".pg-post__slug-view a").GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(permalink), "发布后没有固定链接。");
        var front = await page.Context.NewPageAsync();
        await front.GotoAsync(permalink!);
        await Assertions.Expect(front.Locator("main p", new PageLocatorOptions { HasText = "第一段" })).ToHaveCountAsync(1);
        await Assertions.Expect(front.Locator("main p", new PageLocatorOptions { HasText = "第二段" })).ToHaveCountAsync(1);
        await front.CloseAsync();

        // 发布时间：编辑 → 年份 +1 → 确定（面板滑上去收起）
        var date = page.Locator("details[data-np-misc-date]");
        await date.Locator("summary").ClickAsync();
        var year = page.Locator("#np-edit-aa");
        await Assertions.Expect(year).ToBeVisibleAsync();
        // 等面板滑完（200ms）再填：Playwright 的 fill 在动画途中整段替换会落空，真键盘输入不受影响
        await page.WaitForFunctionAsync("() => document.querySelector('details[data-np-misc-date] .pg-misc__panel').getAnimations().length === 0");
        var next = (int.Parse(await year.InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await year.FillAsync(next);
        await date.Locator("[data-np-misc-ok]").ClickAsync();
        await Assertions.Expect(year).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator(".pg-misc").Nth(2)).ToContainTextAsync("预定发布于：" + next + " 年");
        await Assertions.Expect(primary).ToHaveTextAsync("定时发布");

        await primary.ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已定时发布");
        await Assertions.Expect(page.Locator(".pg-misc").First).ToContainTextAsync("已计划");
        await Assertions.Expect(primary).ToHaveTextAsync("更新");
    }
}
