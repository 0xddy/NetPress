using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ④：「上传媒体」页（media-new.php）选一张测试 PNG → 下面出现结果行 → 网格里点它就地打开附件详情窗口，分辨率是上传时的宽高；
/// 改标题就地保存（「已保存。」）、网格里那一格跟着变，Esc 关掉窗口、焦点回到那一格。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class MediaFlowTests(HostFixture host) : E2EFlow(host)
{
    private const int Width = 160;
    private const int Height = 120;

    [Fact]
    public async Task 上传图片后网格与详情都对()
    {
        Ready();
        var name = "e2e-" + Guid.NewGuid().ToString("N")[..6];

        await using var session = await SignInAsync();
        var page = session.Page;

        // 上传区是服务端渲染的（?upload=1）；有 JS 时选了文件就逐个上传，结果列在下面
        await page.GotoAsync("/admin/media?upload=1");
        await Assertions.Expect(page.Locator(".np-dropzone")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.SetInputFilesAsync("#np-media-file", new FilePayload
        {
            Name = name + ".png",
            MimeType = "image/png",
            Buffer = TestImage.Png(Width, Height, (0x2F, 0x5F, 0xD0)),
        });
        var row = page.Locator(".np-upload-item[data-state=done]").First;
        await Assertions.Expect(row).ToContainTextAsync(name + ".png", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 网格里出现了（底部名字条）
        await page.GotoAsync("/admin/media");
        var tile = page.Locator("a.np-media-tile", new PageLocatorOptions { HasTextString = name }).First;
        await Assertions.Expect(tile).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 点开附件详情：类型、分辨率
        await tile.ClickAsync();
        var drawer = page.Locator("[data-np-media-modal]");
        await Assertions.Expect(drawer).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync("image/png", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync($"分辨率：{Width}×{Height} 像素", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 文件地址真的能取到这张图
        var url = await drawer.Locator("#np-media-url").InputValueAsync();
        Assert.False(string.IsNullOrEmpty(url), "附件详情里没有文件地址。");
        var response = await page.Context.APIRequest.GetAsync(url);
        Assert.Equal(200, response.Status);
        Assert.Contains("image/png", response.Headers.TryGetValue("content-type", out var mime) ? mime : "", StringComparison.Ordinal);

        // 就地打开（WordPress 媒体网格：地址跟着变成 ?media=），字段改了就存：转圈后「已保存。」
        Assert.Contains("media=", page.Url, StringComparison.Ordinal);
        var mediaId = await page.EvaluateAsync<long>("() => Number(new URL(location.href).searchParams.get('media'))");
        var title = drawer.Locator("#np-media-title");
        await title.FillAsync(name + " 改");
        await title.PressAsync("Tab");
        await Assertions.Expect(drawer.Locator(".pg-media__saved")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        // 网格里那一格的名字跟着变
        await Assertions.Expect(page.Locator("a.np-media-tile[aria-label='" + name + " 改']")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        var usageTitle = name + " 引用位置";
        var postId = await page.EvaluateAsync<long>(
            """
            async ({title, mediaId}) => {
              const csrf = document.querySelector('meta[name="np-csrf"]');
              const result = await fetch('/api/v1/content/post', {method:'POST',
                headers:{'Content-Type':'application/json',[csrf.dataset.header || 'X-CSRF-Token']:csrf.content},
                body:JSON.stringify({title, status:'draft', featuredMediaId:mediaId, body:{v:1,blocks:[
                  {type:'core/group',children:[{type:'core/image',attrs:{media:mediaId}}]}]}})});
              if(!result.ok)throw Error(await result.text());return (await result.json()).id;
            }
            """, new { title = usageTitle, mediaId });
        await drawer.GetByRole(AriaRole.Link, new() { Name = "查看引用位置" }).ClickAsync();
        var usage = drawer.Locator("li").Filter(new() { HasText = usageTitle });
        await Assertions.Expect(usage.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", $"/admin/content/post/{postId}");
        await Assertions.Expect(usage).ToContainTextAsync("特色图片");
        await Assertions.Expect(usage).ToContainTextAsync("区块位置：1.1");
        await CaptureEditorAsync(page, "media-usages", "attachment");

        var warning = new TaskCompletionSource<IDialog>(TaskCreationOptions.RunContinuationsAsynchronously);
        void CaptureDialog(object? sender, IDialog dialog) => warning.TrySetResult(dialog);
        page.Dialog += CaptureDialog;
        try
        {
            var click = drawer.Locator("[data-np-media-delete]").ClickAsync();
            var dialog = await warning.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await dialog.DismissAsync();
            await click;
            Assert.Contains("引用", dialog.Message, StringComparison.Ordinal);
            await Assertions.Expect(drawer).ToBeVisibleAsync();
        }
        finally
        {
            page.Dialog -= CaptureDialog;
        }

        // Esc 关掉窗口：地址回到网格，焦点回到那一格
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(drawer).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        Assert.DoesNotContain("media=", page.Url, StringComparison.Ordinal);
        Assert.Equal(name + " 改", await page.EvaluateAsync<string>("() => document.activeElement.getAttribute('aria-label')"));
        await CheckUserAvatarAsync(page, name, mediaId);
    }

    private static async Task CheckUserAvatarAsync(IPage page, string name, long mediaId)
    {
        var id = await page.EvaluateAsync<long>(
            """
            async ({name, mediaId}) => {
              const csrf = document.querySelector('meta[name="np-csrf"]');
              const result = await fetch('/api/v1/users', {method:'POST',
                headers:{'Content-Type':'application/json',[csrf.dataset.header || 'X-CSRF-Token']:csrf.content},
                body:JSON.stringify({userName:name,displayName:'媒体头像用户',email:name+'@example.test',
                  avatarMediaId:mediaId,password:crypto.randomUUID()+'aA!9'})});
              if(!result.ok)throw Error(await result.text());return (await result.json()).id;
            }
            """, new { name, mediaId });
        await page.GotoAsync("/admin/users?q=" + name);
        var row = page.Locator("tbody tr").Filter(new() { HasText = name });
        var avatar = row.Locator("img");
        await Assertions.Expect(avatar).ToHaveAttributeAsync("alt", "");
        await Assertions.Expect(avatar).ToHaveAttributeAsync("width", "32");
        await Assertions.Expect(avatar).ToHaveAttributeAsync("height", "32");
        Assert.True((await page.APIRequest.GetAsync((await avatar.GetAttributeAsync("src"))!)).Ok);
        await CaptureEditorAsync(page, "admin-accounts", "avatar");
        await row.HoverAsync();
        await row.GetByRole(AriaRole.Link, new() { Name = "删除", Exact = true }).ClickAsync();
        var select = page.Locator("#np-user-reassign");
        await Assertions.Expect(select).ToHaveValueAsync("");
        await Assertions.Expect(select.Locator($"option[value='{id}']")).ToHaveCountAsync(0);
        await CaptureEditorAsync(page, "admin-accounts", "reassign");
        var admin = await page.EvaluateAsync<string>("async () => String((await (await fetch('/api/v1/me')).json()).id)");
        await select.SelectOptionAsync(admin);
        await page.GetByRole(AriaRole.Button, new() { Name = "确认删除" }).ClickAsync();
        await Assertions.Expect(page.Locator("tbody tr").Filter(new() { HasText = name })).ToHaveCountAsync(0);
        Assert.Equal(404, (await page.APIRequest.GetAsync($"/api/v1/users/{id}")).Status);
    }
}
