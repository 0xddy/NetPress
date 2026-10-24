using System.Globalization;
using System.Text;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 无障碍：仪表盘、内容列表、编辑页、媒体库、站点设置、主题设置各跑一次 axe。
/// 判定线是 critical / serious 为 0；moderate / minor 只列进测试输出，不算失败。
/// </summary>
/// <param name="host">夹具。</param>
/// <param name="output">测试输出。</param>
public sealed class AccessibilityTests(HostFixture host, ITestOutputHelper output) : E2EFlow(host)
{
    private static readonly string[] Severe = ["critical", "serious"];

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
            ("媒体库", "/admin/media"),
            ("站点设置", "/admin/settings"),
            ("主题设置", "/admin/themes/aurora/settings"),
        ];

        var report = new StringBuilder();
        var failures = new List<string>();
        foreach (var (name, path) in pages)
        {
            await page.GotoAsync(path);
            await Assertions.Expect(page.Locator("h1.np-h1")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            var result = await page.RunAxe();
            var violations = result.Violations;
            var severe = violations.Where(static v => Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase)).ToList();
            var mild = violations.Where(static v => !Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase)).ToList();

            report.Append(CultureInfo.InvariantCulture, $"{name}（{path}）：违例 {violations.Length} 条，严重（critical / serious）{severe.Count} 条，一般（moderate / minor）{mild.Count} 条");
            report.AppendLine();
            foreach (var violation in violations)
            {
                report.Append(CultureInfo.InvariantCulture, $"  [{violation.Impact ?? "—"}] {violation.Id}：{violation.Help}（{violation.Nodes.Length} 处）");
                report.AppendLine();
                foreach (var node in violation.Nodes.Take(3))
                {
                    report.Append(CultureInfo.InvariantCulture, $"      {node.Target} {Short(node.Html)}");
                    report.AppendLine();
                    foreach (var check in node.Any.Concat(node.All).Concat(node.None))
                    {
                        report.Append(CultureInfo.InvariantCulture, $"        {check.Id}：{Short(check.Message, 200)} / {Short(check.Data?.ToString(), 200)}");
                        report.AppendLine();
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
                    report.Append(CultureInfo.InvariantCulture, $"    现场 {selector}：{seen}");
                    report.AppendLine();
                }
            }

            failures.AddRange(severe.Select(v => $"{name}：[{v.Impact}] {v.Id} —— {v.Help}（{v.Nodes.Length} 处）"));
        }

        output.WriteLine(report.ToString());
        Assert.Empty(failures);
    }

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
