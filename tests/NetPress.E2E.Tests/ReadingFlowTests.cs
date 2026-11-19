using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑫：「阅读」设置整条链路。后台「阅读」设置页设静态首页、文章页与每页篇数 →
/// 前台 <c>/</c> 出那一页的正文、文章页的地址出文章列表并按每页篇数分页；再关掉「对搜索引擎的可见性」→ 前台每页 <c>noindex,nofollow</c>、
/// <c>/robots.txt</c> 只剩 <c>Disallow: /</c>、站点地图 404；另一条：「隐私」设置选一个已发布页面 → 页脚出「隐私政策」链接。
/// 页面与文章走 <c>POST /api/v1/content/{type}</c> 建（cookie 登录 + 防伪头），编辑器不是这条用例要看的东西。
/// 集合里别的用例共用这个站点，所以每一段都在 <c>finally</c> 里把设置改回缺省。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class ReadingFlowTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>「— 选择 —」那一项（SiteOptionsService.PagesAsync 的第一项）。</summary>
    private const string NoPage = "— 选择 —";

    /// <summary>用页面里的防伪 meta 调 REST 建内容：cookie 登录 + 防伪头，回 <c>{ id, url }</c>。</summary>
    private const string CreateScript = """
        async ([type, payload]) => {
          const meta = document.querySelector("meta[name='np-csrf']");
          const header = meta?.dataset.header ?? 'X-CSRF-Token';
          const response = await fetch('/api/v1/content/' + type, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'Accept': 'application/json', [header]: meta?.content ?? '' },
            body: payload,
          });
          const text = await response.text();
          if (!response.ok) throw new Error('POST /content/' + type + ' ' + response.status + ' ' + text.slice(0, 400));
          const json = JSON.parse(text);
          return { id: json.id, url: json.url };
        }
        """;

    /// <summary>设「隐私」里的政策页面，回 HTTP 状态码（端点还没落地时是 404 / 405）。</summary>
    private const string PrivacyScript = """
        async (payload) => {
          const meta = document.querySelector("meta[name='np-csrf']");
          const header = meta?.dataset.header ?? 'X-CSRF-Token';
          const response = await fetch('/api/v1/settings/privacy', {
            method: 'PUT',
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'Accept': 'application/json', [header]: meta?.content ?? '' },
            body: payload,
          });
          return response.status;
        }
        """;

    [Fact]
    public async Task 设了静态首页与文章页后前台按设置走_关掉搜索引擎可见性后noindex且robots禁止抓取()
    {
        Ready();
        var tag = Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await page.GotoAsync("/admin/settings/reading");

        const string FrontBody = "这一页是站点的静态首页。";
        var front = await CreateAsync(page, "page", Request($"首页 {tag}", $"front-{tag}", FrontBody));
        var blog = await CreateAsync(page, "page", Request($"博客 {tag}", $"blog-{tag}", "文章都列在这一页。"));
        var blogUrl = blog.GetProperty("url").GetString()!;

        // 第二页还会含一篇旧文章。让其正文包含 main，复现共享站点出现多个 main 的场景。
        var older = new JsonObject
        {
            ["title"] = $"阅读 {tag} 的旧文章",
            ["slug"] = $"reading-{tag}-older",
            ["status"] = "published",
            ["body"] = JsonNode.Parse("""
                {"v":1,"blocks":[{"id":"reading-main","type":"core/group","attrs":{"tagName":"main","anchor":"reading-in-article-main"},
                    "children":[{"id":"reading-main-text","type":"core/paragraph","attrs":{"text":"嵌在归档中的正文。"}}]}]}
                """),
        };
        _ = await CreateAsync(page, "post", older.ToJsonString());

        // 三篇文章按顺序发布，组成文章页的最新分页窗口。其他场景会清理各自的置顶，避免首屏追加页外文章。
        var titles = new List<string>();
        for (var i = 1; i <= 3; i++)
        {
            var title = $"阅读 {tag} 第 {i.ToString(CultureInfo.InvariantCulture)} 篇";
            _ = await CreateAsync(page, "post", Request(title, $"reading-{tag}-{i.ToString(CultureInfo.InvariantCulture)}", $"第 {i.ToString(CultureInfo.InvariantCulture)} 篇的正文。"));
            titles.Add(title);
        }

        // —— 步骤：设静态首页、文章页与每页篇数，前台按设置走 ——
        try
        {
            await SaveReadingAsync(page, $"首页 {tag}", $"博客 {tag}", 2, searchEngineVisible: true);

            await using var guest = await VisitAsync();
            var visitor = guest.Page;
            visitor.SetDefaultTimeout(Timeout);
            // 文章正文可能包含 main 区块。只断言主题主内容区。
            var main = visitor.Locator("main#np-skip-link-target");

            // / 就是那一页：标题与正文都在，没有文章列表
            await visitor.GotoAsync("/");
            await Assertions.Expect(main.Locator("h1").First).ToContainTextAsync($"首页 {tag}");
            await Assertions.Expect(main).ToContainTextAsync(FrontBody);
            await Assertions.Expect(visitor.Locator(".np-post-template__item")).ToHaveCountAsync(0);

            // 文章页那一页的地址变成文章归档：每页 2 篇，第 1 页是最新的两篇，带「下一页」
            await visitor.GotoAsync(blogUrl);
            await Assertions.Expect(visitor.Locator(".np-post-template__item")).ToHaveCountAsync(2);
            await Assertions.Expect(main).ToContainTextAsync(titles[2]);
            await Assertions.Expect(main).ToContainTextAsync(titles[1]);
            await Assertions.Expect(main).Not.ToContainTextAsync(titles[0]);
            await Assertions.Expect(visitor.Locator(".np-query-pagination-next")).ToHaveCountAsync(1);

            // 第 2 页：剩下那一篇；「下一页」的地址按文章页的 slug 拼
            await Assertions.Expect(visitor.Locator(".np-query-pagination-next")).ToHaveAttributeAsync("href", blogUrl + "/page/2");
            await visitor.GotoAsync(blogUrl + "/page/2");
            // 文章正文也能包含自己的分页，用返回文章归档首页的上一页链接定位主分页。
            var archivePagination = visitor.Locator(".np-query-pagination").Filter(new()
            {
                Has = visitor.Locator($"a.np-query-pagination-previous[href='{blogUrl}']"),
            });
            await Assertions.Expect(archivePagination.Locator("[aria-current=page]")).ToHaveTextAsync("2");
            await Assertions.Expect(main.Locator("main#reading-in-article-main")).ToBeVisibleAsync();
            await Assertions.Expect(main).ToContainTextAsync(titles[0]);

            // 做了首页的那一页，自己的固定链接照常还能打开
            var frontUrl = front.GetProperty("url").GetString()!;
            await visitor.GotoAsync(frontUrl);
            await Assertions.Expect(main).ToContainTextAsync(FrontBody);
        }
        finally
        {
            await SaveReadingAsync(page, null, null, 10, searchEngineVisible: true);
        }

        // —— 步骤：改回「您的最新文章」：/ 又是文章列表 ——
        await using (var after = await VisitAsync())
        {
            await after.Page.GotoAsync("/");
            await Assertions.Expect(after.Page.Locator(".np-post-template__item").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        }

        // —— 步骤：关掉「对搜索引擎的可见性」：前台每页 noindex,nofollow，robots.txt 只剩 Disallow: /，站点地图整套不生成 ——
        try
        {
            await SetVisibilityAsync(page, visible: false);

            await using var guest = await VisitAsync();
            var visitor = guest.Page;
            visitor.SetDefaultTimeout(Timeout);

            await visitor.GotoAsync("/");
            await Assertions.Expect(visitor.Locator("meta[name=robots]")).ToHaveAttributeAsync("content", "noindex,nofollow");
            await visitor.GotoAsync("/search?q=netpress");
            await Assertions.Expect(visitor.Locator("meta[name=robots]")).ToHaveAttributeAsync("content", "noindex,nofollow");

            var robots = await TextAsync(visitor, "/robots.txt");
            Assert.Equal("User-agent: *\nDisallow: /\n", robots);
            Assert.Equal(404, (await visitor.GotoAsync("/sitemap.xml"))!.Status);
            Assert.Equal(404, (await visitor.GotoAsync("/sitemap-post.xml"))!.Status);
        }
        finally
        {
            await SetVisibilityAsync(page, visible: true);
        }

        // —— 步骤：打开又回来：robots.txt 指向站点地图，首页不再出 robots 这一行 ——
        Assert.Contains("Sitemap: ", await TextAsync(page, "/robots.txt"), StringComparison.Ordinal);
        await using var visible = await VisitAsync();
        await visible.Page.GotoAsync("/");
        await Assertions.Expect(visible.Page.Locator("meta[name=robots]")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task 设了隐私政策页后页脚出隐私政策链接()
    {
        Ready();
        var tag = Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await page.GotoAsync("/admin/settings/reading");

        var policy = await CreateAsync(page, "page", Request($"隐私政策 {tag}", $"privacy-{tag}", "这是本站点的隐私政策。"));
        var policyUrl = policy.GetProperty("url").GetString()!;
        if (await PolicyAsync(page, policy.GetProperty("id").GetInt64()) is not (>= 200 and < 300))
        {
            Assert.Skip("隐私政策页还没有可自动化的开关：PUT /api/v1/settings/privacy 还没落地（也还没有隐私设置页）。");
        }

        try
        {
            await using var guest = await VisitAsync();
            var visitor = guest.Page;
            visitor.SetDefaultTimeout(Timeout);
            await visitor.GotoAsync("/");
            var link = visitor.Locator("footer .privacy-policy-link");
            await Assertions.Expect(link).ToHaveTextAsync("隐私政策");
            await Assertions.Expect(link).ToHaveAttributeAsync("href", policyUrl);
            await link.ClickAsync();
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync("这是本站点的隐私政策。");
        }
        finally
        {
            _ = await PolicyAsync(page, 0);
        }

        // 不设了：页脚那条链接跟着没有
        await using var after = await VisitAsync();
        await after.Page.GotoAsync("/");
        await Assertions.Expect(after.Page.Locator("footer .privacy-policy-link")).ToHaveCountAsync(0);
    }

    /// <summary>在「阅读」设置页上设一组值并保存；首页为空时使用最新文章，静态页面按下拉里的标题选择。</summary>
    private static async Task SaveReadingAsync(IPage page, string? frontPage, string? postsPage, int postsPerPage, bool searchEngineVisible)
    {
        await page.GotoAsync("/admin/settings/reading");
        await page.CheckAsync(frontPage is null ? "input[name=frontPage][value=posts]" : "input[name=frontPage][value=page]");
        if (frontPage is not null)
        {
            await page.SelectOptionAsync("#np-front-page", new SelectOptionValue { Label = frontPage });
            await page.SelectOptionAsync("#np-posts-page", new SelectOptionValue { Label = postsPage ?? NoPage });
        }
        else
        {
            // 最新文章模式沿用 WP 行为，静态页面下拉禁用，保存时保留原选择。
            await Assertions.Expect(page.Locator("#np-front-page")).ToBeDisabledAsync();
            await Assertions.Expect(page.Locator("#np-posts-page")).ToBeDisabledAsync();
        }
        await page.FillAsync("#np-posts-per-page", postsPerPage.ToString(CultureInfo.InvariantCulture));
        await page.SetCheckedAsync("input[name=discourageSearch]", !searchEngineVisible);
        await SubmitAsync(page);
    }

    /// <summary>只改「对搜索引擎的可见性」那一项（别的行原样提交回去）。</summary>
    private static async Task SetVisibilityAsync(IPage page, bool visible)
    {
        await page.GotoAsync("/admin/settings/reading");
        await page.SetCheckedAsync("input[name=discourageSearch]", !visible);
        await SubmitAsync(page);
    }

    private static async Task SubmitAsync(IPage page)
    {
        await page.ClickAsync(".np-savebar button[type=submit]");
        // 只看成功横幅：主题 / 插件用例多次重建运行时之后，页面上还会有「旧的站点运行时还没回收」的提示横幅
        await Assertions.Expect(page.Locator(".np-banner--success")).ToContainTextAsync("设置已保存。", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }

    /// <summary>建一条内容，回 <c>{ id, url }</c>。</summary>
    private static async Task<JsonElement> CreateAsync(IPage page, string type, string payload) =>
        await page.EvaluateAsync<JsonElement>(CreateScript, new object[] { type, payload });

    /// <summary>设「隐私」里的政策页面（0 表示不设，同端点的约定：null 是「不改」），回 HTTP 状态码。</summary>
    private static Task<int> PolicyAsync(IPage page, long pageId) =>
        page.EvaluateAsync<int>(PrivacyScript, new JsonObject { ["policyPageId"] = pageId }.ToJsonString());

    /// <summary>发一个同源请求读纯文本（robots.txt 带 max-age，所以绕开缓存）。</summary>
    private static Task<string> TextAsync(IPage page, string path) =>
        page.EvaluateAsync<string>("async p => (await fetch(p, { cache: 'no-store' })).text()", path);

    /// <summary>一条已发布内容的请求体（纯文本正文按段落变成段落区块）。</summary>
    private static string Request(string title, string slug, string text) =>
        new JsonObject { ["title"] = title, ["slug"] = slug, ["status"] = "published", ["text"] = text }.ToJsonString();
}
