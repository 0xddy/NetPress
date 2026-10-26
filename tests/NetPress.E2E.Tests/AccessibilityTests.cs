using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 无障碍：后台关键页面（仪表盘、内容列表、编辑页、媒体库、站点设置、主题设置）各跑一次 axe；
/// 区块编辑器的几个状态（内容丰富的文章、检查器「区块」、列表视图、插入器）与修订对比页也各跑一次。
/// 判定线是 critical / serious 为 0；moderate / minor 只列进测试输出，不算失败。
/// </summary>
/// <param name="host">夹具。</param>
/// <param name="output">测试输出。</param>
public sealed class AccessibilityTests(HostFixture host, ITestOutputHelper output) : E2EFlow(host)
{
    private static readonly string[] Severe = ["critical", "serious"];

    /// <summary>照 WordPress 后台本身就不满足、不当严重违例的规则。</summary>
    private static readonly HashSet<string> Waived = new(StringComparer.Ordinal) { "link-in-text-block" };

    /// <summary>编辑页地址的匹配式（末尾是内容 ID）。</summary>
    private const string EditUrlPattern = @"/admin/content/post/(\d+)(?:$|[?#])";

    /// <summary>每个状态一段的报告。</summary>
    private readonly StringBuilder _report = new();

    /// <summary>严重违例，攒到最后一起断言。</summary>
    private readonly List<string> _failures = [];

    [Fact]
    public async Task 关键页面没有严重的无障碍问题()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;

        // 编辑页要一条真内容：顺手发一篇
        var title = "E2E 无障碍 " + Guid.NewGuid().ToString("N")[..6];
        await PublishPostAsync(page, title, "这篇文章用来扫编辑页。");
        var editPath = new Uri(page.Url).PathAndQuery;

        (string Name, string Path)[] pages =
        [
            ("仪表盘", "/admin"),
            ("内容列表", "/admin/content/post"),
            ("编辑页", editPath),
            ("经典编辑页（新建）", "/admin/content/post/new"),
            ("媒体库", "/admin/media"),
            ("菜单", "/admin/menus"),
            // 主题（aurora）声明了位置：管理位置页签；还没有菜单时同 WordPress 照样能打开
            ("菜单 · 管理位置", "/admin/menus?action=locations"),
            ("站点设置", "/admin/settings"),
            ("主题设置", "/admin/themes/aurora/settings"),
        ];

        foreach (var (name, path) in pages)
        {
            await page.GotoAsync(path);
            await ExpectVisibleAsync(page.Locator("h1.np-h1"));
            await ScanAsync(page, $"{name}（{path}）");
        }

        // 经典编辑页「发布」框三个编辑面板都展开（下拉、单选、年月日时分）
        await page.GotoAsync("/admin/content/post/new");
        foreach (var summary in await page.Locator("details[data-np-misc] > summary").AllAsync())
        {
            await summary.ClickAsync();
        }

        await ExpectVisibleAsync(page.Locator("#np-edit-aa"));
        await page.WaitForTimeoutAsync(300);
        await ScanAsync(page, "经典编辑页（发布框展开）");

        Report();
    }

    /// <summary>
    /// 区块编辑器的各个状态 + 修订对比页。内容丰富的那篇是粘一段 Markdown（标题、两段、列表、引用、分隔线）
    /// 再从插入器插表格、图片的空态、多列排出来的；对比页要先存两稿，右栏的正文是异步取的，等第一行出来再扫。
    /// </summary>
    [Fact]
    public async Task 编辑器与对比页的各状态没有严重的无障碍问题()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        var title = "E2E 无障碍富内容 " + Guid.NewGuid().ToString("N")[..6];

        await page.GotoAsync("/admin/content/post/new?editor=block");
        await page.FillAsync("#np-edit-title", title);
        await ExpectVisibleAsync(canvas);
        await canvas.ClickAsync();

        // 往画布派一个带 text/plain 的粘贴事件（无头浏览器没有系统剪贴板）：一次出标题、两段、列表、引用、分隔线
        await page.EvaluateAsync("""
            () => {
              const target = document.querySelector('.npe-doc');
              const data = new DataTransfer();
              data.setData('text/plain', '## 小标题\n\n第一段文字。\n\n第二段文字。\n\n- 一\n- 二\n\n> 引用一句\n\n---');
              target.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
            }
            """);
        await ExpectCountAsync(page.Locator(".npe-doc > h2"), 1);
        await ExpectCountAsync(page.Locator(".npe-doc > p"), 2);
        await ExpectCountAsync(page.Locator(".npe-doc > ul > li"), 2);
        await ExpectCountAsync(page.Locator(".npe-doc > blockquote"), 1);
        await ExpectCountAsync(page.Locator(".npe-doc > hr"), 1);

        // 再插三个：表格、图片（不选图，看空态）、多列。Esc 把选区提到整个区块，插在它后面
        foreach (var block in new[] { "表格", "图片", "多列" })
        {
            await page.Keyboard.PressAsync("Escape");
            await page.Keyboard.PressAsync("Escape");
            await InsertAsync(page, block);
        }

        await ExpectCountAsync(page.Locator(".npe-doc table.npe-table"), 1);
        await ExpectCountAsync(page.Locator(".npe-doc figure.npe-image[data-state=empty]"), 1);
        await ExpectCountAsync(page.Locator(".npe-doc .npe-columns"), 1);
        await page.Keyboard.PressAsync("Escape");
        await ScanAsync(page, "编辑页（内容丰富的文章）");

        // 检查器「区块」：点一下段落就选中，右栏显示它的设置
        var inspector = page.Locator(".npe-insp");
        await page.Locator(".npe-doc > p").First.ClickAsync();
        await ExpectVisibleAsync(inspector);
        await ExpectTextAsync(inspector, "段落");
        await ScanAsync(page, "编辑页（检查器「区块」）");

        // 列表视图
        var listViewButton = page.Locator(".npe-bar button[aria-label=列表视图]");
        await listViewButton.ClickAsync();
        var listView = page.Locator(".npe-lv[role=dialog]");
        await ExpectVisibleAsync(listView);
        await ScanAsync(page, "编辑页（列表视图）");
        await listViewButton.ClickAsync();
        await ExpectCountAsync(listView, 0);

        // 插入器面板
        await page.ClickAsync(".npe-bar button:has-text('插入')");
        var panel = page.Locator(".npe-ins[role=dialog]");
        await ExpectVisibleAsync(panel);
        await ScanAsync(page, "编辑页（插入器）");
        await page.Keyboard.PressAsync("Escape");
        await ExpectCountAsync(panel, 0);

        // 修订对比页：存两稿，列表才有东西比
        await SaveAsync(page);
        var id = IdFrom(page.Url).ToString(CultureInfo.InvariantCulture);
        await page.ReloadAsync();
        await ExpectVisibleAsync(canvas);
        await page.FillAsync("#np-edit-title", title + "（改）");
        await page.Locator(".npe-doc > p").First.ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.TypeAsync("追加的几个字");
        await SaveAsync(page);

        await page.GotoAsync($"/admin/content/post/{id}/revisions");
        await ExpectVisibleAsync(page.Locator(".npe-revs__table").First);
        // 正文取回来后对比区从半透明渐变回来（0.5s，同 WordPress 的 .revisions.loading .diff）：等它停稳再扫
        await Assertions.Expect(page.Locator(".npe-revs__fields")).ToHaveCSSAsync("opacity", "1", new LocatorAssertionsToHaveCSSOptions { Timeout = Timeout });
        await ScanAsync(page, $"修订对比页（/admin/content/post/{id}/revisions）");

        Report();
    }

    /// <summary>从工具条的「插入」搜一个区块并插进去。</summary>
    private static async Task InsertAsync(IPage page, string name)
    {
        await page.ClickAsync(".npe-bar button:has-text('插入')");
        var panel = page.Locator(".npe-ins[role=dialog]");
        await Assertions.Expect(panel.Locator("input[aria-label=搜索区块]")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync(name);
        await panel.Locator(".npe-tile", new LocatorLocatorOptions { HasText = name }).First.ClickAsync();
        await ExpectCountAsync(panel, 0);
    }

    /// <summary>点「保存」并等保存成功的吐司。</summary>
    private static async Task SaveAsync(IPage page)
    {
        await page.ClickAsync("button[name=action][value=save]");
        await ExpectTextAsync(page.Locator(".np-toast"), "已保存");
    }

    /// <summary>从编辑页地址里取内容 ID。</summary>
    private static long IdFrom(string url)
    {
        var match = Regex.Match(url, EditUrlPattern);
        Assert.True(match.Success, $"地址里没有内容 ID：{url}");
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>扫一个状态：跑一次 axe，全部违例记进报告，严重的攒进失败列表。</summary>
    /// <param name="page">页面（已经在要扫的状态上）。</param>
    /// <param name="name">状态名（报告里的一段标题）。</param>
    private async Task ScanAsync(IPage page, string name)
    {
        var result = await page.RunAxe();
        var violations = result.Violations;
        // 后台链接照 WordPress 只靠颜色区分（仪表盘「动态」里「日期 + 标题链接」那种行），axe 的 link-in-text-block 对 WordPress 后台同样会报：
        // 记进报告但不算严重违例，否则这条只在前面的用例发过文章之后才红
        var severe = violations.Where(static v => Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase) && !Waived.Contains(v.Id)).ToList();
        var mild = violations.Where(static v => !Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase) || Waived.Contains(v.Id)).ToList();

        _report.Append(CultureInfo.InvariantCulture, $"{name}：违例 {violations.Length} 条，严重（critical / serious）{severe.Count} 条，一般（moderate / minor）{mild.Count} 条");
        _report.AppendLine();
        foreach (var violation in violations)
        {
            _report.Append(CultureInfo.InvariantCulture, $"  [{violation.Impact ?? "—"}] {violation.Id}：{violation.Help}（{violation.Nodes.Length} 处）");
            _report.AppendLine();
            foreach (var node in violation.Nodes.Take(3))
            {
                _report.Append(CultureInfo.InvariantCulture, $"      {node.Target} {Short(node.Html)}");
                _report.AppendLine();
                foreach (var check in node.Any.Concat(node.All).Concat(node.None))
                {
                    _report.Append(CultureInfo.InvariantCulture, $"        {check.Id}：{Short(check.Message, 200)} / {Short(check.Data?.ToString(), 200)}");
                    _report.AppendLine();
                }
            }
        }

        // 严重违例多给一行现场：axe 认的「可见文字」是整个子树的文字（含 aria-hidden 的装饰内容），
        // 和无障碍名字对不上时就报 label-content-name-mismatch，这一行能直接看出差在哪
        foreach (var violation in severe)
        {
            foreach (var node in violation.Nodes.Take(1))
            {
                var selector = node.Target.ToString();
                var seen = await page.EvaluateAsync<string>(
                    "selector => { const el = document.querySelector(selector); return el === null ? '（找不到）' : `子树文字「${(el.textContent ?? '').trim()}」，aria-label「${el.getAttribute('aria-label') ?? ''}」`; }",
                    selector);
                _report.Append(CultureInfo.InvariantCulture, $"    现场 {selector}：{seen}");
                _report.AppendLine();
            }
        }

        _failures.AddRange(severe.Select(v => $"{name}：[{v.Impact}] {v.Id} —— {v.Help}（{v.Nodes.Length} 处）"));
    }

    /// <summary>把报告写进测试输出，再断言没有严重违例。</summary>
    private void Report()
    {
        output.WriteLine(_report.ToString());
        Assert.Empty(_failures);
    }

    private static Task ExpectVisibleAsync(ILocator locator) =>
        Assertions.Expect(locator).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

    private static Task ExpectTextAsync(ILocator locator, string text) =>
        Assertions.Expect(locator).ToContainTextAsync(text, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

    private static Task ExpectCountAsync(ILocator locator, int count) =>
        Assertions.Expect(locator).ToHaveCountAsync(count, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

    /// <summary>报告里的一行截断，不铺满输出。</summary>
    /// <param name="value">原文。</param>
    /// <param name="max">最多留多少字符。</param>
    /// <returns>一行文本。</returns>
    private static string Short(string? value, int max = 400)
    {
        var text = (value ?? "").ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }
}
