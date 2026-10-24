using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑥：添加插件页上传一个测试 nupkg（勾「装完启用」）→ 结果对话框显示已安装、已生效 →
/// 插件列表里出现这个插件、状态是「已启用」。做完把它停用，不影响别的用例（它会给标题加后缀）。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class PluginFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 上传插件包装上并启用()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;

        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await Assertions.Expect(form).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{TestPluginPackage.Id}.{TestPluginPackage.Version}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = TestPluginPackage.Build(),
        });

        // 装完启用：开；查漏洞库：关（离线跑，不依赖漏洞库）
        await form.Locator("input[name=enable]").CheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();

        // 结果对话框：已安装 + 启用那一行写着「已生效，描述版本 n」
        var done = page.Locator("#np-install-done");
        await Assertions.Expect(done).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已安装", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync(TestPluginPackage.Id, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 插件列表：这一行在，状态「已启用」
        await page.GotoAsync("/admin/plugins");
        var row = page.Locator("tbody tr", new PageLocatorOptions { HasTextString = TestPluginPackage.Id }).First;
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(row).ToContainTextAsync(TestPluginPackage.Name, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(row).ToContainTextAsync("已启用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 收尾：停用（它给所有标题加后缀，留着会影响别的用例）
        await row.Locator($"button[value='disable:{TestPluginPackage.Id}']").ClickAsync();
        await Assertions.Expect(page.Locator(".np-toast")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        var after = page.Locator("tbody tr", new PageLocatorOptions { HasTextString = TestPluginPackage.Id }).First;
        await Assertions.Expect(after).ToContainTextAsync("已停用", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }
}
