using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Samples.ReadingTime;
using NetPress.Themes;
using NetPress.Theming.Assets;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>
/// 示例插件的验收（15「只依赖 SDK 完成」）：Events 的自定义类型、字段、否决、端点、标签与按页排队的样式，
/// ReadingTime 的过滤器、头部 meta 与接口字段。两个插件都只引用 NetPress.Sdk（由架构测试把关）。
/// </summary>
public sealed class SampleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 活动插件的类型字段与否决()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界") }, Ct);

        // 结束时间早于开始时间：被 Content.Saving 否决，消息原样回到调用方
        var rejected = await store.SaveAsync(
            new ContentDraft(EventsSample.EventType)
            {
                Title = "时间写反的活动",
                Slug = "backwards",
                Status = ContentStatus.Published,
                Fields = FieldTypeTests.Fields(("starts_at", "\"2026-03-01T10:00:00Z\""), ("ends_at", "\"2026-02-01T10:00:00Z\"")),
            },
            Ct);
        Assert.True(rejected.Vetoed);
        Assert.Equal(["结束时间早于开始时间"], rejected.Messages);

        // 合法的活动：四个字段都落下来，固定链接与归档都由注册表生成
        var saved = await store.SaveAsync(
            new ContentDraft(EventsSample.EventType)
            {
                Title = "周年聚会",
                Slug = "annual-meetup",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("今年也办一场。"),
                Fields = FieldTypeTests.Fields(("starts_at", "\"2026-02-01T10:00:00Z\""), ("ends_at", "\"2026-02-01T18:00:00Z\""), ("venue", "\"北京\""), ("capacity", "80")),
            },
            Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        Assert.Equal(80, saved.Content!.Fields["capacity"].GetInt32());
        var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();
        Assert.Equal("/events/annual-meetup", router.PermalinkFor(saved.Content));
        Assert.Equal("/events", router.ArchiveFor(EventsSample.EventType));

        // 活动单页出样式，归档页与文章页不出：地址是 /_plugins/{插件ID}/{版本}/events.css
        var style = site.Shell.Services.GetRequiredService<IAssetRegistry>().Find(EventsSample.StyleHandle)!;
        var href = PageAssets.Href(style);
        Assert.StartsWith("/_plugins/netpress.samples.events/", href, StringComparison.Ordinal);
        Assert.EndsWith("/events.css", href, StringComparison.Ordinal);

        var single = await site.SendAsync("/events/annual-meetup", Ct);
        Assert.Equal(StatusCodes.Status200OK, single.StatusCode);
        Assert.Contains("周年聚会", single.Body, StringComparison.Ordinal);
        Assert.Contains($"<link rel=\"stylesheet\" id=\"events-css\" href=\"{href}\">", single.Body, StringComparison.Ordinal);

        var archive = await site.SendAsync("/events", Ct);
        Assert.Equal(StatusCodes.Status200OK, archive.StatusCode);

        var post = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(StatusCodes.Status200OK, post.StatusCode);
        Assert.DoesNotContain("events-css", post.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 即将开始的活动接口与标签()
    {
        // 夹具的时钟停在 2026-01-01：两场在未来，一场在过去
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var (title, slug, startsAt) in new[] { ("远的活动", "far", "2026-03-01T10:00:00Z"), ("过去的活动", "past", "2025-12-01T10:00:00Z"), ("近的活动", "near", "2026-02-01T10:00:00Z") })
            {
                var result = await store.SaveAsync(
                    new ContentDraft(EventsSample.EventType) { Title = title, Slug = slug, Status = ContentStatus.Published, Fields = FieldTypeTests.Fields(("starts_at", $"\"{startsAt}\"")) },
                    Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
            }
        }

        // 插件端点挂在 /api/{插件ID}/v1 下：只出未来的，按开始时间正序
        var response = await ApiClient.GetAsync(site, "/api/netpress.samples.events/v1/upcoming", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var upcoming = ApiClient.Json(response);
        Assert.Equal(2, upcoming.GetArrayLength());
        Assert.Equal(["近的活动", "远的活动"], upcoming.EnumerateArray().Select(static e => e.GetProperty("title").GetString()));
        Assert.Equal("/events/near", upcoming[0].GetProperty("url").GetString());
        Assert.Equal(new DateTimeOffset(2026, 2, 1, 10, 0, 0, TimeSpan.Zero), upcoming[0].GetProperty("startsAt").GetDateTimeOffset());
        Assert.True(upcoming[0].GetProperty("id").GetInt64() > 0);

        // limit 由查询串与标签参数各自控制
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/netpress.samples.events/v1/upcoming?limit=1", cancellationToken: Ct)).GetArrayLength());
        await using (var scope = site.CreateScope())
        {
            var templates = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.False((await templates.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}{% upcoming_events limit: 1 %}", Ct)).Vetoed);
        }

        var home = await site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, home.StatusCode);
        Assert.Contains("<ul class=\"upcoming-events\"><li><a href=\"/events/near\">近的活动</a></li></ul>", home.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("远的活动", home.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 阅读时间插件的过滤器头部与接口()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ReadingTimePlugin)], cancellationToken: Ct);
        long postId;
        await using (var scope = site.CreateScope())
        {
            // 700 个汉字（每分钟 300 字）加 200 个西文词（每分钟 200 词）：ceil(7/3 + 1) = 4 分钟
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var body = BlockTree.FromText(new string('字', 700) + "\n" + string.Join(' ', Enumerable.Repeat("word", 200)));
            var saved = await store.SaveAsync(new ContentDraft("post") { Title = "长文", Slug = "long-read", Status = ContentStatus.Published, Body = body }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            postId = saved.Content!.Id;

            var templates = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            const string template = "{% layout 'base' %}<p class=\"minutes\">{{ content.body | reading_minutes }}</p><p class=\"short\">{{ '短' | reading_minutes }}</p>";
            Assert.False((await templates.SaveAsync("aurora", "templates/single-post.liquid", template, Ct)).Vetoed);
        }

        var page = await site.SendAsync("/long-read", Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<p class=\"minutes\">4</p>", page.Body, StringComparison.Ordinal);
        Assert.Contains("<p class=\"short\">1</p>", page.Body, StringComparison.Ordinal);
        Assert.Contains($"<meta name=\"{ReadingTimePlugin.MetaName}\" content=\"4\">", page.Body, StringComparison.Ordinal);

        // 接口响应：不带键注册的过滤器对所有内容类型生效，单条与列表都走它
        var api = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{postId}", cancellationToken: Ct));
        Assert.Equal(4, api.GetProperty("readingMinutes").GetInt32());
        var list = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post", cancellationToken: Ct));
        Assert.Equal(4, list.GetProperty("items")[0].GetProperty("readingMinutes").GetInt32());

        // 首页不是单页：没有 meta
        Assert.DoesNotContain(ReadingTimePlugin.MetaName, (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
    }
}
