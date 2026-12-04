using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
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

    [Fact]
    public async Task 缓存命中文章页在严格CSP下懒加载防伪提交首条评论()
    {
        Ready();
        const string slug = "cached-comment-e2e";
        const string permalink = "/" + slug;
        var comment = "缓存页首条评论 " + Guid.NewGuid().ToString("N")[..6];

        var dataDirectory = Path.Combine(Path.GetTempPath(), "netpress-e2e-cached-comment", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        Process? cachedHost = null;
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var baseUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);

            await RunCliAsync(dataDirectory, "install", "--name", "CachedE2E", "--url", baseUrl, "--locale", "zh-CN", "--time-zone", "Asia/Shanghai",
                "--admin-user", HostFixture.AdminUser, "--admin-email", HostFixture.AdminEmail, "--admin-password", HostFixture.AdminPassword);
            await RunCliAsync(dataDirectory, "content", "create", "--type", "post", "--title", "Cached Comment E2E", "--slug", slug, "--status", "published", "--body", "缓存页面评论端到端测试正文。");

            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = RepoPaths.Root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(RepoPaths.HostDll);
            start.ArgumentList.Add("--contentRoot");
            start.ArgumentList.Add(RepoPaths.HostContentRoot);
            start.ArgumentList.Add("--urls");
            start.ArgumentList.Add(baseUrl);
            start.Environment["DataDirectory"] = dataDirectory;
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            start.Environment["Caching__Pages__Enabled"] = "true";
            start.Environment["Caching__Pages__Paths__0"] = permalink;
            start.Environment["Themes__ContentSecurityPolicy"] = "default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; img-src * data:";
            start.Environment["Plugins__EnableOfficialMarketplace"] = "false";
            start.Environment["Logging__LogLevel__Default"] = "Warning";

            cachedHost = Process.Start(start) ?? throw new InvalidOperationException("无法启动带页面缓存的 E2E 宿主。");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(60))
            {
                if (cachedHost.HasExited)
                    throw new InvalidOperationException($"缓存 E2E 宿主提前退出：{cachedHost.ExitCode}");
                try
                {
                    using var health = await http.GetAsync(new Uri(baseUrl + "/health"), TestContext.Current.CancellationToken);
                    if (health.StatusCode == HttpStatusCode.OK)
                        break;
                }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) { }
                await Task.Delay(250, TestContext.Current.CancellationToken);
            }

            // 预热缓存后，用干净匿名浏览器上下文验证第 2 次 GET 命中缓存、无 np_csrf、CSP nonce 一致，并直接通过键盘完成零评论首条留言
            using (var warmup = await http.GetAsync(new Uri(baseUrl + permalink), TestContext.Current.CancellationToken))
                Assert.Equal(HttpStatusCode.OK, warmup.StatusCode);

            await using var guestContext = await Host.Browser.NewContextAsync(new BrowserNewContextOptions
            {
                BaseURL = baseUrl,
                ViewportSize = new ViewportSize { Width = 1440, Height = 900 },
                Locale = "zh-CN",
            });
            var guestPage = await guestContext.NewPageAsync();
            var cspViolations = new List<string>();
            guestPage.Console += (_, message) =>
            {
                if (message.Type == "error")
                    cspViolations.Add(message.Text);
            };

            var response = await guestPage.GotoAsync(permalink);
            Assert.NotNull(response);
            Assert.Equal(200, response.Status);
            var headers = await response.AllHeadersAsync();
            Assert.Contains("hit", headers.GetValueOrDefault("cache-status", ""), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("np_csrf=", headers.GetValueOrDefault("set-cookie", ""), StringComparison.Ordinal);

            var commentForm = guestPage.Locator(".np-post-comments-form");
            var lazyInput = commentForm.Locator("input[data-np-csrf-lazy='/api/v1/account/csrf']");
            await Assertions.Expect(lazyInput).ToHaveCountAsync(1);
            Assert.Equal("", await lazyInput.InputValueAsync());

            await commentForm.Locator("input[name=authorName]").FillAsync("缓存访客");
            await commentForm.Locator("input[name=authorEmail]").FillAsync("cached-" + Guid.NewGuid().ToString("N")[..6] + "@example.com");
            await commentForm.Locator("textarea[name=body]").FillAsync(comment);
            await commentForm.GetByRole(AriaRole.Button, new() { Name = "发表评论", Exact = true }).PressAsync("Enter");

            var comments = guestPage.Locator(".np-block-comments");
            await Assertions.Expect(comments).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await Assertions.Expect(comments).ToContainTextAsync(comment, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
            await Assertions.Expect(guestPage.Locator(".comment-awaiting-moderation:visible")).ToHaveCountAsync(1);
            Assert.Empty(cspViolations);
        }
        finally
        {
            if (cachedHost is not null && !cachedHost.HasExited)
            {
                try
                {
                    cachedHost.Kill(entireProcessTree: true);
                }
                catch
                {
                }
            }
            cachedHost?.Dispose();
            try
            {
                Directory.Delete(dataDirectory, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static async Task RunCliAsync(string dataDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoPaths.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(RepoPaths.CliDll);
        start.ArgumentList.Add("--data-directory");
        start.ArgumentList.Add(dataDirectory);
        foreach (var arg in arguments)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 CLI。");
        var stdout = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"CLI 退出码 {process.ExitCode}：{stdout}{stderr}");
    }

    /// <summary>读视图链接上的计数（<c>.np-views__count</c>，形如「（2）」）。</summary>
    private static async Task<int> CountAsync(ILocator tab)
    {
        var text = await tab.Locator(".np-views__count").First.InnerTextAsync();
        return int.Parse(text.Trim().Trim('（', '）'), System.Globalization.CultureInfo.InvariantCulture);
    }
}
