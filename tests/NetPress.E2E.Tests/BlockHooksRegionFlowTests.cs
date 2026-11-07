using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程：区块钩子与区域编辑（42 第 4 周）。装上声明了 <c>blockHooks</c> 的插件包 → 新建文章时钩子区块已实体化在画布末尾（服务端预览）→
/// 发布后前台正文之后出它一次 → 重开编辑页删掉它再保存，忽略表记着，前台不再出 →「外观 → 区域」用同一个编辑器外壳改页脚区块，
/// 保存后前台即变，列表里「已自定义」，恢复缺省后前台回到主题原始页脚 → 收尾卸载插件。
/// </summary>
/// <param name="host">夹具。</param>
public sealed partial class BlockHooksRegionFlowTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>Twenty Twenty-Five 声明、页脚部件里 <c>{% region %}</c> 渲染的区域。</summary>
    private const string FooterRegion = "footer";

    [Fact]
    public async Task 钩子区块在编辑器里自动出现可删_区域用编辑器改完前台即变()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // 别的用例可能把同一个 HelloHooks 包留在站上（停用没卸）：先清掉，再装带钩子区块的那一版
        await UninstallAsync(page);
        await InstallAsync(page);
        try
        {
            var doc = page.Locator(".npe-doc[contenteditable=true]");
            var hooked = doc.Locator($".npe-plugin[data-block='{TestPluginPackage.HookedBlockName}']");

            // —— 步骤：新建文章：钩子区块已实体化在画布里（服务端预览），不用手插 ——
            await page.GotoAsync("/admin/content/post/new?editor=block");
            await PrepareBlockEditorAsync(page);
            await Assertions.Expect(doc).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await Assertions.Expect(hooked).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
            await Assertions.Expect(hooked).ToHaveAttributeAsync("data-state", "preview", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
            await Assertions.Expect(hooked).ToContainTextAsync("点赞这篇", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

            await page.Locator(".npe-post-title").ClickAsync();
            await page.Keyboard.TypeAsync("钩子试稿");
            await page.Keyboard.PressAsync("Enter");
            await page.Keyboard.TypeAsync("正文一段。");
            await Assertions.Expect(doc.Locator("p", new LocatorLocatorOptions { HasText = "正文一段。" })).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

            // 发布：顶栏「发布」→ 发布前检查里再点「发布」→ 发布后面板；地址换成 /{id}
            await page.ClickAsync(".npe-header__publish");
            await page.ClickAsync(".npe-publish-panel__header-publish button");
            await Assertions.Expect(page.Locator(".npe-publish-panel.is-post")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await Assertions.Expect(page).ToHaveURLAsync(EditUrlPattern(), new PageAssertionsToHaveURLOptions { Timeout = Timeout });
            var id = long.Parse(EditUrlPattern().Match(page.Url).Groups[1].Value, CultureInfo.InvariantCulture);
            var permalink = await page.EvaluateAsync<string>("async (id) => { const response = await fetch('/api/v1/content/post/' + id); return (await response.json()).url; }", id);
            Assert.False(string.IsNullOrEmpty(permalink), "发布后 REST 没有给固定链接。");

            // —— 步骤：前台：正文之后出钩子区块，只出一次（编辑器实体化时记进了忽略表，渲染不会再插） ——
            await using (var guest = await VisitAsync())
            {
                await guest.Page.GotoAsync(permalink);
                await Assertions.Expect(guest.Page.Locator("." + TestPluginPackage.HookedBlockClass)).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
                var html = await guest.Page.ContentAsync();
                var body = html.IndexOf("正文一段。", StringComparison.Ordinal);
                var like = html.IndexOf("点赞这篇", StringComparison.Ordinal);
                Assert.True(body >= 0 && like > body, "钩子区块要在正文之后");
            }

            // —— 步骤：重开编辑页：存下来的是真区块（只有一个）；删掉再保存，前台不再出 ——
            await page.ReloadAsync();
            await Assertions.Expect(doc).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await Assertions.Expect(hooked).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
            await hooked.ClickAsync();
            await page.Keyboard.PressAsync("Delete");
            await Assertions.Expect(hooked).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
            await page.ClickAsync(".npe-header__publish");   // 已发布的内容：「保存」
            await Assertions.Expect(page.Locator(".npe-c-snackbar").Last).ToContainTextAsync("已更新", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await using (var guest = await VisitAsync())
            {
                await guest.Page.GotoAsync(permalink);
                await Assertions.Expect(guest.Page.Locator(".np-post-content")).ToContainTextAsync("正文一段。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
                await Assertions.Expect(guest.Page.Locator("." + TestPluginPackage.HookedBlockClass)).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
            }

            // —— 步骤：「外观 → 区域」→ 页脚：同一个外壳，顶栏只有「保存」；替换为一段保存，前台页脚即变 ——
            string defaultFooter;
            await using (var guest = await VisitAsync())
            {
                await guest.Page.GotoAsync("/");
                var footer = guest.Page.Locator(".np-region-" + FooterRegion);
                await Assertions.Expect(footer).ToContainTextAsync("Designed with NetPress");
                defaultFooter = await footer.InnerTextAsync();
            }
            await page.GotoAsync("/admin/themes/current/regions");
            var footerRow = page.Locator("tbody tr").Filter(new LocatorFilterOptions
            {
                Has = page.Locator($"a[href='/admin/themes/current/regions/{FooterRegion}']"),
            });
            await Assertions.Expect(footerRow).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await footerRow.Locator($"a[href='/admin/themes/current/regions/{FooterRegion}']").First.ClickAsync();
            await Assertions.Expect(doc).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await Assertions.Expect(page.Locator(".npe-header__publish")).ToHaveTextAsync("保存", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
            await Assertions.Expect(page.Locator(".npe-header__save-draft")).ToHaveCountAsync(0);
            await page.Keyboard.PressAsync("Control+Shift+Alt+KeyM");
            await page.Locator("#npe-code-editor-body").FillAsync("""{"v":1,"blocks":[{"id":"footer-e2e","type":"core/paragraph","attrs":{"text":"页脚试稿一行。"}}]}""");
            await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
            await Assertions.Expect(doc.Locator(":scope > p")).ToHaveTextAsync("页脚试稿一行。");
            await page.ClickAsync(".npe-header__publish");
            await Assertions.Expect(page.Locator(".npe-c-snackbar").Last).ToContainTextAsync("区域已更新", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await using (var guest = await VisitAsync())
            {
                await guest.Page.GotoAsync("/");
                await Assertions.Expect(guest.Page.Locator(".np-region-" + FooterRegion)).ToHaveTextAsync("页脚试稿一行。", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
            }

            // —— 步骤：列表里「已自定义，1 个区块」；恢复后回到主题原始页脚内容 ——
            await page.GotoAsync("/admin/themes/current/regions");
            await Assertions.Expect(footerRow).ToContainTextAsync("已自定义，1 个区块", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await footerRow.HoverAsync();   // 行操作悬停才出（同 WordPress 列表）
            await footerRow.Locator($"button[name=region][value='{FooterRegion}']").ClickAsync();
            await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("区域已恢复", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await Assertions.Expect(footerRow).Not.ToContainTextAsync("已自定义", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await using (var guest = await VisitAsync())
            {
                await guest.Page.GotoAsync("/");
                await Assertions.Expect(guest.Page.Locator(".np-region-" + FooterRegion)).Not.ToContainTextAsync("页脚试稿一行。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
                await Assertions.Expect(guest.Page.Locator(".np-region-" + FooterRegion)).ToHaveTextAsync(defaultFooter, new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
            }
        }
        finally
        {
            await UninstallAsync(page);
        }
    }

    /// <summary>上传带钩子区块的 HelloHooks 包、装完即启用。</summary>
    private static async Task InstallAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await Assertions.Expect(form).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{TestPluginPackage.Id}.{TestPluginPackage.Version}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = TestPluginPackage.Build(hookedBlock: true),
        });

        // 装完启用：开；查漏洞库：关（离线跑）
        await form.Locator("input[name=enable]").CheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();

        var done = page.Locator("#np-install-done");
        await Assertions.Expect(done).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已安装", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }

    /// <summary>停用再卸载（连数据一起删）；没装着就什么都不做。</summary>
    private static async Task UninstallAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins");
        var row = page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']").First;
        if (await row.CountAsync() == 0)
        {
            return;
        }

        var disable = row.Locator($"button[value='disable:{TestPluginPackage.Id}']");
        if (await disable.CountAsync() > 0)
        {
            await disable.ClickAsync();
            await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        }

        await page.GotoAsync($"/admin/plugins?uninstall={TestPluginPackage.Id}");
        var dialog = page.Locator("#np-plugin-uninstall");
        await Assertions.Expect(dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await dialog.Locator("input[name=deleteData]").CheckAsync();
        await dialog.Locator("input[name=confirm]").CheckAsync();
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator($"tbody tr[data-plugin='{TestPluginPackage.Id}']")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
    }

    [GeneratedRegex(@"/admin/content/post/(\d+)$")]
    private static partial Regex EditUrlPattern();
}
