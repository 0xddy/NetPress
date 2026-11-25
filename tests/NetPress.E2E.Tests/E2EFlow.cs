using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程用例的共同部分：门控（没设 <c>NETPRESS_E2E=1</c> 就跳过）、登录一个后台会话、发一篇文章，
/// 以及区块编辑器新外壳（照 WordPress 的 <c>.npe-app</c>）的几个常用步骤（打开、写标题、保存草稿、发布、取固定链接）。
/// 每条用例开一个独立的浏览器上下文，互不共享 cookie；集合内串行，所以站点状态在用例之间是干净的
/// （改了全局状态的用例——换主题、装插件——自己在结尾恢复）。
/// </summary>
[Collection(E2ESuite.Name)]
public abstract partial class E2EFlow(HostFixture host)
{
    /// <summary>断言的统一超时（毫秒）：宿主第一次编译 Razor、重建 Shell 会慢一点。</summary>
    protected const float Timeout = 30_000;

    /// <summary>用当前作者会话上传真实 PNG，返回用于编辑和重开核对的媒体响应。</summary>
    protected static Task<JsonElement> UploadEditorImageAsync(IPage page, string title, string? alt = null, string? caption = null, string? description = null) =>
        page.EvaluateAsync<JsonElement>(
            """
            async ({ base64, fields }) => {
              const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const form = new FormData();
              form.append('file', new Blob([Uint8Array.from(atob(base64), c => c.charCodeAt(0))], { type: 'image/png' }), fields.title + '.png');
              for (const [name, value] of Object.entries(fields)) if (value != null) form.append(name, value);
              const response = await fetch(ctx.apiBase + '/media', {
                method: 'POST', headers: { [ctx.csrf.header]: ctx.csrf.token }, body: form
              });
              if (response.status !== 201) throw new Error('上传媒体失败 ' + response.status + ' ' + await response.text());
              return response.json();
            }
            """,
            new { base64 = Convert.ToBase64String(TestImage.Png(64, 48, (40, 80, 120))), fields = new { title, alt, caption, description } });

    /// <summary>夹具：站点与浏览器。</summary>
    protected HostFixture Host { get; } = host;

    /// <summary>门控 + 夹具就绪检查，每条用例第一句。</summary>
    protected void Ready()
    {
        Assert.SkipUnless(HostFixture.Enabled, HostFixture.GateMessage);
        Host.EnsureReady();
    }

    /// <summary>开一个新上下文并登录后台。</summary>
    /// <param name="options">可选设备配置；省略时保持桌面上下文。</param>
    /// <returns>会话（用完 <c>await using</c> 关掉）。</returns>
    protected async Task<AdminSession> SignInAsync(BrowserNewContextOptions? options = null)
    {
        var context = await Host.NewContextAsync(options);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/login");
        await page.FillAsync("#login-user", HostFixture.AdminUser);
        await page.FillAsync("#login-pass", HostFixture.AdminPassword);
        await page.ClickAsync(".pg-auth__form button[type=submit]");
        await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("仪表盘", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        return new AdminSession(context, page);
    }

    /// <summary>开一个新上下文当前台访客（没有后台 cookie，所以留的评论要审核）。</summary>
    /// <returns>访客上下文。</returns>
    protected async Task<GuestSession> VisitAsync()
    {
        var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        return new GuestSession(context, page);
    }

    /// <summary>保留验收时的视口，减少动效不影响截图。</summary>
    protected static async Task CaptureViewportAsync(IPage page, string group, string fileName)
    {
        var directory = Path.Combine(RepoPaths.Artifacts, group);
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, fileName), Animations = ScreenshotAnimations.Disabled, Caret = ScreenshotCaret.Initial });
    }

    /// <summary>用键盘打开命令面板并执行「已保存的视图」，返回当前列表的真实对话框。</summary>
    protected static async Task<ILocator> OpenSavedViewsAsync(IPage page)
    {
        // 表单导航后，服务器输出的列表已可见，快捷键要等本页行为层注册完成。
        await page.Locator("html.np-js").WaitForAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+k");
        await page.Locator("[data-np-cmdk-input]").FillAsync("已保存的视图");
        await Assertions.Expect(page.Locator("[data-np-cmdk-list] [data-np-cmdk-id='netpress:saved-list-views']")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Enter");
        var dialog = page.Locator("[data-np-saved-list-views]");
        await Assertions.Expect(dialog).ToBeVisibleAsync();
        return dialog;
    }

    /// <summary>编辑页地址的匹配式（末尾是内容 ID）。</summary>
    /// <returns>匹配式。</returns>
    [GeneratedRegex(@"/admin/(?:posts|pages|patterns|content/[a-z0-9-]+)/(\d+)(?:$|[?#])")]
    protected static partial Regex EditUrl();

    /// <summary>打开新建的区块编辑页，完成空白内容的编辑准备。</summary>
    /// <param name="page">已登录的页面。</param>
    /// <param name="type">内容类型（缺省 <c>post</c>）。</param>
    protected static async Task OpenBlockEditorAsync(IPage page, string type = "post")
    {
        var path = type switch
        {
            "post" => "/admin/posts/new",
            "page" => "/admin/pages/new",
            "pattern" => "/admin/patterns/new",
            _ => $"/admin/content/{type}/new",
        };
        await page.GotoAsync(path + "?editor=block");
        await PrepareBlockEditorAsync(page);
    }

    /// <summary>等编辑器及起始样板加载完成，通过关闭样板窗口保留空白内容。</summary>
    /// <param name="page">已进入区块编辑器的页面。</param>
    protected static async Task PrepareBlockEditorAsync(IPage page)
    {
        await ExpectVisibleAsync(page.Locator(".npe-app"));
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        // 起始样板在画布挂载后异步读取；先等初始请求结束，避免检查窗口时列表尚未返回。
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = Timeout });
        var starters = page.Locator(".npe-starter-patterns[role=dialog]");
        if (await starters.IsVisibleAsync())
        {
            // 头部只有关闭按钮，按结构定位也适用于英文界面；不更改「始终显示」偏好。
            await starters.Locator(".npe-c-modal__header").GetByRole(AriaRole.Button).ClickAsync();
            await Assertions.Expect(starters).ToBeHiddenAsync(new() { Timeout = Timeout });
        }
    }

    /// <summary>在画布里的标题（contenteditable 的 h1）上写字：点一下，有旧字先全选掉再打。</summary>
    /// <param name="page">编辑页。</param>
    /// <param name="title">标题。</param>
    protected static async Task FillTitleAsync(IPage page, string title)
    {
        var heading = page.Locator(".npe-post-title");
        await ExpectVisibleAsync(heading);
        await heading.ClickAsync();
        if (!string.IsNullOrEmpty(await heading.TextContentAsync()))
        {
            await page.Keyboard.PressAsync("ControlOrMeta+a");
        }

        await page.Keyboard.TypeAsync(title);
        await Assertions.Expect(heading).ToHaveTextAsync(title, new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
    }

    /// <summary>平台访问键与编辑器按浏览器报告的平台选择。</summary>
    protected static Task<bool> UsesAppleKeyboardAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => /Mac|iPhone|iPad/.test(navigator.platform)");

    /// <summary>发送编辑器在当前浏览器平台上的访问快捷键。</summary>
    protected static async Task PressEditorAccessKeyAsync(IPage page, string key)
    {
        var modifiers = await UsesAppleKeyboardAsync(page) ? "Control+Alt" : "Shift+Alt";
        await page.Keyboard.PressAsync($"{modifiers}+{key}");
    }

    /// <summary>在正文中移动光标或扩展选区。Apple 平台的 Home/End 不移动文本光标。</summary>
    protected static async Task MoveEditorCaretAsync(IPage page, string key)
    {
        if (await UsesAppleKeyboardAsync(page))
        {
            key = key switch
            {
                "Home" => "Meta+ArrowLeft",
                "End" => "Meta+ArrowRight",
                "Shift+Home" => "Meta+Shift+ArrowLeft",
                "Shift+End" => "Meta+Shift+ArrowRight",
                "Control+Home" => "Meta+ArrowUp",
                "Control+End" => "Meta+ArrowDown",
                _ => throw new ArgumentOutOfRangeException(nameof(key), key, "请使用编辑光标的边界键。"),
            };
        }

        await page.Keyboard.PressAsync(key);
    }

    /// <summary>顶栏「保存草稿」→ 提示条「草稿已保存。」。</summary>
    /// <param name="page">编辑页。</param>
    protected static async Task SaveDraftAsync(IPage page)
    {
        await page.ClickAsync(".npe-header__save-draft");
        // 上一次保存的提示条可能仍在，等本次保存结束再允许重载页面。
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync(
            "已保存", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await ExpectSnackbarAsync(page, "草稿已保存");
    }

    /// <summary>顶栏「发布」→ 右栏「发布前检查」里再点一次「发布」→「发布之后」面板。</summary>
    /// <param name="page">编辑页。</param>
    protected static async Task PublishAsync(IPage page)
    {
        await page.ClickAsync(".npe-header__publish");
        await ExpectVisibleAsync(page.Locator(".npe-publish-panel.is-pre"));
        await page.ClickAsync(".npe-publish-panel__header-publish button");
        await ExpectVisibleAsync(page.Locator(".npe-publish-panel.is-post"));
    }

    /// <summary>已发布内容的顶栏主按钮（文字是「保存」）→ 提示条「…已更新。」。</summary>
    /// <param name="page">编辑页。</param>
    protected static async Task UpdateAsync(IPage page)
    {
        await page.ClickAsync(".npe-header__publish");
        // 旧提示条可能尚未消失；按钮结束保存且不再有未保存改动，才可以重载前台。
        await Assertions.Expect(page.Locator(".npe-header__publish:not(.is-busy)")).ToHaveAttributeAsync(
            "aria-disabled", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        await ExpectSnackbarAsync(page, "已更新");
    }

    /// <summary>最近一条提示条里有这几个字。</summary>
    /// <param name="page">编辑页。</param>
    /// <param name="text">要出现的字。</param>
    protected static Task ExpectSnackbarAsync(IPage page, string text) =>
        Assertions.Expect(page.Locator(".npe-c-snackbar").Last).ToContainTextAsync(
            text, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

    /// <summary>从编辑页地址里取内容 ID。</summary>
    /// <param name="url">当前地址。</param>
    /// <returns>内容 ID。</returns>
    protected static long ContentIdOf(string url)
    {
        var match = EditUrl().Match(url);
        Assert.True(match.Success, $"地址里没有内容 ID：{url}");
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>REST 取一条内容（新外壳没有隐藏字段，正文与固定链接都从这里看）。</summary>
    /// <param name="page">已登录的页面（带 cookie）。</param>
    /// <param name="id">内容 ID。</param>
    /// <param name="type">内容类型。</param>
    /// <returns>响应 JSON 的原文。</returns>
    protected static async Task<string> FetchContentAsync(IPage page, long id, string type = "post") =>
        await page.EvaluateAsync<string>(
            """
            async (path) => {
              const response = await fetch(path, { headers: { Accept: 'application/json' } });
              if (!response.ok) throw new Error('GET ' + path + ' → ' + response.status);
              return await response.text();
            }
            """,
            $"/api/v1/content/{type}/{id.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>REST 取一条内容的正文（区块树 JSON）。</summary>
    /// <param name="page">已登录的页面。</param>
    /// <param name="id">内容 ID。</param>
    /// <param name="type">内容类型。</param>
    /// <returns>区块树的 JSON。</returns>
    protected static async Task<string> FetchBodyAsync(IPage page, long id, string type = "post")
    {
        using var document = System.Text.Json.JsonDocument.Parse(await FetchContentAsync(page, id, type));
        return document.RootElement.GetProperty("body").GetRawText();
    }

    /// <summary>REST 取一条内容的固定链接。</summary>
    /// <param name="page">已登录的页面。</param>
    /// <param name="id">内容 ID。</param>
    /// <param name="type">内容类型。</param>
    /// <returns>前台地址。</returns>
    protected static async Task<string> PermalinkAsync(IPage page, long id, string type = "post")
    {
        using var document = System.Text.Json.JsonDocument.Parse(await FetchContentAsync(page, id, type));
        var url = document.RootElement.TryGetProperty("url", out var value) ? value.GetString() : null;
        Assert.False(string.IsNullOrEmpty(url), "REST 没有给固定链接。");
        return url!;
    }

    /// <summary>在区块编辑页写一篇文章并发布：标题 + 一段正文 → 发布。</summary>
    /// <param name="page">已登录的页面。</param>
    /// <param name="title">标题。</param>
    /// <param name="body">正文（一段）。</param>
    /// <returns>发布后前台的固定链接。</returns>
    protected static async Task<string> PublishPostAsync(IPage page, string title, string body)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, title);

        // 标题里按回车进正文第一个区块（同 WordPress）
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync(body);
        await Assertions.Expect(page.Locator(".npe-doc > p", new PageLocatorOptions { HasText = body }))
            .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });

        await PublishAsync(page);
        await Assertions.Expect(page).ToHaveURLAsync(EditUrl(), new PageAssertionsToHaveURLOptions { Timeout = Timeout });
        return await PermalinkAsync(page, ContentIdOf(page.Url));
    }

    /// <summary>可见性断言（统一超时）。</summary>
    /// <param name="locator">定位器。</param>
    /// <returns>任务。</returns>
    protected static Task ExpectVisibleAsync(ILocator locator) =>
        Assertions.Expect(locator).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
}

/// <summary>一个登录了后台的浏览器上下文。</summary>
/// <param name="context">上下文。</param>
/// <param name="page">页面。</param>
public sealed class AdminSession(IBrowserContext context, IPage page) : IAsyncDisposable
{
    /// <summary>浏览器上下文。</summary>
    public IBrowserContext Context { get; } = context;

    /// <summary>页面。</summary>
    public IPage Page { get; } = page;

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await Context.CloseAsync();
}

/// <summary>一个没登录的前台浏览器上下文。</summary>
/// <param name="context">上下文。</param>
/// <param name="page">页面。</param>
public sealed class GuestSession(IBrowserContext context, IPage page) : IAsyncDisposable
{
    /// <summary>浏览器上下文。</summary>
    public IBrowserContext Context { get; } = context;

    /// <summary>页面。</summary>
    public IPage Page { get; } = page;

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await Context.CloseAsync();
}
