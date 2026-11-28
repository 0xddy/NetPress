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
    public async Task 列表与顶栏首次新建文章_等待区块定义时显示加载状态_往返后编辑器仍可用()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        const string newPost = "/admin/posts/new";
        var listLink = page.Locator($".np-page-head__actions a[href='{newPost}']");
        var topbarLink = page.Locator($"#np-adminbar a.np-ab__link[href='{newPost}']");
        var loading = page.Locator("[data-np-editor-loading]");
        var title = page.Locator(".npe-post-title");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/v1/blocks", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });

        await page.GotoAsync("/admin/posts");
        await page.Locator("html.np-js").WaitForAsync();
        try
        {
            await listLink.ClickAsync();
            await ExpectVisibleAsync(loading);
            await Assertions.Expect(title).ToHaveCountAsync(0);
        }
        finally
        {
            release.TrySetResult();
        }

        await ExpectVisibleAsync(title);
        await Assertions.Expect(loading).ToHaveCountAsync(0);

        await page.GoBackAsync(new() { WaitUntil = WaitUntilState.Commit });
        await ExpectVisibleAsync(listLink);
        await page.GoForwardAsync(new() { WaitUntil = WaitUntilState.Commit });
        await ExpectVisibleAsync(title);

        await page.GoBackAsync(new() { WaitUntil = WaitUntilState.Commit });
        await topbarLink.ClickAsync();
        await ExpectVisibleAsync(title);
        await Assertions.Expect(loading).ToHaveCountAsync(0);

        // D6-ARCH-03：目录请求失败时可写编辑器必须 fail-closed 展示报错，不得静默退回内置目录。
        await page.UnrouteAsync("**/api/v1/blocks");
        var failOnce = true;
        await page.RouteAsync("**/api/v1/blocks", async route =>
        {
            if (failOnce)
            {
                failOnce = false;
                await route.FulfillAsync(new() { Status = 503, ContentType = "application/json", Body = """{"detail":"catalog unavailable"}""" });
                return;
            }
            await route.ContinueAsync();
        });
        await page.GotoAsync(newPost);
        await ExpectVisibleAsync(page.Locator(".npe-app-error"));
        await Assertions.Expect(title).ToHaveCountAsync(0);
    }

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

        // 经典编辑器默认停用，从文章列表点「写文章」直接进入区块编辑器。
        await page.GotoAsync("/admin/posts");
        await page.Locator(".np-page-head__actions a[href='/admin/posts/new']").ClickAsync();
        await PrepareBlockEditorAsync(page);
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
        // 共享站点已有无别名文章时，服务端会为缺省建议加上查重后缀。
        var untitled = new Regex(@"^untitled(?:-(?:[2-9]|[1-9][0-9]+))?$");
        await Assertions.Expect(slugButton).ToHaveTextAsync(untitled);
        await slugButton.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "别名" });
        var slugInput = dialog.GetByRole(AriaRole.Textbox, new() { Name = "别名" });
        await Assertions.Expect(slugInput).ToHaveValueAsync(untitled);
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
        await using var classicEditor = await ClassicEditorScope.OpenAsync(page.Context, defaultToClassic: false, allowSwitching: true);
        await page.GotoAsync($"/admin/posts/{postId}?editor=classic");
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
        await CheckClassicMediaPickerAfterEnhancedNavAsync(page, postId);
        await page.GotoAsync($"/admin/posts/{postId}?editor=block");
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
            await page.GotoAsync("/admin/posts/new?editor=classic");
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
        // 尚无 ID 的新稿只在本地重命名，两个回收站入口都不出现。
        var writes = new List<IRequest>();
        page.Request += (_, request) =>
        {
            if (request.Method is "POST" or "PUT" or "DELETE" && request.Url.Contains("/api/v1/content/post", StringComparison.Ordinal))
                writes.Add(request);
        };
        var cardActions = page.Locator(".npe-post-card .npe-c-dropdown > button");
        async Task<ILocator> OpenActionAsync(string name)
        {
            await cardActions.ClickAsync();
            await page.GetByRole(AriaRole.Menuitem, new() { Name = name, Exact = true }).ClickAsync();
            var action = page.GetByRole(AriaRole.Dialog, new() { Name = name, Exact = true });
            await Assertions.Expect(action).ToBeVisibleAsync();
            return action;
        }
        await Assertions.Expect(page.Locator(".npe-post-trash")).ToHaveCountAsync(0);
        await cardActions.ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitem, new() { Name = "移至回收站", Exact = true })).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重命名", Exact = true }).ClickAsync();
        var rename = page.GetByRole(AriaRole.Dialog, new() { Name = "重命名", Exact = true });
        await rename.GetByRole(AriaRole.Textbox, new() { Name = "显示名称" }).FillAsync("本地新稿");
        await rename.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
        await Assertions.Expect(rename).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync("本地新稿");
        Assert.Empty(writes);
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
        Assert.Matches(@"/admin/posts/\d+$", page.Url);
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

        // 已存文章的取消不写入，保存则从 REST 和重开页面双向核对。
        writes.Clear();
        await cardActions.ClickAsync();
        await CaptureViewportAsync(page, "post-status-actions-netpress", "card.png");
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重命名", Exact = true }).PressAsync("Escape");
        rename = await OpenActionAsync("重命名");
        var displayName = rename.GetByRole(AriaRole.Textbox, new() { Name = "显示名称" });
        await Assertions.Expect(displayName).ToBeFocusedAsync();
        await Assertions.Expect(displayName).ToHaveValueAsync("编辑器往返");
        await displayName.FillAsync("取消的名称");
        await CaptureViewportAsync(page, "post-status-actions-netpress", "rename.png");
        await rename.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(rename).ToBeHiddenAsync();
        await Assertions.Expect(cardActions).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync("编辑器往返");
        Assert.Empty(writes);
        rename = await OpenActionAsync("重命名");
        await displayName.FillAsync("文章卡重命名已保存");
        await rename.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
        await Assertions.Expect(rename).ToBeHiddenAsync();
        using (var renamed = JsonDocument.Parse(await FetchContentAsync(page, id)))
            Assert.Equal("文章卡重命名已保存", renamed.RootElement.GetProperty("title").GetString());
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync("文章卡重命名已保存");

        // 两种确认分别核对尺寸、初始焦点和取消回焦；确认只提交状态与版本，脏正文和题名不能被带走。
        var savedBody = await FetchBodyAsync(page, id);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            writes.Clear();
            var bottom = page.GetByRole(AriaRole.Button, new() { Name = "移动至回收站", Exact = true });
            var actionName = attempt == 0 ? "移至回收站" : "移动至回收站";
            async Task<ILocator> OpenTrashAsync()
            {
                if (attempt == 0)
                    return await OpenActionAsync(actionName);
                await bottom.ClickAsync();
                return page.GetByRole(AriaRole.Dialog, new() { Name = actionName, Exact = true });
            }
            for (var cancel = 0; cancel < 2; cancel++)
            {
                var trash = await OpenTrashAsync();
                await Assertions.Expect(attempt == 0 ? trash.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }) : trash).ToBeFocusedAsync();
                await Assertions.Expect(trash.Locator(".npe-c-modal__header")).ToHaveCountAsync(0);
                Assert.Equal(attempt == 0 ? 504 : 400, await trash.EvaluateAsync<int>("el => el.offsetWidth"));
                await CaptureViewportAsync(page, "post-status-actions-netpress", attempt == 0 ? "card-trash.png" : "trash.png");
                if (cancel == 0)
                    await trash.PressAsync("Escape");
                else
                    await trash.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
                await Assertions.Expect(trash).ToBeHiddenAsync();
                await Assertions.Expect(attempt == 0 ? cardActions : bottom).ToBeFocusedAsync();
                Assert.Empty(writes);
            }
            await FillTitleAsync(page, "不应随回收站保存的题名");
            await canvas.ClickAsync();
            await MoveEditorCaretAsync(page, "End");
            await page.Keyboard.TypeAsync("不应随回收站保存的正文");
            await page.GetByRole(AriaRole.Tab, new() { Name = "文章", Exact = true }).ClickAsync();
            using var beforeTrash = JsonDocument.Parse(await FetchContentAsync(page, id));
            var confirm = await OpenTrashAsync();
            await confirm.GetByRole(AriaRole.Button, new() { Name = actionName, Exact = true }).ClickAsync();
            await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/posts$"));
            var request = Assert.Single(writes);
            Assert.Equal("PUT", request.Method);
            using var payload = JsonDocument.Parse(request.PostData!);
            Assert.Equal(new[] { "status", "version" }, payload.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal("trashed", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(beforeTrash.RootElement.GetProperty("version").GetInt64(), payload.RootElement.GetProperty("version").GetInt64());
            using var trashed = JsonDocument.Parse(await FetchContentAsync(page, id));
            Assert.Equal("trashed", trashed.RootElement.GetProperty("status").GetString());
            Assert.Equal("文章卡重命名已保存", trashed.RootElement.GetProperty("title").GetString());
            Assert.Equal(savedBody, trashed.RootElement.GetProperty("body").GetRawText());
            if (attempt == 0)
            {
                await page.GotoAsync("/admin/posts?status=trashed");
                await page.Locator($"#post-{id}").HoverAsync();
                await page.Locator($"button[value='restore:{id}']").ClickAsync();
                await page.WaitForLoadStateAsync();
                using var restored = JsonDocument.Parse(await FetchContentAsync(page, id));
                Assert.Equal("draft", restored.RootElement.GetProperty("status").GetString());
                await page.GotoAsync($"/admin/posts/{id}?editor=block");
                await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync("文章卡重命名已保存");
            }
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
        var json = await code.InputValueAsync();
        Assert.Matches(new Regex("\"type\": \"core/list\""), json);

        // D6-BUG-08：代码模式应用合法 JSON 后退出，历史记录保留且可撤销回改前正文。
        await code.FillAsync(json.Replace("引用", "代码模式改动", StringComparison.Ordinal));
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > blockquote")).ToContainTextAsync("代码模式改动");
        await page.GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > blockquote")).ToContainTextAsync("引用");
    }

    private static async Task CheckClassicMediaPickerAfterEnhancedNavAsync(IPage page, long postId)
    {
        var pageErrors = new List<string>();
        void OnPageError(object? _, string error) => pageErrors.Add(error);
        page.PageError += OnPageError;
        try
        {
            var pick = page.Locator("[data-np-media-field] [data-np-media-when=\"empty\"] [data-np-media-pick]").First;
            var picker = page.Locator("dialog.np-picker");
            await pick.ScrollIntoViewIfNeededAsync();
            await pick.ClickAsync();
            await ExpectVisibleAsync(picker);
            Assert.Equal("none", await picker.EvaluateAsync<string>("el => getComputedStyle(el).boxShadow"));

            var uploadTab = picker.Locator("#np-picker-tab-upload");
            var libraryTab = picker.Locator("#np-picker-tab-library");
            // 桌面鼠标按下（pointerdown）即切换，无需等待松手后的 click。
            var uploadBox = await uploadTab.BoundingBoxAsync();
            Assert.NotNull(uploadBox);
            await page.Mouse.MoveAsync(uploadBox.X + (uploadBox.Width / 2), uploadBox.Y + (uploadBox.Height / 2));
            await page.Mouse.DownAsync();
            await Assertions.Expect(uploadTab).ToHaveAttributeAsync("aria-selected", "true");
            await Assertions.Expect(picker.Locator("#np-picker-panel-upload")).Not.ToHaveClassAsync(new Regex(@"\bis-hidden\b"));
            await page.Mouse.UpAsync();
            await Assertions.Expect(uploadTab).ToHaveAttributeAsync("aria-selected", "true");
            await libraryTab.ClickAsync();
            await Assertions.Expect(libraryTab).ToHaveAttributeAsync("aria-selected", "true");
            await picker.Locator(".np-picker__close").ClickAsync();
            await Assertions.Expect(picker).ToBeHiddenAsync();

            // 经 Blazor 增强导航离开并回到经典编辑页后，脱离文档的旧 dialog 必须自动重建，再次打开不报 InvalidStateError。
            async Task EnhancedNavigateAsync(string url) => await page.EvaluateAsync(
                """
                url => new Promise((resolve, reject) => {
                  const blazor = window.Blazor;
                  if (!blazor?.navigateTo || !blazor?.addEventListener) {
                    reject(new Error('Blazor enhanced navigation unavailable'));
                    return;
                  }
                  const timer = setTimeout(() => {
                    blazor.removeEventListener?.('enhancedload', done);
                    reject(new Error('enhancedload timeout: ' + url));
                  }, 10000);
                  function done() {
                    clearTimeout(timer);
                    blazor.removeEventListener?.('enhancedload', done);
                    resolve(true);
                  }
                  blazor.addEventListener('enhancedload', done);
                  blazor.navigateTo(url);
                })
                """,
                url);

            await page.EvaluateAsync("() => { window.__npPickerEnhancedMarker = 1; }");
            await EnhancedNavigateAsync("/admin/posts");
            await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/posts$"));
            await Assertions.Expect(picker).ToHaveCountAsync(0);
            await EnhancedNavigateAsync($"/admin/posts/{postId}?editor=classic");
            await Assertions.Expect(page).ToHaveURLAsync(new Regex($@"/admin/posts/{postId}\?editor=classic$"));
            await pick.WaitForAsync();
            Assert.Equal(1, await page.EvaluateAsync<int>("() => window.__npPickerEnhancedMarker ?? 0"));

            await pick.ScrollIntoViewIfNeededAsync();
            await pick.ClickAsync();
            await ExpectVisibleAsync(picker);
            await picker.Locator(".np-picker__close").ClickAsync();
            await Assertions.Expect(picker).ToBeHiddenAsync();

            // 经典编辑器特色图片框未设时同时展示 URL 与图片描述输入框、换行右对齐「确定」与「从媒体库中选择」，输入过程不提前加载；
            // 点「确定」后隐藏全部输入区仅留静态预览与红色「移除特色图片」，移除后清空并恢复空态。
            var emptyArea = page.Locator("#postimagediv [data-np-media-when=\"empty\"]").First;
            var urlInput = emptyArea.Locator("[data-np-media-url]");
            var altInput = emptyArea.Locator("[data-np-media-alt]");
            var applyBtn = emptyArea.Locator("[data-np-media-url-apply]");
            var thumb = page.Locator("#postimagediv [data-np-media-thumb]").First;
            var clearLink = page.Locator("#postimagediv [data-np-media-clear]").First;
            await Assertions.Expect(pick).ToHaveTextAsync("从媒体库中选择");
            await Assertions.Expect(urlInput).ToBeVisibleAsync();
            await Assertions.Expect(altInput).ToBeVisibleAsync();
            await Assertions.Expect(altInput).ToHaveAttributeAsync("placeholder", "图片描述");
            await Assertions.Expect(applyBtn).ToHaveTextAsync("确定");
            await Assertions.Expect(page.Locator("#postimagediv")).Not.ToContainTextAsync("点击图片来修改或更新");
            await urlInput.FillAsync("https://example.test/featured.png");
            await altInput.FillAsync("文章封面示例");
            await Assertions.Expect(emptyArea).ToBeVisibleAsync();
            await Assertions.Expect(thumb.Locator("img")).ToHaveCountAsync(0);
            await applyBtn.ClickAsync();
            await Assertions.Expect(emptyArea).ToBeHiddenAsync();
            await Assertions.Expect(thumb).ToBeVisibleAsync();
            await Assertions.Expect(thumb.Locator("img")).ToHaveAttributeAsync("src", "https://example.test/featured.png");
            await Assertions.Expect(thumb.Locator("img")).ToHaveAttributeAsync("alt", "文章封面示例");
            await Assertions.Expect(clearLink).ToBeVisibleAsync();
            await clearLink.ClickAsync();
            await Assertions.Expect(emptyArea).ToBeVisibleAsync();
            await Assertions.Expect(urlInput).ToHaveValueAsync("");
            await Assertions.Expect(altInput).ToHaveValueAsync("");
            await Assertions.Expect(thumb.Locator("img")).ToHaveCountAsync(0);

            // 从媒体库上传并选取非正方形图片（2:1）：预览必须保持原图比例，不能退化成 150×150 正方形裁切缩略图。
            await pick.ClickAsync();
            await ExpectVisibleAsync(picker);
            await picker.Locator("#np-picker-tab-upload").ClickAsync();
            await picker.Locator("#np-picker-file").SetInputFilesAsync(new FilePayload
            {
                Name = $"featured-wide-{Guid.NewGuid():N}.png",
                MimeType = "image/png",
                Buffer = TestImage.Png(360, 180, (0x2F, 0x5F, 0xD0)),
            });
            var confirmPick = picker.GetByRole(AriaRole.Button, new() { Name = "设置特色图片", Exact = true });
            await Assertions.Expect(confirmPick).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = Timeout });
            await confirmPick.ClickAsync();
            await Assertions.Expect(picker).ToBeHiddenAsync();
            await Assertions.Expect(emptyArea).ToBeHiddenAsync();
            var pickedImg = thumb.Locator("img");
            await Assertions.Expect(pickedImg).ToBeVisibleAsync();
            await Assertions.Expect(pickedImg).ToHaveJSPropertyAsync("complete", true);
            var dims = await pickedImg.EvaluateAsync<int[]>("el => [el.naturalWidth, el.naturalHeight]");
            Assert.Equal([360, 180], dims);
            var rendered = await pickedImg.BoundingBoxAsync();
            Assert.NotNull(rendered);
            Assert.True(rendered.Width > rendered.Height * 1.8f, $"预期保持 2:1 宽图比例，实际渲染 {rendered.Width}x{rendered.Height}");
            await clearLink.ClickAsync();
            await Assertions.Expect(emptyArea).ToBeVisibleAsync();
            Assert.Empty(pageErrors);
        }
        finally
        {
            page.PageError -= OnPageError;
        }
    }
}
