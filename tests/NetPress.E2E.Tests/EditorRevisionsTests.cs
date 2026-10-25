using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 自动保存、修订对比与预览（38 第 9 周）：
/// 改两稿后在对比页（照 WordPress revision.php：滑块、上一个 / 下一个、比较任意两个版本、「已删除 | 已添加」两栏）看标题与正文的字级 diff、
/// 「恢复此版本」，恢复后内容回到那一版，恢复本身又留下一条修订；保存留的修订是「保存后的那一版」，所以最后一个刻度就是当前修订版本；
/// 自动保存由编辑器自己发（<c>POST /api/v1/content/post/{id}/autosave</c>，体里只有 title / excerpt / body），页头显示「已自动保存 HH:mm」；
/// 「预览」先存后看——有没正式保存的改动时先 flush 自动保存，再带 <c>?autosave=1</c> 开预览，没存的字也看得见。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class EditorRevisionsTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>编辑页地址的匹配式（末尾是内容 ID）。</summary>
    private const string EditUrlPattern = @"/admin/content/post/(\d+)(?:$|[?#])";

    /// <summary>自动保存请求的匹配式。</summary>
    private const string AutosaveGlob = "**/api/v1/content/post/*/autosave";

    [Fact]
    public async Task 改两稿后对比并恢复()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var canvas = page.Locator(".npe-doc[contenteditable=true]");

        // 第一稿：新建 → 标题 + 两段正文 → 保存（新建还没有 id，所以这一段没有自动保存）
        // 第二段后面一直不动，用来看「无变化」的行与「只看差异」
        await page.GotoAsync("/admin/content/post/new?editor=block");
        await page.FillAsync("#np-edit-title", "修订对比");
        await ExpectVisibleAsync(canvas);
        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync("第一段原文。");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("第二段不动。");
        await SaveAsync(page);
        var id = IdFrom(page.Url);

        // 第二稿：改标题、在第一段末尾追几个字、再插一段 → 保存
        // 保存后整页重载再动编辑器：保存走的是表单 POST，重载后画布一定是挂在新 DOM 上的
        await page.ReloadAsync();
        await ExpectVisibleAsync(canvas);
        await page.FillAsync("#np-edit-title", "修订对比（改）");
        await page.Locator(".npe-doc > p").First.ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.TypeAsync("追加的几个字");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("新加的第二段。");
        await ExpectCountAsync(page.Locator(".npe-doc > p"), 3);
        await SaveAsync(page);

        // 对比页（照 WordPress revision.php）：每次正式保存都给「保存后的那一版」留一条修订，所以两稿留下两个刻度；
        // 缺省指着最后一个（当前修订版本），和前一版（第一稿）比；当前版本的「恢复此版本」是灰的，「下一个」也是灰的
        await page.GotoAsync($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}/revisions");
        await ExpectTextAsync(page.Locator("h1"), "比较《修订对比（改）》的修订版本");
        await ExpectCountAsync(page.Locator(".npe-revs__ticks > div"), 1);
        var toMeta = page.Locator(".npe-revs__diff-meta--to");
        await ExpectTextAsync(toMeta.Locator(".npe-revs__byline"), "当前修订版本由");
        await Assertions.Expect(page.Locator(".npe-revs__restore")).ToBeDisabledAsync(new LocatorAssertionsToBeDisabledOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-revs__next button")).ToBeDisabledAsync(new LocatorAssertionsToBeDisabledOptions { Timeout = Timeout });
        // 只有两版时没有「比较任意两个版本」（WordPress：少于 3 个修订就藏起来）
        await ExpectCountAsync(page.Locator(".npe-revs__toggle"), 0);

        // 「已删除 | 已添加」两栏：正文是异步取的，下面每条断言都自己等
        await ExpectTextAsync(page.Locator(".npe-revs__fields > h2").First, "标题");
        await ExpectTextAsync(page.Locator(".npe-revs__added ins").First, "（改）");
        await ExpectTextAsync(page.Locator(".npe-revs__added ins").Nth(1), "追加的几个字");
        await ExpectTextAsync(page.Locator(".npe-revs__added").Nth(2), "新加的第二段。");
        await ExpectTextAsync(page.Locator(".npe-revs__context").Last, "第二段不动。");

        // 「上一个」：指着第一稿（和空的比，全是添加），地址栏换成 ?revision=…，「恢复此版本」能点
        await page.Locator(".npe-revs__prev button").ClickAsync();
        await ExpectTextAsync(toMeta.Locator(".npe-revs__byline"), "作出的版本");
        await page.WaitForURLAsync(new Regex(@"/revisions\?revision=\d+$"), new PageWaitForURLOptions { Timeout = Timeout });
        await ExpectCountAsync(page.Locator(".npe-revs__deleted"), 0);

        // 恢复此版本：不再确认（同 WordPress），成功后回编辑页并弹「文章已还原到在 … 的版本。」
        await page.Locator(".npe-revs__restore").ClickAsync();
        await page.WaitForURLAsync(
            new Regex($@"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}$"),
            new PageWaitForURLOptions { Timeout = Timeout });
        await ExpectTextAsync(page.Locator(".np-toast"), "文章已还原到在");

        // 回到第一稿的样子
        await Assertions.Expect(page.Locator("#np-edit-title")).ToHaveValueAsync(
            "修订对比", new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });
        await ExpectVisibleAsync(canvas);
        await ExpectCountAsync(page.Locator(".npe-doc > p"), 2);
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveTextAsync(
            ["第一段原文。", "第二段不动。"], new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });

        // 右侧「修订」一组里有去对比页的入口
        var compare = page.Locator(".pg-edit__revisions a:has-text('对比与恢复')");
        await ExpectVisibleAsync(compare);
        Assert.EndsWith($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}/revisions", await compare.GetAttributeAsync("href") ?? "", StringComparison.Ordinal);

        // 恢复本身也存成了一条修订（恢复前的「当前版本」仍换得回来）：三个刻度，有了「比较任意两个版本」
        await page.GotoAsync($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}/revisions");
        await ExpectVisibleAsync(page.Locator(".npe-revs__toggle input"));
        Assert.True(await page.Locator(".npe-revs__ticks > div").CountAsync() >= 2, "恢复之后应该多出一条修订。");

        // 比较任意两个版本：两个把手，「从：」那一行露出来，地址栏 ?from=…&to=…
        await page.Locator(".npe-revs__toggle input").CheckAsync();
        await ExpectCountAsync(page.Locator(".npe-revs__handle"), 2);
        await ExpectVisibleAsync(page.Locator(".npe-revs__diff-meta--from"));
        await page.WaitForURLAsync(new Regex(@"/revisions\?from=\d+&to=\d+$"), new PageWaitForURLOptions { Timeout = Timeout });
    }

    [Fact]
    public async Task 预览先存后看与自动保存()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        var paragraph = page.Locator(".npe-doc > p").Last;

        // 先存一稿，拿到 id（新建没有自动保存）
        await page.GotoAsync("/admin/content/post/new?editor=block");
        await page.FillAsync("#np-edit-title", "预览自动保存");
        await ExpectVisibleAsync(canvas);
        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync("先存一稿。");
        await SaveAsync(page);
        var id = IdFrom(page.Url);

        await page.ReloadAsync();
        await ExpectVisibleAsync(canvas);
        // 编辑器挂上后自动保存归它管（npui 的整表单自动保存让位）
        await Assertions.Expect(page.Locator("#np-edit")).ToHaveAttributeAsync(
            "data-np-autosave-owner", "editor", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });

        // 对照：刚存完没有未保存的改动，「预览」按原地址开（不带 autosave=1）
        var clean = await page.RunAndWaitForPopupAsync(() => page.ClickAsync("a[href*='/_np/preview/']"));
        await clean.WaitForURLAsync("**/_np/preview/**", new PageWaitForURLOptions { Timeout = Timeout });
        Assert.DoesNotContain("autosave", clean.Url, StringComparison.Ordinal);
        await clean.CloseAsync();

        // 自动保存：画布有改动后停 10 秒，编辑器自己 POST 一次，体里只有 title / excerpt / body
        var request = await page.RunAndWaitForRequestAsync(
            async () =>
            {
                await paragraph.ClickAsync();
                await page.Keyboard.PressAsync("End");
                await page.Keyboard.TypeAsync("十秒后自动保存");
            },
            AutosaveGlob,
            new PageRunAndWaitForRequestOptions { Timeout = 20_000 });

        Assert.Equal("POST", request.Method);
        var post = request.PostData;
        Assert.False(string.IsNullOrEmpty(post), "自动保存的请求没有请求体。");
        using var payload = JsonDocument.Parse(post!);
        Assert.True(payload.RootElement.TryGetProperty("title", out var title), "载荷里没有 title。");
        Assert.Equal("预览自动保存", title.GetString());
        Assert.True(payload.RootElement.TryGetProperty("body", out var body), "载荷里没有 body。");
        Assert.Equal(JsonValueKind.Array, body.GetProperty("blocks").ValueKind);
        // 自动保存不改状态：整张表单的字段（status、slug、分类……）都不在载荷里
        Assert.False(payload.RootElement.TryGetProperty("status", out _), "载荷里不该有 status。");

        await Assertions.Expect(page.Locator("[data-np-autosave-status]")).ToHaveTextAsync(
            new Regex(@"^已自动保存 \d{2}:\d{2}$"), new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });

        // 预览先存后看：再打几个字不保存，点「预览」→ 先 flush 再把新窗导到 ?autosave=1
        await paragraph.ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.TypeAsync("预览前没正式保存的字");
        var popup = await page.RunAndWaitForPopupAsync(() => page.ClickAsync("a[href*='/_np/preview/']"));
        // window.open 先开的是空窗，flush 完才导过去
        await popup.WaitForURLAsync("**/_np/preview/**", new PageWaitForURLOptions { Timeout = Timeout });
        await popup.WaitForLoadStateAsync(LoadState.DOMContentLoaded);
        Assert.Contains("autosave=1", popup.Url, StringComparison.Ordinal);
        Assert.Contains($"/_np/preview/{id.ToString(CultureInfo.InvariantCulture)}", popup.Url, StringComparison.Ordinal);

        var front = popup.Locator("body");
        await ExpectTextAsync(front, "十秒后自动保存");
        await ExpectTextAsync(front, "预览前没正式保存的字");
        await popup.CloseAsync();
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

    private static Task ExpectVisibleAsync(ILocator locator) =>
        Assertions.Expect(locator).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

    private static Task ExpectTextAsync(ILocator locator, string text) =>
        Assertions.Expect(locator).ToContainTextAsync(text, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

    private static Task ExpectCountAsync(ILocator locator, int count) =>
        Assertions.Expect(locator).ToHaveCountAsync(count, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
}
