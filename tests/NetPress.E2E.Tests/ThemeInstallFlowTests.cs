using System.IO.Compression;
using System.Text;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程：主题包（第 5 周，照 WordPress theme-install.php → update.php → themes.php）。
/// 在测试里拼一个小主题 zip（theme.json + layouts/base.liquid + templates/index.liquid + assets/screenshot.png，放在唯一一层顶级目录下）→
/// 安装主题页上传 → 结果页「主题安装成功。」→ 点结果页的「启用」（长操作）→ 前台首页换成它的模板 → 切回 Twenty Twenty-Five →
/// 主题页打开它的详情浮层点「删除」（confirm 后 Ajax 删，卡片淡出、「主题已删除。」）→ 刷新后卡片没了、前台还是 Twenty Twenty-Five。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class ThemeInstallFlowTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>Twenty Twenty-Five 在前台页面里的标记：它的约定样式表 <c>assets/main.css</c> 排进了 <c>{% head %}</c>。</summary>
    private const string DefaultThemeMarker = "link#twentytwentyfive-css";

    [Fact]
    public async Task 上传主题包装上启用再切回并删除()
    {
        Ready();
        var id = "e2e-" + Guid.NewGuid().ToString("N")[..8];
        var name = "E2E 主题 " + id[4..];
        await using var session = await SignInAsync();
        var page = session.Page;

        // 安装页：没配主题源时上传区直接展开；配了就点标题旁的「上传主题」开关
        await page.GotoAsync("/admin/themes/add");
        var upload = page.Locator("#np-theme-upload");
        if (!await upload.IsVisibleAsync())
        {
            await page.ClickAsync("[data-np-upload-toggle='np-theme-upload']");
            await Assertions.Expect(page.Locator("[data-np-upload-toggle='np-theme-upload']")).ToHaveAttributeAsync("aria-expanded", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        }

        await Assertions.Expect(upload).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        // 没选文件时「立即安装」灰掉（common.js 的 wp-upload-form）
        await Assertions.Expect(page.Locator("#install-theme-submit")).ToBeDisabledAsync(new LocatorAssertionsToBeDisabledOptions { Timeout = Timeout });
        await page.SetInputFilesAsync("#themezip", new FilePayload { Name = id + ".zip", MimeType = "application/zip", Buffer = Package(id, name) });
        await page.ClickAsync("#install-theme-submit");

        // update.php 那样的结果：标题、一步一行、结论、「实时预览 | 启用 | 转到「主题」页面」
        await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("正在安装您上传的主题：" + id + ".zip", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        var steps = page.Locator(".pg-theme-install__steps");
        await Assertions.Expect(steps).ToContainTextAsync("正在解压缩安装包…", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(steps).ToContainTextAsync("主题安装成功。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-theme-install__links")).ToContainTextAsync("转到「主题」页面", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 启用（长操作，重建站点运行时）：回到主题页，它是当前主题
        await page.ClickAsync("button[form=np-theme-result-activate]");
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator($".pg-theme.is-active #pg-theme-{id}")).ToContainTextAsync("已启用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 前台首页换成了它的模板：记号在，Twenty Twenty-Five 的样式表没了
        var front = await page.Context.NewPageAsync();
        await front.GotoAsync("/");
        await Assertions.Expect(front.Locator(".e2e-theme-marker")).ToHaveTextAsync(id, new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator(DefaultThemeMarker)).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        // 切回 Twenty Twenty-Five（当前主题不给删）
        await page.GotoAsync("/admin/themes");
        await page.ClickAsync("button[name=action][value='activate:twentytwentyfive']");
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-theme.is-active #pg-theme-twentytwentyfive")).ToContainTextAsync("已启用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 详情浮层里的「删除」：confirm 后 Ajax 删，浮层关上、卡片淡出、标题下「主题已删除。」
        await page.GotoAsync("/admin/themes?theme=" + id);
        // 浮层外壳本身没有高度（背景与对话框都是 fixed），看得见与否要看里面的 .pg-overlay__wrap
        var overlay = page.Locator($"[data-np-theme-overlay='{id}']");
        await Assertions.Expect(overlay.Locator(".pg-overlay__wrap")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        string? confirmText = null;
        page.Dialog += (_, dialog) =>
        {
            confirmText = dialog.Message;
            _ = dialog.AcceptAsync();
        };
        await overlay.Locator($"[data-np-theme-delete='{id}']").ClickAsync();
        await Assertions.Expect(page.Locator($"[data-np-themes] [data-np-theme='{id}']")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("主题已删除。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        Assert.Equal("您确认删除此主题吗？\n\n点击「取消」放弃，点击「确定」删除。", confirmText);

        // 刷新后也没了；前台还是 Twenty Twenty-Five
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator($"[data-np-theme='{id}']")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        await front.GotoAsync("/");
        await Assertions.Expect(front.Locator(DefaultThemeMarker)).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
    }

    /// <summary>拼一个 WordPress 式的主题 zip：所有文件放在唯一一层顶级目录 <c>{id}/</c> 下。</summary>
    private static byte[] Package(string id, string name)
    {
        var entries = new (string Path, byte[] Content)[]
        {
            ("theme.json", Encoding.UTF8.GetBytes($$"""{ "id": "{{id}}", "name": "{{name}}", "version": "1.0.0", "author": "E2E", "description": "端到端测试上传的主题。", "menus": { "primary": "主导航" } }""")),
            ("layouts/base.liquid", Encoding.UTF8.GetBytes("""
                <!doctype html>
                <html lang="{{ site.locale }}">
                <head>
                  <meta charset="utf-8">
                  {% head %}
                </head>
                <body class="{{ request.body_class }}">
                  <header><a href="/">{{ site.name }}</a></header>
                  <main>{% renderbody %}</main>
                  {% footer %}
                </body>
                </html>
                """)),
            ("templates/index.liquid", Encoding.UTF8.GetBytes("{% layout 'base' %}<p class=\"e2e-theme-marker\">" + id + "</p>")),
            ("assets/screenshot.png", TestImage.Png(12, 8, (0x22, 0x71, 0xB1))),
        };

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                using var stream = zip.CreateEntry(id + "/" + path, CompressionLevel.Fastest).Open();
                stream.Write(content);
            }
        }

        return buffer.ToArray();
    }
}
