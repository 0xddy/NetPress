using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>
/// 38 第 3 周的三个接口：<c>POST /api/v1/blocks/render</c>（整棵树或单个区块）、<c>GET /api/v1/blocks/palette</c>
/// （主题预设）、<c>POST /api/v1/embeds</c>（地址 → 嵌入）。顺带验收 Events 示例的两个区块：零 JS 的
/// <c>event-card</c>（自动生成的检查器 + 服务端预览）与带 JS 编辑模块的 <c>upcoming</c>（38 决定 7 的第二个示例）。
/// </summary>
public sealed class BlockPreviewApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 单块预览回HTML与缓存标签整棵树的老写法照旧()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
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
        var raw = new { block = new { type = "core/paragraph", attrs = new { text = "你好 <script>x()</script>" } }, context = new { contentId = 1, contentType = "post" } };
        var clean = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", raw, users.Subscriber, cancellationToken: Ct));
        Assert.Equal("<p>你好 </p>\n", clean.GetProperty("html").GetString());

        // 整棵树：tree 与老名字 body 等价
        var blocks = new object[] { new { type = "core/paragraph", attrs = new { text = "甲" } }, new { type = "core/separator" } };
        var fromBody = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { body = new { v = 1, blocks } }, users.Subscriber, cancellationToken: Ct));
        var fromTree = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { tree = new { v = 1, blocks } }, users.Subscriber, cancellationToken: Ct));
        Assert.Equal("<p>甲</p>\n<hr>\n", fromBody.GetProperty("html").GetString());
        Assert.Equal(fromBody.GetProperty("html").GetString(), fromTree.GetProperty("html").GetString());
        Assert.Empty(fromTree.GetProperty("cacheTags").EnumerateArray());
    }

    [Fact]
    public async Task 调色板要登录带强ETag()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/blocks/palette", cancellationToken: Ct)).StatusCode);

        var response = await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal("private, no-cache", response.Headers.CacheControl.ToString());
        var json = ApiClient.Json(response);
        foreach (var name in new[] { "colors", "fontSizes", "spacing" })
        {
            Assert.Equal(JsonValueKind.Array, json.GetProperty(name).ValueKind);
            Assert.All(json.GetProperty(name).EnumerateArray(), static preset =>
            {
                Assert.False(string.IsNullOrEmpty(preset.GetProperty("slug").GetString()));
                Assert.False(string.IsNullOrEmpty(preset.GetProperty("name").GetString()));
                Assert.False(string.IsNullOrEmpty(preset.GetProperty("value").GetString()));
            });
        }

        // 原样透出主题合并后的预设（aurora 的槽名见 BlockThemingTests）；主题子系统没注册 IThemePalette 时是三个空数组
        Assert.Contains("primary", json.GetProperty("colors").EnumerateArray().Select(static c => c.GetProperty("slug").GetString()), StringComparer.Ordinal);
        Assert.NotEmpty(json.GetProperty("fontSizes").EnumerateArray());
        Assert.NotEmpty(json.GetProperty("spacing").EnumerateArray());

        var etag = response.Headers.ETag.ToString();
        Assert.DoesNotContain("W/", etag, StringComparison.Ordinal);
        var again = await ApiClient.GetAsync(site, "/api/v1/blocks/palette", users.Subscriber, ApiClient.Headers(("If-None-Match", etag)), Ct);
        Assert.Equal(StatusCodes.Status304NotModified, again.StatusCode);
    }

    [Fact]
    public async Task 嵌入接口按白名单解析要media上传能力()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var youtube = new { url = "https://youtu.be/dQw4w9WgXcQ" };

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", youtube, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", youtube, users.Subscriber, cancellationToken: Ct)).StatusCode);

        var response = await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", youtube, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var json = ApiClient.Json(response);
        Assert.Equal("youtube", json.GetProperty("provider").GetString());
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", json.GetProperty("url").GetString());
        Assert.Contains("youtube-nocookie.com/embed/dQw4w9WgXcQ", json.GetProperty("html").GetString()!, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(json.GetProperty("title").GetString()));

        // 不认识的地址 422，没给地址 400
        var rejected = await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url = "https://example.com/x" }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejected.StatusCode);
        Assert.Contains("不支持这个地址", rejected.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", "/api/v1/embeds", new { url = " " }, users.Author, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 近期活动区块的定义带编辑模块与样式表的站内地址()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var items = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, cancellationToken: Ct)).GetProperty("items");
        var block = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == EventsSample.Upcoming);

        Assert.Equal("近期活动", block.GetProperty("title").GetString());
        Assert.Equal("widgets", block.GetProperty("category").GetString());
        Assert.Equal("calendar", block.GetProperty("icon").GetString());
        Assert.Equal("netpress.samples.events", block.GetProperty("pluginId").GetString());
        Assert.Equal("none", block.GetProperty("content").GetProperty("kind").GetString());
        Assert.Equal(["wide", "full"], block.GetProperty("supports").GetProperty("align").EnumerateArray().Select(static a => a.GetString()));

        // 三个属性按声明顺序，缺省值与上下限都在 schema 里（编辑模块按它画控件）
        var attributes = block.GetProperty("attributes");
        Assert.Equal(["heading", "count", "showVenue"], attributes.EnumerateObject().Select(static p => p.Name));
        Assert.Equal("近期活动", attributes.GetProperty("heading").GetProperty("default").GetString());
        Assert.Equal(60, attributes.GetProperty("heading").GetProperty("maxLength").GetInt32());
        Assert.Equal(3, attributes.GetProperty("count").GetProperty("default").GetInt32());
        Assert.Equal(1d, attributes.GetProperty("count").GetProperty("min").GetDouble());
        Assert.Equal(10d, attributes.GetProperty("count").GetProperty("max").GetDouble());
        Assert.True(attributes.GetProperty("showVenue").GetProperty("default").GetBoolean());

        // 定义里写的是相对插件 wwwroot 的路径，接口给的是站内地址 /_plugins/{插件ID}/{版本}/…
        var version = TypePluginSource.Describe(typeof(EventsSample)).Version.ToNormalizedString();
        Assert.Equal($"/_plugins/netpress.samples.events/{version}/admin/upcoming-block.js", block.GetProperty("editor").GetString());
        Assert.Equal($"/_plugins/netpress.samples.events/{version}/admin/upcoming-block.css", block.GetProperty("editorStyle").GetString());

        // 同一个插件里的活动卡片是零 JS 的那条路：没有编辑模块
        var card = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == EventsSample.EventCard);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("editor").ValueKind);
    }

    [Fact]
    public async Task 近期活动区块只出即将开始的按条数截断可关地点()
    {
        // 夹具的时钟停在 2026-01-01
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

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
