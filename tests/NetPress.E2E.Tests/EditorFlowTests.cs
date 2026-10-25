using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 编辑器接进 P05（38 第 4 周）：在真正的内容编辑页里打字（含中文输入法合成）、保存草稿、重新打开还在；
/// 标题末尾回车变段落、Esc 选中整块；Markdown 粘贴成区块。
/// </summary>
public sealed class EditorFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 编辑器里打的字保存后重新打开还在()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.GotoAsync("/admin/content/post/new?editor=block");
        await page.FillAsync("#np-edit-title", "编辑器往返");

        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        // 空文档：唯一的空段落带占位
        await Assertions.Expect(page.Locator(".npe-doc > .npe-empty")).ToHaveAttributeAsync("data-placeholder", "输入文字，或按 / 插入区块");

        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync("## 第一节");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("正文第一段。");

        // 输入法：合成「nihao」后落字「你好」
        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "nihao", ["selectionStart"] = 5, ["selectionEnd"] = 5 });
        await cdp.SendAsync("Input.insertText", new Dictionary<string, object> { ["text"] = "你好" });

        // 工具条的计数跟着变
        await Assertions.Expect(page.Locator(".npe-bar__stats")).ToContainTextAsync("2 个区块", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        await page.ClickAsync("button[name=action][value=save]");
        await Assertions.Expect(page.Locator(".np-toast")).ToContainTextAsync("已保存", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        Assert.Matches(@"/admin/content/post/\d+$", page.Url);

        // 重新打开：标题与段落都在，输入法的字在
        await page.ReloadAsync();
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("第一节");
        await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveTextAsync("正文第一段。你好");
        // 隐藏字段里是服务端序列化的区块树（非 ASCII 转成 \uXXXX），按 JSON 读
        using var body = System.Text.Json.JsonDocument.Parse(await page.Locator("#np-edit-body").InputValueAsync());
        var blocks = body.RootElement.GetProperty("blocks");
        Assert.Equal("core/heading", blocks[0].GetProperty("type").GetString());
        Assert.Equal("core/paragraph", blocks[1].GetProperty("type").GetString());
        Assert.Contains("正文第一段。你好", blocks[1].GetProperty("attrs").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 粘贴Markdown变成区块()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        await page.GotoAsync("/admin/content/post/new?editor=block");
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(canvas).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await canvas.ClickAsync();

        // 往画布派一个带 text/plain 的粘贴事件（无头浏览器没有系统剪贴板）
        await page.EvaluateAsync("""
            () => {
              const target = document.querySelector('.npe-doc');
              const data = new DataTransfer();
              data.setData('text/plain', '## 标题\n\n- 一\n- 二\n\n> 引用');
              target.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
            }
            """);

        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("标题", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-doc > ul > li")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".npe-doc > blockquote")).ToContainTextAsync("引用");
        var body = await page.Locator("#np-edit-body").InputValueAsync();
        Assert.Matches(new Regex("\"type\":\"core/list\""), body);
    }
}
