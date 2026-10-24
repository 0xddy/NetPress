using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>流程 ④：媒体库上传一张测试 PNG → toast → 网格里出现这一项 → 点开详情抽屉，尺寸是上传时的宽高。</summary>
/// <param name="host">夹具。</param>
public sealed class MediaFlowTests(HostFixture host) : E2EFlow(host)
{
    private const int Width = 160;
    private const int Height = 120;

    [Fact]
    public async Task 上传图片后网格与详情都对()
    {
        Ready();
        var title = "E2E 图片 " + Guid.NewGuid().ToString("N")[..6];

        await using var session = await SignInAsync();
        var page = session.Page;

        // 上传对话框是服务端渲染的（?upload=1），没有 JS 也在
        await page.GotoAsync("/admin/media?upload=1");
        var dialog = page.Locator("#np-media-upload");
        await Assertions.Expect(dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        await page.SetInputFilesAsync("#np-media-file", new FilePayload
        {
            Name = "e2e.png",
            MimeType = "image/png",
            Buffer = TestImage.Png(Width, Height, (0x2F, 0x5F, 0xD0)),
        });
        await dialog.Locator("input[name=title]").FillAsync(title);
        await dialog.Locator("input[name=alt]").FillAsync("一张端到端测试用的纯色图");
        await dialog.Locator("button[type=submit]").ClickAsync();

        await Assertions.Expect(page.Locator(".np-toast")).ToContainTextAsync("已上传", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 网格里出现了
        var tile = page.Locator("a.np-media-tile", new PageLocatorOptions { HasTextString = title }).First;
        await Assertions.Expect(tile).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(tile.Locator(".np-media-tile__name")).ToHaveTextAsync(title, new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });

        // 点开详情抽屉：标题、类型、尺寸
        await tile.ClickAsync();
        var drawer = page.Locator(".np-drawer.pg-media__drawer");
        await Assertions.Expect(drawer).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync("image/png", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync("尺寸", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync($"{Width} × {Height}", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 文件地址真的能取到这张图
        var url = await drawer.Locator("#np-media-url").InputValueAsync();
        Assert.False(string.IsNullOrEmpty(url), "抽屉里没有文件地址。");
        var response = await page.Context.APIRequest.GetAsync(url);
        Assert.Equal(200, response.Status);
        Assert.Contains("image/png", response.Headers.TryGetValue("content-type", out var mime) ? mime : "", StringComparison.Ordinal);
    }
}
