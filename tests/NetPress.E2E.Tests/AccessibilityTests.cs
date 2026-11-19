using System.Globalization;
using System.Text;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 无障碍，登录一次连着扫：后台关键页面（仪表盘、内容列表、媒体库、菜单、站点设置、主题设置、经典编辑页「发布」框展开）各跑一次 axe；
/// 区块编辑器的几个状态（已发布的一篇、内容丰富的文章、设置栏「区块」、文档概览的列表视图、插入器、发布前检查）与修订对比页也各跑一次。
/// 判定线是 critical / serious 为 0；moderate / minor 只列进测试输出，不算失败。
/// </summary>
/// <param name="host">夹具。</param>
/// <param name="output">测试输出。</param>
public sealed class AccessibilityTests(HostFixture host, ITestOutputHelper output) : E2EFlow(host)
{
    private static readonly string[] Severe = ["critical", "serious"];

    /// <summary>每个状态一段的报告。</summary>
    private readonly StringBuilder _report = new();

    /// <summary>严重违例，攒到最后一起断言。</summary>
    private readonly List<string> _failures = [];

    [Fact]
    public async Task 关键页面与编辑器各状态及对比页没有严重的无障碍问题()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // —— 步骤：编辑页要一条真内容：顺手发一篇；逐页扫 ——
        var title = "E2E 无障碍 " + Guid.NewGuid().ToString("N")[..6];
        await PublishPostAsync(page, title, "这篇文章用来扫编辑页。");
        var editPath = new Uri(page.Url).PathAndQuery;
        await using var classicEditor = await ClassicEditorScope.OpenAsync(page.Context, defaultToClassic: false, allowSwitching: true);

        const string themeSettingsPath = "/admin/themes/twentytwentyfive/settings";
        (string Name, string Path)[] pages =
        [
            ("仪表盘", "/admin"),
            ("内容列表", "/admin/content/post"),
            ("经典编辑页（新建）", "/admin/content/post/new?editor=classic"),
            ("媒体库", "/admin/media"),
            ("菜单", "/admin/menus"),
            // 主题（twentytwentyfive）声明了位置：管理位置页签；还没有菜单时同 WordPress 照样能打开
            ("菜单 · 管理位置", "/admin/menus?action=locations"),
            ("站点设置", "/admin/settings"),
            ("应用", "/admin/applications"),
            ("主题设置", themeSettingsPath),
        ];

        foreach (var (name, path) in pages)
        {
            await page.GotoAsync(path);
            await ExpectVisibleAsync(page.Locator("h1.np-h1"));
            if (path == "/admin")
            {
                // 必须扫描本场景刚发布文章后的真实动态，避免空仪表盘掩盖文字中的链接问题。
                await Assertions.Expect(page.Locator("#np-dash-published .pg-dash__posts a").Filter(new() { HasTextString = title })).ToBeVisibleAsync();
                // 同时覆盖日期旁的草稿链接，单跑也能扫到没有标题的草稿。
                var draftText = title + " 草稿";
                await page.Locator("#np-quick-content").FillAsync(draftText);
                await page.Locator("#np-quick-press button[type=submit]").ClickAsync();
                await Assertions.Expect(page.Locator("#np-quick-drafts li").Filter(new() { HasTextString = draftText }).Locator(".pg-dash__draft-title a"))
                    .ToHaveCSSAsync("text-decoration-line", "underline");
            }

            // 预览 iframe 禁止运行脚本。axe 4.14.0 在帧内等待计时器，导致主题设置扫描挂起。
            // 扫描宿主页面及 iframe 元素，保留预览的沙箱设置。上游修复：dequelabs/axe-core-nuget#300。
            var options = path == themeSettingsPath ? new AxeRunOptions { Iframes = false } : null;
            await ScanAsync(page, $"{name}（{path}）", options);
        }

        // —— 步骤：区块编辑页（刚发的那一篇）：新外壳是整页应用，没有后台页头，等外壳与画布挂好再扫 ——
        await page.GotoAsync(editPath);
        await ExpectVisibleAsync(page.Locator(".npe-app"));
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await ScanAsync(page, $"区块编辑页（{editPath}）");

        // —— 步骤：经典编辑页「发布」框三个编辑面板都展开（下拉、单选、年月日时分） ——
        await page.GotoAsync("/admin/content/post/new?editor=classic");
        foreach (var summary in await page.Locator("details[data-np-misc] > summary").AllAsync())
        {
            await summary.ClickAsync();
        }

        await ExpectVisibleAsync(page.Locator("#np-edit-aa"));
        await page.WaitForTimeoutAsync(300);
        await ScanAsync(page, "经典编辑页（发布框展开）");

        // —— 步骤：内容丰富的文章：粘一段 Markdown（标题、两段、列表、引用、分隔符），再从插入器插表格、图片的空态、栏目 ——
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        var rich = "E2E 无障碍富内容 " + Guid.NewGuid().ToString("N")[..6];

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, rich);
        await canvas.ClickAsync();

        // 往画布派一个带 text/plain 的粘贴事件（无头浏览器没有系统剪贴板）：一次出标题、两段、列表、引用、分隔符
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

        // 再插三个：表格、图片（不选图，看空态）、栏目。Esc 把选区提到整个区块，插在它后面
        foreach (var block in new[] { "表格", "图片", "栏目" })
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

        // —— 步骤：设置栏的「区块」标签：点一下段落就选中，右栏显示它的设置 ——
        await page.Locator(".npe-doc > p").First.ClickAsync();
        await page.Locator(".npe-sidebar__tabs [role=tab]", new PageLocatorOptions { HasText = "区块" }).ClickAsync();
        var blockTab = page.Locator(".npe-block-tab");
        await ExpectVisibleAsync(blockTab);
        await ExpectTextAsync(blockTab, "段落");
        await ScanAsync(page, "编辑页（设置栏「区块」）");

        // —— 步骤：文档概览的列表视图 ——
        await page.ClickAsync(".npe-header__overview-toggle");
        var listView = page.Locator(".npe-lv");
        await ExpectVisibleAsync(listView);
        await ScanAsync(page, "编辑页（文档概览 · 列表视图）");
        await page.ClickAsync(".npe-header__overview-toggle");
        await ExpectCountAsync(listView, 0);

        // —— 步骤：插入器面板 ——
        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await ExpectVisibleAsync(panel);
        await ScanAsync(page, "编辑页（插入器）");
        await panel.Locator("button[aria-label='关闭区块插入器']").ClickAsync();
        await ExpectCountAsync(panel, 0);

        // —— 步骤：发布前检查（盖住整个右侧设置栏的那个面板） ——
        await page.ClickAsync(".npe-header__publish");
        var prePublish = page.Locator(".npe-publish-panel.is-pre");
        await ExpectVisibleAsync(prePublish);
        await ScanAsync(page, "编辑页（发布前检查）");
        await prePublish.Locator(".npe-publish-panel__header-cancel button").ClickAsync();
        await ExpectCountAsync(prePublish, 0);

        await page.Locator(".npe-document-bar__command").ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-commands"));
        await Assertions.Expect(page.Locator(".npe-commands")).ToHaveCSSAsync("opacity", "1");
        await ScanAsync(page, "编辑页（命令面板）");
        await page.Keyboard.PressAsync("Escape");
        await ExpectCountAsync(page.Locator(".npe-commands"), 0);

        // —— 步骤：修订对比页：存两稿，列表才有东西比；右栏的正文是异步取的，等第一行出来再扫 ——
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url).ToString(CultureInfo.InvariantCulture);
        await page.ReloadAsync();
        await ExpectVisibleAsync(canvas);
        await FillTitleAsync(page, rich + "（改）");
        await page.Locator(".npe-doc > p").First.ClickAsync();
        await MoveEditorCaretAsync(page, "End");
        await page.Keyboard.TypeAsync("追加的几个字");
        await SaveDraftAsync(page);

        await page.GotoAsync($"/admin/content/post/{id}/revisions");
        await ExpectVisibleAsync(page.Locator(".npe-revs__table").First);
        // 正文取回来后对比区从半透明渐变回来（0.5s，同 WordPress 的 .revisions.loading .diff）：等它停稳再扫
        await Assertions.Expect(page.Locator(".npe-revs__fields")).ToHaveCSSAsync("opacity", "1", new LocatorAssertionsToHaveCSSOptions { Timeout = Timeout });
        await ScanAsync(page, $"修订对比页（/admin/content/post/{id}/revisions）");

        Report();
    }

    /// <summary>从顶栏的插入器搜一个区块并插进去，插完关掉面板把焦点还给画布。</summary>
    private static async Task InsertAsync(IPage page, string name)
    {
        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToBeFocusedAsync();
        // 搜索框是受控输入：一次填进去（同输入法一次上字），别一个字一个字敲
        await panel.Locator(".npe-ins-search__input").FillAsync(name);
        await panel.Locator(".npe-ins-item", new LocatorLocatorOptions { HasText = name }).First.ClickAsync();
        await panel.Locator("button[aria-label='关闭区块插入器']").ClickAsync();
        await ExpectCountAsync(panel, 0);
    }

    /// <summary>扫一个状态：跑一次 axe，全部违例记进报告，严重的攒进失败列表。</summary>
    /// <param name="page">页面（已经在要扫的状态上）。</param>
    /// <param name="name">状态名（报告里的一段标题）。</param>
    /// <param name="options">当前页面的扫描选项。</param>
    private async Task ScanAsync(IPage page, string name, AxeRunOptions? options = null)
    {
        output.WriteLine($"运行 axe {name}");
        AxeResult result;
        try
        {
            result = await page.RunAxe(options).WaitAsync(TimeSpan.FromMilliseconds(Timeout), TestContext.Current.CancellationToken);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"axe 扫描超时 {name}（{page.Url}）", exception);
        }

        var violations = result.Violations;
        var severe = violations.Where(static v => Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase)).ToList();
        var mild = violations.Where(static v => !Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase)).ToList();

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
