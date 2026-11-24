using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Documents;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Samples.Events.Contracts;
using NetPress.Samples.Events.Data;
using NetPress.Samples.HelloHooks;
using NetPress.Samples.ReadingTime;
using NetPress.Themes;
using NetPress.Theming.Assets;
using EventsSample = NetPress.Samples.Events.EventsPlugin;

namespace NetPress.Contents.Tests;

/// <summary>
/// 示例插件的验收（15「只依赖 SDK 完成」）：Events 的即将开始接口与标签、自定义类型、字段、否决、按页排队的样式、自建表报名与生命周期回调；
/// ReadingTime 的过滤器、头部 meta 与接口字段；HelloHooks 用文档存储记问候。三个插件都只引用 NetPress.Sdk（由架构测试把关）。
/// </summary>
public sealed class SampleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 活动插件的接口标签类型字段否决样式与自建表()
    {
        // 夹具的时钟停在 2026-01-01：两场在未来，一场在过去
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsSample)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        // —— 步骤：即将开始的活动接口与标签 ——
        foreach (var (title, slug, startsAt, password) in new[]
        {
            ("远的活动", "far", "2026-03-01T10:00:00Z", (string?)null),
            ("过去的活动", "past", "2025-12-01T10:00:00Z", (string?)null),
            ("近的活动", "near", "2026-02-01T10:00:00Z", (string?)null),
            ("加密活动", "secret-event", "2026-02-15T10:00:00Z", "event-secret"),
        })
        {
            var result = await store.SaveAsync(
                new ContentDraft(EventsSample.EventType) { Title = title, Slug = slug, Status = ContentStatus.Published, Password = password, Fields = FieldTypeTests.Fields(("starts_at", $"\"{startsAt}\"")) },
                Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }

        // 插件端点挂在 /api/{插件ID}/v1 下：只出未来的公开活动，按开始时间正序
        var response = await ApiClient.GetAsync(site, "/api/netpress.samples.events/v1/upcoming", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var upcoming = ApiClient.Json(response);
        Assert.Equal(2, upcoming.GetArrayLength());
        Assert.Equal(["近的活动", "远的活动"], upcoming.EnumerateArray().Select(static e => e.GetProperty("title").GetString()));
        Assert.DoesNotContain(upcoming.EnumerateArray(), static e => e.GetProperty("url").GetString() == "/events/secret-event");
        Assert.Equal("/events/near", upcoming[0].GetProperty("url").GetString());
        Assert.Equal(new DateTimeOffset(2026, 2, 1, 10, 0, 0, TimeSpan.Zero), upcoming[0].GetProperty("startsAt").GetDateTimeOffset());
        Assert.True(upcoming[0].GetProperty("id").GetInt64() > 0);

        // limit 由查询串与标签参数各自控制
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/netpress.samples.events/v1/upcoming?limit=1", cancellationToken: Ct)).GetArrayLength());
        var templates = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
        Assert.False((await templates.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}{% upcoming_events limit: 1 %}", Ct)).Vetoed);

        var home = await site.SendAsync("/", Ct);
        Assert.Equal(StatusCodes.Status200OK, home.StatusCode);
        Assert.Contains("<ul class=\"upcoming-events\"><li><a href=\"/events/near\">近的活动</a></li></ul>", home.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("远的活动", home.Body, StringComparison.Ordinal);

        // —— 步骤：活动插件的类型、字段与否决 ——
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

        // 插件绑定的字段选择、普通字段保存与两个同值投影共用真实文章上下文。
        var users = await TestUsers.CreateAsync(site, Ct);
        var definitions = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Editor, cancellationToken: Ct);
        var editors = ApiClient.Json(definitions).GetProperty("bindingEditors");
        var prefix = href[..href.LastIndexOf('/')];
        Assert.Equal(prefix + "/binding-text.js", editors.GetProperty("netpress.samples.events/text").GetString());
        Assert.Equal(prefix + "/binding-text-readonly.js", editors.GetProperty("netpress.samples.events/text-readonly").GetString());
        var etag = definitions.Headers.ETag.ToString();
        Assert.NotEmpty(etag);
        Assert.Equal(StatusCodes.Status304NotModified, (await ApiClient.GetAsync(site, "/api/v1/blocks", users.Editor, ApiClient.Headers(("If-None-Match", etag)), Ct)).StatusCode);
        var bindings = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/bindings", new
        {
            block = new { type = "core/paragraph" },
            context = new { contentId = saved.Content.Id, contentType = "event", draft = new { fields = new { binding_text = "未保存文本", binding_url = "/draft.png", binding_alt = "未保存替代文本" } } },
        }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bindings.StatusCode);
        foreach (var source in ApiClient.Json(bindings).GetProperty("items").EnumerateArray().Where(static item => item.GetProperty("name").GetString()!.StartsWith("netpress.samples.events/", StringComparison.Ordinal)))
        {
            var sourceFields = source.GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(["binding_text", "binding_url", "binding_alt"], sourceFields.Select(field => field.GetProperty("args").GetProperty("key").GetString()));
            Assert.Equal(["未保存文本", "/draft.png", "未保存替代文本"], sourceFields.Select(field => field.GetProperty("value").GetString()));
        }
        var newBindings = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/bindings", new
        {
            block = new { type = "core/paragraph" },
            context = new { contentType = "event" },
        }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, newBindings.StatusCode);
        var newSources = ApiClient.Json(newBindings).GetProperty("items").EnumerateArray().Where(static item => item.GetProperty("name").GetString()!.StartsWith("netpress.samples.events/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, newSources.Length);
        foreach (var source in newSources)
            Assert.Equal(["binding_text", "binding_url", "binding_alt"], source.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("name").GetString()));
        var boundBody = new BlockTree
        {
            Blocks = new[] { "netpress.samples.events/text", "netpress.samples.events/text-readonly" }.SelectMany(source => new Block[]
            {
                new()
                {
                    Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = "作者回退" }),
                    Bindings = new Dictionary<string, BlockBinding> { ["text"] = new() { Source = source, Args = JsonSerializer.SerializeToElement(new { key = "binding_text" }) } },
                },
                new()
                {
                    Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { src = "/fallback.png", alt = "回退替代文本" }),
                    Bindings = new Dictionary<string, BlockBinding>
                    {
                        ["src"] = new() { Source = source, Args = JsonSerializer.SerializeToElement(new { key = "binding_url" }) },
                        ["alt"] = new() { Source = source, Args = JsonSerializer.SerializeToElement(new { key = "binding_alt" }) },
                    },
                },
            }).ToList()
        };
        var updated = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/event/{saved.Content.Id}", new
        {
            version = saved.Content.Version,
            fields = new { starts_at = "2026-02-01T10:00:00Z", binding_text = "插件文本 <&🚀", binding_url = "/bound.png", binding_alt = "插件图片 <&🚀" },
            body = boundBody,
        }, users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        Assert.Equal("插件文本 <&🚀", ApiClient.Json(updated).GetProperty("fields").GetProperty("binding_text").GetString());
        using var boundDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await site.SendAsync("/events/annual-meetup", Ct)).Body);
        Assert.Equal(2, boundDocument.QuerySelectorAll("p").Count(static element => element.TextContent == "插件文本 <&🚀"));
        Assert.Equal(2, boundDocument.QuerySelectorAll("img").Count(static element => element.GetAttribute("src") == "/bound.png" && element.GetAttribute("alt") == "插件图片 <&🚀"));

        var single = await site.SendAsync("/events/annual-meetup", Ct);
        Assert.Equal(StatusCodes.Status200OK, single.StatusCode);
        Assert.Contains("周年聚会", single.Body, StringComparison.Ordinal);
        Assert.Contains($"<link rel=\"stylesheet\" id=\"events-css\" href=\"{href}\">", single.Body, StringComparison.Ordinal);

        var archive = await site.SendAsync("/events", Ct);
        Assert.Equal(StatusCodes.Status200OK, archive.StatusCode);

        var post = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(StatusCodes.Status200OK, post.StatusCode);
        Assert.DoesNotContain("events-css", post.Body, StringComparison.Ordinal);

        // —— 步骤：活动插件的自建表、报名与生命周期回调 ——
        // 1. 插件自己的表与自己的迁移历史表都建好了（Shell 构建的迁移步在 Freeze 之后、分布式锁里跑）
        var tables = await TablesAsync(site.DatabasePath!);
        Assert.Contains("netpress_samples_events_registrations", tables);
        Assert.Contains("__efmigrations_netpress_samples_events", tables);

        // 2. 首次启用的生命周期回调真的被调到了
        Assert.Contains(factory.Logs.Entries, static e => e.Message.Contains("首次启用", StringComparison.Ordinal));

        // 3. 报名端点：同一活动同一邮箱报两次（大小写不同），报名数还是 1，姓名被更新
        const string Register = "/api/netpress.samples.events/v1/events/annual-meetup/register";
        var first = await ApiClient.FormAsync(site, Register, Fields(("name", "张三"), ("email", "A@example.com")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        Assert.Equal("annual-meetup", ApiClient.Json(first).GetProperty("event").GetString());
        Assert.Equal(1, ApiClient.Json(first).GetProperty("registrations").GetInt32());

        var again = await ApiClient.FormAsync(site, Register, Fields(("name", "张三（改）"), ("email", "a@example.com")), cancellationToken: Ct);
        Assert.Equal(1, ApiClient.Json(again).GetProperty("registrations").GetInt32());

        // 缺字段、超长标识或非法邮箱：400；不存在的活动：404，不写表
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, Register, Fields(("name", "李四")), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, Register, Fields(("name", "李四"), ("email", "not-an-email")), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, $"/api/netpress.samples.events/v1/events/{new string('a', 201)}/register", Fields(("name", "李四"), ("email", "c@example.com")), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.FormAsync(site, "/api/netpress.samples.events/v1/events/no-such-event/register", Fields(("name", "李四"), ("email", "c@example.com")), cancellationToken: Ct)).StatusCode);

        // 4. 导出的契约上也有报名：换个邮箱 → 2；另一个活动各算各的
        var calendar = scope.ServiceProvider.GetRequiredService<IEventCalendar>();
        Assert.Equal(2, await calendar.RegisterAsync("annual-meetup", "李四", "b@example.com", Ct));
        Assert.Equal(1, await calendar.RegisterAsync("other-party", "王五", "b@example.com", Ct));

        // 5. 行确实落在插件自己的表里，表名带插件前缀
        await using (var fresh = site.CreateScope())
        {
            var db = fresh.ServiceProvider.GetRequiredService<EventsDbContext>();
            Assert.Equal("netpress_samples_events_", db.TablePrefix);
            var rows = await db.Registrations.OrderBy(static r => r.Id).ToListAsync(Ct);
            Assert.Equal(["a@example.com", "b@example.com", "b@example.com"], rows.Select(static r => r.Email));
            Assert.Equal(["annual-meetup", "annual-meetup", "other-party"], rows.Select(static r => r.EventSlug));
            Assert.Equal("张三（改）", rows[0].Name);
            Assert.All(rows, static r => Assert.Null(r.Extra));
        }
        var manifest = TypePluginSource.Describe(new TypePluginSource.Entry(typeof(EventsSample))).Manifest with { Version = "2.0.0" };
        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), new TypePluginSource.Entry(typeof(EventsSample), manifest)], Ct)).Succeeded);
        var changed = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Editor, ApiClient.Headers(("If-None-Match", etag)), Ct);
        Assert.Equal(StatusCodes.Status200OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag.ToString());
        Assert.Equal("/_plugins/netpress.samples.events/2.0.0/binding-text.js", ApiClient.Json(changed).GetProperty("bindingEditors").GetProperty("netpress.samples.events/text").GetString());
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

        // 受密码保护的文章不泄漏阅读时长 meta 或接口字段
        long secretId;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var savedSecret = await store.SaveAsync(new ContentDraft("post")
            {
                Title = "加密长文",
                Slug = "secret-read",
                Status = ContentStatus.Published,
                Password = "pass",
                Body = BlockTree.FromText(new string('字', 700)),
            }, Ct);
            Assert.False(savedSecret.Vetoed, string.Join("；", savedSecret.Messages));
            secretId = savedSecret.Content!.Id;
        }
        Assert.DoesNotContain(ReadingTimePlugin.MetaName, (await site.SendAsync("/secret-read", Ct)).Body, StringComparison.Ordinal);
        var secretApi = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/content/post/{secretId}", cancellationToken: Ct));
        Assert.False(secretApi.TryGetProperty("readingMinutes", out _));
    }

    [Fact]
    public async Task 最小示例用文档存储记一条问候()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(HelloHooksPlugin)], cancellationToken: Ct);

        long id;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = await store.SaveAsync(new ContentDraft("post") { Title = "你好", Slug = "ni-hao", Status = ContentStatus.Published }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            id = saved.Content!.Id;
        }

        // 发布钩子写了一条文档（不用建表、不用迁移），这里按键读回、按声明的索引字段查回
        await using (var scope = site.CreateScope())
        {
            var documents = scope.ServiceProvider.GetRequiredService<IDocumentStore<Greeting>>();
            var key = HelloHooksPlugin.KeyFor(id);
            var one = await documents.GetAsync(HelloHooksPlugin.GreetingCollection, key, Ct);
            Assert.NotNull(one);
            Assert.Equal("你好", one.Name);
            Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), one.At);

            var found = await documents.QueryAsync(HelloHooksPlugin.GreetingCollection, new DocumentQuery { Field = HelloHooksPlugin.NameIndex, EqualTo = "你好" }, Ct);
            Assert.Equal(key, Assert.Single(found).Key);
            Assert.Equal(1, await documents.CountAsync(HelloHooksPlugin.GreetingCollection, cancellationToken: Ct));
            Assert.Empty(await documents.QueryAsync(HelloHooksPlugin.GreetingCollection, new DocumentQuery { Field = HelloHooksPlugin.NameIndex, EqualTo = "没有这条" }, Ct));

            // 没声明过的索引字段查不了
            _ = await Assert.ThrowsAsync<ArgumentException>(() => documents.CountAsync(HelloHooksPlugin.GreetingCollection, new DocumentQuery { Field = "at", EqualTo = "x" }, Ct));
        }

        Assert.Contains(factory.Logs.Entries, static e => e.Message == "HelloHooks：问候「你好」已记下，同名共 1 条");
    }

    /// <summary>表单字段。</summary>
    private static Dictionary<string, string> Fields(params (string Name, string Value)[] fields) =>
        fields.ToDictionary(static f => f.Name, static f => f.Value, StringComparer.Ordinal);

    /// <summary>直接开 SQLite 连接看库里有哪些表。</summary>
    private static async Task<HashSet<string>> TablesAsync(string databasePath)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath}");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            _ = tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
