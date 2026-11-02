using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 编辑器接进 P05（38 第 4 周），登录一次连着走：在真正的内容编辑页里打字（含中文输入法合成）、保存草稿、重新打开还在；
/// 再新开一篇，Markdown 粘贴成区块。43 起外壳照 WordPress 重做：标题是画布里的 contenteditable、
/// 保存走 REST（不刷新页面），正文的区块树从 REST 与「代码编辑器」看。
/// </summary>
public sealed class EditorFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 新建文章默认当前作者_发布自动别名_保存手工别名()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await page.SetViewportSizeAsync(1440, 900);
        var me = await page.EvaluateAsync<JsonElement>("async () => (await fetch('/api/v1/me')).json()");
        var authorName = me.GetProperty("displayName").GetString();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var title = $"Editor Defaults {suffix}";
        var slug = $"editor-defaults-{suffix}";

        // 从文章列表点「写文章」，在默认的经典编辑器里切到区块编辑器。
        await page.GotoAsync("/admin/content/post");
        await page.Locator(".np-page-head__actions a[href='/admin/content/post/new']").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "切换到区块编辑器" }).ClickAsync();
        var formatButton = page.GetByRole(AriaRole.Button, new() { Name = "更改格式：标准" });
        await formatButton.ClickAsync();
        var quote = page.GetByRole(AriaRole.Radio, new() { Name = "引语", Exact = true });
        await quote.CheckAsync();
        await Assertions.Expect(quote).ToBeCheckedAsync();
        await CaptureViewportAsync(page, "post-formats", "block-quote.png");
        await quote.PressAsync("Escape");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "更改格式：引语" })).ToBeFocusedAsync();
        await ExpectVisibleAsync(page.GetByRole(AriaRole.Button, new() { Name = $"更改作者：{authorName}", Exact = true }));
        var slugButton = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^更改链接：") });
        await Assertions.Expect(slugButton).ToHaveTextAsync("untitled");
        await slugButton.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "别名" });
        var slugInput = dialog.GetByRole(AriaRole.Textbox, new() { Name = "别名" });
        await Assertions.Expect(slugInput).ToHaveValueAsync("untitled");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "关闭" }).ClickAsync();
        await FillTitleAsync(page, title);
        await Assertions.Expect(slugButton).ToHaveTextAsync(slug);
        await PublishAsync(page);
        using var published = JsonDocument.Parse(await FetchContentAsync(page, ContentIdOf(page.Url)));
        Assert.Equal("published", published.RootElement.GetProperty("status").GetString());
        Assert.Equal("quote", published.RootElement.GetProperty("format").GetString());
        Assert.Equal(me.GetProperty("id").GetInt64(), published.RootElement.GetProperty("authorId").GetInt64());
        Assert.Equal(slug, published.RootElement.GetProperty("slug").GetString());

        // 两套编辑器共享同一条形式关系。经典编辑器改选时，直到更新文章才落库。
        var postId = ContentIdOf(page.Url);
        await page.GotoAsync($"/admin/content/post/{postId}?editor=classic");
        var classic = page.Locator("#formatdiv");
        var quoteClassic = classic.GetByRole(AriaRole.Radio, new() { Name = "引语", Exact = true });
        if (!await quoteClassic.IsVisibleAsync())
            await classic.Locator("[data-np-postbox-toggle]").ClickAsync();
        await Assertions.Expect(quoteClassic).ToBeCheckedAsync();
        await CaptureViewportAsync(page, "post-formats", "classic-quote.png");
        await classic.GetByRole(AriaRole.Radio, new() { Name = "标准", Exact = true }).CheckAsync();
        using (var beforeUpdate = JsonDocument.Parse(await FetchContentAsync(page, postId)))
            Assert.Equal("quote", beforeUpdate.RootElement.GetProperty("format").GetString());
        await page.Locator("[data-np-publish-primary]").ClickAsync();
        await page.WaitForLoadStateAsync();
        using (var afterUpdate = JsonDocument.Parse(await FetchContentAsync(page, postId)))
            Assert.Equal("standard", afterUpdate.RootElement.GetProperty("format").GetString());
        await page.GotoAsync($"/admin/content/post/{postId}?editor=block");
        await Assertions.Expect(formatButton).ToBeVisibleAsync();

        await page.GotoAsync("/admin/settings/writing");
        var setting = page.GetByLabel("默认文章形式", new() { Exact = true });
        var previous = await setting.InputValueAsync();
        try
        {
            await setting.SelectOptionAsync("audio");
            await page.GetByRole(AriaRole.Button, new() { Name = "保存更改" }).ClickAsync();
            await page.ReloadAsync();
            await Assertions.Expect(setting).ToHaveValueAsync("audio");
            await CaptureViewportAsync(page, "post-formats", "writing-settings.png");
            await page.GotoAsync("/admin/content/post/new?editor=classic");
            await Assertions.Expect(page.Locator("#post-format-audio")).ToBeCheckedAsync();
            using (var existing = JsonDocument.Parse(await FetchContentAsync(page, postId)))
                Assert.Equal("standard", existing.RootElement.GetProperty("format").GetString());
            // 同名新稿的建议要避开已发布文章。手工改过后，再改标题也应保留手工值。
            await OpenBlockEditorAsync(page);
            await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "更改格式：音频" })).ToBeVisibleAsync();
            await FillTitleAsync(page, title);
            await Assertions.Expect(slugButton).ToHaveTextAsync(slug + "-2");
            await slugButton.ClickAsync();
            var customSlug = $"manual-{suffix}";
            await slugInput.FillAsync(customSlug);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "关闭" }).ClickAsync();
            await FillTitleAsync(page, title + " Revised");
            await Assertions.Expect(slugButton).ToHaveTextAsync(customSlug);
            await SaveDraftAsync(page);
            using var draft = JsonDocument.Parse(await FetchContentAsync(page, ContentIdOf(page.Url)));
            Assert.Equal(customSlug, draft.RootElement.GetProperty("slug").GetString());
            Assert.Equal("audio", draft.RootElement.GetProperty("format").GetString());
        }
        finally
        {
            await page.GotoAsync("/admin/settings/writing");
            await setting.SelectOptionAsync(previous);
            await page.GetByRole(AriaRole.Button, new() { Name = "保存更改" }).ClickAsync();
        }
    }

    [Fact]
    public async Task 编辑器里打的字保存后重新打开还在_粘贴Markdown变成区块()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "编辑器往返");

        // —— 步骤：空文档：唯一的空段落带占位；打字、输入法合成「nihao」后落字「你好」，文档概览的区块数跟着变 ——
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-empty")).ToHaveAttributeAsync("data-placeholder", "输入 / 来选择一个区块");

        await canvas.ClickAsync();
        await page.Keyboard.TypeAsync("## 第一节");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("正文第一段。");

        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "nihao", ["selectionStart"] = 5, ["selectionEnd"] = 5 });
        await cdp.SendAsync("Input.insertText", new Dictionary<string, object> { ["text"] = "你好" });

        // 区块数搬到了左次栏的「文档概览」（列表视图一行一个顶层区块）
        await page.ClickAsync(".npe-header__overview-toggle");
        await ExpectVisibleAsync(page.Locator(".npe-lv table[role=treegrid]"));
        await Assertions.Expect(page.Locator(".npe-lv tr[role=row]")).ToHaveCountAsync(2, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        await page.ClickAsync(".npe-header__overview-toggle");

        // —— 步骤：保存草稿 ——
        await SaveDraftAsync(page);
        Assert.Matches(@"/admin/content/post/\d+$", page.Url);
        var id = ContentIdOf(page.Url);

        // —— 步骤：重新打开：标题与段落都在，输入法的字在；REST 取回来的是服务端存下的区块树 ——
        await page.ReloadAsync();
        await ExpectVisibleAsync(canvas);
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync("编辑器往返");
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("第一节");
        await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveTextAsync("正文第一段。你好");
        using (var body = System.Text.Json.JsonDocument.Parse(await FetchBodyAsync(page, id)))
        {
            var blocks = body.RootElement.GetProperty("blocks");
            Assert.Equal("core/heading", blocks[0].GetProperty("type").GetString());
            Assert.Equal("core/paragraph", blocks[1].GetProperty("type").GetString());
            Assert.Contains("正文第一段。你好", blocks[1].GetProperty("attrs").GetProperty("text").GetString(), StringComparison.Ordinal);
        }

        // —— 步骤：新开一篇，往画布派一个带 text/plain 的粘贴事件（无头浏览器没有系统剪贴板）：Markdown 变成区块 ——
        await OpenBlockEditorAsync(page);
        await canvas.ClickAsync();

        await page.EvaluateAsync("""
            () => {
              const target = document.querySelector('.npe-doc');
              const data = new DataTransfer();
              data.setData('text/plain', '## 标题\n\n- 一\n- 二\n\n> 引用');
              target.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
            }
            """);

        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("标题", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".npe-doc > ul > li")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".npe-doc > blockquote")).ToContainTextAsync("引用");

        // 还没保存：从「⋮ → 代码编辑器」看编辑器手头的那棵树（新外壳里没有隐藏字段了）
        await page.ClickAsync(".npe-more-menu button");
        await page.Locator("[role=menu] [role^=menuitem]", new PageLocatorOptions { HasText = "代码编辑器" }).ClickAsync();
        var code = page.Locator(".npe-code-editor__body");
        await ExpectVisibleAsync(code);
        Assert.Matches(new Regex("\"type\": \"core/list\""), await code.InputValueAsync());
    }
}
