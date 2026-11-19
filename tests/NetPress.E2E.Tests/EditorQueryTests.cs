using System.Text.Json;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>真实插入器建立循环查询，经设置、切换预览、撤销、发布与重开验证同一份文章模板。</summary>
public sealed class EditorQueryTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>使用已登录页面的 cookie 与防伪令牌准备和还原查询数据。</summary>
    private const string WriteFixtureScript = """
        async (payload) => {
          const script = document.querySelector('script[data-np-ctx]');
          const ctx = script ? JSON.parse(script.textContent) : null;
          const meta = document.querySelector("meta[name='np-csrf']");
          const apiBase = ctx?.apiBase ?? '/api/v1';
          const header = ctx?.csrf?.header ?? meta?.dataset.header ?? 'X-CSRF-Token';
          const token = ctx?.csrf?.token ?? meta?.content ?? '';
          if (!token) throw new Error('缺少 CSRF 令牌');
          const method = payload.method ?? 'POST';
          const response = await fetch(apiBase + payload.path, {
            method,
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', Accept: 'application/json', [header]: token },
            body: JSON.stringify(payload.body),
          });
          const text = await response.text();
          if (!response.ok) throw new Error(method + ' ' + payload.path + ' ' + response.status + ' ' + text.slice(0, 400));
          return JSON.parse(text);
        }
        """;

    /// <summary>一个站点中完整验证查询结果与持久化模板的边界。</summary>
    [Fact]
    public async Task 循环查询从插入选择样式到筛选排序切换预览撤销发布并重开()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[query 页面错误] " + error);

        var prefix = "E2EQuery" + Guid.NewGuid().ToString("N");
        var stickyIds = new List<long>();
        try
        {
            var terms = await SeedAsync(page, prefix, stickyIds);
            await RunScenarioAsync(page, prefix, terms);
        }
        finally
        {
            // 只还原本场景的置顶记录，避免它们进入同站点其他场景的首页或文章页。
            foreach (var id in stickyIds)
            {
                var restored = await page.EvaluateAsync<JsonElement>(WriteFixtureScript, new
                {
                    path = FormattableString.Invariant($"/content/post/{id}"),
                    method = "PUT",
                    body = new { sticky = false },
                });
                Assert.False(restored.GetProperty("sticky").GetBoolean());
            }
        }
    }

    /// <summary>在已准备文章和分类的站点中验证查询编辑与访客输出。</summary>
    private async Task RunScenarioAsync(IPage page, string prefix, QueryTerms terms)
    {
        var alpha = prefix + " Alpha";
        var beta = prefix + " Beta";
        var gamma = prefix + " Gamma";
        var draft = prefix + " Draft";

        await OpenBlockEditorAsync(page);
        var title = "循环查询验收文章 " + Guid.NewGuid().ToString("N")[..8];
        await FillTitleAsync(page, title);
        await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
        await InsertQueryAsync(page);
        var panel = await SelectQueryAsync(page);
        var starter = page.Locator(".npe-query-starter");
        await starter.GetByRole(AriaRole.Button, new() { Name = "选择", Exact = true }).ClickAsync();
        var picker = page.GetByRole(AriaRole.Dialog, new() { Name = "选择一个样板", Exact = true });
        await ExpectVisibleAsync(picker);
        await picker.GetByRole(AriaRole.Searchbox, new() { Name = "搜索", Exact = true }).FillAsync("网格");
        var pattern = picker.GetByRole(AriaRole.Option, new() { Name = "网格", Exact = true });
        await ExpectVisibleAsync(pattern);
        await Assertions.Expect(picker.GetByRole(AriaRole.Option)).ToHaveCountAsync(1);
        await pattern.ClickAsync();
        await Assertions.Expect(picker).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-query-template__list")).ToHaveCSSAsync("display", "grid");
        // 已插入的样板先显示内容概览，编辑样板后才开放查询设置。
        await page.Locator(".npe-block-tab").GetByRole(AriaRole.Button, new() { Name = "编辑样板", Exact = true }).ClickAsync();
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton, new() { Name = "每页项目", Exact = true })).ToHaveValueAsync("6");
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(starter);
        await starter.GetByRole(AriaRole.Button, new() { Name = "开始空白", Exact = true }).ClickAsync();
        var variation = starter.GetByRole(AriaRole.Button, new() { Name = "标题和日期", Exact = true });
        await ExpectVisibleAsync(variation);
        await ScreenshotAsync(page, "editor-query-starter.png");
        await variation.ClickAsync();
        await Assertions.Expect(starter).ToHaveCountAsync(0);

        panel = await SelectQueryAsync(page);
        await panel.GetByRole(AriaRole.Radio, new() { Name = "自定义", Exact = true }).ClickAsync();
        await panel.GetByRole(AriaRole.Button, new() { Name = "筛选条件 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 关键字", Exact = true }).ClickAsync();
        var search = panel.GetByRole(AriaRole.Textbox, new() { Name = "关键字", Exact = true });
        await search.FillAsync(prefix);
        await ExpectResultsAsync(page, beta, gamma, alpha);
        var list = page.Locator(".npe-query-template__list");
        await Assertions.Expect(list).Not.ToContainTextAsync(title);
        await Assertions.Expect(list).Not.ToContainTextAsync(draft);
        await Assertions.Expect(list.Locator("li .np-post-date time").Nth(0))
            .ToHaveAttributeAsync("datetime", "2025-01-01T08:00:00+08:00");
        await Assertions.Expect(list.Locator("li .np-post-date time").Nth(1))
            .ToHaveAttributeAsync("datetime", "2025-03-01T08:00:00+08:00");
        await Assertions.Expect(list.Locator("li .np-post-date time").Nth(2))
            .ToHaveAttributeAsync("datetime", "2025-02-01T08:00:00+08:00");

        var sort = panel.GetByRole(AriaRole.Combobox, new() { Name = "排序依据", Exact = true });
        var sticky = panel.GetByRole(AriaRole.Combobox, new() { Name = "置顶文章", Exact = true });
        await sort.SelectOptionAsync("title/desc");
        await sticky.SelectOptionAsync("ignore");
        await ExpectResultsAsync(page, gamma, beta, alpha);
        await sticky.SelectOptionAsync("only");
        await ExpectResultsAsync(page, beta);
        await sticky.SelectOptionAsync("");
        await ExpectResultsAsync(page, beta, gamma, alpha);
        await panel.GetByRole(AriaRole.Button, new() { Name = "筛选条件 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 分类法", Exact = true }).ClickAsync();
        await SelectTermAsync(panel, "分类目录", terms.CategoryName);
        await ExpectResultsAsync(page, beta, gamma, alpha);
        await SelectTermAsync(panel, "排除：分类目录", terms.ChildName);
        await ExpectResultsAsync(page, beta, gamma);
        await SelectTermAsync(panel, "标签", terms.TagName);
        await ExpectResultsAsync(page, beta, gamma);
        var excludedTags = panel.GetByRole(AriaRole.Combobox, new() { Name = "排除：标签", Exact = true });
        await excludedTags.FillAsync(terms.TagName);
        await ExpectVisibleAsync(panel.GetByRole(AriaRole.Option, new() { Name = terms.ExcludedTagName, Exact = true }));
        await Assertions.Expect(panel.GetByRole(AriaRole.Option, new() { Name = terms.TagName, Exact = true })).ToHaveCountAsync(0);
        await SelectTermAsync(panel, "排除：标签", terms.ExcludedTagName);
        await Assertions.Expect(page.Locator(".npe-query-template__notice"))
            .ToHaveTextAsync("未找到结果。", new() { Timeout = Timeout });
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await ExpectResultsAsync(page, beta, gamma);
        await Assertions.Expect(panel.GetByRole(AriaRole.Button, new() { Name = "移除项目", Exact = true })).ToHaveCountAsync(3);
        await ScreenshotAsync(page, "editor-query-taxonomies.png");
        var accessibility = await page.RunAxe();
        Assert.DoesNotContain(accessibility.Violations, static violation => violation.Impact is "critical" or "serious");
        await panel.GetByRole(AriaRole.Spinbutton, new() { Name = "每页项目", Exact = true }).FillAsync("2");
        await ExpectResultsAsync(page, beta, gamma);

        // 点击第二条服务端预览只切换文章上下文，正文仍然只有一份可编辑模板。
        var second = list.Locator(":scope > li").Nth(1);
        await Assertions.Expect(second).ToHaveAttributeAsync("role", "button");
        await second.ClickAsync();
        await Assertions.Expect(page.Locator(".npe-query-template__active .np-post-title"))
            .ToHaveTextAsync(gamma, new() { Timeout = Timeout });
        await ExpectResultsAsync(page, beta, gamma);
        await Assertions.Expect(page.Locator(".npe-doc [data-block='core/post-template']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-query-template__active > [data-block]"))
            .ToHaveCountAsync(2);
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        AssertQueryBody(await FetchBodyAsync(page, id), prefix, terms);

        panel = await SelectQueryAsync(page);
        // 受控输入只填一次，顶栏的一次撤销必须恢复整条搜索条件。
        await panel.GetByRole(AriaRole.Textbox, new() { Name = "关键字", Exact = true })
            .FillAsync(prefix + "-no-match");
        var notice = page.Locator(".npe-query-template__notice");
        await Assertions.Expect(notice).ToHaveTextAsync("未找到结果。", new() { Timeout = Timeout });
        await ExpectVisibleAsync(notice);
        await Assertions.Expect(list.Locator(":scope > li:visible")).ToHaveCountAsync(0);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await Assertions.Expect(panel.GetByRole(AriaRole.Textbox, new() { Name = "关键字", Exact = true }))
            .ToHaveValueAsync(prefix);
        await ExpectResultsAsync(page, beta, gamma);
        await Assertions.Expect(notice).ToBeHiddenAsync();
        await ScreenshotAsync(page, "editor-query.png");

        await Assertions.Expect(page.Locator(".npe-header__save-draft")).ToHaveCountAsync(0);
        AssertQueryBody(await FetchBodyAsync(page, id), prefix, terms);
        await PublishAsync(page);
        using var published = JsonDocument.Parse(await FetchContentAsync(page, id));
        Assert.Equal("published", published.RootElement.GetProperty("status").GetString());
        Assert.Equal(title, published.RootElement.GetProperty("title").GetString());
        var savedBody = published.RootElement.GetProperty("body").GetRawText();
        AssertQueryBody(savedBody, prefix, terms);

        await using var guest = await VisitAsync();
        await guest.Page.GotoAsync(await PermalinkAsync(page, id));
        var frontContent = guest.Page.Locator(".np-post-content");
        var front = frontContent.Locator(".np-query .np-post-template");
        await Assertions.Expect(front).ToHaveCountAsync(1);
        await Assertions.Expect(front.Locator(":scope > li")).ToHaveCountAsync(2);
        await Assertions.Expect(front.Locator(".np-post-title")).ToHaveTextAsync([beta, gamma], new() { Timeout = Timeout });
        await Assertions.Expect(front.Locator(".np-post-date time")).ToHaveCountAsync(2);
        await Assertions.Expect(front).Not.ToContainTextAsync(draft);
        await Assertions.Expect(front).Not.ToContainTextAsync(title);

        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync(title);
        await ExpectResultsAsync(page, beta, gamma);
        panel = await SelectQueryAsync(page);
        await Assertions.Expect(panel.GetByRole(AriaRole.Radio, new() { Name = "自定义", Exact = true })).ToBeCheckedAsync();
        await Assertions.Expect(panel.GetByRole(AriaRole.Textbox, new() { Name = "关键字", Exact = true })).ToHaveValueAsync(prefix);
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox, new() { Name = "排序依据", Exact = true })).ToHaveValueAsync("title/desc");
        await Assertions.Expect(panel.GetByRole(AriaRole.Combobox, new() { Name = "置顶文章", Exact = true })).ToHaveValueAsync("");
        await Assertions.Expect(panel.GetByRole(AriaRole.Spinbutton, new() { Name = "每页项目", Exact = true })).ToHaveValueAsync("2");
        await ExpectVisibleAsync(panel.GetByText(terms.CategoryName, new() { Exact = true }));
        await ExpectVisibleAsync(panel.GetByText(terms.ChildName, new() { Exact = true }));
        await ExpectVisibleAsync(panel.GetByText(terms.TagName, new() { Exact = true }));
        Assert.Equal(savedBody, await FetchBodyAsync(page, id));

        // 分页参数改变前台结果，编辑器仍编辑同一份模板；无结果内容始终可以在画布编辑。
        await panel.GetByRole(AriaRole.Spinbutton, new() { Name = "每页项目", Exact = true }).FillAsync("1");
        await ExpectResultsAsync(page, beta);
        var emptyMessage = "没有符合条件的文章 " + prefix[^8..];
        await page.Locator(".npe-doc [data-block='core/query-no-results'] > p").FillAsync(emptyMessage);
        var paginationPanel = await SelectBlockAsync(page, "分页");
        await paginationPanel.GetByRole(AriaRole.Radio, new() { Name = "箭", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc .np-query-pagination")).ToContainTextAsync("→");
        var showLabel = paginationPanel.GetByRole(AriaRole.Switch, new() { Name = "显示标签文本", Exact = true });
        await showLabel.UncheckAsync();
        await Assertions.Expect(page.Locator(".npe-doc .np-query-pagination")).ToContainTextAsync("←");
        await showLabel.CheckAsync();
        var nextLabel = page.Locator(".npe-doc .np-query-pagination-next").GetByRole(AriaRole.Textbox, new() { Name = "下一页链接", Exact = true });
        await nextLabel.ClickAsync();
        Assert.True(await nextLabel.EvaluateAsync<bool>("element => element.contains(element.ownerDocument.getSelection()?.anchorNode)"));
        await page.Keyboard.InsertTextAsync("继续阅读");
        await Assertions.Expect(nextLabel).ToHaveTextAsync("继续阅读");
        var paginationFontSize = await page.EvaluateAsync<string>("""
            () => {
              const probe = document.createElement('span');
              probe.style.cssText = 'position:absolute;visibility:hidden;font-size:var(--np-font-size-medium)';
              document.querySelector('.npe-canvas').append(probe);
              try { return getComputedStyle(probe).fontSize; }
              finally { probe.remove(); }
            }
            """);
        await Assertions.Expect(page.Locator(".npe-doc .np-query-pagination")).ToHaveCSSAsync("font-size", paginationFontSize);
        Assert.Equal("19.2px", await page.Locator(".npe-doc .np-query-pagination").EvaluateAsync<string>("e => getComputedStyle(e).marginTop"));
        await ScreenshotAsync(page, "editor-query-pagination-settings.png");
        var numbersPanel = await SelectBlockAsync(page, "页码");
        await numbersPanel.GetByRole(AriaRole.Slider, new() { Name = "链接数", Exact = true }).PressAsync("Home");
        await Assertions.Expect(page.Locator(".npe-doc .np-query-pagination-numbers .current")).ToHaveTextAsync("1");
        await ScreenshotAsync(page, "editor-query-page-numbers.png");
        Assert.DoesNotContain((await page.RunAxe()).Violations, v => v.Impact is "critical" or "serious");
        await UpdateAsync(page);
        using (var updated = JsonDocument.Parse(await FetchBodyAsync(page, id)))
        {
            var pagination = updated.RootElement.GetProperty("blocks")[0].GetProperty("children").EnumerateArray()
                .Single(block => block.GetProperty("type").GetString() == "core/query-pagination");
            var next = pagination.GetProperty("children").EnumerateArray()
                .Single(block => block.GetProperty("type").GetString() == "core/query-pagination-next");
            Assert.Equal("继续阅读", next.GetProperty("attrs").GetProperty("label").GetString());
        }

        var permalink = await PermalinkAsync(page, id);
        await guest.Page.GotoAsync(permalink + (permalink.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "keep=query-test");
        await Assertions.Expect(front.Locator(".np-post-title")).ToHaveTextAsync([beta]);
        var navigation = frontContent.GetByRole(AriaRole.Navigation, new() { Name = "分页", Exact = true });
        await ExpectVisibleAsync(navigation);
        await Assertions.Expect(navigation.Locator(".np-query-pagination-previous")).ToHaveCountAsync(0);
        await Assertions.Expect(frontContent.Locator(".np-query-no-results")).ToHaveCountAsync(0);
        var nextPage = navigation.Locator(".np-query-pagination-next");
        await Assertions.Expect(nextPage).ToHaveAccessibleNameAsync("继续阅读");
        await nextPage.ClickAsync();
        Assert.Contains("keep=query-test", guest.Page.Url, StringComparison.Ordinal);
        await Assertions.Expect(front.Locator(".np-post-title")).ToHaveTextAsync([gamma]);
        await Assertions.Expect(navigation.Locator("[aria-current=page]")).ToHaveTextAsync("2");
        await Assertions.Expect(navigation.Locator(".np-query-pagination-next")).ToHaveCountAsync(0);
        await navigation.GetByRole(AriaRole.Link, new() { Name = "上一页", Exact = true }).ClickAsync();
        await Assertions.Expect(front.Locator(".np-post-title")).ToHaveTextAsync([beta]);
        Assert.DoesNotContain("-page=", guest.Page.Url, StringComparison.Ordinal);
        Assert.Contains("keep=query-test", guest.Page.Url, StringComparison.Ordinal);

        panel = await SelectQueryAsync(page);
        await ShowDisplayFieldAsync(page, panel, "要显示的最大页面数");
        var maximumPages = panel.GetByRole(AriaRole.Spinbutton, new() { Name = "要显示的最大页面数", Exact = true });
        await maximumPages.FillAsync("1");
        await UpdateAsync(page);
        await guest.Page.ReloadAsync();
        await Assertions.Expect(front.Locator(".np-post-title")).ToHaveTextAsync([beta]);
        await Assertions.Expect(navigation).ToHaveCountAsync(0);
        await maximumPages.FillAsync("0");
        await ShowDisplayFieldAsync(page, panel, "偏移");
        var offset = panel.GetByRole(AriaRole.Spinbutton, new() { Name = "偏移", Exact = true });
        await offset.FillAsync("1");
        await ExpectResultsAsync(page, gamma);
        await UpdateAsync(page);
        await guest.Page.ReloadAsync();
        await Assertions.Expect(front.Locator(".np-post-title")).ToHaveTextAsync([gamma]);
        await Assertions.Expect(navigation).ToHaveCountAsync(0);
        await offset.FillAsync("0");
        await panel.GetByRole(AriaRole.Textbox, new() { Name = "关键字", Exact = true }).FillAsync(prefix + "-no-match");
        await Assertions.Expect(notice).ToHaveTextAsync("未找到结果。");
        await UpdateAsync(page);
        await guest.Page.ReloadAsync();
        await Assertions.Expect(front).ToHaveCountAsync(0);
        await Assertions.Expect(frontContent.Locator(".np-query-no-results")).ToHaveTextAsync(emptyMessage);
        await Assertions.Expect(navigation).ToHaveCountAsync(0);
        await panel.GetByRole(AriaRole.Textbox, new() { Name = "关键字", Exact = true }).FillAsync(prefix);
        await UpdateAsync(page);
        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc .np-query-pagination"));
        await Assertions.Expect(page.Locator(".npe-doc .np-query-pagination-next")).ToContainTextAsync("继续阅读");
        await Assertions.Expect(page.Locator(".npe-doc [data-block='core/query-no-results']")).ToContainTextAsync(emptyMessage);
        await SelectQueryAsync(page);
        await ScreenshotAsync(page, "editor-query-pagination.png");
    }

    /// <summary>同一篇公开文章的两个查询验证悬停预取、历史恢复与跨区翻页竞态。</summary>
    [Fact]
    public async Task 增强查询分页复用预取和历史且跨区竞态清除忙碌状态()
    {
        Ready();
        await using var admin = await SignInAsync();
        var prefix = "E2EPagination" + Guid.NewGuid().ToString("N");
        var titles = new[] { prefix + " Alpha", prefix + " Beta", prefix + " Gamma" };
        foreach (var title in titles)
        {
            await admin.Page.EvaluateAsync<JsonElement>(WriteFixtureScript, new
            {
                path = "/content/page",
                body = new { title, status = "published", text = "查询分页测试数据。" },
            });
        }

        var post = await admin.Page.EvaluateAsync<JsonElement>(WriteFixtureScript, new
        {
            path = "/content/post",
            body = new
            {
                title = "增强查询分页 " + prefix,
                slug = prefix,
                status = "published",
                body = new { v = 1, blocks = new[] { Query(901), Query(902) } },
            },
        });
        var permalink = await PermalinkAsync(admin.Page, post.GetProperty("id").GetInt64());
        var initial = permalink + (permalink.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "query-902-page=1";
        await using var guest = await VisitAsync();
        var page = guest.Page;
        await page.GotoAsync(initial);
        var initialUrl = new Uri(page.Url);
        var left = page.Locator("[data-np-query-enhanced=true][data-np-query-parameter='query-901-page']");
        var right = page.Locator("[data-np-query-enhanced=true][data-np-query-parameter='query-902-page']");
        var leftResult = left.Locator(".np-post-template .np-post-title a");
        var rightResult = right.Locator(".np-post-template .np-post-title a");
        var busy = page.Locator("[data-np-query-enhanced=true][aria-busy]");
        var next = right.Locator("a.np-query-pagination-next");
        var wait = TimeSpan.FromMilliseconds(Timeout);
        var cancellationToken = TestContext.Current.CancellationToken;
        var hovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHover = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefetchedThird = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStale = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;

        await page.RouteAsync(url => new Uri(url).AbsolutePath == initialUrl.AbsolutePath, async route =>
        {
            Interlocked.Increment(ref requests);
            var url = new Uri(route.Request.Url);
            if (HasParameter(url, "query-902-page=2"))
            {
                hovered.TrySetResult();
                await releaseHover.Task.WaitAsync(wait, cancellationToken);
            }
            if (HasParameter(url, "query-902-page=3"))
            {
                prefetchedThird.TrySetResult();
            }
            if (HasParameter(url, "query-901-page=2"))
            {
                staleStarted.TrySetResult();
                await releaseStale.Task.WaitAsync(wait, cancellationToken);
            }
            await route.ContinueAsync();
        });

        try
        {
            await Assertions.Expect(leftResult).ToHaveTextAsync(titles[0]);
            await Assertions.Expect(rightResult).ToHaveTextAsync(titles[0]);
            var secondUrl = new Uri(initialUrl, (await next.GetAttributeAsync("href"))!).AbsoluteUri;
            await next.HoverAsync();
            await hovered.Task.WaitAsync(wait, cancellationToken);
            await next.PressAsync("Enter");
            await Assertions.Expect(right).ToHaveAttributeAsync("aria-busy", "true");
            releaseHover.SetResult();
            await Assertions.Expect(page).ToHaveURLAsync(secondUrl);
            await Assertions.Expect(rightResult).ToHaveTextAsync(titles[1]);
            await Assertions.Expect(rightResult).ToBeFocusedAsync();
            await prefetchedThird.Task.WaitAsync(wait, cancellationToken);
            Assert.Equal(2, Volatile.Read(ref requests)); // 第 2 页只请求一次，第 3 页由相邻预取发出。

            await page.GoBackAsync();
            await Assertions.Expect(page).ToHaveURLAsync(initialUrl.AbsoluteUri);
            await Assertions.Expect(rightResult).ToHaveTextAsync(titles[0]);
            await page.GoForwardAsync();
            await Assertions.Expect(page).ToHaveURLAsync(secondUrl);
            await Assertions.Expect(rightResult).ToHaveTextAsync(titles[1]);
            await Assertions.Expect(busy).ToHaveCountAsync(0);
            Assert.Equal(2, Volatile.Read(ref requests));

            // 重新打开同一地址，清空前一轮的内存预取，让两个数字链接分别发出请求。
            await page.GotoAsync(initialUrl.AbsoluteUri);
            var leftSecond = left.Locator(".np-query-pagination-numbers").GetByRole(AriaRole.Link, new() { Name = "2", Exact = true });
            var rightThird = right.Locator(".np-query-pagination-numbers").GetByRole(AriaRole.Link, new() { Name = "3", Exact = true });
            var thirdUrl = new Uri(initialUrl, (await rightThird.GetAttributeAsync("href"))!).AbsoluteUri;
            await leftSecond.ClickAsync();
            await staleStarted.Task.WaitAsync(wait, cancellationToken);
            await Assertions.Expect(left).ToHaveAttributeAsync("aria-busy", "true");
            await rightThird.ClickAsync();
            await Assertions.Expect(page).ToHaveURLAsync(thirdUrl);
            await Assertions.Expect(rightResult).ToHaveTextAsync(titles[2]);
            await Assertions.Expect(rightResult).ToBeFocusedAsync();

            var stale = await page.RunAndWaitForResponseAsync(() =>
            {
                releaseStale.SetResult();
                return Task.CompletedTask;
            }, response => HasParameter(new Uri(response.Url), "query-901-page=2"));
            Assert.True(stale.Ok);
            Assert.Null(await stale.FinishedAsync());
            await page.EvaluateAsync("() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))");
            await Assertions.Expect(page).ToHaveURLAsync(thirdUrl);
            await Assertions.Expect(leftResult).ToHaveTextAsync(titles[0]);
            await Assertions.Expect(rightResult).ToHaveTextAsync(titles[2]);
            await Assertions.Expect(rightResult).ToBeFocusedAsync();
            await Assertions.Expect(busy).ToHaveCountAsync(0);
        }
        finally
        {
            releaseHover.TrySetResult();
            releaseStale.TrySetResult();
        }

        static bool HasParameter(Uri url, string parameter) => url.Query.Split(['?', '&']).Contains(parameter, StringComparer.Ordinal);

        object Query(int queryId) => new
        {
            type = "core/query",
            attrs = new
            {
                queryId,
                enhancedPagination = true,
                query = new { inherit = false },
                perPage = 1,
                postType = "page",
                orderBy = "title",
                order = "asc",
                search = prefix,
            },
            children = new[]
            {
                new
                {
                    type = "core/post-template",
                    children = new object[] { new { type = "core/post-title", attrs = new { isLink = true } } },
                },
                new
                {
                    type = "core/query-pagination",
                    children = new object[]
                    {
                        new { type = "core/query-pagination-previous" },
                        new { type = "core/query-pagination-numbers" },
                        new { type = "core/query-pagination-next" },
                    },
                },
            },
        };
    }

    /// <summary>以固定发布日期建三篇公开文章与一篇置顶草稿，记录需清除置顶的文章并核验 REST 写入结果。</summary>
    private static async Task<QueryTerms> SeedAsync(IPage page, string prefix, List<long> stickyIds)
    {
        var categoryName = "分类" + prefix[^8..];
        var childName = "子分类" + prefix[^8..];
        var tagName = "标签" + prefix[^8..];
        var excludedTagName = "排除标签" + prefix[^8..];
        var category = await page.EvaluateAsync<JsonElement>(WriteFixtureScript, new { path = "/terms/category", body = new { name = categoryName } });
        var categoryId = category.GetProperty("id").GetInt64();
        var child = await page.EvaluateAsync<JsonElement>(WriteFixtureScript, new { path = "/terms/category", body = new { name = childName, parentId = categoryId } });
        var childId = child.GetProperty("id").GetInt64();
        var tag = await page.EvaluateAsync<JsonElement>(WriteFixtureScript, new { path = "/terms/tag", body = new { name = tagName } });
        var tagId = tag.GetProperty("id").GetInt64();
        var excludedTag = await page.EvaluateAsync<JsonElement>(WriteFixtureScript, new { path = "/terms/tag", body = new { name = excludedTagName } });
        var excludedTagId = excludedTag.GetProperty("id").GetInt64();
        var posts = new[]
        {
            (Suffix: "Alpha", Date: "2025-02-01T00:00:00Z", Sticky: false, Status: "published"),
            (Suffix: "Beta", Date: "2025-01-01T00:00:00Z", Sticky: true, Status: "published"),
            (Suffix: "Gamma", Date: "2025-03-01T00:00:00Z", Sticky: false, Status: "published"),
            (Suffix: "Draft", Date: "2025-04-01T00:00:00Z", Sticky: true, Status: "draft"),
        };
        foreach (var post in posts)
        {
            var created = await page.EvaluateAsync<JsonElement>(WriteFixtureScript, new
            {
                path = "/content/post",
                body = new
                {
                    title = prefix + " " + post.Suffix,
                    status = post.Status,
                    publishedAt = post.Date,
                    sticky = post.Sticky,
                    text = "查询场景的种子正文。",
                    terms = new Dictionary<string, long[]>
                    {
                        ["category"] = [post.Suffix == "Alpha" ? childId : categoryId],
                        ["tag"] = post.Suffix == "Alpha" ? [] : [tagId, excludedTagId],
                    },
                },
            });
            var id = created.GetProperty("id").GetInt64();
            if (post.Sticky)
            {
                stickyIds.Add(id);
            }

            using var content = JsonDocument.Parse(await FetchContentAsync(page, id));
            var stored = content.RootElement;
            Assert.Equal(prefix + " " + post.Suffix, stored.GetProperty("title").GetString());
            Assert.Equal(post.Status, stored.GetProperty("status").GetString());
            Assert.Equal(post.Sticky, stored.GetProperty("sticky").GetBoolean());
        }

        return new QueryTerms(categoryId, childId, tagId, categoryName, childName, tagName, excludedTagName);
    }

    /// <summary>当前站点场景的分类与标签。</summary>
    private sealed record QueryTerms(long Category, long Child, long Tag, string CategoryName, string ChildName, string TagName, string ExcludedTagName);

    /// <summary>通过真实候选列表选中既有术语。</summary>
    private static async Task SelectTermAsync(ILocator panel, string label, string name)
    {
        var input = panel.GetByRole(AriaRole.Combobox, new() { Name = label, Exact = true });
        await input.FillAsync(name);
        var option = panel.GetByRole(AriaRole.Option, new() { Name = name, Exact = true });
        await ExpectVisibleAsync(option);
        await option.ClickAsync();
        await Assertions.Expect(input).ToHaveValueAsync("");
        await input.PressAsync("Escape");
    }

    /// <summary>通过真实插入器搜索并插入循环查询。</summary>
    private static async Task InsertQueryAsync(IPage page)
    {
        await page.Locator(".npe-header__inserter-toggle").ClickAsync();
        var inserter = page.Locator(".npe-ins");
        await Assertions.Expect(inserter.Locator(".npe-ins-search__input")).ToBeFocusedAsync();
        await inserter.Locator(".npe-ins-search__input").FillAsync("循环查询");
        await inserter.Locator(".npe-ins-item", new LocatorLocatorOptions { HasText = "循环查询" }).ClickAsync();
        await inserter.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器", Exact = true }).ClickAsync();
        await Assertions.Expect(inserter).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc [data-block='core/query']")).ToHaveCountAsync(1);
    }

    /// <summary>从文档概览选中循环查询，并展开右栏的区块设置。</summary>
    private static async Task<ILocator> SelectQueryAsync(IPage page)
    {
        await page.Locator(".npe-header__overview-toggle").ClickAsync();
        var overview = page.Locator(".npe-list-view-panel");
        await overview.Locator(".npe-lv__button", new LocatorLocatorOptions { HasText = "循环查询" }).ClickAsync();
        await overview.GetByRole(AriaRole.Button, new() { Name = "关闭", Exact = true }).ClickAsync();
        await Assertions.Expect(overview).ToHaveCountAsync(0);
        var settings = page.Locator(".npe-header__sidebar-toggle");
        if (await settings.GetAttributeAsync("aria-expanded") != "true")
        {
            await settings.ClickAsync();
        }

        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
        var panel = page.Locator(".npe-query");
        await ExpectVisibleAsync(panel);
        await panel.GetByRole(AriaRole.Tab, new() { Name = "设置", Exact = true }).ClickAsync();
        return panel;
    }

    /// <summary>同时核验全部结果、唯一编辑项与其余预览项，等待真实标题完成刷新。</summary>
    private static async Task ExpectResultsAsync(IPage page, params string[] titles)
    {
        var template = page.Locator(".npe-query-template");
        await Assertions.Expect(template).ToHaveCountAsync(1);
        await Assertions.Expect(template.Locator(".npe-query-template__list > li"))
            .ToHaveCountAsync(titles.Length, new() { Timeout = Timeout });
        await Assertions.Expect(template.Locator(".npe-query-template__list > li .np-post-title"))
            .ToHaveTextAsync(titles, new() { Timeout = Timeout });
        await Assertions.Expect(template.Locator(".npe-query-template__active:visible")).ToHaveCountAsync(1);
        await Assertions.Expect(template.Locator("li.npe-query-template__preview[role=button]"))
            .ToHaveCountAsync(titles.Length - 1);
        await Assertions.Expect(template.Locator(".np-post-date time")).ToHaveCountAsync(titles.Length);
        await Assertions.Expect(template.Locator("[data-state=loading], [aria-busy=true]"))
            .ToHaveCountAsync(0, new() { Timeout = Timeout });
    }

    /// <summary>默认属性按序列化契约省略，非默认查询条件与唯一模板必须完整持久化。</summary>
    private static void AssertQueryBody(string body, string prefix, QueryTerms terms)
    {
        using var document = JsonDocument.Parse(body);
        var blocks = document.RootElement.GetProperty("blocks").EnumerateArray().SelectMany(Descendants).ToArray();
        var query = Assert.Single(blocks, block => block.GetProperty("type").GetString() == "core/query");
        var attrs = query.GetProperty("attrs");
        Assert.Equal(prefix, attrs.GetProperty("search").GetString());
        Assert.Equal(2, attrs.GetProperty("perPage").GetInt32());
        Assert.Equal("title", attrs.GetProperty("orderBy").GetString());
        Assert.Equal("desc", attrs.TryGetProperty("order", out var order) ? order.GetString() : "desc");
        Assert.Equal("", attrs.TryGetProperty("sticky", out var sticky) ? sticky.GetString() : "");
        Assert.Equal("post", attrs.TryGetProperty("postType", out var postType) ? postType.GetString() : "post");
        Assert.False(attrs.TryGetProperty("inherit", out var inherit) && inherit.GetBoolean());
        var filters = attrs.GetProperty("termFilters").EnumerateArray().ToArray();
        Assert.Equal(3, filters.Length);
        foreach (var expected in new[] { (Taxonomy: "category", Id: terms.Category, Exclude: false), (Taxonomy: "category", Id: terms.Child, Exclude: true), (Taxonomy: "tag", Id: terms.Tag, Exclude: false) })
        {
            var filter = Assert.Single(filters, item => item.GetProperty("taxonomy").GetString() == expected.Taxonomy
                && (item.TryGetProperty("exclude", out var exclude) && exclude.GetBoolean()) == expected.Exclude);
            Assert.Equal([expected.Id], filter.GetProperty("ids").EnumerateArray().Select(static item => item.GetInt64()));
        }

        var queryChildren = query.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(["core/post-template", "core/query-pagination", "core/query-no-results"], queryChildren.Select(child => child.GetProperty("type").GetString()));
        var template = queryChildren[0];
        Assert.Equal("core/post-template", template.GetProperty("type").GetString());
        var children = template.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(["core/post-title", "core/post-date"], children.Select(child => child.GetProperty("type").GetString()).ToArray());
        Assert.False(children[0].TryGetProperty("attrs", out var titleAttrs)
            && titleAttrs.TryGetProperty("isLink", out var isLink)
            && isLink.GetBoolean());
        Assert.Single(blocks, block => block.GetProperty("type").GetString() == "core/post-template");
        Assert.Single(blocks, block => block.GetProperty("type").GetString() == "core/post-title");
        Assert.Single(blocks, block => block.GetProperty("type").GetString() == "core/post-date");
        var ids = blocks.Select(block => block.GetProperty("id").GetString()).ToArray();
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>遍历持久化正文，捕捉被误写成多个副本的模板及子块。</summary>
    private static IEnumerable<JsonElement> Descendants(JsonElement block)
    {
        yield return block;
        if (block.TryGetProperty("children", out var children))
        {
            foreach (var child in children.EnumerateArray().SelectMany(Descendants))
            {
                yield return child;
            }
        }
    }

    /// <summary>从文档概览选择唯一名称的查询子区块。</summary>
    private static async Task<ILocator> SelectBlockAsync(IPage page, string name)
    {
        await page.Locator(".npe-header__overview-toggle").ClickAsync();
        var overview = page.Locator(".npe-list-view-panel");
        foreach (var ancestor in name == "页码" ? new[] { "循环查询", "分页" } : ["循环查询"])
        {
            var row = overview.GetByRole(AriaRole.Row).Filter(new() { Has = page.GetByText(ancestor, new() { Exact = true }) });
            // 列表视图先自动展开当前区块的祖先；编辑链接文本时选择仍可能停留在分页容器。
            if (ancestor == "分页" && await row.GetAttributeAsync("aria-expanded") == "false")
            {
                await row.Locator(".npe-lv__expander").ClickAsync();
            }

            await Assertions.Expect(row).ToHaveAttributeAsync("aria-expanded", "true");
        }

        await overview.Locator(".npe-lv__button", new LocatorLocatorOptions { HasText = name }).ClickAsync();
        await overview.GetByRole(AriaRole.Button, new() { Name = "关闭", Exact = true }).ClickAsync();
        return page.Locator(".npe-sidebar__panel");
    }

    /// <summary>通过显示菜单启用尚未显示的查询字段。</summary>
    private static async Task ShowDisplayFieldAsync(IPage page, ILocator panel, string name)
    {
        await panel.GetByRole(AriaRole.Button, new() { Name = "显示 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 " + name, Exact = true }).ClickAsync();
        await page.Keyboard.PressAsync("Escape");
    }

    /// <summary>设置栏可见、预览就绪且布局稳定后禁用动画截图。</summary>
    private static async Task ScreenshotAsync(IPage page, string fileName)
    {
        await ExpectVisibleAsync(page.Locator(".npe-query"));
        await Assertions.Expect(page.Locator(".npe-doc [aria-busy=true], .npe-doc [data-state=loading]"))
            .ToHaveCountAsync(0, new() { Timeout = Timeout });
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        await page.Mouse.MoveAsync(1000, 800);
        var app = await page.Locator(".npe-app").ElementHandleAsync();
        Assert.NotNull(app);
        await app.WaitForElementStateAsync(ElementState.Stable);
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "query");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new PageScreenshotOptions
        {
            Path = Path.Combine(directory, fileName),
            Animations = ScreenshotAnimations.Disabled,
        });
    }
}
