using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>Chromium 手机触屏视口中的连续写作验收；模拟设备，不代表真机或系统输入法验收。</summary>
public sealed class EditorMobileTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>在同一页面触摸写中文、换行、选择区块和开关面板，再通过可点击按钮保存并重开。</summary>
    [Fact]
    public async Task 手机触屏写作_中文换行与区块面板_保存重开保留正文()
    {
        Ready();
        await using var session = await SignInAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 390, Height = 844 },
            IsMobile = true,
            HasTouch = true,
            DeviceScaleFactor = 1,
        });
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        var stage = "打开编辑器";
        try
        {
            await OpenBlockEditorAsync(page);
            Assert.True(await page.EvaluateAsync<bool>("matchMedia('(pointer: coarse)').matches && navigator.maxTouchPoints > 0"));
            Assert.Equal(390, await page.EvaluateAsync<int>("innerWidth"));
            var header = page.Locator(".npe-app__header");
            await Assertions.Expect(header).ToHaveCSSAsync("height", "64px");
            await Assertions.Expect(header.GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true })).ToHaveCountAsync(0);
            await Assertions.Expect(header.GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true })).ToHaveCountAsync(0);

            stage = "关闭初始检查器，恢复写作画布";
            var settings = page.Locator(".npe-header__sidebar-toggle");
            if (await settings.GetAttributeAsync("aria-expanded") == "true")
            {
                await TapAsync(settings);
            }

            await Assertions.Expect(settings).ToHaveAttributeAsync("aria-expanded", "false");
            await Assertions.Expect(page.Locator(".npe-app__sidebar")).ToHaveCountAsync(0);
            await AssertCanvasWidthAsync(page);

            stage = "触摸标题并输入中文正文和换行";
            var title = "手机写作 " + Guid.NewGuid().ToString("N")[..6];
            await TapAsync(page.Locator(".npe-post-title"));
            await page.Keyboard.InsertTextAsync(title);
            await page.Keyboard.PressAsync("Enter");
            const string first = "触屏写作第一段，中文可以完整保存。";
            const string second = "换行后的第二段，继续记录旅途见闻。";
            await page.Keyboard.InsertTextAsync(first);
            await page.Keyboard.PressAsync("Enter");
            await page.Keyboard.InsertTextAsync(second);
            await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveCountAsync(2);
            await Assertions.Expect(page.Locator(".npe-doc > p").Nth(0)).ToHaveTextAsync(first);
            await Assertions.Expect(page.Locator(".npe-doc > p").Nth(1)).ToHaveTextAsync(second);
            await ScreenshotAsync(page, "writing");

            stage = "触摸文档概览并选中正文区块";
            var overview = page.Locator(".npe-header__overview-toggle");
            await TapAsync(overview);
            await Assertions.Expect(overview).ToHaveAttributeAsync("aria-expanded", "true");
            var tree = page.Locator(".npe-app__secondary .npe-lv__button");
            await Assertions.Expect(tree).ToHaveCountAsync(2);
            await TapAsync(tree.First);
            await Assertions.Expect(page.Locator(".npe-lv tr[role=row]").First).ToHaveAttributeAsync("aria-selected", "true");
            await ScreenshotAsync(page, "overview");
            var left = page.Locator(".npe-app__secondary.is-open");
            var sidebar = page.Locator(".npe-app__sidebar.is-open");
            await Assertions.Expect(left).ToHaveCSSAsync("width", "390px");
            // 参考站的设置和概览各自记住开关；在手机上，设置盖住概览。
            await TapAsync(settings);
            await Assertions.Expect(overview).ToHaveAttributeAsync("aria-expanded", "true");
            await Assertions.Expect(settings).ToHaveAttributeAsync("aria-expanded", "true");
            await Assertions.Expect(sidebar).ToHaveCSSAsync("width", "390px");
            await Assertions.Expect(sidebar).ToHaveCSSAsync("height", "734px");
            await Assertions.Expect(page.Locator(".npe-app__footer")).ToBeHiddenAsync();
            Assert.True(await sidebar.EvaluateAsync<bool>("panel => panel.contains(document.elementFromPoint(195, 190))"));
            await page.SetViewportSizeAsync(782, 844);
            await Assertions.Expect(sidebar).ToHaveCSSAsync("width", "782px");
            await Assertions.Expect(sidebar).ToHaveCSSAsync("height", "701px");
            await Assertions.Expect(page.Locator(".npe-app__footer")).ToBeVisibleAsync();
            await page.SetViewportSizeAsync(783, 844);
            await Assertions.Expect(sidebar).ToHaveCSSAsync("width", "280px");
            await page.SetViewportSizeAsync(390, 844);
            // 回到紧凑视口时设置栏自动收起，文档概览保留先前的开关。
            await Assertions.Expect(settings).ToHaveAttributeAsync("aria-expanded", "false");
            await Assertions.Expect(left).ToBeVisibleAsync();
            await TapAsync(overview);
            await Assertions.Expect(page.Locator(".npe-app__secondary")).ToHaveCountAsync(0);

            stage = "触摸打开和关闭区块检查器";
            await TapAsync(settings);
            await Assertions.Expect(settings).ToHaveAttributeAsync("aria-expanded", "true");
            await ExpectVisibleAsync(page.Locator(".npe-app__sidebar.is-open"));
            await ScreenshotAsync(page, "inspector");
            await TapAsync(settings);
            await Assertions.Expect(page.Locator(".npe-app__sidebar")).ToHaveCountAsync(0);
            await AssertCanvasWidthAsync(page);

            stage = "触摸滚动顶栏下方的手机工具栏并打开区块选项";
            var tools = page.Locator(".npe-phone-tools .npe-wbt");
            await ExpectVisibleAsync(tools);
            await Assertions.Expect(tools).ToHaveCSSAsync("height", "46px");
            var toolbarBounds = (await tools.BoundingBoxAsync())!;
            var headerBounds = (await page.Locator(".npe-app__header").BoundingBoxAsync())!;
            Assert.InRange(toolbarBounds.Y - headerBounds.Y - headerBounds.Height, -1, 1);
            if (await tools.EvaluateAsync<bool>("element => element.scrollWidth > element.clientWidth"))
            {
                var bounds = await tools.BoundingBoxAsync();
                Assert.NotNull(bounds);
                var cdp = await session.Context.NewCDPSessionAsync(page);
                try
                {
                    // 派发实际触点序列；合成滚动手势在当前移动 Chromium 中不会推动此区域。
                    var touchY = bounds.Y + bounds.Height / 2;
                    await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
                    {
                        ["type"] = "touchStart",
                        ["touchPoints"] = new[] { new { x = bounds.X + bounds.Width * 0.8f, y = touchY } },
                    });
                    for (var step = 1; step <= 8; step++)
                    {
                        await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
                        {
                            ["type"] = "touchMove",
                            ["touchPoints"] = new[] { new { x = bounds.X + bounds.Width * (0.8f - 0.6f * step / 8), y = touchY } },
                        });
                        await page.WaitForTimeoutAsync(30);
                    }

                    await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
                    {
                        ["type"] = "touchEnd",
                        ["touchPoints"] = Array.Empty<object>(),
                    });
                }
                finally
                {
                    await cdp.DetachAsync();
                }

                await page.WaitForFunctionAsync("() => document.querySelector('.npe-phone-tools .npe-wbt').scrollLeft > 0", null,
                    new PageWaitForFunctionOptions { Timeout = Timeout });
            }

            var blockOptions = tools.Locator("button[aria-label='选项']");
            // 原生手机栏高 46、按钮高 48，上下各裁掉 1px；横向仍须完整滚入。
            await TapAsync(blockOptions, 0.95f);
            await ExpectVisibleAsync(page.GetByRole(AriaRole.Menu));
            await ScreenshotAsync(page, "toolbar-menu");
            await TapAsync(blockOptions, 0.95f);
            await Assertions.Expect(page.GetByRole(AriaRole.Menu)).ToHaveCountAsync(0);
            await AssertCanvasWidthAsync(page);

            stage = "触摸保存草稿按钮";
            // 选中区块不产生文档改动；追加文字使按钮即使在自动保存后也可点击。
            await TapAsync(page.Locator(".npe-doc > p").Nth(1));
            await MoveEditorCaretAsync(page, "Control+End");
            await page.Keyboard.InsertTextAsync("已核对。");
            await TapAsync(page.Locator(".npe-header__save-draft"));
            await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
            await ExpectSnackbarAsync(page, "草稿已保存");
            await Assertions.Expect(page).ToHaveURLAsync(EditUrl());
            var editUrl = page.Url;

            stage = "离开后在同一页面重开并核对正文";
            await page.GotoAsync("/admin/content/post");
            await page.GotoAsync(editUrl);
            await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
            await Assertions.Expect(page.Locator(".npe-post-title")).ToHaveTextAsync(title);
            await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveCountAsync(2);
            await Assertions.Expect(page.Locator(".npe-doc > p").Nth(0)).ToHaveTextAsync(first);
            await Assertions.Expect(page.Locator(".npe-doc > p").Nth(1)).ToHaveTextAsync(second + "已核对。");
            await AssertCanvasWidthAsync(page);
            await ScreenshotAsync(page, "reopened");
            stage = "打开发布检查并返回草稿";
            await TapAsync(header.Locator(".npe-header__publish"));
            var publishPanel = page.Locator(".npe-app__actions");
            await Assertions.Expect(publishPanel).ToHaveCSSAsync("width", "390px");
            await Assertions.Expect(publishPanel).ToHaveCSSAsync("height", "798px");
            await Assertions.Expect(header).ToBeHiddenAsync();
            await ScreenshotAsync(page, "publish");
            await TapAsync(publishPanel.Locator(".npe-publish-panel__header-cancel button"));
            await Assertions.Expect(header).ToBeVisibleAsync();
            stage = "直接从手机顶栏预览已保存草稿";
            var previewLink = header.GetByRole(AriaRole.Link, new() { Name = "预览（在新窗口中打开）", Exact = true });
            var preview = await page.RunAndWaitForPopupAsync(() => TapAsync(previewLink));
            try
            {
                await Assertions.Expect(preview.Locator(".np-post-content")).ToContainTextAsync(second);
            }
            finally
            {
                await preview.CloseAsync();
            }
        }
        catch (Exception exception)
        {
            var directory = Path.Combine(RepoPaths.Artifacts, "mobile-editor");
            Directory.CreateDirectory(directory);
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(directory, "failure.png"), FullPage = true });
            await File.WriteAllTextAsync(Path.Combine(directory, "failure.html"), await page.ContentAsync(), TestContext.Current.CancellationToken);
            var controls = await page.EvaluateAsync<string>(
                """
                () => JSON.stringify([...document.querySelectorAll('.npe-app__header button, .npe-app__canvas, .npe-wbt')].map(element => {
                  const rect = element.getBoundingClientRect();
                  return { label: element.getAttribute('aria-label') ?? element.textContent,
                    className: element.className, x: rect.x, y: rect.y, width: rect.width, height: rect.height,
                    scrollWidth: element.scrollWidth, clientWidth: element.clientWidth };
                }), null, 2)
                """);
            await File.WriteAllTextAsync(Path.Combine(directory, "failure.log"), $"步骤：{stage}\n{exception}\n控件位置：{controls}\n{Host.HostLog}", TestContext.Current.CancellationToken);
            throw;
        }
    }

    /// <summary>要求整个控件在视口内，并用真实触摸命中检查祖先裁剪与覆盖，不强制点击。</summary>
    private static async Task TapAsync(ILocator target, float minimumRatio = 1)
    {
        await Assertions.Expect(target).ToBeInViewportAsync(new LocatorAssertionsToBeInViewportOptions { Ratio = minimumRatio });
        await target.TapAsync();
    }

    /// <summary>保留修复后关键写作步骤的手机视口截图，与首次失败证据分开。</summary>
    private static Task ScreenshotAsync(IPage page, string name) =>
        CaptureViewportAsync(page, "mobile-editor", $"current-{name}.png");

    /// <summary>面板关闭后画布应占满手机宽度，正文不能靠横向滚动才能读写。</summary>
    private static async Task AssertCanvasWidthAsync(IPage page)
    {
        var canvas = await page.Locator(".npe-app__canvas").BoundingBoxAsync();
        Assert.NotNull(canvas);
        Assert.InRange(canvas.Width, 389, 390);
        Assert.True(await page.Locator(".npe-app__canvas").EvaluateAsync<bool>("element => element.scrollWidth <= element.clientWidth + 1"), "手机画布存在横向溢出。");
    }
}
