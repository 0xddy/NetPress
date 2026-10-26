using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑥：测试包里带着 JS 应用页的模块 → 添加插件页上传这个 nupkg（勾「装完启用」）→ 结果对话框显示已安装、已生效 →
/// 插件列表里出现这个插件、是已启用的行→ 打开它登记的 JS 应用页，模块真挂上了（这一步同时验 import map
/// 解析了 <c>react</c>、脚本随机数放行了模块、插件包里的 <c>wwwroot</c> 真出成了 <c>/_plugins/…</c>）。
/// 做完把它停用，不影响别的用例（它会给标题加后缀）。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class PluginFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 插件包里带着JS应用页的模块_上传装上并启用后模块挂上()
    {
        Ready();

        // —— 步骤：测试包里带着 JS 应用页的模块 ——
        Assert.Contains(TestPluginPackage.ModuleEntry, TestPluginPackage.Entries(), StringComparer.Ordinal);

        await using var session = await SignInAsync();
        var page = session.Page;

        // —— 步骤：添加插件页上传 nupkg：装完启用：开；查漏洞库：关（离线跑，不依赖漏洞库） ——
        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await Assertions.Expect(form).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{TestPluginPackage.Id}.{TestPluginPackage.Version}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = TestPluginPackage.Build(),
        });

        await form.Locator("input[name=enable]").CheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();

        // 结果对话框：已安装 + 启用那一行写着「已生效，描述版本 n」
        var done = page.Locator("#np-install-done");
        await Assertions.Expect(done).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已安装", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync(TestPluginPackage.Id, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // —— 步骤：插件列表：这一行在，状态「已启用」 ——
        await page.GotoAsync("/admin/plugins");
        var row = page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']").First;
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(row).ToContainTextAsync(TestPluginPackage.Name, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(row).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bis-active\b"), new LocatorAssertionsToHaveClassOptions { Timeout = Timeout });

        // —— 步骤：插件登记的 JS 应用页：模块是插件包里的 wwwroot/admin/hello.js，里面 import "react"（由后台的 import map 解析），
        // 整个过程不许有控制台报错——有 CSP 时随机数没放行、import map 没出或模块 404，都会在这里显出来 ——
        var errors = new List<string>();
        void OnConsole(object? sender, IConsoleMessage message)
        {
            if (string.Equals(message.Type, "error", StringComparison.Ordinal))
            {
                errors.Add(message.Text);
            }
        }

        page.Console += OnConsole;
        try
        {
            await page.GotoAsync("/admin/hello");
            var mounted = page.Locator("[data-testid=hello-mounted]");
            try
            {
                await Assertions.Expect(mounted).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            }
            catch (PlaywrightException) when (errors.Count > 0)
            {
                // 没挂上时控制台里才有原因（模块 404、import map 没解析、随机数没放行），带出来才看得懂
                Assert.Fail("JS 应用页没挂上：" + string.Join(" || ", errors));
            }

            await Assertions.Expect(mounted.Locator("h2")).ToContainTextAsync(HostFixture.AdminUser, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await Assertions.Expect(mounted).ToContainTextAsync("问候", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        }
        finally
        {
            page.Console -= OnConsole;
        }

        Assert.Empty(errors);

        // —— 步骤：收尾：停用（它给所有标题加后缀，留着会影响别的用例） ——
        await page.GotoAsync("/admin/plugins");
        row = page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']").First;
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await row.Locator($"button[value='disable:{TestPluginPackage.Id}']").ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        var after = page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']").First;
        await Assertions.Expect(after.Locator($"button[value='enable:{TestPluginPackage.Id}']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
    }
}
