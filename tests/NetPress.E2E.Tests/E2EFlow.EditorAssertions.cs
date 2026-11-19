using System.Text.Json.Nodes;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>编辑器场景共用的顶层区块操作、正文断言和验收产物。</summary>
public abstract partial class E2EFlow
{
    private static readonly string EditorEvidenceRun = Guid.NewGuid().ToString("N");
    private static long _editorEvidenceSequence;

    /// <summary>只按顶层行定位，列表项不影响根区块索引。</summary>
    /// <param name="page">编辑页。</param>
    /// <param name="index">顶层区块索引。</param>
    /// <returns>文档列表中的顶层区块行。</returns>
    protected static ILocator TopLevelBlockRow(IPage page, int index) =>
        page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);

    /// <summary>经文档列表选择顶层区块，支持锁定区块及整个列表容器。</summary>
    /// <param name="page">编辑页。</param>
    /// <param name="index">顶层区块索引。</param>
    /// <returns>选择任务。</returns>
    protected static Task SelectTopLevelBlockAsync(IPage page, int index) =>
        TopLevelBlockRow(page, index).Locator(".npe-lv__button").ClickAsync();

    /// <summary>顶栏一步撤销，避免在输入框内触发浏览器原生撤销。</summary>
    /// <param name="page">编辑页。</param>
    /// <returns>撤销任务。</returns>
    protected static Task UndoEditorAsync(IPage page) => page.Locator(".npe-app__header")
        .GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    /// <summary>打开文档列表及区块设置，兼容外壳保存的面板偏好。</summary>
    /// <param name="page">编辑页。</param>
    protected static async Task OpenBlockPanelsAsync(IPage page)
    {
        foreach (var selector in new[] { ".npe-header__overview-toggle", ".npe-header__sidebar-toggle" })
        {
            var toggle = page.Locator(selector);
            if (await toggle.GetAttributeAsync("aria-expanded") != "true")
                await toggle.ClickAsync();
        }
        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
    }

    /// <summary>取预期树的顶层区块属性，只修改断言用的内存副本。</summary>
    /// <param name="tree">预期区块树。</param>
    /// <param name="index">顶层区块索引。</param>
    /// <returns>顶层区块属性。</returns>
    protected static JsonObject BlockAttrs(JsonNode tree, int index) => tree["blocks"]![index]!["attrs"]!.AsObject();

    /// <summary>等待当前保存请求结束再读取 REST 正文，逐项比较整棵区块树。</summary>
    /// <param name="page">编辑页。</param>
    /// <param name="id">文章编号。</param>
    /// <param name="expected">预期区块树。</param>
    protected static async Task SaveBodyAndAssertAsync(IPage page, long id, JsonNode expected)
    {
        var response = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("ControlOrMeta+KeyS"),
            response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
        Assert.True(response.Ok, await response.TextAsync());
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        var actual = JsonNode.Parse(await FetchBodyAsync(page, id));
        Assert.True(JsonNode.DeepEquals(expected, actual), $"预期 {expected.ToJsonString()}{Environment.NewLine}实际 {actual}");
    }

    /// <summary>全页执行 axe，记录全部问题并要求 serious/critical 为零。</summary>
    /// <param name="page">待扫描页面。</param>
    /// <param name="stage">验收阶段。</param>
    protected static async Task AssertNoSevereAccessibilityAsync(IPage page, string stage)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        var report = string.Join(Environment.NewLine, result.Violations.Select(violation => $"[{violation.Impact}] {violation.Id}: " + string.Join("; ", violation.Nodes.Select(static node => node.Html))));
        Console.WriteLine($"{stage} axe serious/critical {severe.Length}{Environment.NewLine}{report}");
        Assert.Empty(severe);
    }

    /// <summary>把真实浏览器截图保存到当前进程唯一的运行目录，以递增序号防止证据覆盖。</summary>
    /// <param name="page">待截图页面。</param>
    /// <param name="directory">场景产物子目录。</param>
    /// <param name="stage">验收阶段，作为截图文件名的后缀。</param>
    protected static async Task CaptureEditorAsync(IPage page, string directory, string stage)
    {
        var directoryPath = Path.Combine(RepoPaths.Artifacts, directory, "run-" + EditorEvidenceRun);
        Directory.CreateDirectory(directoryPath);
        var sequence = Interlocked.Increment(ref _editorEvidenceSequence);
        var path = Path.Combine(directoryPath, $"{sequence:D6}-{stage}.png");
        var screenshot = await page.ScreenshotAsync(new() { Animations = ScreenshotAnimations.Disabled });
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await stream.WriteAsync(screenshot);
        Console.WriteLine($"编辑器截图证据：{path}");
    }
}
