using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ②：登录一次连着走——区块编辑器新建文章 → 标题 + 一段正文 → 发布 → toast「已发布。」→ 前台固定链接上看到标题与正文；
/// 启用经典编辑器插件后：代码视图写两段 → 「发布」→ 前台按自动分段出两个段落 → 「发布」框里把年份改到明年 → 时间行变「预定发布于」、
/// 主按钮变「定时发布」（照 WordPress post.js 的 updateText）→ 提交后状态「已计划」；
/// 站内点「写文章」「新建页面」（增强导航，不整页刷新）进经典编辑器：样式表还在、工具条挂上，从一个编辑页直接点到另一个，编辑器重挂，上一页没保存的字不会跑进新页面。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class PublishFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 区块编辑器发文并在前台看到_经典编辑器发布后改成定时_站内切换编辑页时经典编辑器重新挂上()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // —— 步骤：区块编辑器写一篇并发布：主按钮是「发布」（有 content:publish 能力时），点了先出右栏的「发布前检查」 ——
        var title = "E2E 发文 " + Guid.NewGuid().ToString("N")[..6];
        var body = "这是端到端测试写进区块编辑器的一段正文。";

        // 区块编辑器（@netpress/editor）由 npui.js 以 JS 应用页模块挂上：外壳与画布都出现了才算挂好
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, title);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync(body);

        var publish = page.Locator(".npe-header__publish");
        await Assertions.Expect(publish).ToHaveTextAsync("发布", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        var saveDraft = page.Locator(".npe-header__save-draft");
        await ExpectVisibleAsync(saveDraft);
        await publish.ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-publish-panel.is-pre"));
        await Assertions.Expect(saveDraft).ToBeHiddenAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(publish).ToBeFocusedAsync();
        await ExpectVisibleAsync(saveDraft);
        await PublishAsync(page);

        // 发布成功：底部提示条、「发布之后」面板说「已发布」、地址换成 /admin/content/post/{id}，主按钮变「保存」
        await ExpectSnackbarAsync(page, "已发布");
        await Assertions.Expect(page.Locator(".npe-publish-panel__header-title")).ToHaveTextAsync("已发布", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(publish).ToHaveTextAsync("保存", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        Assert.Matches(@"/admin/content/post/\d+$", page.Url);

        var permalink = await PermalinkAsync(page, ContentIdOf(page.Url));

        // 前台：固定链接上标题与正文都在
        var front = await page.Context.NewPageAsync();
        await front.GotoAsync(permalink);
        await Assertions.Expect(front.Locator("h1").First).ToContainTextAsync(title, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync(body, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await front.CloseAsync();

        // —— 步骤：经典编辑器代码视图写两段并发布，前台按自动分段出两个段落 ——
        await using var classicEditor = await ClassicEditorScope.OpenAsync(page.Context, defaultToClassic: true, allowSwitching: false);
        var classic = "E2E 经典 " + Guid.NewGuid().ToString("N")[..8];
        await page.GotoAsync("/admin/content/post/new");
        await page.FillAsync("#np-edit-title", classic);
        await page.ClickAsync("[data-np-classic-mode=html]");
        await page.FillAsync("#np-edit-content", "第一段\n\n第二段");
        var primary = page.Locator("[data-np-publish-primary]");
        await Assertions.Expect(primary).ToHaveTextAsync("发布");
        await primary.ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已发布");
        Assert.Matches(@"/admin/content/post/\d+$", page.Url);

        // 已发布的「发布」框里是「预览更改」（同 WordPress）；前台地址取固定链接那一行
        await Assertions.Expect(page.Locator(".pg-publish [data-np-preview]")).ToHaveTextAsync("预览更改");
        var classicLink = await page.Locator(".pg-post__slug-view a").GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(classicLink), "发布后没有固定链接。");
        front = await page.Context.NewPageAsync();
        await front.GotoAsync(classicLink!);
        await Assertions.Expect(front.Locator("main p", new PageLocatorOptions { HasText = "第一段" })).ToHaveCountAsync(1);
        await Assertions.Expect(front.Locator("main p", new PageLocatorOptions { HasText = "第二段" })).ToHaveCountAsync(1);
        await front.CloseAsync();

        // —— 步骤：发布时间：编辑 → 年份 +1 → 确定（面板滑上去收起），主按钮变「定时发布」，提交后「已计划」 ——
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

        // 切回「可视化」：经典编辑器把视图记在这台浏览器的 localStorage 里，下一段要从可视化开始
        await page.ClickAsync("[data-np-classic-mode=tmce]");

        // —— 步骤：站内点「写文章」进经典编辑器：样式表还在、工具条挂上 ——
        await page.GotoAsync("/admin/content/post");
        // 菜单换页走 Blazor 增强导航（同一文档里换地址，没有新的 load）：轮询地址，不用 WaitForURL 等 load
        await page.EvalOnSelectorAsync("#np-menu a[href='/admin/content/post/new']", "a => a.click()");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("/admin/content/post/new$"));
        await Assertions.Expect(page.Locator(".npc-format")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("link[href*='classic.css']")).ToHaveCountAsync(1);

        // —— 步骤：从一个编辑页直接点到另一个：编辑器重挂，上一页没保存的字不会跑进新页面 ——
        await page.ClickAsync(".ProseMirror");
        await page.Keyboard.TypeAsync("这段字不该跑到新页面里");
        await page.EvalOnSelectorAsync("#np-menu a[href='/admin/content/page/new']", "a => a.click()");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("/admin/content/page/new$"));
        await Assertions.Expect(page.Locator(".npc-format")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("link[href*='classic.css']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#np-edit-content")).ToHaveValueAsync("");
        await Assertions.Expect(page.Locator(".ProseMirror")).ToHaveTextAsync("");
    }
}
