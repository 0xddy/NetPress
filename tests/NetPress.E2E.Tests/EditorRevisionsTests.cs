using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 自动保存、修订对比与预览（38 第 9 周）：
/// 改两稿后在对比页（P06 / E8）看标题与正文的字级 diff、「只看差异」、「恢复此版本」，恢复后内容回到那一版，恢复本身又留下一条修订；
/// 保存留的修订是「保存后的那一版」，所以缺省选中的最近一条和当前版本一模一样，要往前翻一条才看得到改动；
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

        // 对比页：每次正式保存都给「保存后的那一版」留一条修订，所以两稿留下两条（当前版本那行不是 option）
        await page.GotoAsync($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}/revisions");
        var options = page.Locator(".npe-rev__item[role=option]");
        await ExpectCountAsync(options, 2);

        // 最近那条正式修订 = 刚保存的那一版，与当前版本一模一样：列表标「同当前」，缺省跳过它选第一稿（列表按时间倒序，所以它在最后）
        await ExpectTextAsync(options.First, "修订对比（改）");
        await ExpectTextAsync(options.First.Locator(".npe-rev__same"), "同当前");
        var firstDraft = options.Last;
        await ExpectTextAsync(firstDraft, "修订对比");
        await Assertions.Expect(firstDraft).ToHaveAttributeAsync(
            "aria-selected", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        await Assertions.Expect(options.First).ToHaveAttributeAsync(
            "aria-selected", "false", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });

        // 点「同当前」那条：标题「（相同）」、正文没有改动；再点回第一稿
        await options.First.ClickAsync();
        await ExpectTextAsync(page.Locator("[data-field=\"标题\"]"), "（相同）");
        await ExpectTextAsync(page.Locator("[data-summary]"), "正文没有改动");
        await firstDraft.ClickAsync();
        await Assertions.Expect(firstDraft).ToHaveAttributeAsync(
            "aria-selected", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });

        // 右栏正文是异步取的（先「正在载入…」）：下面每条断言都自己等
        await ExpectTextAsync(page.Locator("[data-field=\"标题\"] ins").First, "（改）");
        await ExpectTextAsync(page.Locator("[data-summary]"), "1 处改动");
        await ExpectTextAsync(page.Locator("[data-summary]"), "1 处新增");
        await ExpectTextAsync(page.Locator(".npe-cmp__row[data-kind=changed] ins").First, "追加的几个字");
        await ExpectTextAsync(page.Locator(".npe-cmp__row[data-kind=added]"), "新加的第二段");
        await ExpectTextAsync(page.Locator(".npe-cmp__row[data-kind=same]"), "第二段不动。");

        // 只看差异：无变化的那一行不画了
        var onlyDiff = page.Locator(".npe-rev__bar button:text-is('只看差异')");
        await onlyDiff.ClickAsync();
        await Assertions.Expect(onlyDiff).ToHaveAttributeAsync(
            "aria-pressed", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        await ExpectCountAsync(page.Locator(".npe-cmp__row[data-kind=same]"), 0);

        // 恢复此版本：confirm 要在点之前接住；成功后 location.assign 回编辑页
        page.Dialog += AcceptDialog;
        try
        {
            await page.Locator(".npe-rev__bar button.np-btn--primary:text-is('恢复此版本')").ClickAsync();
            await page.WaitForURLAsync(
                new Regex($@"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}$"),
                new PageWaitForURLOptions { Timeout = Timeout });
        }
        finally
        {
            page.Dialog -= AcceptDialog;
        }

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

        // 恢复本身也存成了一条修订（恢复前的「当前版本」仍换得回来）
        await page.GotoAsync($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}/revisions");
        await ExpectVisibleAsync(options.Nth(2));
        Assert.True(await options.CountAsync() >= 3, "恢复之后应该多出一条修订。");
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

    /// <summary>接住 <c>window.confirm</c>（「恢复此版本」）。</summary>
    private static void AcceptDialog(object? sender, IDialog dialog) => _ = dialog.AcceptAsync();

    private static Task ExpectVisibleAsync(ILocator locator) =>
        Assertions.Expect(locator).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

    private static Task ExpectTextAsync(ILocator locator, string text) =>
        Assertions.Expect(locator).ToContainTextAsync(text, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

    private static Task ExpectCountAsync(ILocator locator, int count) =>
        Assertions.Expect(locator).ToHaveCountAsync(count, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
}
