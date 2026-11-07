using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ③：前台访客（独立上下文，没有后台 cookie，所以评论落在「待审」）在已发布文章下留一条评论 →
/// 本人凭短期链接能看待审，去掉凭据仍不可见 → 后台批准 → 普通前台能看到这条评论。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class CommentFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 访客留言审核通过后前台可见()
    {
        Ready();
        // 标题只用 ASCII：别名（也就是固定链接）里有中文时，评论表单端点回跳会撞上一个真 bug，
        // 见报告里的「POST /api/v1/comments/form 的 Location 头没有百分号编码」。
        var title = "E2E comment " + Guid.NewGuid().ToString("N")[..6];
        var comment = "端到端测试留下的一条评论 " + Guid.NewGuid().ToString("N")[..6];

        await using var session = await SignInAsync();
        var page = session.Page;
        var permalink = await PublishPostAsync(page, title, "这篇文章用来接评论。");

        // 待审计数的基线
        await page.GotoAsync("/admin/comments");
        var pendingTab = page.Locator("ul.np-views a:has-text('待审')").First;
        await Assertions.Expect(pendingTab).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        var before = await CountAsync(pendingTab);

        // 前台：访客填名字、邮箱、评论，提交
        await using var guest = await VisitAsync();
        await guest.Page.GotoAsync(permalink);
        var commentForm = guest.Page.Locator(".np-post-comments-form");
        var comments = guest.Page.Locator(".np-block-comments");
        await commentForm.Locator("input[name=authorName]").FillAsync("E2E 访客");
        // 「讨论」设置缺省开着「先前须有评论通过」：同一邮箱第二次就直接通过，所以每次用新邮箱
        await commentForm.Locator("input[name=authorEmail]").FillAsync("guest-" + Guid.NewGuid().ToString("N")[..6] + "@example.com");
        await commentForm.Locator("textarea[name=body]").FillAsync(comment);
        await commentForm.GetByRole(AriaRole.Button, new() { Name = "发表评论", Exact = true }).ClickAsync();

        // 待审评论只对持有短期凭据的提交者可见。
        await Assertions.Expect(comments).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(comments).ToContainTextAsync(comment, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(guest.Page.Locator(".comment-awaiting-moderation:visible")).ToHaveCountAsync(1);
        // 保留同一浏览器的评论者偏好；普通地址没有短期凭据，不能凭邮箱回填扩大读取权限。
        await guest.Page.GotoAsync(permalink);
        await Assertions.Expect(comments).Not.ToContainTextAsync(comment, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 仪表盘：待审行使用方形头像和紧凑的正文，行操作能打开这条评论的回复框
        await page.GotoAsync("/admin");
        var recent = page.Locator(".pg-dash__comment.is-pending").Filter(new LocatorFilterOptions { HasTextString = title });
        await Assertions.Expect(recent.Locator(".pg-dash__comment-meta").GetByRole(AriaRole.Link, new() { Name = title, Exact = true }))
            .ToHaveCSSAsync("text-decoration-line", "underline");
        Assert.DoesNotContain((await page.RunAxe()).Violations, rule => rule.Id == "link-in-text-block");
        await Assertions.Expect(recent.Locator(".np-avatar")).ToHaveCSSAsync("border-radius", "0px");
        await Assertions.Expect(recent.Locator("blockquote")).ToHaveCSSAsync("margin-top", "0px");
        await Assertions.Expect(recent.Locator(".pg-dash__pending svg")).ToBeVisibleAsync();
        await recent.HoverAsync();
        await Assertions.Expect(recent.GetByLabel("编辑此评论")).ToBeVisibleAsync();
        await recent.GetByLabel("回复此评论").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Textbox, new PageGetByRoleOptions { Name = "回复 E2E 访客" })).ToBeVisibleAsync();

        // 后台：待审计数 +1，待审列表里有这条
        await page.GotoAsync("/admin/comments?status=pending");
        await Assertions.Expect(page.Locator("ul.np-views a:has-text('待审')").First).ToContainTextAsync("（" + (before + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "）", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        var row = page.Locator("tbody tr", new PageLocatorOptions { HasTextString = comment }).First;
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        // 待审的行（照 WordPress）浅黄底 + 左边红线
        await Assertions.Expect(row).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-unapproved"), new LocatorAssertionsToHaveClassOptions { Timeout = Timeout });

        // 勾上 → 批量操作「通过」→ 应用
        await row.Locator("input[name=ids]").CheckAsync();
        await page.SelectOptionAsync("#np-bulk-action", "approve");
        await page.ClickAsync("[data-np-bulk-apply]");
        // 批量操作整页提交回来，标题下面出 WordPress 那样的提示（#moderated）
        await Assertions.Expect(page.Locator(".pg-comments__notice")).ToContainTextAsync("已批准 1 条评论。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 已批准视图里有它
        await page.GotoAsync("/admin/comments?status=approved");
        await Assertions.Expect(page.Locator("tbody tr", new PageLocatorOptions { HasTextString = comment }).First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 前台：刷新就看见了
        await guest.Page.ReloadAsync();
        await Assertions.Expect(comments).ToContainTextAsync(comment, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 原地回复和取消使用同一张表单，保留草稿和正确的父评论。
        var guestPage = guest.Page;
        var url = guestPage.Url;
        var reply = comments.Locator("a.comment-reply-link").First;
        var parent = await reply.GetAttributeAsync("data-np-reply-link");
        Assert.NotNull(parent);
        var body = commentForm.Locator("textarea[name=body]");
        const string draftReply = "尚未提交的回复";
        await body.FillAsync(draftReply);
        await reply.PressAsync("Enter");
        await Assertions.Expect(guestPage.Locator($"#comment-{parent} + .comment-respond")).ToBeVisibleAsync();
        await Assertions.Expect(body).ToBeFocusedAsync();
        await Assertions.Expect(body).ToHaveValueAsync(draftReply);
        await Assertions.Expect(commentForm.Locator("[name=parentId]")).ToHaveValueAsync(parent);
        await commentForm.Locator(".cancel-reply").PressAsync("Enter");
        await Assertions.Expect(reply).ToBeFocusedAsync();
        await Assertions.Expect(body).ToHaveValueAsync(draftReply);
        await Assertions.Expect(commentForm.Locator("[name=parentId]")).ToHaveCountAsync(0);
        Assert.Equal(url, guestPage.Url);
    }

    /// <summary>读视图链接上的计数（<c>.np-views__count</c>，形如「（2）」）。</summary>
    private static async Task<int> CountAsync(ILocator tab)
    {
        var text = await tab.Locator(".np-views__count").First.InnerTextAsync();
        return int.Parse(text.Trim().Trim('（', '）'), System.Globalization.CultureInfo.InvariantCulture);
    }
}
