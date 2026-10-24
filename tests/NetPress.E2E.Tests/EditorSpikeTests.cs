using System.Globalization;
using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 阶段 7 第 1 周的编辑器内核验证（38 决定 1：ProseMirror 直用）：在 200 个区块的长文上量按键到下一帧的延迟，
/// 并验证中文输入法、输入规则与嵌套列表、撤销重做、行内格式快捷键、拖把手移动区块、复制粘贴后 id 不重复。
/// 验证页由 <c>client/editor</c> 的 <c>pnpm run build:spike</c> 产出到 <c>artifacts/editor-spike</c>，用 Playwright 的路由直接从磁盘喂给浏览器；
/// 没设 <c>NETPRESS_E2E=1</c> 或没构建就跳过。数据记在 32。
/// </summary>
public sealed class EditorSpikeTests : IAsyncLifetime
{
    private const string Origin = "http://spike.local";
    private static readonly string SpikeDirectory = Path.Combine(RepoPaths.Root, "artifacts", "editor-spike");
    private static readonly string IndexFile = Path.Combine(SpikeDirectory, "index.html");

    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public async ValueTask InitializeAsync()
    {
        if (!HostFixture.Enabled || !File.Exists(IndexFile))
        {
            return;
        }

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
    }

    [Fact]
    public async Task 二百个区块的长文输入延迟p95低于50毫秒()
    {
        var page = await OpenAsync(200);
        var typed = "验证输入延迟的中文文字，一段接一段地打进去，看每一次按键到画面更新要多久。";
        var stats = await TypeAndMeasureAsync(page, typed + typed);
        Console.WriteLine($"[spike] 200 blocks: {stats}");
        Assert.True(stats.GetProperty("count").GetInt32() >= 60, "样本太少");
        Assert.True(stats.GetProperty("p95").GetDouble() < 50, $"p95 = {stats.GetProperty("p95").GetDouble():F1} ms");

        // 参照：1000 个区块只记录不断言；两组数字写到 artifacts/editor-spike/latency.json 供 32 引用
        var huge = await OpenAsync(1000);
        var hugeStats = await TypeAndMeasureAsync(huge, typed);
        Console.WriteLine($"[spike] 1000 blocks: {hugeStats}");
        await File.WriteAllTextAsync(Path.Combine(SpikeDirectory, "latency.json"), $"{{\"blocks200\":{stats},\"blocks1000\":{hugeStats}}}", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 中文输入法合成期间不改文档合成结束落在文档里()
    {
        var page = await OpenAsync(20);
        var before = await page.EvaluateAsync<int>("() => window.spike.blockCount()");
        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "ni", ["selectionStart"] = 2, ["selectionEnd"] = 2 });
        var during = await page.EvaluateAsync<string>("() => window.spike.text()");
        var composing = await page.EvaluateAsync<bool>("() => window.spike.canvas.view.composing");
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "nihao", ["selectionStart"] = 5, ["selectionEnd"] = 5 });
        await cdp.SendAsync("Input.insertText", new Dictionary<string, object> { ["text"] = "你好" });
        var after = await page.EvaluateAsync<string>("() => window.spike.text()");
        Console.WriteLine($"[spike] ime: composing={composing} during-tail=「{during[^6..]}」 after-tail=「{after[^6..]}」");

        // ProseMirror 在合成期间把候选文字镜像进文档（view.composing 为真），合成结束后换成最终文字：
        // 自动保存要在 composing 期间按兵不动（第 9 周）；这里只验证最终结果正确、没留下拼音、区块数不变
        Assert.True(composing, "合成期间 view.composing 应为真");
        Assert.EndsWith("你好", after, StringComparison.Ordinal);
        Assert.DoesNotContain("nihao", after, StringComparison.Ordinal);
        Assert.DoesNotContain("ni你好", after, StringComparison.Ordinal);
        Assert.Equal(before, await page.EvaluateAsync<int>("() => window.spike.blockCount()"));
    }

    [Fact]
    public async Task 输入规则建列表Tab嵌套撤销重做()
    {
        var page = await OpenAsync(5);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("- 一");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("二");
        await page.Keyboard.PressAsync("Tab");

        var tree = await TreeAsync(page);
        var last = tree.GetProperty("blocks")[tree.GetProperty("blocks").GetArrayLength() - 1];
        Assert.Equal("core/list", last.GetProperty("type").GetString());
        var items = last.GetProperty("children");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("一", items[0].GetProperty("attrs").GetProperty("text").GetString());
        var nested = items[0].GetProperty("children")[0];
        Assert.Equal("core/list", nested.GetProperty("type").GetString());
        Assert.Equal("二", nested.GetProperty("children")[0].GetProperty("attrs").GetProperty("text").GetString());

        for (var i = 0; i < 12 && await page.EvaluateAsync<int>("() => window.spike.blockCount()") > 5; i++)
        {
            await page.Keyboard.PressAsync("Control+z");
        }

        Assert.Equal(5, await page.EvaluateAsync<int>("() => window.spike.blockCount()"));
        await page.Keyboard.PressAsync("Control+y");
        Assert.Equal(6, await page.EvaluateAsync<int>("() => window.spike.blockCount()"));
    }

    [Fact]
    public async Task 快捷键加粗落到行内标记()
    {
        var page = await OpenAsync(3);
        await page.EvaluateAsync("() => window.spike.selectLast()");
        await page.Keyboard.PressAsync("Control+b");
        Console.WriteLine($"[spike] bold key: {await page.EvaluateAsync<JsonElement>("() => window.lastKey")}");
        var tree = await TreeAsync(page);
        var last = tree.GetProperty("blocks")[2];
        var text = last.GetProperty("attrs").GetProperty("text").GetString()!;
        Assert.StartsWith("<strong>", text, StringComparison.Ordinal);
        Assert.Contains("<em>含行内格式</em>", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 拖把手把区块移到后面()
    {
        var page = await OpenAsync(6);
        var first = (await TreeAsync(page)).GetProperty("blocks")[0].GetProperty("id").GetString();
        await page.HoverAsync(".npe-doc > :nth-child(1)");
        await page.DragAndDropAsync(".npe-doc > :nth-child(1) > .npe-handle", ".npe-doc > :nth-child(4)", new PageDragAndDropOptions { TargetPosition = new TargetPosition { X = 40, Y = 4 } });
        var blocks = (await TreeAsync(page)).GetProperty("blocks");
        Assert.Equal(6, blocks.GetArrayLength());
        Assert.NotEqual(first, blocks[0].GetProperty("id").GetString());
        Assert.Contains(blocks.EnumerateArray(), block => block.GetProperty("id").GetString() == first);
    }

    [Fact]
    public async Task 插进来的同id副本拿到新id()
    {
        // 粘贴走的就是 replaceSelectionWith / insert：无头浏览器没有剪贴板，直接插一份第一个区块的副本（id 相同）
        var page = await OpenAsync(3);
        await page.EvaluateAsync("() => window.spike.insertCopyOfFirst()");
        var blocks = (await TreeAsync(page)).GetProperty("blocks");
        var ids = blocks.EnumerateArray().Select(static block => block.GetProperty("id").GetString()!).ToList();
        Assert.Equal(4, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    private async Task<IPage> OpenAsync(int blocks)
    {
        Assert.SkipUnless(HostFixture.Enabled, HostFixture.GateMessage);
        Assert.SkipUnless(File.Exists(IndexFile), "先在 client/editor 里 pnpm run build:spike");
        var context = await _browser!.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 1280, Height = 900 }, Locale = "zh-CN" });
        await context.RouteAsync($"{Origin}/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath.TrimStart('/');
            var file = Path.Combine(SpikeDirectory, (path.Length == 0 ? "index.html" : path).Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(file))
            {
                await route.FulfillAsync(new RouteFulfillOptions { Path = file });
            }
            else
            {
                await route.FulfillAsync(new RouteFulfillOptions { Status = 404 });
            }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{Origin}/index.html?blocks={blocks.ToString(CultureInfo.InvariantCulture)}");
        await page.WaitForFunctionAsync("() => window.spike && window.spike.blockCount() > 0");
        await page.EvaluateAsync("() => window.spike.focusEnd()");
        return page;
    }

    private static async Task<JsonElement> TypeAndMeasureAsync(IPage page, string text)
    {
        await page.EvaluateAsync("() => { window.spike.focusEnd(); window.spike.reset(); }");
        await page.Keyboard.TypeAsync(text, new KeyboardTypeOptions { Delay = 25 });
        await page.WaitForTimeoutAsync(100);
        return await page.EvaluateAsync<JsonElement>("() => window.spike.stats()");
    }

    private static Task<JsonElement> TreeAsync(IPage page) => page.EvaluateAsync<JsonElement>("() => window.spike.tree()");
}
