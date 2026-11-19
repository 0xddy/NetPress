using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 内容列表与经典编辑页照 WordPress 的交互（docs/plan/40-admin-wp-interactions-content.html）：
/// 快速编辑（行内展开、回车保存、新行淡入、焦点回「快速编辑」）、批量编辑（顶上展开、Esc 收起、焦点回「应用」）、
/// 显示选项里关列当场生效、移至回收站后标题下的提示与「撤销」；另一条连着走经典编辑页的「可见性」设密码保护 + 快速编辑置顶后
/// 列表的标注与前台的密码表单，以及固定链接「确定」经服务端变干净。查看模式覆盖文章摘要、页面共用偏好、重载与快速编辑返回行。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class ContentInteractionFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 快速编辑批量编辑与撤销移至回收站()
    {
        Ready();
        var title = "E2E 快编 " + Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await PublishPostAsync(page, title, "快速编辑用的正文。");

        await page.GotoAsync("/admin/content/post?q=" + Uri.EscapeDataString(title));
        var row = page.Locator("tr[data-np-row]", new PageLocatorOptions { HasText = title });
        await Assertions.Expect(row).ToHaveCountAsync(1);
        var table = page.Locator("[data-np-list-table]");
        await ApplyListModeAsync(page, "list", "紧凑视图");
        await page.Mouse.MoveAsync(0, 0);
        Assert.True(await row.Locator(".np-row-actions").EvaluateAsync<bool>("el => el.getBoundingClientRect().right < 0"));
        await Assertions.Expect(row.Locator("[data-np-col-primary]")).Not.ToContainTextAsync("快速编辑用的正文。");
        await CaptureViewportAsync(page, "post-list-mode-netpress", "01-compact.png");
        var innerWidth = await table.EvaluateAsync<int>("t => t.clientWidth");
        var categoryWidth = await table.Locator("thead [data-np-col=category]").EvaluateAsync<double>("c => c.getBoundingClientRect().width");
        Assert.InRange(categoryWidth, (innerWidth * 0.15) + 19, (innerWidth * 0.15) + 21);

        // —— 步骤：显示选项应用扩展视图后，正文摘要在标题下；重载与页面列表共用这个偏好，页面不展示摘要 ——
        await ApplyListModeAsync(page, "excerpt", "扩展视图");
        await page.Mouse.MoveAsync(0, 0);
        Assert.True(await row.Locator(".np-row-actions").EvaluateAsync<bool>("el => el.getBoundingClientRect().left >= 0"));
        await Assertions.Expect(row.Locator("[data-np-col-primary]")).ToContainTextAsync("快速编辑用的正文。");
        await CaptureViewportAsync(page, "post-list-mode-netpress", "02-expanded.png");
        await page.ReloadAsync();
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-excerpt\b"));
        await Assertions.Expect(row.Locator("[data-np-col-primary]")).ToContainTextAsync("快速编辑用的正文。");

        var pageTitle = title + "页面";
        const string pageBody = "层级页面的正文不应成为列表摘要。";
        await OpenBlockEditorAsync(page, "page");
        await FillTitleAsync(page, pageTitle);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync(pageBody);
        await PublishAsync(page);
        await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/content/page/\d+$"));
        await page.GotoAsync("/admin/content/page?q=" + Uri.EscapeDataString(pageTitle));
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-excerpt\b"));
        var pageRow = page.Locator("tr[data-np-row]", new PageLocatorOptions { HasText = pageTitle });
        await Assertions.Expect(pageRow).ToHaveCountAsync(1);
        await Assertions.Expect(pageRow.Locator("[data-np-col-primary]")).Not.ToContainTextAsync(pageBody);
        await CaptureViewportAsync(page, "post-list-mode-netpress", "03-pages-expanded.png");
        await page.GotoAsync("/admin/content/post?q=" + Uri.EscapeDataString(title));
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-excerpt\b"));

        // —— 步骤：快速编辑：行藏起来、编辑行出现、焦点在标题框；回车保存，新的一行淡入，焦点回到它的「快速编辑」 ——
        await row.HoverAsync();
        await row.Locator("[data-np-quick-edit]").ClickAsync();
        var editRow = page.Locator("tr[data-np-inline-row]");
        await Assertions.Expect(editRow).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-np-inline-field=title]")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("[data-np-inline-field=title]")).ToHaveValueAsync(title);
        await page.FillAsync("[data-np-inline-field=title]", title + "（改）");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(editRow).ToHaveCountAsync(0);
        var updated = page.Locator("tr[data-np-row]", new PageLocatorOptions { HasText = title + "（改）" });
        await Assertions.Expect(updated).ToBeVisibleAsync();
        await Assertions.Expect(updated.Locator("[data-np-quick-edit]")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#np-a11y-speak-polite")).ToHaveTextAsync("更改已保存。");
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-excerpt\b"));
        await Assertions.Expect(updated.Locator("[data-np-col-primary]")).ToContainTextAsync("快速编辑用的正文。");
        await CaptureViewportAsync(page, "post-list-mode-netpress", "04-quick-edit-expanded.png");

        // —— 步骤：Esc 收起不保存，焦点回「快速编辑」 ——
        await updated.Locator("[data-np-quick-edit]").ClickAsync();
        await Assertions.Expect(editRow).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(editRow).ToHaveCountAsync(0);
        await Assertions.Expect(updated.Locator("[data-np-quick-edit]")).ToBeFocusedAsync();

        // —— 步骤：批量编辑：勾上 → 批量操作选「编辑」→ 应用：表格顶上展开，左栏列出标题；Esc 收起，焦点回「应用」 ——
        await updated.Locator("input[name=ids]").CheckAsync();
        await page.SelectOptionAsync("#np-bulk-action", "edit");
        await page.ClickAsync("#np-bulk-apply");
        var bulk = page.Locator("tr[data-np-bulk-row]");
        await Assertions.Expect(bulk).ToBeVisibleAsync();
        await Assertions.Expect(bulk.Locator(".pg-inline__ntdel-title")).ToHaveTextAsync([title + "（改）"]);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(bulk).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#np-bulk-apply")).ToBeFocusedAsync();

        // —— 步骤：显示选项：关掉「作者」列，表头与单元格当场藏起来 ——
        await page.ClickAsync(".np-screen-meta-toggle");
        var author = page.Locator("input[data-np-col-toggle][value=author]");
        await Assertions.Expect(author).ToBeVisibleAsync();
        await author.UncheckAsync();
        await Assertions.Expect(page.Locator("thead [data-np-col=author]")).ToBeHiddenAsync();
        // 手机上仅展示标题，展开本行后按「显示选项」列出详情。
        await page.SetViewportSizeAsync(390, 844);
        var details = updated.Locator("[data-np-row-toggle]");
        await Assertions.Expect(updated.Locator("[data-np-col=date]")).ToBeHiddenAsync();
        await details.ClickAsync();
        await Assertions.Expect(updated.Locator("[data-np-col=date]")).ToBeVisibleAsync();
        await Assertions.Expect(updated.Locator("[data-np-col=author]")).ToBeHiddenAsync();
        await details.ClickAsync();
        await page.SetViewportSizeAsync(1440, 900);
        await author.CheckAsync();
        await Assertions.Expect(page.Locator("thead [data-np-col=author]")).ToBeVisibleAsync();
        await page.ClickAsync(".np-screen-meta-toggle");

        // —— 步骤：恢复紧凑视图，刷新后文章摘要消失，页面也同步恢复紧凑 ——
        await ApplyListModeAsync(page, "list", "紧凑视图");
        await page.ReloadAsync();
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-list\b"));
        await Assertions.Expect(updated.Locator("[data-np-col-primary]")).Not.ToContainTextAsync("快速编辑用的正文。");
        await CaptureViewportAsync(page, "post-list-mode-netpress", "05-compact-restored.png");
        await page.GotoAsync("/admin/content/page?q=" + Uri.EscapeDataString(pageTitle));
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-list\b"));
        await Assertions.Expect(pageRow.Locator("[data-np-col-primary]")).Not.ToContainTextAsync(pageBody);
        await page.GotoAsync("/admin/content/post?q=" + Uri.EscapeDataString(title));

        // —— 步骤：移至回收站：标题下「已移动 1 篇文章到回收站。」带「撤销」，地址栏去掉结果参数；撤销后「1 篇文章已从回收站中恢复。」 ——
        await updated.HoverAsync();
        await updated.Locator("button[value^='trash:']").ClickAsync();
        var notice = page.Locator("[data-np-clean-url]");
        await Assertions.Expect(notice).ToContainTextAsync("已移动 1 篇文章到回收站。");
        // 结果参数是脚本在提示出来之后用 replaceState 去掉的：等它去掉再看地址（带 trashed= 的地址也匹配 ?q=）
        await page.WaitForFunctionAsync("() => !location.search.includes('trashed=')");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/content/post\?q="));
        Assert.DoesNotContain("trashed=", page.Url, StringComparison.Ordinal);
        await notice.Locator("button[form=np-undo]").ClickAsync();
        await Assertions.Expect(page.Locator("[data-np-clean-url]")).ToContainTextAsync("1 篇文章已从回收站中恢复。");

        // —— 步骤：命名视图保存已应用的查询与扩展布局；改查询、改布局后，用键盘命令恢复 ——
        var savedName = "E2E 文章视图 " + Guid.NewGuid().ToString("N")[..6];
        var savedQuery = "/admin/content/post?q=" + Uri.EscapeDataString(title)
            + "&status=draft&order=title&term.category=uncategorized&page=1&updated=1";
        await page.GotoAsync(savedQuery);
        await ApplyListModeAsync(page, "excerpt", "扩展视图");
        await Assertions.Expect(updated).ToBeVisibleAsync();
        Assert.Equal(title, System.Web.HttpUtility.ParseQueryString(new Uri(page.Url).Query)["q"]);
        await OpenSavedViewsAsync(page);
        var views = page.Locator("[data-np-saved-list-views]");
        var choices = views.Locator("[data-view-choice]");
        var savedOption = choices.Locator("option", new LocatorLocatorOptions { HasText = savedName });
        await views.Locator("[data-view-name]").FillAsync(savedName);
        await views.Locator("[data-view-save]").ClickAsync();
        await Assertions.Expect(savedOption).ToHaveCountAsync(1);
        await Assertions.Expect(views.Locator("[data-view-status]")).ToHaveTextAsync(new Regex(@"\S"));
        await CaptureViewportAsync(page, "saved-list-views-netpress", "01-saved.png");
        await views.Locator("[data-np-dialog-close]").ClickAsync();
        await ApplyListModeAsync(page, "list", "紧凑视图");
        await page.GotoAsync("/admin/content/post?status=draft&q=另一个查询&order=-title&page=2");
        await OpenSavedViewsAsync(page);
        await choices.SelectOptionAsync(new SelectOptionValue { Label = savedName });
        await views.Locator("[data-view-apply]").ClickAsync();
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\btable-view-excerpt\b"));
        await Assertions.Expect(updated.Locator("[data-np-col-primary]")).ToContainTextAsync("快速编辑用的正文。");
        var restoredQuery = System.Web.HttpUtility.ParseQueryString(new Uri(page.Url).Query);
        Assert.True(restoredQuery.Count == 4, $"恢复后的地址为 {page.Url}");
        Assert.Equal(title, restoredQuery["q"]);
        Assert.Equal("draft", restoredQuery["status"]);
        Assert.Equal("title", restoredQuery["order"]);
        Assert.Equal("uncategorized", restoredQuery["term.category"]);
        await CaptureViewportAsync(page, "saved-list-views-netpress", "02-restored.png");

        // —— 步骤：刷新仍能使用；切到页面与用户列表时，同名视图不跨列表出现；回文章列表删除测试视图 ——
        var restoredUrl = page.Url;
        await page.ReloadAsync();
        await OpenSavedViewsAsync(page);
        await Assertions.Expect(savedOption).ToHaveCountAsync(1);
        await views.Locator("[data-np-dialog-close]").ClickAsync();
        foreach (var otherList in new[] { "/admin/content/page", "/admin/users" })
        {
            await page.GotoAsync(otherList);
            await OpenSavedViewsAsync(page);
            await Assertions.Expect(savedOption).ToHaveCountAsync(0);
            await views.Locator("[data-np-dialog-close]").ClickAsync();
        }
        await page.GotoAsync(restoredUrl);
        await OpenSavedViewsAsync(page);
        await choices.SelectOptionAsync(new SelectOptionValue { Label = savedName });
        await views.Locator("[data-view-delete]").ClickAsync();
        await Assertions.Expect(savedOption).ToHaveCountAsync(0);
        await CaptureViewportAsync(page, "saved-list-views-netpress", "03-deleted.png");
        await views.Locator("[data-np-dialog-close]").ClickAsync();
        await page.ReloadAsync();
        await OpenSavedViewsAsync(page);
        await Assertions.Expect(savedOption).ToHaveCountAsync(0);
        await views.Locator("[data-np-dialog-close]").ClickAsync();
        await ApplyListModeAsync(page, "list", "紧凑视图");
    }

    [Fact]
    public async Task 经典编辑页设密码保护与置顶后前台要先输密码_固定链接经服务端变干净()
    {
        Ready();
        var title = "E2E password " + Guid.NewGuid().ToString("N")[..6];
        const string password = "qiutian2026";
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);

        // —— 步骤：经典编辑页写一篇，在「发布」框的「可见性」里选「密码保护」填密码（同 WordPress：选密码保护会去掉置顶，所以置顶后面用快速编辑加） ——
        await using var classicEditor = await ClassicEditorScope.OpenAsync(page.Context, defaultToClassic: true, allowSwitching: false);
        await page.GotoAsync("/admin/content/post/new");
        await page.FillAsync("#np-edit-title", title);
        await page.ClickAsync("[data-np-classic-mode=html]");
        await page.FillAsync("#np-edit-content", "密码保护的正文。");
        var visibility = page.Locator("details[data-np-misc-visibility]");
        var label = page.Locator(".pg-misc:has(details[data-np-misc-visibility]) [data-np-misc-label]");
        await visibility.Locator("summary").ClickAsync();
        await visibility.Locator("input[name=visibility][value=password]").CheckAsync();
        await Assertions.Expect(page.Locator("[data-np-visibility-sticky]")).ToBeHiddenAsync();
        await page.FillAsync("#np-edit-password", password);
        await visibility.Locator("[data-np-misc-ok]").ClickAsync();
        await Assertions.Expect(label).ToHaveTextAsync("密码保护");
        await page.ClickAsync("[data-np-publish-primary]");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/content/post/\d+$"));
        await Assertions.Expect(label).ToHaveTextAsync("密码保护");
        var permalink = await page.Locator("[data-np-slug] a").First.GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(permalink), "没有拿到固定链接。");
        var postId = ContentIdOf(page.Url);

        // —— 步骤：列表：标题后面「— 密码保护」；快速编辑再勾上「置顶这篇文章」→「— 密码保护, 置顶」 ——
        var listUrl = "/admin/content/post?q=" + Uri.EscapeDataString(title);
        await page.GotoAsync(listUrl);
        var row = page.Locator(FormattableString.Invariant($"tr[data-np-row='{postId}']"));
        await Assertions.Expect(row.Locator(".np-cell-state")).ToHaveTextAsync("— 密码保护");
        await row.HoverAsync();
        await row.Locator("[data-np-quick-edit]").ClickAsync();
        await Assertions.Expect(page.Locator("[data-np-inline-field=password]")).ToHaveValueAsync(password);
        var sticky = page.Locator("[data-np-inline-sticky]");
        try
        {
            await sticky.CheckAsync();
            await page.ClickAsync("[data-np-inline-save]");
            await Assertions.Expect(page.Locator("tr[data-np-inline-row]")).ToHaveCountAsync(0);
            await Assertions.Expect(row.Locator(".np-cell-state")).ToHaveTextAsync("— 密码保护, 置顶");

            // —— 步骤：前台：访客先看到密码表单，输对了才看到正文 ——
            await using var guest = await VisitAsync();
            guest.Page.SetDefaultTimeout(Timeout);
            await guest.Page.GotoAsync(permalink!);
            var form = guest.Page.Locator(".post-password-form");
            await Assertions.Expect(form).ToBeVisibleAsync();
            await Assertions.Expect(guest.Page.Locator("body")).Not.ToContainTextAsync("密码保护的正文。");
            await form.Locator("input[name=password]").FillAsync(password);
            await form.Locator("input[type=submit]").ClickAsync();
            await Assertions.Expect(guest.Page.Locator("body")).ToContainTextAsync("密码保护的正文。");
            await Assertions.Expect(guest.Page.Locator(".post-password-form")).ToHaveCountAsync(0);
        }
        finally
        {
            // 仅清除本篇文章的置顶，保留密码保护与发布状态。
            await page.GotoAsync(listUrl);
            await row.HoverAsync();
            await row.Locator("[data-np-quick-edit]").ClickAsync();
            await sticky.UncheckAsync();
            await page.ClickAsync("[data-np-inline-save]");
            await Assertions.Expect(page.Locator("tr[data-np-inline-row]")).ToHaveCountAsync(0);
            await Assertions.Expect(row.Locator(".np-cell-state")).ToHaveTextAsync("— 密码保护");
        }

        // —— 步骤：新建：标题框失焦后按标题问一次固定链接，那一行才露出来 ——
        var slugTitle = "E2E 别名 " + Guid.NewGuid().ToString("N")[..6];
        await page.GotoAsync("/admin/content/post/new");
        var slugRow = page.Locator("[data-np-slug]");
        await Assertions.Expect(slugRow).ToBeHiddenAsync();
        await page.FillAsync("#np-edit-title", slugTitle);
        await page.Locator("#np-edit-title").BlurAsync();
        await Assertions.Expect(slugRow).ToBeVisibleAsync();

        // —— 步骤：保存草稿，再改别名：「确定」后输入框与显示态都是干净的别名，焦点回「编辑」 ——
        await page.ClickAsync("[data-np-publish-save]");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/content/post/\d+$"));
        await page.ClickAsync("[data-np-slug-edit]");
        await page.FillAsync("#np-edit-slug", "My Slug Test");
        await page.ClickAsync("[data-np-slug-ok]");
        await Assertions.Expect(page.Locator("[data-np-slug-text]")).ToHaveTextAsync("my-slug-test");
        await Assertions.Expect(page.Locator("#np-edit-slug")).ToHaveValueAsync("my-slug-test");
        await Assertions.Expect(page.Locator("[data-np-slug-edit]")).ToBeFocusedAsync();
    }

    /// <summary>通过真实显示选项表单应用文章与页面共用的查看模式。</summary>
    private static async Task ApplyListModeAsync(IPage page, string mode, string label)
    {
        await page.ClickAsync(".np-screen-meta-toggle");
        var form = page.Locator(".np-screen-meta__form");
        await Assertions.Expect(form.Locator("legend").Filter(new LocatorFilterOptions { HasText = "查看模式" })).ToBeVisibleAsync();
        var radio = form.GetByRole(AriaRole.Radio, new LocatorGetByRoleOptions { Name = label, Exact = true });
        await Assertions.Expect(radio).ToHaveAttributeAsync("name", "mode");
        await Assertions.Expect(radio).ToHaveValueAsync(mode);
        await radio.CheckAsync();
        await form.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("[data-np-list-table]")).ToHaveClassAsync(new Regex(@"\btable-view-" + mode + @"\b"));
    }
}
