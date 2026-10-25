using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 插件与主题几页照 WordPress 复刻的交互（updates.js、plugin-install.js、theme.js、theme-plugin-editor.js）：
/// 都是就地完成、不整页刷新——每条用例开头在 window 上放一个记号，做完交互记号还在，就说明页面没换过。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class ExtendInteractionTests(HostFixture host) : E2EFlow(host)
{
    private const string Stay = "window.__npStay = 1";
    private const string Stayed = "window.__npStay === 1";

    [Fact]
    public async Task 插件列表即时搜索与详情窗()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.GotoAsync("/admin/plugins");
        var rows = page.Locator(".pg-plugins__table tbody tr[data-plugin]:not([data-plugin-notice])");
        await Assertions.Expect(rows.First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        var all = await rows.CountAsync();
        await page.EvaluateAsync(Stay);

        // 边输入边搜：停顿 500ms 后换掉列表，地址跟着改，标题后出「搜索结果：」
        await page.Locator("#np-plugin-search").PressSequentiallyAsync("feed", new LocatorPressSequentiallyOptions { Delay = 50 });
        await page.WaitForURLAsync(new Regex(@"q=feed"), new PageWaitForURLOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-plugins__subtitle")).ToContainTextAsync("搜索结果：feed", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(rows).Not.ToHaveCountAsync(all, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        Assert.True(await page.EvaluateAsync<bool>(Stayed));

        // 「查看详情」开详情窗（不跳页）：焦点在关闭按钮，Esc 关掉、焦点回到链接
        var details = rows.First.Locator("a[data-np-plugin-modal]");
        await details.ClickAsync();
        var window = page.Locator("#np-tb-window");
        await Assertions.Expect(window.Locator(".pg-pinfo h1")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        Assert.Equal("pg-tb__close", await page.EvaluateAsync<string>("document.activeElement.className"));
        await window.Locator("a[data-np-tab='versions']").ClickAsync();
        await Assertions.Expect(window.Locator("[data-np-section='versions']")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.Locator("#np-tb-overlay")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        Assert.Equal("查看详情", await page.EvaluateAsync<string>("document.activeElement.textContent"));
        Assert.True(await page.EvaluateAsync<bool>(Stayed));

        // Esc 清空搜索框：回到全部
        await page.Locator("#np-plugin-search").PressAsync("Escape");
        await Assertions.Expect(rows).ToHaveCountAsync(all, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
    }

    [Fact]
    public async Task 插件就地删除整行淡出()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;

        // 先上传测试插件包（不启用）
        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await Assertions.Expect(form).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(form.Locator("button[type=submit]")).ToBeDisabledAsync();   // 没选文件时灰掉（common.js）
        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{TestPluginPackage.Id}.{TestPluginPackage.Version}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = TestPluginPackage.Build(),
        });
        await form.Locator("input[name=enable]").UncheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator("#np-install-done")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        await page.GotoAsync("/admin/plugins");
        var row = page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']:not([data-plugin-notice])").First;
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        var disable = row.Locator($"button[value='disable:{TestPluginPackage.Id}']");
        if (await disable.CountAsync() > 0)
        {
            await disable.ClickAsync();
            await Assertions.Expect(row.Locator($"button[value='enable:{TestPluginPackage.Id}']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        }

        await page.EvaluateAsync(Stay);
        string? asked = null;
        void OnDialog(object? sender, IDialog dialog)
        {
            asked = dialog.Message;
            _ = dialog.AcceptAsync();
        }

        page.Dialog += OnDialog;
        try
        {
            await row.Locator($"a[data-np-plugin-delete='{TestPluginPackage.Id}']").ClickAsync();
            await Assertions.Expect(page.Locator(".pg-plugins__deleted")).ToContainTextAsync($"{TestPluginPackage.Name} 被成功删除。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        }
        finally
        {
            page.Dialog -= OnDialog;
        }

        Assert.Equal($"您确定要删除 {TestPluginPackage.Name} 及其数据吗？", asked);
        await Assertions.Expect(page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']")).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>(Stayed));

        // 真删了：刷新后也没有
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
    }

    [Fact]
    public async Task 主题详情浮层就地切换与键盘()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.GotoAsync("/admin/themes");
        await Assertions.Expect(page.Locator("[data-np-theme='starter']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.EvaluateAsync(Stay);

        // 点卡片：浮层就地打开，地址 ?theme=
        await page.Locator("[data-np-theme='starter'] .pg-theme__name").ClickAsync();
        var starter = page.Locator("[data-np-theme-overlay='starter'] .pg-overlay__wrap");
        await Assertions.Expect(starter).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        Assert.EndsWith("?theme=starter", page.Url, StringComparison.Ordinal);

        // Alt + ←：上一个主题（WordPress 7.1 要按住 Alt）
        await page.Keyboard.PressAsync("Alt+ArrowLeft");
        await Assertions.Expect(page.Locator("[data-np-theme-overlay='aurora'] .pg-overlay__wrap")).ToBeVisibleAsync();
        await Assertions.Expect(starter).ToBeHiddenAsync();

        // Esc：淡出后关闭，地址回到列表
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.Locator("[data-np-theme-overlay='aurora'] .pg-overlay__wrap")).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        Assert.EndsWith("/admin/themes", page.Url, StringComparison.Ordinal);
        Assert.True(await page.EvaluateAsync<bool>(Stayed));

        // 即时搜索：只剩匹配的卡片，计数跟着变
        await page.Locator("#np-theme-search").FillAsync("starter");
        await Assertions.Expect(page.Locator("[data-np-theme-count]")).ToHaveTextAsync("1", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("[data-np-theme='aurora']")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task 模板编辑器警告与就地保存()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        const string path = "/admin/themes/aurora/templates?path=templates%2Findex.liquid";
        await page.GotoAsync(path);

        // 第一次来：「小心！」，点「我明白」后这台浏览器不再弹
        var warning = page.Locator("[data-np-file-warning]");
        await Assertions.Expect(warning.Locator("h1")).ToHaveTextAsync("小心！", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await warning.Locator("[data-np-file-warning-dismiss]").ClickAsync();
        await Assertions.Expect(warning).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("#np-tpl-content")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("[data-np-file-warning]")).ToHaveCountAsync(0);

        // 当前文件所在的目录展开，其余收起；树能用方向键走
        await Assertions.Expect(page.Locator("[data-np-tree] a[aria-current='true']")).ToBeVisibleAsync();

        // 改一下，Ctrl+S：就地保存，出「文件修改成功。」
        await page.EvaluateAsync(Stay);
        var area = page.Locator("#np-tpl-content");
        await area.ClickAsync();
        await page.Keyboard.PressAsync("Control+End");
        await page.Keyboard.TypeAsync("\n{% comment %}E2E{% endcomment %}");
        await page.Keyboard.PressAsync("Control+s");
        await Assertions.Expect(page.Locator("[data-np-file-notices]")).ToContainTextAsync("文件修改成功。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-templates__restore")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        Assert.True(await page.EvaluateAsync<bool>(Stayed));

        // 收尾：还原到主题文件
        await page.GotoAsync(path + "&restore=1");
        await page.Locator("#np-tpl-restore button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator(".pg-templates__restore")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
    }
}
