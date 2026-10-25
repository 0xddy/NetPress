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
        var title = drawer.Locator("#np-media-title");
        await title.FillAsync(name + " 改");
        await title.PressAsync("Tab");
        await Assertions.Expect(drawer.Locator(".pg-media__saved")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        // 网格里那一格的名字跟着变
        await Assertions.Expect(page.Locator("a.np-media-tile[aria-label='" + name + " 改']")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        // Esc 关掉窗口：地址回到网格，焦点回到那一格
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(drawer).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        Assert.DoesNotContain("media=", page.Url, StringComparison.Ordinal);
        Assert.Equal(name + " 改", await page.EvaluateAsync<string>("() => document.activeElement.getAttribute('aria-label')"));
    }
}
