using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>同一篇已保存文章验证待检查提示、按唯一标识导航、修正与正式保存后的恢复。</summary>
public sealed class EditorReviewTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>非法标题首次打开即提示，定位嵌套标题后可编辑，修正保存并重开后诊断消失。</summary>
    [Fact]
    public async Task 已保存非法标题显示路径名称_定位修正正式保存并重开后恢复()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var id = await SeedAsync(page);
        await page.GotoAsync("/admin/content/post/" + id.ToString(CultureInfo.InvariantCulture) + "?editor=block");
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));

        var notice = page.Locator(".npe-review-notice[role=status]");
        await ExpectVisibleAsync(notice);
        await Assertions.Expect(notice).ToContainTextAsync("区块需要检查");
        await Assertions.Expect(notice.Locator("li")).ToHaveCountAsync(1);
        var target = notice.GetByRole(AriaRole.Button, new() { Name = "2.1 · 待修正标题", Exact = true });
        await ExpectVisibleAsync(target);
        await OpenBlockPanelsAsync(page);

        // 两个同类型标题使用相同正文，只有诊断条目的唯一 ID 能定位到组内的目标。
        await target.ClickAsync();
        var heading = page.Locator(".npe-doc > .npe-group h6");
        await Assertions.Expect(heading).ToHaveTextAsync("相同的标题正文");
        await Assertions.Expect(heading).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));
        await heading.ClickAsync();
        await MoveEditorCaretAsync(page, "End");
        await page.Keyboard.TypeAsync(" 已修正");
        await Assertions.Expect(heading).ToHaveTextAsync("相同的标题正文 已修正");
        await Assertions.Expect(page.Locator(".npe-doc > h4")).ToHaveTextAsync("相同的标题正文");
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".npe-wbt__switcher button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "三级标题", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group h3")).ToHaveTextAsync("相同的标题正文 已修正");
        // 提示来自上次正式保存，未保存的修正不能提前清掉诊断。
        await ExpectVisibleAsync(notice);
        var response = await page.RunAndWaitForResponseAsync(() => SaveDraftAsync(page),
            response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
        Assert.True(response.Ok, await response.TextAsync());
        await Assertions.Expect(notice).ToHaveCountAsync(0);
        AssertRepairedBody(await FetchBodyAsync(page, id));

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await Assertions.Expect(notice).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group h3")).ToHaveTextAsync("相同的标题正文 已修正");
        await Assertions.Expect(page.Locator(".npe-doc > h4")).ToHaveTextAsync("相同的标题正文");
        AssertRepairedBody(await FetchBodyAsync(page, id));
    }

    /// <summary>仅通过 REST 建立历史非法属性，修正与保存均由真实作者界面完成。</summary>
    private static async Task<long> SeedAsync(IPage page)
    {
        var created = await page.EvaluateAsync<JsonElement>(
            """
            async (title) => {
              const script = document.querySelector('script[data-np-ctx]');
              const ctx = script ? JSON.parse(script.textContent) : null;
              const meta = document.querySelector("meta[name='np-csrf']");
              const header = ctx?.csrf?.header ?? meta?.dataset.header ?? 'X-CSRF-Token';
              const token = ctx?.csrf?.token ?? meta?.content ?? '';
              if (!token) throw new Error('缺少 CSRF 令牌');
              const response = await fetch((ctx?.apiBase ?? '/api/v1') + '/content/post', {
                method: 'POST', credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', Accept: 'application/json', [header]: token },
                body: JSON.stringify({ title, status: 'draft', body: { v: 1, blocks: [
                  { id: 'review-reference', type: 'core/heading', attrs: { text: '相同的标题正文', level: 4 } },
                  { id: 'review-group', type: 'core/group', children: [
                    { id: 'review-target', type: 'core/heading', name: '待修正标题', attrs: { text: '相同的标题正文', level: 99 } }
                  ] }
                ] } }),
              });
              const text = await response.text();
              if (!response.ok) throw new Error('创建待检查场景文章失败 ' + response.status + ' ' + text.slice(0, 400));
              return JSON.parse(text);
            }
            """,
            "待检查区块验收 " + Guid.NewGuid().ToString("N")[..8]);
        return created.GetProperty("id").GetInt64();
    }

    /// <summary>检查修正后的持久化值、稳定标识与旁边同类型区块，且服务端不再返回诊断。</summary>
    private static void AssertRepairedBody(string body)
    {
        using var document = JsonDocument.Parse(body);
        var blocks = document.RootElement.GetProperty("blocks");
        var reference = blocks[0];
        Assert.Equal("review-reference", reference.GetProperty("id").GetString());
        Assert.Equal(4, reference.GetProperty("attrs").GetProperty("level").GetInt32());
        Assert.Equal("相同的标题正文", reference.GetProperty("attrs").GetProperty("text").GetString());
        var target = Assert.Single(blocks[1].GetProperty("children").EnumerateArray());
        Assert.Equal("review-target", target.GetProperty("id").GetString());
        Assert.Equal("待修正标题", target.GetProperty("name").GetString());
        Assert.Equal(3, target.GetProperty("attrs").GetProperty("level").GetInt32());
        Assert.Equal("相同的标题正文 已修正", target.GetProperty("attrs").GetProperty("text").GetString());
        Assert.DoesNotContain("\"needsReview\":true", body.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }
}
