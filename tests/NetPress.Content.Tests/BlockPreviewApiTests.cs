using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Kernel.Plugins;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Themes;
using NetPress.Users;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>
/// 38 第 3 周的三个接口：<c>POST /api/v1/blocks/render</c>（整棵树或单个区块）、<c>GET /api/v1/blocks/palette</c>
/// （主题预设）、<c>POST /api/v1/embeds</c>（地址 → 嵌入）。Events 示例站点上一气验收它的两个区块：带 JS 编辑模块的
/// <c>upcoming</c>（定义、只出即将开始的、按条数截断、可关地点）与零 JS 的 <c>event-card</c>（自动生成的检查器 + 服务端预览）；
/// 调色板与嵌入接口在一个裸站点上走完。
/// </summary>
public sealed class BlockPreviewApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Events示例的两个区块定义预览与渲染()
    {
        // 夹具的时钟停在 2026-01-01
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：近期活动区块的定义带编辑模块与样式表的站内地址 ——
        var items = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, cancellationToken: Ct)).GetProperty("items");
        foreach (var name in new[] { "core/post-template", "core/post-title", "core/query-pagination", "core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next" })
        {
            var supports = items.EnumerateArray().Single(item => item.GetProperty("name").GetString() == name).GetProperty("supports");
            Assert.True(supports.GetProperty("interactivity").GetProperty("clientNavigation").GetBoolean());
        }

        var upcoming = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == EventsSample.Upcoming);

        Assert.Equal("近期活动", upcoming.GetProperty("title").GetString());
        Assert.Equal("widgets", upcoming.GetProperty("category").GetString());
        Assert.Equal("calendar", upcoming.GetProperty("icon").GetString());
        Assert.Equal("netpress.samples.events", upcoming.GetProperty("pluginId").GetString());
        Assert.Equal("none", upcoming.GetProperty("content").GetProperty("kind").GetString());
        Assert.Equal(["wide", "full"], upcoming.GetProperty("supports").GetProperty("align").EnumerateArray().Select(static a => a.GetString()));

        // 三个属性按声明顺序，缺省值与上下限都在 schema 里（编辑模块按它画控件）
        var attributes = upcoming.GetProperty("attributes");
        Assert.Equal(["heading", "count", "showVenue"], attributes.EnumerateObject().Select(static p => p.Name));
        Assert.Equal("近期活动", attributes.GetProperty("heading").GetProperty("default").GetString());
        Assert.Equal(60, attributes.GetProperty("heading").GetProperty("maxLength").GetInt32());
        Assert.Equal(3, attributes.GetProperty("count").GetProperty("default").GetInt32());
        Assert.Equal(1d, attributes.GetProperty("count").GetProperty("min").GetDouble());
        Assert.Equal(10d, attributes.GetProperty("count").GetProperty("max").GetDouble());
        Assert.True(attributes.GetProperty("showVenue").GetProperty("default").GetBoolean());

        // 定义里写的是相对插件 wwwroot 的路径，接口给的是站内地址 /_plugins/{插件ID}/{版本}/…
        var version = TypePluginSource.Describe(typeof(EventsSample)).Version.ToNormalizedString();
        Assert.Equal($"/_plugins/netpress.samples.events/{version}/admin/upcoming-block.js", upcoming.GetProperty("editor").GetString());
        Assert.Equal($"/_plugins/netpress.samples.events/{version}/admin/upcoming-block.css", upcoming.GetProperty("editorStyle").GetString());

        // 同一个插件里的活动卡片是零 JS 的那条路：没有编辑模块
        var cardDefinition = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == EventsSample.EventCard);
        Assert.Equal(JsonValueKind.Null, cardDefinition.GetProperty("editor").ValueKind);

        // —— 步骤：近期活动区块只出即将开始的，按条数截断，可关地点 ——
        // 一条活动都没有：空文案。缓存标签是区块名 + 活动类型（任何一条活动变了就失效）
        var none = ApiClient.Json(await RenderUpcomingAsync(site, users.Admin, new { }));
        Assert.Equal("<p class=\"ev-upcoming__empty\">近期没有活动。</p>\n", none.GetProperty("html").GetString());
        Assert.Equal(["block:" + EventsSample.Upcoming, "type:" + EventsSample.EventType], none.GetProperty("cacheTags").EnumerateArray().Select(static t => t.GetString()));

        await CreateEventsAsync(site);

        // 缺省（heading 近期活动、count 3、showVenue 开）：过期的那条不出，按开始时间正序，没填地点的只出时间
        var all = ApiClient.Json(await RenderUpcomingAsync(site, users.Admin, new { }));
        Assert.Equal(
            "<div class=\"ev-upcoming\"><h3>近期活动</h3><ul>"
            + "<li><a href=\"/events/near\">近的活动</a><span>2月1日 10:00 · 北京</span></li>"
            + "<li><a href=\"/events/mid\">中间的活动</a><span>2月15日 09:00</span></li>"
            + "<li><a href=\"/events/far\">远的活动</a><span>3月1日 10:00 · 上海</span></li>"
            + "</ul></div>\n",
            all.GetProperty("html").GetString());
        Assert.DoesNotContain("过去的活动", all.GetProperty("html").GetString()!, StringComparison.Ordinal);

        // count 截断、自定义标题
        var one = ApiClient.Json(await RenderUpcomingAsync(site, users.Admin, new { heading = "马上就来", count = 1 }));
        Assert.Equal(
            "<div class=\"ev-upcoming\"><h3>马上就来</h3><ul><li><a href=\"/events/near\">近的活动</a><span>2月1日 10:00 · 北京</span></li></ul></div>\n",
            one.GetProperty("html").GetString());

        // 关掉地点：只剩时间；标题留空就不出标题
        var bare = ApiClient.Json(await RenderUpcomingAsync(site, users.Admin, new { heading = "", count = 2, showVenue = false }));
        Assert.Equal(
            "<div class=\"ev-upcoming\"><ul>"
            + "<li><a href=\"/events/near\">近的活动</a><span>2月1日 10:00</span></li>"
            + "<li><a href=\"/events/mid\">中间的活动</a><span>2月15日 09:00</span></li>"
            + "</ul></div>\n",
            bare.GetProperty("html").GetString());

        // —— 步骤：单块预览回 HTML 与缓存标签，整棵树的老写法照旧 ——
        var eventId = await CreateEventAsync(site);

        // 单块：清洗后按预览渲染，回这块的缓存标签
        var card = new { block = new { type = EventsSample.EventCard, attrs = new { @event = eventId, showMap = true } } };
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", card, cancellationToken: Ct)).StatusCode);
        var rendered = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", card, users.Admin, cancellationToken: Ct));
        Assert.Equal(
            "<div class=\"ev-card\"><h3><a href=\"/events/annual\">年会</a></h3><p>12月1日 19:30 · 大礼堂</p>"
            + "<div class=\"ev-card__map\" data-place=\"大礼堂\">地图</div></div>\n",
            rendered.GetProperty("html").GetString());
        Assert.Equal(
            ["block:" + EventsSample.EventCard, $"content:{eventId}"],
            rendered.GetProperty("cacheTags").EnumerateArray().Select(static t => t.GetString()));

        // 没选活动：不输出，也没有内容标签
        var empty = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = EventsSample.EventCard, attrs = new { showMap = true } } }, users.Admin, cancellationToken: Ct));
        Assert.Equal("", empty.GetProperty("html").GetString());
        Assert.Equal(["block:" + EventsSample.EventCard], empty.GetProperty("cacheTags").EnumerateArray().Select(static t => t.GetString()));

        // 活动已经不存在：也不输出
        var gone = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = EventsSample.EventCard, attrs = new { @event = 999999 } } }, users.Admin, cancellationToken: Ct));
        Assert.Equal("", gone.GetProperty("html").GetString());

        // 单块也按能力清洗：订阅者没有 html:unfiltered
        var raw = new { block = new { type = "core/paragraph", attrs = new { text = "你好 <script>x()</script>" } } };
        var clean = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", raw, users.Subscriber, cancellationToken: Ct));
        Assert.Equal("<p>你好 </p>\n", clean.GetProperty("html").GetString());

        // 整棵树：tree 与老名字 body 等价
        var blocks = new object[] { new { type = "core/paragraph", attrs = new { text = "甲" } }, new { type = "core/separator" } };
        var fromBody = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { body = new { v = 1, blocks } }, users.Subscriber, cancellationToken: Ct));
        var fromTree = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { tree = new { v = 1, blocks } }, users.Subscriber, cancellationToken: Ct));
        Assert.Equal("<p>甲</p>\n<hr class=\"np-block-separator\">\n", fromBody.GetProperty("html").GetString());
        Assert.Equal(fromBody.GetProperty("html").GetString(), fromTree.GetProperty("html").GetString());
        Assert.Empty(fromTree.GetProperty("cacheTags").EnumerateArray());
    }

    [Fact]
    public async Task 调色板要登录带强ETag嵌入接口按白名单解析要media上传能力()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：调色板要登录，带强 ETag ——
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/blocks/palette", cancellationToken: Ct)).StatusCode);

        var response = await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal("private, no-cache", response.Headers.CacheControl.ToString());
        var palette = ApiClient.Json(response);
        Assert.True(palette.GetProperty("supportsStickyPosition").GetBoolean());
        Assert.False(palette.GetProperty("imageLightboxEnabled").GetBoolean());
        Assert.True(palette.GetProperty("canEditImageLightbox").GetBoolean());
        Assert.True(palette.GetProperty("supportsCustomDuotone").GetBoolean());
        Assert.Equal("480px", palette.GetProperty("viewportBreakpoints").GetProperty("mobile").GetString());
        Assert.Equal("782px", palette.GetProperty("viewportBreakpoints").GetProperty("tablet").GetString());
        Assert.Equal(JsonValueKind.Array, palette.GetProperty("duotones").ValueKind);
        foreach (var name in new[] { "colors", "fontSizes", "spacing", "gradients" })
        {
            Assert.Equal(JsonValueKind.Array, palette.GetProperty(name).ValueKind);
            Assert.All(palette.GetProperty(name).EnumerateArray(), static preset =>
            {
                Assert.False(string.IsNullOrEmpty(preset.GetProperty("slug").GetString()));
                Assert.False(string.IsNullOrEmpty(preset.GetProperty("name").GetString()));
                Assert.False(string.IsNullOrEmpty(preset.GetProperty("value").GetString()));
            });
        }

        // 原样透出主题合并后的预设（aurora 的槽名见 BlockThemingTests）；主题子系统没注册 IThemePalette 时是三个空数组
        Assert.Contains("primary", palette.GetProperty("colors").EnumerateArray().Select(static c => c.GetProperty("slug").GetString()), StringComparer.Ordinal);
        Assert.NotEmpty(palette.GetProperty("fontSizes").EnumerateArray());
        Assert.NotEmpty(palette.GetProperty("spacing").EnumerateArray());

        var etag = response.Headers.ETag.ToString();
        Assert.DoesNotContain("W/", etag, StringComparison.Ordinal);
        var again = await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Subscriber, ApiClient.Headers(("If-None-Match", etag)), Ct);
        Assert.Equal(StatusCodes.Status304NotModified, again.StatusCode);

        // 关闭主题能力后，同一份已保存的置顶属性仍能读回，但访客预览不再应用置顶 CSS。
        var group = new { block = new { type = "core/group", attrs = new { position = "sticky" } } };
        async Task<string> RenderStickyAsync() => ApiClient.Json(await ApiClient.SendAsync(site, "POST",
            "/api/v1/blocks/render", group, users.Subscriber, cancellationToken: Ct)).GetProperty("html").GetString()!;
        Assert.Contains("position:sticky", await RenderStickyAsync(), StringComparison.Ordinal);
        await using (var scope = site.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().SaveAsync("aurora",
                new ThemeSettings
                {
                    Styles = JsonSerializer.SerializeToElement(new
                    {
                        settings = new
                        {
                            position = new { sticky = false },
                            viewport = new { mobile = false, tablet = " 56.25rem " },
                            blocks = new Dictionary<string, object> { ["core/image"] = new { lightbox = new { enabled = true, allowEditing = false } } },
                            color = new
                            {
                                customDuotone = false,
                                defaultDuotone = false,
                                duotone = new[] { new { slug = "sunset", name = "落日双色", colors = new[] { "#FFEE58", "#503AA8" } } },
                            },
                        },
                    }),
                }, Ct);
            Assert.False(saved.Vetoed);
        }
        var changed = await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Subscriber, ApiClient.Headers(("If-None-Match", etag)), Ct);
        var viewports = ApiClient.Json(changed).GetProperty("viewportBreakpoints");
        Assert.False(viewports.TryGetProperty("mobile", out _));
        Assert.Equal("56.25rem", viewports.GetProperty("tablet").GetString());
        Assert.False(ApiClient.Json(changed).GetProperty("supportsStickyPosition").GetBoolean());
        Assert.True(ApiClient.Json(changed).GetProperty("imageLightboxEnabled").GetBoolean());
        Assert.False(ApiClient.Json(changed).GetProperty("canEditImageLightbox").GetBoolean());
        async Task<string> RenderImageAsync(object attrs) => ApiClient.Json(await ApiClient.SendAsync(site, "POST",
            "/api/v1/blocks/render", new { block = new { type = "core/image", attrs } }, users.Subscriber, cancellationToken: Ct)).GetProperty("html").GetString()!;
        Assert.Contains("np-image__enlarge", await RenderImageAsync(new { src = "/pic.png" }), StringComparison.Ordinal);
        Assert.DoesNotContain("np-image__enlarge", await RenderImageAsync(new { src = "/pic.png", lightbox = new { enabled = false } }), StringComparison.Ordinal);
        Assert.DoesNotContain("position:sticky", await RenderStickyAsync(), StringComparison.Ordinal);

        // —— 步骤：活动主题的 WP colors 色对透出双色 DTO，关闭自定义选项仍可渲染已存预设 ——
        Assert.Equal(StatusCodes.Status200OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag.ToString());
        var changedPalette = ApiClient.Json(changed);
        Assert.False(changedPalette.GetProperty("supportsCustomDuotone").GetBoolean());
        var duotone = Assert.Single(changedPalette.GetProperty("duotones").EnumerateArray());
        Assert.Equal("sunset", duotone.GetProperty("slug").GetString());
        Assert.Equal("落日双色", duotone.GetProperty("name").GetString());
        Assert.Equal("#FFEE58", duotone.GetProperty("shadow").GetString());
        Assert.Equal("#503AA8", duotone.GetProperty("highlight").GetString());
        var toned = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render",
            new { block = new { type = "core/image", attrs = new { src = "/lake.png?x=1&y=2", alt = "山湖", caption = "示例说明", link = "/full", duotonePreset = "sunset" } } },
            users.Subscriber, cancellationToken: Ct)).GetProperty("html").GetString()!;
        Assert.Contains("<feFuncR type=\"table\" tableValues=\"1 0.3137254901960784\"", toned, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/full\"><img src=\"/lake.png?x=1&amp;y=2\" alt=\"山湖\" style=\"filter:url(#", toned, StringComparison.Ordinal);
        Assert.Contains("</a><figcaption>示例说明</figcaption>", toned, StringComparison.Ordinal);

        // —— 步骤：嵌入接口按白名单解析，需要媒体上传或内容编辑能力 ——
        var catalog = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks", users.Author, cancellationToken: Ct));
        var variations = catalog.GetProperty("items").EnumerateArray()
            .Single(static item => item.GetProperty("name").GetString() == "core/embed").GetProperty("variations");
        foreach (var provider in new[] { "videopress", "wordpress-tv", "pocket-casts" })
        {
            var variation = Assert.Single(variations.EnumerateArray(), item => item.GetProperty("name").GetString() == provider);
            Assert.Equal(provider, variation.GetProperty("attributes").GetProperty("provider").GetString());
        }
        var youtube = new { url = "https://youtu.be/dQw4w9WgXcQ" };

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", youtube, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", youtube, users.Subscriber, cancellationToken: Ct)).StatusCode);

        var embedded = await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", youtube, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, embedded.StatusCode);
        var json = ApiClient.Json(embedded);
        Assert.Equal("youtube", json.GetProperty("provider").GetString());
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", json.GetProperty("url").GetString());
        Assert.Contains("youtube-nocookie.com/embed/dQw4w9WgXcQ", json.GetProperty("html").GetString()!, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(json.GetProperty("title").GetString()));

        // 不认识的地址 422，没给地址 400
        var rejected = await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url = "https://example.com/x" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejected.StatusCode);
        Assert.Contains("不支持这个地址", rejected.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url = " " }, users.Author, cancellationToken: Ct)).StatusCode);

        await VerifyLocalEmbedsAsync(site, users.Author, users.Contributor, users.Subscriber);
    }

    /// <summary>同站串联本站嵌入、匿名卡片、密码与发布状态变更，以及嵌套父块缓存。</summary>
    private static async Task VerifyLocalEmbedsAsync(NetPress.Testing.TestSite site,
        System.Security.Claims.ClaimsPrincipal author, System.Security.Claims.ClaimsPrincipal contributor, System.Security.Claims.ClaimsPrincipal subscriber)
    {
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IContentStore>();
        var media = (await services.GetRequiredService<IMediaLibrary>().UploadAsync(new MediaUpload
        {
            FileName = "embed-cover.png",
            Content = new MemoryStream(ApiClient.Pixel),
            AuthorId = author.GetUserId()!.Value,
        }, Ct)).Item!;
        var target = (await store.SaveAsync(new ContentDraft("post")
        {
            Title = "本站嵌入文章",
            Slug = "local-embed-target",
            Status = ContentStatus.Published,
            AuthorId = author.GetUserId(),
            Body = BlockTree.FromText("卡片正文"),
            Excerpt = "公开的卡片摘要",
            FeaturedMediaId = media.Id,
        }, Ct)).Content!;
        var permalink = services.GetRequiredService<IPermalinkRouter>().PermalinkFor(target)!;
        var cardPath = $"/api/v1/embeds/{target.Id}";
        async Task<NetPress.Testing.TestResponse> Resolve(string url) =>
            await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url }, author, cancellationToken: Ct);
        var local = await Resolve("http://localhost" + permalink);
        Assert.Equal(StatusCodes.Status200OK, local.StatusCode);
        var embed = ApiClient.Json(local);
        Assert.Equal("wordpress", embed.GetProperty("provider").GetString());
        Assert.Equal("http://localhost" + permalink, embed.GetProperty("url").GetString());
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        using var resolvedDocument = parser.ParseDocument(embed.GetProperty("html").GetString()!);
        var iframe = resolvedDocument.QuerySelector("iframe")!;
        Assert.Equal("500", iframe.GetAttribute("width"));
        Assert.Equal("allow-scripts", iframe.GetAttribute("sandbox"));
        Assert.StartsWith("http://localhost" + cardPath + "#?secret=", iframe.GetAttribute("src"), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(iframe.GetAttribute("data-secret")));
        var publicCard = await ApiClient.GetAsync(site, cardPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, publicCard.StatusCode);
        Assert.Equal("no-store", publicCard.Headers.CacheControl.ToString());
        Assert.Contains("公开的卡片摘要", publicCard.Body, StringComparison.Ordinal);
        Assert.Contains("wp-embed-featured-image", publicCard.Body, StringComparison.Ordinal);
        Assert.Contains("no-referrer", publicCard.Headers["Referrer-Policy"].ToString(), StringComparison.Ordinal);
        using var cardDocument = parser.ParseDocument(publicCard.Body);
        Assert.Null(cardDocument.QuerySelector(".wp-embed-excerpt a"));
        var nonce = cardDocument.QuerySelector("script")!.GetAttribute("nonce");
        Assert.NotEmpty(nonce!);
        Assert.Equal(nonce, cardDocument.QuerySelector("style")!.GetAttribute("nonce"));
        var csp = publicCard.Headers["Content-Security-Policy"].ToString().Split(';', StringSplitOptions.TrimEntries);
        Assert.Contains($"script-src 'nonce-{nonce}'", csp);
        Assert.Contains($"style-src 'nonce-{nonce}'", csp);
        Assert.Contains("sandbox allow-scripts", csp);

        // 分享框提供可复制的地址和文本，分享 iframe 不在卡片中执行。
        var shareLink = cardDocument.QuerySelector("#embed-link input[readonly]")!;
        Assert.Equal("http://localhost" + permalink, shareLink.GetAttribute("value"));
        var shareHtml = cardDocument.QuerySelector("#embed-html textarea[readonly]")!;
        Assert.DoesNotContain("<iframe", publicCard.Body, StringComparison.OrdinalIgnoreCase);
        using var shareDocument = parser.ParseDocument(shareHtml.TextContent);
        var shareFrame = Assert.Single(shareDocument.QuerySelectorAll("iframe"));
        Assert.Equal("600", shareFrame.GetAttribute("width"));
        Assert.Equal("allow-scripts", shareFrame.GetAttribute("sandbox"));
        var shareSecret = shareFrame.GetAttribute("data-secret");
        Assert.False(string.IsNullOrWhiteSpace(shareSecret));
        Assert.Equal("http://localhost" + cardPath + "#?secret=" + shareSecret, shareFrame.GetAttribute("src"));

        foreach (var invalid in new[] { "https://outside.example" + permalink, "http://user@localhost" + permalink, "http://localhost/api/v1/content/post", "http://localhost/other-base" + permalink })
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await Resolve(invalid)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url = permalink }, subscriber, cancellationToken: Ct)).StatusCode);
        var contributorEmbed = await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url = permalink }, contributor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, contributorEmbed.StatusCode);
        Assert.Equal("http://localhost" + permalink, ApiClient.Json(contributorEmbed).GetProperty("url").GetString());

        // 同一父树先后引用不同来源；客户端提交的 iframe 代码没有任何可信度。
        var renderer = services.GetRequiredService<IBlockRenderer>();
        BlockTree Parent(string url) => new()
        {
            Blocks = [new Block { Type = "core/group", Children = [new Block
        {
            Type = "core/embed", Attrs = JsonSerializer.SerializeToElement(new { url, provider = "youtube", caption = "图注<strong>保留</strong><script>captionAttack()</script>", html = "<iframe src=\"https://attacker.example\"></iframe>" }),
        }] }]
        };
        var parent = Parent("http://localhost" + permalink);
        async Task<BlockRenderResult> RenderParent() => await renderer.RenderBlockAsync(parent.Blocks[0], cancellationToken: Ct);
        var initialParent = await RenderParent();
        Assert.Contains("np-embed--wordpress", initialParent.Html.Value, StringComparison.Ordinal);
        Assert.Contains("contents", initialParent.CacheTags);
        var moved = await renderer.RenderBlockAsync(Parent("https://youtu.be/dQw4w9WgXcQ").Blocks[0], cancellationToken: Ct);
        Assert.Contains("np-embed--youtube", moved.Html.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", moved.Html.Value, StringComparison.Ordinal);
        var preview = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { tree = parent }, subscriber, cancellationToken: Ct)).GetProperty("html").GetString()!;
        Assert.Contains("<strong>保留</strong>", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("captionAttack", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", preview, StringComparison.Ordinal);

        target = (await store.SaveAsync(target.ToDraft() with { Password = "embed-secret", Body = BlockTree.FromText("密码正文秘密"), Excerpt = "密码自定义摘要秘密" }, Ct)).Content!;
        Assert.Equal(StatusCodes.Status200OK, (await Resolve(permalink)).StatusCode);
        foreach (var identity in new[] { (System.Security.Claims.ClaimsPrincipal?)null, author })
        {
            var protectedCard = await ApiClient.GetAsync(site, cardPath + "?password=embed-secret", identity, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, protectedCard.StatusCode);
            Assert.Equal("no-store", protectedCard.Headers.CacheControl.ToString());
            Assert.Contains("无法提供摘要。这是一篇受保护的文章。", protectedCard.Body, StringComparison.Ordinal);
            using var protectedDocument = parser.ParseDocument(protectedCard.Body);
            Assert.Contains("保护", protectedDocument.QuerySelector(".wp-embed-heading")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("密码正文秘密", protectedCard.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("密码自定义摘要秘密", protectedCard.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("embed-secret", protectedCard.Body, StringComparison.Ordinal);
            Assert.Null(protectedDocument.QuerySelector(".wp-embed-excerpt a"));
            Assert.Null(protectedDocument.QuerySelector(".wp-embed-featured-image, img"));
            Assert.DoesNotContain(media.Url, protectedCard.Body, StringComparison.Ordinal);
        }
        foreach (var status in new[] { ContentStatus.Private, ContentStatus.Draft, ContentStatus.Trashed, ContentStatus.Published })
        {
            target = (await store.SaveAsync(target.ToDraft() with { Status = status }, Ct)).Content!;
            var card = await ApiClient.GetAsync(site, cardPath, cancellationToken: Ct);
            Assert.Equal(status == ContentStatus.Published ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, card.StatusCode);
            Assert.Equal("no-store", card.Headers.CacheControl.ToString());
            Assert.Equal(status == ContentStatus.Published ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity, (await Resolve(permalink)).StatusCode);
            var rendered = await RenderParent();
            Assert.Contains("contents", rendered.CacheTags);
            Assert.Equal(status == ContentStatus.Published, rendered.Html.Value.Contains("np-embed--wordpress", StringComparison.Ordinal));
        }
        var internalContent = await store.SaveAsync(new ContentDraft("pattern") { Title = "内部样板", Status = ContentStatus.Published, AuthorId = author.GetUserId() }, Ct);
        Assert.False(internalContent.Vetoed, string.Join("；", internalContent.Messages));
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"/api/v1/embeds/{internalContent.Content!.Id}", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/embeds/9223372036854775807", cancellationToken: Ct)).StatusCode);

        // 实际请求的来源与 PathBase 都参与匹配；其它来源或同源的错误基址不能借路由绕过。
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("embed.example");
        http.Request.PathBase = "/blog";
        accessor.HttpContext = http;
        try
        {
            var resolver = services.GetRequiredService<IEmbedResolver>();
            var fromBase = await resolver.ResolveAsync("https://embed.example/blog" + permalink, Ct);
            Assert.NotNull(fromBase);
            Assert.Equal("https://embed.example/blog" + permalink, fromBase.Url);
            Assert.Contains("https://embed.example/blog" + cardPath, fromBase.Html.Value, StringComparison.Ordinal);
            foreach (var invalid in new[] { "https://embed.example" + permalink, "https://embed.example/other" + permalink, "https://elsewhere.example/blog" + permalink, "https://user@embed.example/blog" + permalink })
                Assert.Null(await resolver.ResolveAsync(invalid, Ct));
        }
        finally
        {
            accessor.HttpContext = previous;
        }
    }

    [Fact]
    public async Task 区块额外CSS在预览保留而无权限保存剥除并拒绝危险声明()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string customCss = " border-bottom-style: dashed; opacity: .7; ";
        var blocks = new[] { "core/separator", "core/paragraph", "core/heading" }.Select(type => new { type, attrs = new { customCss, text = "文字" } }).ToArray();
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new
        {
            title = "额外样式",
            slug = "separator-css",
            status = "published",
            body = new { v = 1, blocks },
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var saved = ApiClient.Json(created);
        var path = $"/api/v1/content/post/{saved.GetProperty("id").GetInt64()}";
        var body = saved.GetProperty("body");
        Assert.All(body.GetProperty("blocks").EnumerateArray(), item => Assert.Equal(customCss, item.GetProperty("attrs").GetProperty("customCss").GetString()));

        var read = await ApiClient.GetAsync(site, path, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, read.StatusCode);
        Assert.All(ApiClient.Json(read).GetProperty("body").GetProperty("blocks").EnumerateArray(), item => Assert.Equal(customCss, item.GetProperty("attrs").GetProperty("customCss").GetString()));
        foreach (var user in new[] { users.Admin, users.Author, users.Subscriber })
        {
            var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { tree = body }, user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
            var html = ApiClient.Json(preview).GetProperty("html").GetString()!;
            Assert.Contains("np-block-separator", html, StringComparison.Ordinal);
            Assert.Equal(3, html.Split("border-bottom-style:dashed;opacity:.7", StringSplitOptions.None).Length - 1);
        }

        const string nested = "letter-spacing: 2.5px; & strong { color: rgb(18, 52, 86); } @media (min-width: 600px) { & { word-spacing: 6px; } }";
        var scope = BlockCss.Scoped(nested)!.Value;
        Assert.Null(BlockCss.Declarations(nested));
        Assert.True(BlockCss.IsScopeClass(scope.ClassName));
        Assert.True(BlockCss.IsScopeClass("wp-custom-css-0"));
        Assert.False(BlockCss.IsScopeClass("wp-custom-css-brand"));
        Assert.Equal($".{scope.ClassName}{{letter-spacing:2.5px}}.{scope.ClassName} strong{{color:rgb(18, 52, 86)}}@media (min-width: 600px){{.{scope.ClassName}{{word-spacing:6px}}}}", scope.Stylesheet);
        var nestedPreview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = "core/paragraph", attrs = new { text = "正文", customCss = nested } } }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, nestedPreview.StatusCode);
        Assert.Contains(scope.ClassName, ApiClient.Json(nestedPreview).GetProperty("html").GetString(), StringComparison.Ordinal);
        var impersonation = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = "core/quote", attrs = new { className = "editorial " + scope.ClassName } } }, users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, impersonation.StatusCode);
        var quoted = ApiClient.Json(impersonation).GetProperty("html").GetString()!;
        Assert.Contains("editorial", quoted, StringComparison.Ordinal);
        Assert.DoesNotContain(scope.ClassName, quoted, StringComparison.Ordinal);

        // 所有角色的渲染都拒绝资源请求、越界选择器及可执行声明。整条规则一起拒绝。
        foreach (var css in new[] { "background:url(javascript:bad)", "color:red;}body{display:none", "width:expression(bad)", "position:fixed", "color:red;/*bad*/opacity:.5",
            "color:red; & + p{color:blue}", "&, body & {color:red}", "@import x; &{color:red}", "& {color:red", "&{&{&{&{&{color:red}}}}}", string.Concat(Enumerable.Repeat("&{color:red}", 65)) })
        {
            Assert.False(BlockCss.IsSupported(css));
            foreach (var user in new[] { users.Admin, users.Subscriber })
            {
                var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = "core/separator", attrs = new { customCss = css } } }, user, cancellationToken: Ct);
                Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
                var html = ApiClient.Json(preview).GetProperty("html").GetString()!;
                Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
                Assert.DoesNotContain("has-custom-css", html, StringComparison.Ordinal);
                Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
                Assert.DoesNotContain("expression", html, StringComparison.Ordinal);
            }
        }

        // 编辑可读到旧值，提交内容时才按 html:unfiltered 能力剥除。
        var updated = await ApiClient.SendAsync(site, "PUT", path, new { body }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        Assert.All(ApiClient.Json(updated).GetProperty("body").GetProperty("blocks").EnumerateArray(), item => Assert.False(item.GetProperty("attrs").TryGetProperty("customCss", out _)));
        var reread = ApiClient.Json(await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct));
        Assert.All(reread.GetProperty("body").GetProperty("blocks").EnumerateArray(), item => Assert.False(item.GetProperty("attrs").TryGetProperty("customCss", out _)));
    }

    /// <summary>单块预览：POST /blocks/render 渲染一个「近期活动」。</summary>
    private static Task<NetPress.Testing.TestResponse> RenderUpcomingAsync(NetPress.Testing.TestSite site, System.Security.Claims.ClaimsPrincipal user, object attrs) =>
        ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = EventsSample.Upcoming, attrs } }, user, cancellationToken: Ct);

    /// <summary>四条活动：一条已经过去，三条未来的（故意乱序存，顺序由查询给）。</summary>
    private static async Task CreateEventsAsync(NetPress.Testing.TestSite site)
    {
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        foreach (var (title, slug, startsAt, venue) in new[]
        {
            ("远的活动", "far", "2026-03-01T10:00:00Z", "上海"),
            ("过去的活动", "past", "2025-12-01T10:00:00Z", "旧址"),
            ("中间的活动", "mid", "2026-02-15T09:00:00Z", ""),
            ("近的活动", "near", "2026-02-01T10:00:00Z", "北京"),
        })
        {
            var fields = venue.Length > 0
                ? FieldTypeTests.Fields(("starts_at", $"\"{startsAt}\""), ("venue", $"\"{venue}\""))
                : FieldTypeTests.Fields(("starts_at", $"\"{startsAt}\""));
            var result = await store.SaveAsync(
                new ContentDraft(EventsSample.EventType) { Title = title, Slug = slug, Status = ContentStatus.Published, Fields = fields },
                Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }
    }

    private static async Task<long> CreateEventAsync(NetPress.Testing.TestSite site)
    {
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var result = await store.SaveAsync(
            new ContentDraft(EventsSample.EventType)
            {
                Title = "年会",
                Slug = "annual",
                Status = ContentStatus.Published,
                Fields = FieldTypeTests.Fields(("starts_at", "\"2026-12-01T19:30:00Z\""), ("venue", "\"大礼堂\"")),
            },
            Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }
}
