using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// Web Monitor 端到端综合场景（真实 Chromium + 真实宿主）：
/// 1. LoAF（long-animation-frame）归因与强制回流拆解 + 慢交互双向关联 + 无重复上报；
/// 2. nearInput ≥ 600 ms 交互长任务修复与后台定时器长任务区分；
/// 3. 运行时错误（uncaught error / unhandledrejection / console.error）多格式脱敏调用栈与扩展隔离；
/// 4. 操作轨迹（Breadcrumbs）回放与输入框/密码/URL 查询参数严格脱敏；
/// 5. 抽屉折叠上下文展开态保持、出口深拷贝与 LoAF 异常降级 longtask；
/// 6. dispose() 清理与匿名访客零注入门禁。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class WebMonitorFlowTests(HostFixture host) : E2EFlow(host)
{
    private const string PluginId = "netpress.web-monitor";
    private const string PluginVersion = "1.0.0-e2e.1";
    private const string AssemblyFile = "NetPress.Plugins.WebMonitor.dll";

    [Fact]
    public async Task WebMonitor_LoAF归因_异常堆栈_操作轨迹与降级回退完整场景()
    {
        Ready();

        await using var session = await SignInAsync();
        var page = session.Page;

        // 1. 安装并启用当前源码编译的 Web Monitor 插件包
        await UploadAndEnableWebMonitorAsync(page);
        await CheckPostListTimingsAsync(page.Context);

        // 2. 进入后台 Web Monitor 设置页 → 自检沙盒，验证激活态与原生 LoAF 能力
        await page.GotoAsync("/admin/web-monitor");
        await page.WaitForFunctionAsync("() => Boolean(window.__npWebMonitor && window.__npWebMonitor.active === true)", null, new PageWaitForFunctionOptions { Timeout = Timeout });

        var capabilities = await page.EvaluateAsync<JsonElement>("() => window.__npWebMonitor.capabilities");
        Assert.True(capabilities.GetProperty("loaf").GetBoolean(), "Chromium 应启用原生 long-animation-frame 探针");
        Assert.Equal("loaf", capabilities.GetProperty("longFrame").GetString());

        await page.Locator("#wm-tab-sandbox").ClickAsync();
        await Assertions.Expect(page.Locator("[data-wm-sandbox='reflow-300']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 3. 验收标准 1 & 6：触发 300 ms 强制回流长任务，验证 LoAF 归因、forcedLayoutMs、具名入口、无双报与 slow-event 联动
        await page.EvaluateAsync("() => window.__npWebMonitor.clear()");
        await page.Locator("[data-wm-sandbox='reflow-300']").ClickAsync();

        var reflowLongTask = await WaitForIssueAsync(
            page,
            "interaction.long-task",
            issue => issue.TryGetProperty("context", out var ctx)
                && ctx.TryGetProperty("scripts", out var scripts)
                && scripts.GetArrayLength() > 0
                && scripts.EnumerateArray().Any(static s => s.GetProperty("fn").GetString() == "simulateForcedLayoutLongTask"));

        Assert.Equal(1, reflowLongTask.GetProperty("count").GetInt32());
        Assert.Equal("error", reflowLongTask.GetProperty("severity").GetString());
        var reflowCtx = reflowLongTask.GetProperty("context");
        Assert.Equal("loaf", reflowCtx.GetProperty("kind").GetString());
        Assert.True(reflowCtx.GetProperty("nearInput").GetBoolean());
        var reflowBreakdown = reflowCtx.GetProperty("breakdown");
        Assert.True(reflowBreakdown.GetProperty("totalMs").GetInt32() >= 200);
        Assert.True(reflowBreakdown.GetProperty("forcedLayoutMs").GetInt32() > 0, "强制回流耗时应大于 0");
        var topReflowScript = reflowCtx.GetProperty("scripts")[0];
        Assert.Equal("simulateForcedLayoutLongTask", topReflowScript.GetProperty("fn").GetString());
        Assert.Contains("/admin/web-monitor.js", topReflowScript.GetProperty("url").GetString(), StringComparison.Ordinal);

        var slowEvent = await WaitForIssueAsync(
            page,
            "interaction.slow-event",
            issue => issue.TryGetProperty("context", out var ctx)
                && ctx.TryGetProperty("scripts", out var scripts)
                && scripts.GetArrayLength() > 0);
        Assert.Contains("回调执行", slowEvent.GetProperty("detail").GetString() ?? string.Empty, StringComparison.Ordinal);

        var reflowMd = await page.EvaluateAsync<string>("() => window.__npWebMonitor.exportMarkdown()");
        Assert.Contains("- Top Scripts:", reflowMd, StringComparison.Ordinal);
        Assert.Contains("simulateForcedLayoutLongTask", reflowMd, StringComparison.Ordinal);

        // 4. 验收标准 2：触发 800 ms 长任务（>600 ms），验证 nearInput 仍为 true；后台定时器长任务为 false
        await page.EvaluateAsync("() => window.__npWebMonitor.clear()");
        Assert.Empty(await page.EvaluateAsync<JsonElement[]>("() => window.__npWebMonitor.getBreadcrumbs()"));

        await page.Locator("[data-wm-sandbox='block-800']").ClickAsync();
        var heavyTask = await WaitForIssueAsync(
            page,
            "interaction.long-task",
            issue => issue.TryGetProperty("context", out var ctx)
                && ctx.TryGetProperty("breakdown", out var bd)
                && bd.GetProperty("totalMs").GetInt32() >= 600);
        Assert.True(heavyTask.GetProperty("context").GetProperty("nearInput").GetBoolean(), ">=600ms 交互长任务必须保留 nearInput=true");

        await Task.Delay(750, TestContext.Current.CancellationToken);
        await page.EvaluateAsync("""
            () => {
              setTimeout(function sandboxBackgroundLongTask() {
                const end = performance.now() + 220;
                while (performance.now() < end) {}
              }, 20);
            }
            """);
        var bgTask = await WaitForIssueAsync(
            page,
            "interaction.long-task",
            issue => issue.TryGetProperty("context", out var ctx)
                && ctx.TryGetProperty("scripts", out var scripts)
                && scripts.EnumerateArray().Any(static s =>
                    s.GetProperty("invoker").GetString() == "TimerHandler:setTimeout"
                    || s.GetProperty("fn").GetString() == "sandboxBackgroundLongTask"));
        Assert.False(bgTask.GetProperty("context").GetProperty("nearInput").GetBoolean(), "超过输入窗口后的定时器任务应标记 nearInput=false");

        // 5. 验收标准 3 & 4：运行时异常堆栈、查询参数与扩展来源脱敏、无 monitor.js 包装帧、console.error 对象 URL 脱敏
        await page.EvaluateAsync("() => window.__npWebMonitor.clear()");
        var observedPageErrors = new List<string>();
        void OnPageError(object? _, string err) => observedPageErrors.Add(err);
        page.PageError += OnPageError;
        try
        {
            await page.Locator("[data-wm-sandbox='js-error']").ClickAsync();
            await page.Locator("[data-wm-sandbox='promise-rejection']").ClickAsync();
            await page.Locator("[data-wm-sandbox='console-error']").ClickAsync();

            await page.EvaluateAsync("""
                () => {
                  const extErr = new Error("Extension boom https://example.test/api?token=secret&tab=general");
                  extErr.stack = [
                    "Error: Extension boom",
                    "    at extHandler (chrome-extension://abcdefghijklmnop/content.js?token=secret&tab=general:42:9)",
                    "    at async https://127.0.0.1/app.js?token=secret&tab=general:10:3",
                    "firefoxFrame@https://127.0.0.1/ff.js?token=secret&tab=general:88:12",
                    "    at internalSelfHelper (/_plugins/netpress.web-monitor/1.0.0-e2e.1/monitor.js:50:3)",
                    "    at npWebMonitorConsoleError (/_plugins/netpress.web-monitor/1.0.0-e2e.1/monitor.js:1:1)"
                  ].join("\n");
                  window.dispatchEvent(new ErrorEvent("error", {
                    message: "Synthetic error https://127.0.0.1/page?token=secret&tab=general",
                    filename: "https://127.0.0.1/bundle.js?token=secret&tab=general",
                    lineno: 15,
                    colno: 7,
                    error: extErr
                  }));
                  console.error({ url: "/p?token=secret&tab=general" });
                  console.error("plain console warning without Error");
                }
                """);

            var jsErrIssue = await WaitForIssueAsync(
                page,
                "runtime.js-error",
                issue => issue.GetProperty("message").GetString()?.Contains("Synthetic error", StringComparison.Ordinal) == true);
            var jsStackJson = JsonSerializer.Serialize(jsErrIssue.GetProperty("context").GetProperty("stack"));
            Assert.Contains("extension:abcdefghijklmnop/content.js?tab=general:42:9", jsStackJson, StringComparison.Ordinal);
            Assert.Contains("/app.js?tab=general:10:3", jsStackJson, StringComparison.Ordinal);
            Assert.Contains("at firefoxFrame (", jsStackJson, StringComparison.Ordinal);
            Assert.Contains("/ff.js?tab=general:88:12", jsStackJson, StringComparison.Ordinal);
            Assert.DoesNotContain("token=secret", jsStackJson, StringComparison.Ordinal);
            Assert.DoesNotContain("monitor.js", jsStackJson, StringComparison.Ordinal);
            Assert.DoesNotContain("token=secret", jsErrIssue.GetProperty("message").GetString() ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("tab=general", jsErrIssue.GetProperty("message").GetString() ?? string.Empty, StringComparison.Ordinal);

            await WaitForIssueAsync(page, "runtime.unhandled-rejection");
            var consoleWithError = await WaitForIssueAsync(
                page,
                "runtime.console-error",
                issue => issue.GetProperty("message").GetString()?.Contains("Sandbox console.error", StringComparison.Ordinal) == true);
            Assert.True(consoleWithError.GetProperty("context").GetProperty("stack").GetArrayLength() > 0);

            var consolePlain = await WaitForIssueAsync(
                page,
                "runtime.console-error",
                issue => issue.GetProperty("message").GetString()?.Contains("plain console warning", StringComparison.Ordinal) == true);
            Assert.Equal("callsite", consolePlain.GetProperty("context").GetProperty("stackSource").GetString());
            Assert.True(consolePlain.GetProperty("context").GetProperty("stack").GetArrayLength() > 0);

            var consoleObj = await WaitForIssueAsync(
                page,
                "runtime.console-error",
                issue => issue.GetProperty("message").GetString()?.Contains("/p?tab=general", StringComparison.Ordinal) == true);
            Assert.DoesNotContain("token=secret", consoleObj.GetProperty("message").GetString() ?? string.Empty, StringComparison.Ordinal);
            Assert.NotEmpty(observedPageErrors);
        }
        finally
        {
            page.PageError -= OnPageError;
        }

        // 6. 验收标准 5 & 6：操作轨迹、严格隐私保护（不采集输入框/密码/data:URL）、抽屉展开态保持与深拷贝隔离
        await page.EvaluateAsync("() => window.__npWebMonitor.clear()");
        await page.EvaluateAsync("""
            () => {
              const host = document.querySelector(".wm-admin");
              const text = document.createElement("input");
              text.type = "text";
              text.id = "wm-e2e-secret-text";
              const pass = document.createElement("input");
              pass.type = "password";
              pass.id = "wm-e2e-secret-pass";
              host.append(text, pass);
            }
            """);
        const string sentinel = "SENTINEL_SECRET_VALUE_999";
        await page.Locator("#wm-e2e-secret-text").FillAsync(sentinel);
        await page.Locator("#wm-e2e-secret-pass").FillAsync(sentinel);
        await page.Keyboard.PressAsync("a");
        await page.EvaluateAsync("""
            async () => {
              history.pushState({}, "", "/admin/web-monitor?tab=sandbox");
              document.dispatchEvent(new Event("np:content-replaced"));
              await fetch("data:text/plain,private-note-secret");
            }
            """);
        await page.Locator("[data-wm-sandbox='fetch-404']").ClickAsync();
        var fetchErrIssue = await WaitForIssueAsync(page, "runtime.fetch-error");
        var fetchTrailJson = JsonSerializer.Serialize(fetchErrIssue.GetProperty("context").GetProperty("breadcrumbs"));
        Assert.DoesNotContain("__web_monitor_missing_endpoint__", fetchTrailJson, StringComparison.Ordinal);
        Assert.DoesNotContain("private-note-secret", fetchTrailJson, StringComparison.Ordinal);
        Assert.Contains("fetch GET data:(inline)", fetchTrailJson, StringComparison.Ordinal);

        await page.Locator("[data-wm-sandbox='console-error']").ClickAsync();
        var postFetchConsole = await WaitForIssueAsync(
            page,
            "runtime.console-error",
            issue => issue.GetProperty("message").GetString()?.Contains("Sandbox console.error", StringComparison.Ordinal) == true);
        var trailText = JsonSerializer.Serialize(postFetchConsole.GetProperty("context").GetProperty("breadcrumbs"));
        Assert.Contains("nav /admin/web-monitor?tab=sandbox", trailText, StringComparison.Ordinal);
        Assert.Contains("__web_monitor_missing_endpoint__", trailText, StringComparison.Ordinal);
        Assert.DoesNotContain(sentinel, trailText, StringComparison.Ordinal);

        var md = await page.EvaluateAsync<string>("() => window.__npWebMonitor.exportMarkdown()");
        var json = await page.EvaluateAsync<string>("() => window.__npWebMonitor.exportJson()");
        var allCrumbs = await page.EvaluateAsync<string>("() => JSON.stringify(window.__npWebMonitor.getBreadcrumbs())");
        foreach (var exported in new[] { md, json, allCrumbs })
        {
            Assert.DoesNotContain(sentinel, exported, StringComparison.Ordinal);
            Assert.DoesNotContain("private-note-secret", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("token=secret", exported, StringComparison.Ordinal);
        }
        Assert.Contains("- Stack:", md, StringComparison.Ordinal);
        Assert.Contains("- Trail:", md, StringComparison.Ordinal);

        // 抽屉打开 + 展开详情 + 新问题触发后仍保持展开 + 外部修改返回对象不影响内部状态
        await page.EvaluateAsync("() => window.__npWebMonitor.open()");
        var firstDetails = page.Locator(".npwm-context").First;
        await Assertions.Expect(firstDetails).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await firstDetails.Locator(".npwm-context__summary").ClickAsync();
        await Assertions.Expect(firstDetails).ToHaveAttributeAsync("open", "", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });

        await page.EvaluateAsync("() => console.error('keep-details-open-after-rerender')");
        await WaitForIssueAsync(
            page,
            "runtime.console-error",
            issue => issue.GetProperty("message").GetString()?.Contains("keep-details-open-after-rerender", StringComparison.Ordinal) == true);
        await Assertions.Expect(page.Locator(".npwm-context[open]").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        var cloneIntact = await page.EvaluateAsync<bool>("""
            () => {
              const issues = window.__npWebMonitor.getIssues();
              const target = issues.find(i => i.context && Array.isArray(i.context.breadcrumbs) && i.context.breadcrumbs.length > 0);
              if (!target) return false;
              const origLen = target.context.breadcrumbs.length;
              target.context.breadcrumbs.push("MUTATED");
              const reRead = window.__npWebMonitor.getIssues().find(i => i.ruleId === target.ruleId && i.message === target.message);
              return reRead && reRead.context.breadcrumbs.length === origLen;
            }
            """);
        Assert.True(cloneIntact, "getIssues() 返回的 context 必须深拷贝隔离");

        // 7. LoAF 注册抛错时优雅回退 longtask，且 >=600ms 点击仍保持 nearInput=true
        var fallbackContext = await Host.NewContextAsync();
        await fallbackContext.AddInitScriptAsync("""
            (() => {
              const origObserve = PerformanceObserver.prototype.observe;
              PerformanceObserver.prototype.observe = function(options) {
                if (options && (options.type === "long-animation-frame" || options.entryTypes?.includes?.("long-animation-frame"))) {
                  throw new TypeError("Simulated unsupported LoAF");
                }
                return origObserve.apply(this, arguments);
              };
            })();
            """);
        try
        {
            // 使用独立 page 并复用已登录管理员 Cookie
            var cookies = await page.Context.CookiesAsync();
            await fallbackContext.AddCookiesAsync(cookies.Select(static c => new Cookie
            {
                Name = c.Name,
                Value = c.Value,
                Domain = c.Domain,
                Path = c.Path,
                HttpOnly = c.HttpOnly,
                Secure = c.Secure,
                SameSite = c.SameSite,
            }));
            var fallbackPage = await fallbackContext.NewPageAsync();
            await fallbackPage.GotoAsync("/admin/web-monitor");
            await fallbackPage.WaitForFunctionAsync("() => Boolean(window.__npWebMonitor && window.__npWebMonitor.active === true)", null, new PageWaitForFunctionOptions { Timeout = Timeout });
            var fbCaps = await fallbackPage.EvaluateAsync<JsonElement>("() => window.__npWebMonitor.capabilities");
            Assert.False(fbCaps.GetProperty("loaf").GetBoolean());
            Assert.Equal("longtask", fbCaps.GetProperty("longFrame").GetString());

            await fallbackPage.Locator("#wm-tab-sandbox").ClickAsync();
            await fallbackPage.Locator("[data-wm-sandbox='block-800']").ClickAsync();
            var ltIssue = await WaitForIssueAsync(
                fallbackPage,
                "interaction.long-task",
                issue => issue.TryGetProperty("context", out var ctx)
                    && ctx.GetProperty("kind").GetString() == "longtask"
                    && ctx.GetProperty("breakdown").GetProperty("totalMs").GetInt32() >= 600);
            Assert.True(ltIssue.GetProperty("context").GetProperty("nearInput").GetBoolean());
            Assert.Equal("error", ltIssue.GetProperty("severity").GetString());
        }
        finally
        {
            await fallbackContext.CloseAsync();
        }

        // 8. 生命周期 dispose() 清理与匿名访客零注入门禁
        await page.EvaluateAsync("() => window.__npWebMonitor.dispose()");
        Assert.Equal(0, await page.Locator("#np-web-monitor-root").CountAsync());
        Assert.True(await page.EvaluateAsync<bool>("() => window.__npWebMonitor === undefined"));

        await using (var guest = await VisitAsync())
        {
            await guest.Page.GotoAsync("/");
            Assert.Equal(0, await guest.Page.Locator("[data-np-wm]").CountAsync());
            Assert.Equal(0, await guest.Page.Locator("script[src*='monitor.js']").CountAsync());
        }

        // 9. 收尾停用插件，保持集合共享宿主状态干净
        await page.GotoAsync("/admin/plugins");
        var row = page.Locator($"tbody tr[data-plugin='{PluginId}']").First;
        await Assertions.Expect(row).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await row.Locator($"button[value='disable:{PluginId}']").ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }

    // 独立标签页回放文章列表的帧和交互时序，不改变主场景的原生 Chromium 探针。
    private static async Task CheckPostListTimingsAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        try
        {
            await page.AddInitScriptAsync("""
                (() => {
                  const callbacks = new Map();
                  window.PerformanceObserver = class extends PerformanceObserver {
                    constructor(callback) { super(callback); this.callback = callback; }
                    observe(options) {
                      if (["event", "long-animation-frame"].includes(options.type)) callbacks.set(options.type, this.callback);
                      else super.observe(options);
                    }
                  };
                  window.emitTiming = (type, entries) => callbacks.get(type)({ getEntries: () => entries });
                })();
                """);
            await page.GotoAsync("/admin/posts");
            await page.WaitForFunctionAsync("() => window.__npWebMonitor?.active");
            var result = await page.EvaluateAsync<JsonElement>("""
                () => {
                  const wm = window.__npWebMonitor;
                  const link = document.querySelector("a.np-th-sort");
                  const toast = document.querySelector(".npwm-toast");
                  const frame = (startTime, duration = 72, blockingDuration = 0) => emitTiming("long-animation-frame", [{
                    startTime, duration, blockingDuration, renderStart: startTime + duration - 1,
                    scripts: [{ duration: 13, forcedStyleAndLayoutDuration: 4, invoker: "Promise.resolve", invokerType: "resolve-promise" }]
                  }]);
                  const events = startTime => emitTiming("event", ["pointerdown", "pointerup", "click"].map(name => ({
                    name, target: link, startTime, duration: 128, processingStart: startTime + 20, processingEnd: startTime + 24
                  })));
                  const read = () => wm.getIssues().find(i => i.ruleId === "interaction.long-task");
                  const begin = () => {
                    wm.clear();
                    link.addEventListener("click", e => e.preventDefault(), { once: true });
                    link.click();
                    return performance.now();
                  };

                  let t = begin();
                  frame(t + 19);
                  const quiet = { issue: read(), hidden: toast.hidden, markdown: wm.exportMarkdown() };
                  const observer = new MutationObserver(() => {});
                  observer.observe(toast.querySelector(".npwm-toast__msg"), { childList: true });
                  events(t);
                  const lateEvent = read();
                  const notifications = observer.takeRecords().length;
                  observer.disconnect();

                  t = begin();
                  events(t);
                  frame(t + 19);
                  const earlyEvent = read();
                  const linked = wm.getIssues().filter(i => i.ruleId === "interaction.slow-event" && i.context.breakdown?.totalMs === 72);

                  t = begin();
                  frame(t + 19);
                  frame(t + 120, 60, 10);
                  frame(t + 240, 95);
                  const mixed = read();
                  t = begin();
                  frame(t + 19, 100);
                  const boundary = read();

                  // 零阻塞、无脚本/渲染归因的空长帧（如 466 ms）应降级为静默 hint，不弹红灯；但重叠慢交互仍升级为 warn。
                  t = begin();
                  emitTiming("long-animation-frame", [{
                    startTime: t + 19, duration: 466, blockingDuration: 0, scripts: []
                  }]);
                  const emptyUnblocked = { issue: read(), hidden: toast.hidden };
                  events(t);
                  const emptyLateEvent = read();

                  // 真正阻塞的空脚本长帧（blockingDuration > 0）仍应标为 error。
                  t = begin();
                  emitTiming("long-animation-frame", [{
                    startTime: t + 19, duration: 250, blockingDuration: 180, scripts: []
                  }]);
                  const blockedEmpty = read();

                  return { quiet, lateEvent, earlyEvent, notifications, linked: linked.length, mixed, boundary, emptyUnblocked, emptyLateEvent, blockedEmpty };
                }
                """);
            var quiet = result.GetProperty("quiet");
            Assert.Equal("hint", quiet.GetProperty("issue").GetProperty("severity").GetString());
            Assert.True(quiet.GetProperty("hidden").GetBoolean());
            Assert.Contains("[HINT]", quiet.GetProperty("markdown").GetString(), StringComparison.Ordinal);
            Assert.Equal(4, quiet.GetProperty("issue").GetProperty("context").GetProperty("breakdown").GetProperty("forcedLayoutMs").GetInt32());
            foreach (var key in new[] { "lateEvent", "earlyEvent", "boundary", "emptyLateEvent" })
            {
                Assert.Equal("warn", result.GetProperty(key).GetProperty("severity").GetString());
                Assert.Equal(1, result.GetProperty(key).GetProperty("count").GetInt32());
            }

            var emptyUnblocked = result.GetProperty("emptyUnblocked");
            Assert.Equal("hint", emptyUnblocked.GetProperty("issue").GetProperty("severity").GetString());
            Assert.True(emptyUnblocked.GetProperty("hidden").GetBoolean());
            Assert.Equal("error", result.GetProperty("blockedEmpty").GetProperty("severity").GetString());

            Assert.Equal(1, result.GetProperty("notifications").GetInt32());
            Assert.Equal(3, result.GetProperty("linked").GetInt32());
            var mixed = result.GetProperty("mixed");
            Assert.Equal("warn", mixed.GetProperty("severity").GetString());
            Assert.Equal(3, mixed.GetProperty("count").GetInt32());
            Assert.Equal(10, mixed.GetProperty("context").GetProperty("breakdown").GetProperty("blockingMs").GetInt32());
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    private static async Task UploadAndEnableWebMonitorAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await Assertions.Expect(form).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{PluginId}.{PluginVersion}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = BuildWebMonitorPackage(),
        });

        await form.Locator("input[name=enable]").CheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();

        var done = page.Locator("#np-install-done");
        await Assertions.Expect(done).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已安装", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync(PluginId, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(done).ToContainTextAsync("已生效", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }

    private static async Task<JsonElement> WaitForIssueAsync(IPage page, string ruleId, Func<JsonElement, bool>? predicate = null)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(15))
        {
            var issues = await page.EvaluateAsync<JsonElement>(
                "id => window.__npWebMonitor ? window.__npWebMonitor.getIssues({ currentPageOnly: false }).filter(i => i.ruleId === id) : []",
                ruleId);
            foreach (var issue in issues.EnumerateArray())
            {
                if (predicate is null || predicate(issue))
                {
                    return issue.Clone();
                }
            }

            await Task.Delay(80, TestContext.Current.CancellationToken);
        }

        var dump = await page.EvaluateAsync<string>("() => window.__npWebMonitor ? window.__npWebMonitor.exportJson() : '{}'");
        Assert.Fail($"等待规则 {ruleId} 超时。当前监控输出：\n{dump}");
        return default;
    }

    private static byte[] BuildWebMonitorPackage()
    {
        var binDir = RepoPaths.Bin("NetPress.Plugins.WebMonitor");
        var assemblyPath = Path.Combine(binDir, AssemblyFile);
        if (!File.Exists(assemblyPath))
        {
            throw new InvalidOperationException($"缺少 WebMonitor 编译产物：{assemblyPath}");
        }

        var manifest = $$"""
            {
              "id": "{{PluginId}}",
              "name": "Web Monitor",
              "version": "{{PluginVersion}}",
              "description": "Web Monitor E2E Package",
              "authors": ["NetPress"],
              "license": "Apache-2.0",
              "requires": { "netpress": ">=0.1.0" },
              "assembly": "{{AssemblyFile}}",
              "category": "tools"
            }
            """;
        var nuspec = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{PluginId}</id>
                <version>{PluginVersion}</version>
                <description>Web Monitor E2E Package</description>
                <authors>NetPress</authors>
              </metadata>
            </package>
            """;

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddZipEntry(zip, "plugin.json", Encoding.UTF8.GetBytes(manifest));
            AddZipEntry(zip, "lib/net10.0/" + AssemblyFile, File.ReadAllBytes(assemblyPath));
            AddFolderToZip(zip, Path.Combine(binDir, "wwwroot"), "wwwroot");
            AddFolderToZip(zip, Path.Combine(binDir, "languages"), "languages");
            AddZipEntry(zip, PluginId + ".nuspec", Encoding.UTF8.GetBytes(nuspec));
        }

        return buffer.ToArray();
    }

    private static void AddFolderToZip(ZipArchive zip, string sourceDir, string entryPrefix)
    {
        if (!Directory.Exists(sourceDir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(file).StartsWith("._", StringComparison.Ordinal))
            {
                continue;
            }

            var rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            AddZipEntry(zip, $"{entryPrefix}/{rel}", File.ReadAllBytes(file));
        }
    }

    private static void AddZipEntry(ZipArchive zip, string path, byte[] content)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        stream.Write(content);
    }
}
