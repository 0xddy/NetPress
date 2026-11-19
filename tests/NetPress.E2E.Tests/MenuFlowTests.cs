using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 菜单页（照 WordPress nav-menus.php / nav-menu.js），登录一次连着走：新建菜单 → 自定义链接「添加至菜单」脚本请求后淡入追加三项 →
/// 编辑箭头上按 → 降一级、拖动把一项往右拖成子项 → 「移除」一项（收起动画）→ 页面标脏 → 「保存菜单」→ 刷新后结构还在；
/// 再建一个菜单走显示选项里的高级菜单属性（缺省全藏，勾上「CSS 类」才出现）与「管理位置」（挂到主导航 → 前台 li 带上用户类与 WordPress 的类名 → 还原原来的指派）。
/// </summary>
/// <param name="host">夹具。</param>
public sealed partial class MenuFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 添加拖动键盘移除后保存菜单_显示选项打开CSS类后保存并在管理位置挂到主导航()
    {
        Ready();
        var name = "E2E 菜单 " + Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        var page = session.Page;

        // —— 步骤：新建（一个菜单都没有时直接是新建；有的话走「创建一个新菜单」） ——
        await page.GotoAsync("/admin/menus?new=1");
        await page.FillAsync("#np-menu-new-name", name);
        await page.ClickAsync("button:has-text('创建菜单')");
        await Assertions.Expect(page.Locator("#np-menu-name")).ToHaveValueAsync(name, new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });

        // —— 步骤：自定义链接：网址不对时就地提示，不发请求 ——
        await page.ClickAsync("summary:has-text('自定义链接')");
        await page.FillAsync("#np-menu-url", "abc");
        await page.FillAsync("#np-menu-label", "坏链接");
        await page.ClickAsync("button[form=np-menu-add-url]");
        await Assertions.Expect(page.Locator("#np-menu-url-error")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // —— 步骤：三项：脚本请求后追加在末尾（保存前不入库） ——
        foreach (var label in new[] { "甲", "乙", "丙" })
        {
            await page.FillAsync("#np-menu-url", "/" + label);
            await page.FillAsync("#np-menu-label", label);
            await page.ClickAsync("button[form=np-menu-add-url]");
            await Assertions.Expect(Item(page, label)).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        }

        await Assertions.Expect(page.Locator("#np-menu-url-error")).ToBeHiddenAsync();
        Assert.Equal("甲 / 乙 / 丙", await OutlineAsync(page));

        // —— 步骤：编辑箭头上按 →：乙成为甲的子项 ——
        await Item(page, "乙").Locator("[data-np-menu-edit]").FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        Assert.Equal("甲 / -乙 / 丙", await OutlineAsync(page));

        // —— 步骤：拖动：把丙的条往右拖 40，成为子项（深度夹在 [后一项, 前一项 + 1] 之间） ——
        var handle = Item(page, "丙").Locator("[data-np-menu-handle]");
        var box = await handle.BoundingBoxAsync();
        Assert.NotNull(box);
        await page.Mouse.MoveAsync(box.X + 60, box.Y + (box.Height / 2));
        await page.Mouse.DownAsync();
        for (var i = 1; i <= 10; i++)
        {
            await page.Mouse.MoveAsync(box.X + 60 + (i * 4), box.Y + (box.Height / 2));
        }

        await Assertions.Expect(page.Locator(".pg-menus__placeholder")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.Mouse.UpAsync();
        Assert.Equal("甲 / -乙 / -丙", await OutlineAsync(page));

        // —— 步骤：移除乙：收起动画后没了；表单标脏（离开会提醒） ——
        await Item(page, "乙").Locator("[data-np-menu-edit]").ClickAsync();
        await Item(page, "乙").Locator("[data-np-menu-remove]").ClickAsync();
        await Assertions.Expect(Item(page, "乙")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        Assert.Equal("甲 / -丙", await OutlineAsync(page));
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('[data-np-menu-editor]').hasAttribute('data-np-dirty')"));

        // —— 步骤：保存菜单：刷新后结构还在 ——
        await page.ClickAsync(".pg-menus__foot button.np-btn--primary");
        // 按文字找提示：诊断的「旧的站点运行时还没回收」也是 .np-banner，前面的用例装卸过插件时它会排在最前
        await Assertions.Expect(page.Locator(".np-banner, .np-toast", new PageLocatorOptions { HasText = name + " 已更新。" })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.ReloadAsync();
        Assert.Equal("甲 / -丙", await OutlineAsync(page));
        await Assertions.Expect(Item(page, "丙")).ToHaveClassAsync(DepthOne(), new LocatorAssertionsToHaveClassOptions { Timeout = Timeout });

        // —— 步骤：再建一个菜单，加一项自定义链接 ——
        var advanced = "E2E 高级 " + Guid.NewGuid().ToString("N")[..6];
        var path = "/e2e-" + Guid.NewGuid().ToString("N")[..6];
        await page.GotoAsync("/admin/menus?new=1");
        await page.FillAsync("#np-menu-new-name", advanced);
        await page.ClickAsync("button:has-text('创建菜单')");
        await Assertions.Expect(page.Locator("#np-menu-name")).ToHaveValueAsync(advanced, new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });
        await page.ClickAsync("summary:has-text('自定义链接')");
        await page.FillAsync("#np-menu-url", path);
        await page.FillAsync("#np-menu-label", "甲");
        await page.ClickAsync("button[form=np-menu-add-url]");
        var item = Item(page, "甲");
        await Assertions.Expect(item).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // —— 步骤：高级属性缺省藏着；显示选项里勾上「CSS 类」当场出现（新加的项也跟着），存进 np_screen_menus ——
        await item.Locator("[data-np-menu-edit]").ClickAsync();
        await Assertions.Expect(item.Locator(".pg-menus__field--title-attribute")).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        await Assertions.Expect(item.Locator(".pg-menus__field--css-classes")).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        await page.ClickAsync(".np-screen-meta-toggle");
        await page.CheckAsync("#css-classes-hide");
        await Assertions.Expect(item.Locator(".pg-menus__field--css-classes")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await item.Locator(".pg-menus__field--css-classes input").FillAsync("e2e-cta");
        await page.ClickAsync(".pg-menus__foot button.np-btn--primary");
        await Assertions.Expect(page.Locator(".np-banner, .np-toast", new PageLocatorOptions { HasText = advanced + " 已更新。" })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(Item(page, "甲").Locator(".pg-menus__field--css-classes input")).ToHaveValueAsync("e2e-cta", new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });

        // —— 步骤：管理位置：挂到主导航（下拉改了「编辑」链接跟着藏）；原来挂着谁先记下，最后还原 ——
        await page.GotoAsync("/admin/menus?action=locations");
        var select = page.Locator("#locations-primary");
        var original = await select.InputValueAsync();
        await select.SelectOptionAsync(new SelectOptionValue { Label = advanced });
        await Assertions.Expect(page.Locator("[data-np-menu-assign-edit='locations-primary']")).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        await page.ClickAsync("button:has-text('保存更改')");
        await Assertions.Expect(page.Locator(".np-banner, .np-toast", new PageLocatorOptions { HasText = "菜单位置已更新。" })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // —— 步骤：主题原生主导航的 li 保留用户类与自定义链接 ——
        await page.GotoAsync("/");
        var frontLink = page.Locator($".site-header nav.np-navigation li.np-navigation-item.e2e-cta > a[href='{path}']");
        await Assertions.Expect(frontLink).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(frontLink).ToHaveTextAsync("甲");

        // —— 步骤：还原原来的指派 ——
        await page.GotoAsync("/admin/menus?action=locations");
        await page.Locator("#locations-primary").SelectOptionAsync(original);
        await page.ClickAsync("button:has-text('保存更改')");
        await Assertions.Expect(page.Locator(".np-banner, .np-toast", new PageLocatorOptions { HasText = "菜单位置已更新。" })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
    }

    private static ILocator Item(IPage page, string label) =>
        page.Locator("[data-np-menu-list] > li[data-np-menu-item]", new PageLocatorOptions { Has = page.Locator("[data-np-menu-title]", new PageLocatorOptions { HasTextString = label }) });

    /// <summary>菜单结构拍成一行（深一层一个 -）。</summary>
    private static Task<string> OutlineAsync(IPage page) =>
        page.EvaluateAsync<string>(
            "() => [...document.querySelectorAll('[data-np-menu-list] > li[data-np-menu-item]')].map(li => '-'.repeat(Number(li.querySelector('[data-np-menu-depth]').value)) + li.querySelector('[data-np-menu-title]').textContent).join(' / ')");

    [GeneratedRegex("pg-menus__item--d1")]
    private static partial Regex DepthOne();
}
