using System.Globalization;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 评论与用户几页照 WordPress 的就地交互（docs/plan/40-admin-wp-interactions-people.html），登录一次连着走：
/// 评论行操作不整页刷新（批准换状态、计数跟着变；移到回收站留撤销行、撤销回来）、就地回复与快速编辑；
/// 个人资料「设置新密码」露出密码区、取消收起；个人访问令牌就地新建（明文出现在提示里）与吊销；用户列表与添加用户。
/// 这几个状态各跑一次 axe（critical / serious 为 0）。
/// </summary>
/// <param name="host">夹具。</param>
public sealed partial class PeopleFlowTests(HostFixture host) : E2EFlow(host)
{
    private static readonly string[] Severe = ["critical", "serious"];

    [Fact]
    public async Task 评论就地审核撤销回复与快速编辑_个人资料设置新密码与令牌就地新建吊销()
    {
        Ready();
        var title = "E2E people " + Guid.NewGuid().ToString("N")[..6];
        var comment = "就地审核用的评论 " + Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        // 换页时放行离开确认（个人资料表单改了没存）、吊销令牌的 confirm
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();
        _ = await PublishPostAsync(page, title, "这篇文章用来接评论。");
        // 固定链接取编辑页自己的「查看」（新窗口打开的那个）：前一条用例刚换过运行时，页头「查看加载器」通知也是 a.np-btn，会被助手先取到
        var permalink = await page.Locator("a.np-btn[target=_blank]:has-text('查看')").First.GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(permalink), "发布后没有拿到固定链接。");

        await using (var guest = await VisitAsync())
        {
            await guest.Page.GotoAsync(permalink!);
            await guest.Page.FillAsync("#comments input[name=authorName]", "E2E 访客");
            // 「讨论」设置缺省开着「先前须有评论通过」：同一邮箱第二次就直接通过，所以每次用新邮箱
            await guest.Page.FillAsync("#comments input[name=authorEmail]", "guest-" + Guid.NewGuid().ToString("N")[..6] + "@example.com");
            await guest.Page.FillAsync("#comments textarea[name=body]", comment);
            await guest.Page.ClickAsync("#comments button[type=submit]");
            await Assertions.Expect(guest.Page.Locator("#comments")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        }

        await page.GotoAsync("/admin/comments");
        var row = page.Locator("tr[data-np-comment]", new PageLocatorOptions { HasTextString = comment }).First;
        await Assertions.Expect(row).ToHaveClassAsync(Unapproved(), new LocatorAssertionsToHaveClassOptions { Timeout = Timeout });
        var pending = await CountAsync(page, "待审");
        // 页面上做个记号：就地完成的操作不整页刷新，记号一直在
        await page.EvaluateAsync("window.__npPeople = 1");

        // —— 步骤：批准（「全部」视图里就地换状态）：行不再是待审，「待审」计数减一 ——
        await row.HoverAsync();
        await row.Locator(".pg-comments__act--approve button").ClickAsync();
        await Assertions.Expect(row).Not.ToHaveClassAsync(Unapproved(), new LocatorAssertionsToHaveClassOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("ul.np-views a:has-text('待审') .np-views__count").First).ToHaveTextAsync("（" + (pending - 1).ToString(CultureInfo.InvariantCulture) + "）", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });

        // —— 步骤：移至回收站：行淡出、原处出撤销行；撤销后行回来 ——
        var id = await row.GetAttributeAsync("data-np-comment");
        await row.HoverAsync();
        await row.Locator(".pg-comments__act--trash button").ClickAsync();
        var undo = page.Locator($"#undo-{id}");
        await Assertions.Expect(undo).ToContainTextAsync("的评论已移动至回收站。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(row).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        await undo.Locator("[data-np-comment-undo]").ClickAsync();
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(undo).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        // —— 步骤：就地回复：回复行插在下面、聚焦正文框；提交后新评论出现在它下面，回复行收起 ——
        await row.HoverAsync();
        await row.Locator("[data-np-comment-inline=replyto]").ClickAsync();
        var replyRow = page.Locator("#np-replyrow");
        await Assertions.Expect(replyRow).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-replycontent")).ToBeFocusedAsync(new LocatorAssertionsToBeFocusedOptions { Timeout = Timeout });
        await ScanAsync(page, "评论页（回复行打开）");
        var reply = "就地回复 " + Guid.NewGuid().ToString("N")[..6];
        await page.FillAsync("#np-replycontent", reply);
        await page.ClickAsync("#np-replyrow [data-np-reply-save]");
        await Assertions.Expect(page.Locator("tr[data-np-comment]", new PageLocatorOptions { HasTextString = reply })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(replyRow).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        // —— 步骤：快速编辑：原行藏起来、回复行里是原文；改了提交，行里换成新正文 ——
        await row.HoverAsync();
        await row.Locator("[data-np-comment-inline=edit]").ClickAsync();
        await Assertions.Expect(page.Locator("#np-replycontent")).ToHaveValueAsync(comment, new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-author-name")).ToHaveValueAsync("E2E 访客", new LocatorAssertionsToHaveValueOptions { Timeout = Timeout });
        await page.FillAsync("#np-replycontent", comment + "（改过）");
        await page.ClickAsync("#np-replyrow [data-np-reply-save]");
        await Assertions.Expect(page.Locator($"#comment-{id} .pg-comments__text")).ToContainTextAsync("（改过）", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        Assert.Equal(1, await page.EvaluateAsync<int>("window.__npPeople ?? 0"));

        // —— 步骤：个人资料「设置新密码」：露出生成好的明文密码、强度「强」、要填当前密码 ——
        await page.GotoAsync("/admin/account");
        var generate = page.Locator("[data-np-pw=np-account-new] [data-np-pw-generate]");
        var field = page.Locator("#np-account-new");
        await Assertions.Expect(field).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-account-confirm")).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });

        await generate.ClickAsync();
        await Assertions.Expect(field).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(field).ToHaveAttributeAsync("type", "text", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        Assert.Equal(24, (await field.InputValueAsync()).Length);
        await Assertions.Expect(page.Locator("#np-account-new-strength")).ToHaveTextAsync("强", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("#np-account-current")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(generate).ToHaveAttributeAsync("aria-expanded", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });

        // —— 步骤：弱密码：出「确认使用弱密码」，没勾之前「更新个人资料」禁用 ——
        await field.FillAsync("abc");
        await Assertions.Expect(page.Locator("[data-np-pw-weak=np-account-new]")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("button[data-np-pw-submit]")).ToBeDisabledAsync(new LocatorAssertionsToBeDisabledOptions { Timeout = Timeout });
        await ScanAsync(page, "个人资料（密码区打开、弱密码）");

        // —— 步骤：取消：收起，提交按钮恢复 ——
        await page.ClickAsync("[data-np-pw=np-account-new] [data-np-pw-cancel]");
        await Assertions.Expect(field).ToBeHiddenAsync(new LocatorAssertionsToBeHiddenOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator("button[data-np-pw-submit]")).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = Timeout });

        // —— 步骤：令牌就地新建：明文在表单下面的提示里，表格最上面多一行；吊销：行没了，出「已吊销令牌。」 ——
        var name = "E2E 令牌 " + Guid.NewGuid().ToString("N")[..6];
        await page.FillAsync("#np-account-token-name", name);
        await page.ClickAsync("[data-np-token-create]");
        var created = page.Locator(".pg-account__created");
        await Assertions.Expect(created).ToContainTextAsync(name, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        Assert.StartsWith("np_", await created.Locator("input").InputValueAsync(), StringComparison.Ordinal);
        var tokenRow = page.Locator("tr[data-np-token]", new PageLocatorOptions { HasTextString = name });
        await Assertions.Expect(tokenRow).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await tokenRow.Locator("[data-np-token-revoke]").ClickAsync();
        await Assertions.Expect(tokenRow).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-account__notice")).ToContainTextAsync("已吊销令牌。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // —— 步骤：用户列表、添加用户（一进页面就生成密码） ——
        await page.GotoAsync("/admin/users");
        await Assertions.Expect(page.Locator("#np-new-role")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await ScanAsync(page, "用户列表");
        await page.GotoAsync("/admin/users/new");
        await Assertions.Expect(page.Locator("#np-user-password")).ToHaveAttributeAsync("type", "text", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        await ScanAsync(page, "添加用户");
    }

    private static Regex Unapproved() => UnapprovedPattern();

    [GeneratedRegex("is-unapproved")]
    private static partial Regex UnapprovedPattern();

    /// <summary>视图链接上的计数（「（2）」）。</summary>
    private static async Task<int> CountAsync(IPage page, string label)
    {
        var text = await page.Locator($"ul.np-views a:has-text('{label}') .np-views__count").First.InnerTextAsync();
        return int.Parse(text.Trim().Trim('（', '）'), CultureInfo.InvariantCulture);
    }

    /// <summary>跑一次 axe：critical / serious 为 0。</summary>
    private static async Task ScanAsync(IPage page, string name)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static v => Severe.Contains(v.Impact, StringComparer.OrdinalIgnoreCase)).Select(static v => $"{v.Id}：{v.Help}（{v.Nodes.Length} 处，{v.Nodes.FirstOrDefault()?.Target}）").ToList();
        Assert.True(severe.Count == 0, name + "：" + string.Join("；", severe));
    }
}
