using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ④：「上传媒体」页（media-new.php）选一张测试 PNG → 下面出现结果行 → 网格里点它就地打开附件详情窗口，分辨率是上传时的宽高；
/// 改标题就地保存（「已保存。」）、网格里那一格跟着变，Esc 关掉窗口、焦点回到那一格。
/// 同站验证显式开启 SVG 的后台上传与历史 SVG 的匿名浏览器、条件及范围响应只能取到静态安全表示。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class MediaFlowTests(HostFixture host) : E2EFlow(host)
{
    private const int Width = 160;
    private const int Height = 120;

    [Fact]
    public async Task 上传图片后网格与详情都对()
    {
        Ready();
        var name = "e2e-" + Guid.NewGuid().ToString("N")[..6];

        await using var session = await SignInAsync();
        var page = session.Page;

        // 上传区是服务端渲染的（?upload=1）；有 JS 时选了文件就逐个上传，结果列在下面
        await page.GotoAsync("/admin/media?upload=1");
        await Assertions.Expect(page.Locator(".np-dropzone")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.SetInputFilesAsync("#np-media-file", new FilePayload
        {
            Name = name + ".png",
            MimeType = "image/png",
            Buffer = TestImage.Png(Width, Height, (0x2F, 0x5F, 0xD0)),
        });
        var row = page.Locator(".np-upload-item[data-state=done]").First;
        await Assertions.Expect(row).ToContainTextAsync(name + ".png", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 网格里出现了（底部名字条）
        await page.GotoAsync("/admin/media");
        var tile = page.Locator("a.np-media-tile", new PageLocatorOptions { HasTextString = name }).First;
        await Assertions.Expect(tile).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 点开附件详情：类型、分辨率
        await tile.ClickAsync();
        var drawer = page.Locator("[data-np-media-modal]");
        await Assertions.Expect(drawer).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync("image/png", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(drawer).ToContainTextAsync($"分辨率：{Width}×{Height} 像素", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });

        // 文件地址真的能取到这张图
        var url = await drawer.Locator("#np-media-url").InputValueAsync();
        Assert.False(string.IsNullOrEmpty(url), "附件详情里没有文件地址。");
        var response = await page.Context.APIRequest.GetAsync(url);
        Assert.Equal(200, response.Status);
        Assert.Contains("image/png", response.Headers.TryGetValue("content-type", out var mime) ? mime : "", StringComparison.Ordinal);

        // 就地打开（WordPress 媒体网格：地址跟着变成 ?media=），字段改了就存：转圈后「已保存。」
        Assert.Contains("media=", page.Url, StringComparison.Ordinal);
        var mediaId = await page.EvaluateAsync<long>("() => Number(new URL(location.href).searchParams.get('media'))");
        var title = drawer.Locator("#np-media-title");
        await title.FillAsync(name + " 改");
        await title.PressAsync("Tab");
        await Assertions.Expect(drawer.Locator(".pg-media__saved")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        // 网格里那一格的名字跟着变
        await Assertions.Expect(page.Locator("a.np-media-tile[aria-label='" + name + " 改']")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        var usageTitle = name + " 引用位置";
        var postId = await page.EvaluateAsync<long>(
            """
            async ({title, mediaId}) => {
              const csrf = document.querySelector('meta[name="np-csrf"]');
              const result = await fetch('/api/v1/content/post', {method:'POST',
                headers:{'Content-Type':'application/json',[csrf.dataset.header || 'X-CSRF-Token']:csrf.content},
                body:JSON.stringify({title, status:'draft', featuredMediaId:mediaId, body:{v:1,blocks:[
                  {type:'core/group',children:[{type:'core/image',attrs:{media:mediaId}}]}]}})});
              if(!result.ok)throw Error(await result.text());return (await result.json()).id;
            }
            """, new { title = usageTitle, mediaId });
        await drawer.GetByRole(AriaRole.Link, new() { Name = "查看引用位置" }).ClickAsync();
        var usage = drawer.Locator("li").Filter(new() { HasText = usageTitle });
        await Assertions.Expect(usage.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", $"/admin/content/post/{postId}");
        await Assertions.Expect(usage).ToContainTextAsync("特色图片");
        await Assertions.Expect(usage).ToContainTextAsync("区块位置：1.1");
        await CaptureEditorAsync(page, "media-usages", "attachment");

        var warning = new TaskCompletionSource<IDialog>(TaskCreationOptions.RunContinuationsAsynchronously);
        void CaptureDialog(object? sender, IDialog dialog) => warning.TrySetResult(dialog);
        page.Dialog += CaptureDialog;
        try
        {
            var click = drawer.Locator("[data-np-media-delete]").ClickAsync();
            var dialog = await warning.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await dialog.DismissAsync();
            await click;
            Assert.Contains("引用", dialog.Message, StringComparison.Ordinal);
            await Assertions.Expect(drawer).ToBeVisibleAsync();
        }
        finally
        {
            page.Dialog -= CaptureDialog;
        }

        // Esc 关掉窗口：地址回到网格，焦点回到那一格
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(drawer).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        Assert.DoesNotContain("media=", page.Url, StringComparison.Ordinal);
        Assert.Equal(name + " 改", await page.EvaluateAsync<string>("() => document.activeElement.getAttribute('aria-label')"));
        await CheckGridSelectionAsync(page, name);
        // 媒体列表没有内容屏幕选项表单，命名视图从网格回到保存的列表、图片筛选和搜索结果。
        var listUrl = "/admin/media?mode=list&mime=image&q=" + name;
        await page.GotoAsync(listUrl + "&page=1");
        var views = await OpenSavedViewsAsync(page);
        await views.Locator("[data-view-name]").FillAsync("图片清单");
        await views.Locator("[data-view-name]").PressAsync("Enter");
        await Assertions.Expect(views.Locator("[data-view-status]")).ToHaveTextAsync("视图已保存。");
        await page.Keyboard.PressAsync("Escape");
        await page.GotoAsync("/admin/media");
        await Assertions.Expect(page.Locator("[data-np-media-tiles]")).ToBeVisibleAsync();
        views = await OpenSavedViewsAsync(page);
        await views.Locator("[data-view-choice]").SelectOptionAsync("图片清单");
        await views.Locator("[data-view-apply]").ClickAsync();
        await Assertions.Expect(page.Locator(".pg-media__table")).ToContainTextAsync(name + " 改");
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(page.Url).Query);
        Assert.Equal("list", query["mode"]);
        Assert.Equal("image", query["mime"]);
        Assert.Equal(name, query["q"]);
        Assert.Null(query["page"]);
        await CheckUserAvatarAsync(page, name, mediaId);
        await CheckSvgAsync(page, name);
    }

    private static async Task CheckGridSelectionAsync(IPage page, string name)
    {
        // 同一站补齐三个项目，范围选择必须实际包含中间项目；不只检查单项点击。
        await page.GotoAsync("/admin/media?upload=1");
        await page.SetInputFilesAsync("#np-media-file", new[]
        {
            new FilePayload { Name = name + "-second.png", MimeType = "image/png", Buffer = TestImage.Png(Width, Height, (0x31, 0x88, 0x55)) },
            new FilePayload { Name = name + "-third.png", MimeType = "image/png", Buffer = TestImage.Png(Width, Height, (0x88, 0x31, 0x55)) },
        });
        await Assertions.Expect(page.Locator(".np-upload-item[data-state=done]")).ToHaveCountAsync(2, new() { Timeout = Timeout });
        await page.GotoAsync("/admin/media?q=" + name);
        var tiles = page.Locator("[data-np-media-tiles] [data-np-media-id]");
        await Assertions.Expect(tiles).ToHaveCountAsync(3);

        var originalViewport = page.ViewportSize;
        foreach (var width in new[] { 1801, 1082, 390, 320 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.WaitForFunctionAsync("""
                () => {
                  const grid = document.querySelector('[data-np-media-tiles]');
                  const style = getComputedStyle(grid);
                  const width = grid.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
                  const columns = Math.max(1, Math.min(Math.round(width / (innerWidth < 640 ? 135 : 150)), 12));
                  return Math.abs(grid.querySelector('.np-media-tile').getBoundingClientRect().width - width / columns) < 0.2
                    && document.documentElement.scrollWidth <= innerWidth;
                }
                """);
        }

        if (originalViewport is not null)
        {
            await page.SetViewportSizeAsync(originalViewport.Width, originalViewport.Height);
        }

        await page.Locator("[data-np-media-bulk]").ClickAsync();
        await tiles.Nth(0).ClickAsync();
        await tiles.Nth(2).ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await Assertions.Expect(page.Locator("[data-np-media-id][aria-checked=true]")).ToHaveCountAsync(3);
        await tiles.Nth(1).ClickAsync(new() { Modifiers = [KeyboardModifier.ControlOrMeta] });
        await Assertions.Expect(tiles.Nth(1)).ToHaveAttributeAsync("aria-checked", "false");
        await tiles.Nth(1).PressAsync("Shift+Space");
        await Assertions.Expect(page.Locator("[data-np-media-id][aria-checked=true]")).ToHaveCountAsync(3);
        await tiles.Nth(1).PressAsync("Escape");
        await Assertions.Expect(page.Locator("[data-np-media-id][aria-checked]")).ToHaveCountAsync(0);
        Assert.DoesNotContain("media=", page.Url, StringComparison.Ordinal);
    }

    private async Task CheckSvgAsync(IPage page, string name)
    {
        const string source = """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="60" viewBox="0 0 100 60" onload="document.documentElement.setAttribute('data-svg-executed','yes')">
              <style>.paint{fill:url(#paint);stroke:#123456}.bad{fill:url(https://svg.invalid/paint)}</style>
              <defs><linearGradient id="paint"><stop offset="0%" stop-color="red"/><stop offset="100%" stop-color="blue"/></linearGradient><symbol id="shape"><circle cx="4" cy="4" r="3"/></symbol></defs>
              <rect class="paint" width="80" height="40"/><use href="#shape"/>
              <script>document.documentElement.setAttribute('data-svg-executed','yes')</script>
              <foreignObject><div xmlns="http://www.w3.org/1999/xhtml">unsafe-html</div></foreignObject>
              <animate attributeName="href" values="javascript:alert(1)"/><image href="https://svg.invalid/image.png"/>
            </svg>
            """;
        var original = Encoding.UTF8.GetBytes(source);
        await page.GotoAsync("/admin/media?upload=1");
        await page.SetInputFilesAsync("#np-media-file", new FilePayload
        {
            Name = name + "-vector.svg",
            MimeType = "image/svg+xml",
            Buffer = original,
        });
        await Assertions.Expect(page.Locator(".np-upload-item[data-state=done]").First)
            .ToContainTextAsync(name + "-vector.svg", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await page.GotoAsync("/admin/media");
        await page.Locator("a.np-media-tile", new PageLocatorOptions { HasTextString = name + "-vector" }).First.ClickAsync();
        var drawer = page.Locator("[data-np-media-modal]");
        var uploadedUrl = await drawer.Locator("#np-media-url").InputValueAsync();
        var uploadedPath = new Uri(new Uri(Host.BaseUrl), uploadedUrl).AbsolutePath;
        Assert.StartsWith("/media/", uploadedPath, StringComparison.Ordinal);
        var disk = await File.ReadAllBytesAsync(Path.Combine(Host.DataDirectory, "uploads", Uri.UnescapeDataString(uploadedPath["/media/".Length..]).Replace('/', Path.DirectorySeparatorChar)), TestContext.Current.CancellationToken);
        AssertSafeSvg(disk);
        Assert.NotEqual(source, Encoding.UTF8.GetString(disk));

        // 老站点原件未经过上传清洗：直接写入夹具独占上传目录，不能借静态文件、条件或范围响应泄露原字节。
        var relative = "svg-regression-" + Guid.NewGuid().ToString("N");
        var directory = Path.Combine(Host.DataDirectory, "uploads", relative);
        Directory.CreateDirectory(directory);
        var legacy = Path.Combine(directory, "legacy.svg");
        await File.WriteAllBytesAsync(legacy, original, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(directory, "invalid.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"><g></svg>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(directory, "entity.svg"), "<!DOCTYPE svg [<!ENTITY remote SYSTEM 'https://svg.invalid/entity'>]><svg xmlns=\"http://www.w3.org/2000/svg\"><text>&remote;</text></svg>", TestContext.Current.CancellationToken);

        await using var visitor = await Host.NewContextAsync();
        var uploaded = await visitor.APIRequest.GetAsync(uploadedUrl);
        Assert.Equal(200, uploaded.Status);
        Assert.Equal(disk, await uploaded.BodyAsync());
        var legacyUrl = Host.Url($"/media/{relative}/legacy.svg");
        var response = await visitor.APIRequest.GetAsync(legacyUrl);
        Assert.Equal(200, response.Status);
        var clean = await response.BodyAsync();
        AssertSafeSvg(clean);
        Assert.Equal(disk, clean);
        Assert.Equal(original, await File.ReadAllBytesAsync(legacy, TestContext.Current.CancellationToken));
        Assert.Contains("image/svg+xml", response.Headers["content-type"], StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers["x-content-type-options"]);
        Assert.Contains("sandbox", response.Headers["content-security-policy"], StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", response.Headers["content-security-policy"], StringComparison.Ordinal);
        var etag = response.Headers["etag"];
        Assert.Equal('"' + Convert.ToHexStringLower(SHA256.HashData(clean)) + '"', etag);
        var head = await visitor.APIRequest.HeadAsync(legacyUrl);
        Assert.Equal(200, head.Status);
        Assert.Empty(await head.BodyAsync());
        Assert.Equal(clean.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), head.Headers["content-length"]);
        Assert.Equal(etag, head.Headers["etag"]);
        var unchanged = await visitor.APIRequest.GetAsync(legacyUrl, new() { Headers = new Dictionary<string, string> { ["If-None-Match"] = etag } });
        Assert.Equal(304, unchanged.Status);
        Assert.Empty(await unchanged.BodyAsync());
        var unchangedHead = await visitor.APIRequest.HeadAsync(legacyUrl, new() { Headers = new Dictionary<string, string> { ["If-None-Match"] = etag } });
        Assert.Equal(304, unchangedHead.Status);
        Assert.Empty(await unchangedHead.BodyAsync());
        var range = await visitor.APIRequest.GetAsync(legacyUrl, new() { Headers = new Dictionary<string, string> { ["Range"] = "bytes=0-31" } });
        Assert.Equal(206, range.Status);
        Assert.Equal(clean[..32], await range.BodyAsync());
        Assert.Equal($"bytes 0-31/{clean.Length}", range.Headers["content-range"]);
        Assert.Equal("nosniff", range.Headers["x-content-type-options"]);
        foreach (var file in new[] { "invalid.svg", "entity.svg" })
        {
            var rejected = await visitor.APIRequest.GetAsync(Host.Url($"/media/{relative}/{file}"));
            Assert.Equal(415, rejected.Status);
            Assert.Equal("no-store", rejected.Headers["cache-control"]);
            Assert.StartsWith("application/problem+json", rejected.Headers["content-type"], StringComparison.Ordinal);
            using var problem = JsonDocument.Parse(await rejected.BodyAsync());
            Assert.Equal(415, problem.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("Errors.UnsupportedMediaType", problem.RootElement.GetProperty("code").GetString());
        }

        var browser = await visitor.NewPageAsync();
        await browser.RouteAsync("https://svg.invalid/**", route => route.AbortAsync());
        var outbound = new List<string>();
        browser.Request += (_, request) =>
        {
            if (request.Url.StartsWith("https://svg.invalid/", StringComparison.Ordinal))
                outbound.Add(request.Url);
        };
        await browser.GotoAsync(legacyUrl);
        await Assertions.Expect(browser.Locator("svg > rect")).ToHaveCountAsync(1);
        await Assertions.Expect(browser.Locator("svg use")).ToHaveAttributeAsync("href", "#shape");
        Assert.Null(await browser.Locator("svg").GetAttributeAsync("data-svg-executed"));
        Assert.Empty(await browser.Locator("script, foreignObject, animate, [onload]").AllAsync());
        Assert.Empty(outbound);
    }

    private static void AssertSafeSvg(byte[] bytes)
    {
        var source = Encoding.UTF8.GetString(bytes);
        var document = XDocument.Parse(source);
        XNamespace svg = "http://www.w3.org/2000/svg";
        Assert.Equal(svg + "svg", document.Root!.Name);
        Assert.Single(document.Descendants(svg + "linearGradient"));
        Assert.Equal(2, document.Descendants(svg + "stop").Count());
        Assert.Contains(".paint{fill:url(#paint);stroke:#123456;}", document.Root.Element(svg + "style")!.Value, StringComparison.Ordinal);
        Assert.Contains(document.Descendants(svg + "use"), element => element.Attribute("href")?.Value == "#shape");
        Assert.DoesNotContain("svg.invalid", source, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-html", source, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Root.DescendantsAndSelf().Attributes(), attribute => attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(document.Descendants(), element => element.Name.LocalName is "script" or "foreignObject" or "animate");
    }

    private static async Task CheckUserAvatarAsync(IPage page, string name, long mediaId)
    {
        var id = await page.EvaluateAsync<long>(
            """
            async ({name, mediaId}) => {
              const csrf = document.querySelector('meta[name="np-csrf"]');
              const result = await fetch('/api/v1/users', {method:'POST',
                headers:{'Content-Type':'application/json',[csrf.dataset.header || 'X-CSRF-Token']:csrf.content},
                body:JSON.stringify({userName:name,displayName:'媒体头像用户',email:name+'@example.test',
                  avatarMediaId:mediaId,password:crypto.randomUUID()+'aA!9'})});
              if(!result.ok)throw Error(await result.text());return (await result.json()).id;
            }
            """, new { name, mediaId });
        await page.GotoAsync("/admin/users?q=" + name);
        var row = page.Locator("tbody tr").Filter(new() { HasText = name });
        var avatar = row.Locator("img");
        await Assertions.Expect(avatar).ToHaveAttributeAsync("alt", "");
        await Assertions.Expect(avatar).ToHaveAttributeAsync("width", "32");
        await Assertions.Expect(avatar).ToHaveAttributeAsync("height", "32");
        Assert.True((await page.APIRequest.GetAsync((await avatar.GetAttributeAsync("src"))!)).Ok);
        await CaptureEditorAsync(page, "admin-accounts", "avatar");
        await row.HoverAsync();
        await row.GetByRole(AriaRole.Link, new() { Name = "删除", Exact = true }).ClickAsync();
        var select = page.Locator("#np-user-reassign");
        await Assertions.Expect(select).ToHaveValueAsync("");
        await Assertions.Expect(select.Locator($"option[value='{id}']")).ToHaveCountAsync(0);
        await CaptureEditorAsync(page, "admin-accounts", "reassign");
        var admin = await page.EvaluateAsync<string>("async () => String((await (await fetch('/api/v1/me')).json()).id)");
        await select.SelectOptionAsync(admin);
        await page.GetByRole(AriaRole.Button, new() { Name = "确认删除" }).ClickAsync();
        await Assertions.Expect(page.Locator("tbody tr").Filter(new() { HasText = name })).ToHaveCountAsync(0);
        Assert.Equal(404, (await page.APIRequest.GetAsync($"/api/v1/users/{id}")).Status);
    }
}
