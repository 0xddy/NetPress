using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>同站贯通原生周号、真实数据库周过滤、归档列表及站点时区日历。</summary>
public sealed class ArchiveCalendarTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 原生周归档按站点日期筛选且日历和归档只统计已发文章()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wordpress-week-number.json"), Ct));
        var samples = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(161, samples.Length);
        Assert.Equal(5, samples.Count(static value => value.GetProperty("week").ValueKind == JsonValueKind.Null));
        foreach (var sample in samples)
        {
            var date = DateOnly.ParseExact(sample.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var start = (DayOfWeek)sample.GetProperty("weekStart").GetInt32();
            var week = sample.GetProperty("week");
            Assert.Equal(week.ValueKind == JsonValueKind.Null ? (int?)null : week.GetInt32(), DateArchive.WeekNumberFor(date, start));
        }
        // 周二模式在日历年首尾均命中上一年周号，不能压成单个连续范围。
        var split = DateArchive.WeekDays(2025, 52, DayOfWeek.Tuesday);
        Assert.Contains(new DateOnly(2025, 1, 1), split);
        Assert.Contains(new DateOnly(2025, 12, 31), split);
        Assert.DoesNotContain(new DateOnly(2025, 6, 1), split);
        Assert.Equal(split.Order(), split);

        var postgres = Environment.GetEnvironmentVariable("NETPRESS_ARCHIVE_CALENDAR_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        var capture = new SqlCapture();
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new ArchiveProvider(provider, capture), container?.GetConnectionString());
        factory.Fixture.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentStore>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var general = services.GetRequiredService<IGeneralSettings>();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var settings = site.Services.GetRequiredService<SiteStore>();

        // 页面和草稿也有日期，但不应使无文章日历出现。
        await SaveAsync("draft-only", "2026-01-01T00:00:00Z", status: ContentStatus.Draft);
        await SaveAsync("page-only", "2026-01-01T00:00:00Z", type: "page");
        using (var visitor = await RenderAsync("core/calendar"))
            Assert.Null(visitor.QuerySelector("table"));
        using (var preview = await RenderAsync("core/calendar", preview: true))
        {
            Assert.NotNull(preview.QuerySelector(".npe-date-widget-empty"));
            Assert.Null(preview.QuerySelector("table"));
        }
        foreach (var type in new[] { "yearly", "monthly", "weekly", "daily" })
        {
            using var empty = await RenderAsync("core/archives", new { type });
            Assert.NotNull(empty.QuerySelector("div.wp-block-archives"));
            Assert.Empty(empty.QuerySelectorAll("li, a"));
            using var dropdown = await RenderAsync("core/archives", new { type, displayAsDropdown = true });
            Assert.Single(dropdown.QuerySelectorAll("option"));
            Assert.Equal("", dropdown.QuerySelector("option")!.GetAttribute("value"));
        }

        var seeds = new List<(string Slug, DateTimeOffset At)>();
        foreach (var (slug, at) in new[]
        {
            ("year-head", "2025-01-01T12:00:00Z"), ("middle", "2025-06-01T12:00:00Z"),
            ("year-tail", "2025-12-31T12:00:00Z"),
            ("shanghai-new-year", "2025-12-31T16:00:00Z"), ("ny-old-year", "2026-01-01T04:59:59Z"),
            ("ny-new-year", "2026-01-01T05:00:00Z"), ("sunday", "2026-01-04T12:00:00Z"),
            ("monday", "2026-01-05T12:00:00Z"), ("march", "2026-03-01T12:00:00Z"),
            ("december", "2026-12-31T12:00:00Z")
        })
        {
            await SaveAsync(slug, at);
            seeds.Add((slug, DateTimeOffset.Parse(at, CultureInfo.InvariantCulture)));
        }
        var missingYear = await contents.QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published) with { Week = 1, NoCache = true }, Ct);
        Assert.Empty(missingYear.Items);
        Assert.Equal(0, missingYear.Total);

        foreach (var zone in new[] { "Asia/Shanghai", "America/New_York" })
        {
            var current = (await settings.LoadAsync(Ct))!;
            await settings.SaveAsync(current.Name, current.PrimaryUrl, current.Locale, zone, current.Description, Ct);
            site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
            // 元旦两侧的 UTC 时间在两站点时区属于不同年份。
            var expectedYear = seeds.Where(value => LocalDate(value.At, zone).Year == 2026).Select(static value => value.Slug).Order().ToArray();
            Assert.Equal(expectedYear, await QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published) with { Year = 2026 }));
            foreach (var start in Enum.GetValues<DayOfWeek>())
            {
                await general.SaveAsync((await general.GetAsync(Ct)) with { WeekStart = start }, Ct);
                foreach (var (year, week) in new[] { (2026, 0), (2026, 1), (2025, 52), (2026, 53) })
                {
                    var expected = seeds.Where(value => LocalDate(value.At, zone).Year == year && DateArchive.WeekNumberFor(LocalDate(value.At, zone), start) == week)
                        .Select(static value => value.Slug).Order().ToArray();
                    var query = ContentQuery.For("post").WithStatus(ContentStatus.Published) with { Year = year, Week = week };
                    Assert.Equal(expected, await QueryAsync(query));
                    Assert.Equal(expected, await QueryAsync(query with { WeekStart = start }));
                }
                using var calendar = await RenderAsync("core/calendar");
                Assert.Equal(7, calendar.QuerySelectorAll("thead th").Length);
                var culture = CultureInfo.GetCultureInfo(site.Shell.Services.GetRequiredService<ISiteInfo>().Current.Locale);
                Assert.Equal(culture.DateTimeFormat.GetDayName(start), calendar.QuerySelector("thead th")!.GetAttribute("aria-label"));
                Assert.Equal(zone == "Asia/Shanghai" ? "1" : "31", calendar.QuerySelector("#today")!.TextContent);
            }
        }

        // 恢复上海和周日，周 0 直接查询只取 1 日，原生路由 w=0 则按全年查询。
        var snapshot = (await settings.LoadAsync(Ct))!;
        await settings.SaveAsync(snapshot.Name, snapshot.PrimaryUrl, snapshot.Locale, "Asia/Shanghai", snapshot.Description, Ct);
        site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
        await general.SaveAsync((await general.GetAsync(Ct)) with { WeekStart = DayOfWeek.Sunday }, Ct);
        foreach (var week in new[] { 0, 1 })
        {
            var url = router.WeekArchiveFor(2026, week, 2);
            Assert.Equal($"/page/2?m=2026&w={week}", url);
            var route = Match(url);
            Assert.Equal((RouteKind.DateArchive, (int?)2026, (int?)week, 2), (route.Kind, route.Year, route.Week, route.Page));
            Assert.Equal($"/page/3?m=2026&w={week}", router.PageFor(route, 3));
            var query = ContentQuery.FromRoute(route);
            Assert.Equal(week == 0 ? (int?)null : week, query.Week);
            Assert.Null(query.WeekStart);
            Assert.Equal(2026, query.Year);
            var expected = seeds.Where(value => LocalDate(value.At, "Asia/Shanghai").Year == 2026 && (week == 0 || DateArchive.WeekNumberFor(LocalDate(value.At, "Asia/Shanghai"), DayOfWeek.Sunday) == week))
                .Select(static value => value.Slug).Order().ToArray();
            Assert.Equal(expected, await QueryAsync(query with { Page = 1 }));
            var response = await site.SendAsync(router.WeekArchiveFor(2026, week), Ct);
            Assert.Equal(200, response.StatusCode);
            using var page = Parse(response.Body);
            foreach (var slug in expected)
                Assert.Contains(slug, page.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("draft-only", page.QuerySelector("main")!.TextContent, StringComparison.Ordinal);
        }
        foreach (var invalid in new[] { "/?m=2026&w=54", "/?m=2026&w=-1", "/?m=202613&w=1" })
            Assert.Equal(RouteKind.NotFound, Match(invalid).Kind);

        // 四种列表与下拉同一链接和计数，按年/月/日及原生周号降序分桶。
        foreach (var type in new[] { "yearly", "monthly", "weekly", "daily" })
        {
            var groups = seeds.GroupBy(value => ArchiveUrl(LocalDate(value.At, "Asia/Shanghai"), type)).ToDictionary(static group => group.Key, static group => group.Count());
            using var list = await RenderAsync("core/archives", new { type, showPostCounts = true });
            Assert.Equal(groups.Count, list.QuerySelectorAll("li").Length);
            foreach (var item in list.QuerySelectorAll("li"))
            {
                var link = item.QuerySelector("a")!;
                Assert.EndsWith($"\u00a0({groups[link.GetAttribute("href")!]})", item.TextContent, StringComparison.Ordinal);
            }
            using var dropdown = await RenderAsync("core/archives", new { type, displayAsDropdown = true, showPostCounts = true, showLabel = false });
            var select = dropdown.QuerySelector("select")!;
            var label = dropdown.QuerySelector("label")!;
            Assert.Equal(select.Id, label.GetAttribute("for"));
            Assert.Contains("screen-reader-text", label.ClassList);
            Assert.Equal(groups.Count + 1, dropdown.QuerySelectorAll("option").Length);
            foreach (var option in dropdown.QuerySelectorAll("option").Skip(1))
                Assert.EndsWith($"\u00a0({groups[option.GetAttribute("value")!]})", option.TextContent, StringComparison.Ordinal);
            Assert.Equal(list.QuerySelectorAll("li a").Select(static value => value.GetAttribute("href")), dropdown.QuerySelectorAll("option").Skip(1).Select(static value => value.GetAttribute("value")));
        }

        // 月份由请求日期决定，导航跳过没有文章的 2 月，正文仅链接有已发文章的日期。
        var calendarTree = new HtmlBlockConverter().Convert("""
            <!-- wp:calendar {"style":{"color":{"text":"#123456","background":"#abcdef"}}} /-->
            """);
        var overrides = services.GetRequiredService<NetPress.Themes.ITemplateOverrideStore>();
        Assert.False((await overrides.SaveAsync("aurora", "templates/date.liquid", "<main>{% blocks '" + calendarTree.ToJson() + "' %}</main>", Ct)).Vetoed);
        using (var january = Parse((await site.SendAsync("/2026/01", Ct)).Body))
        {
            Assert.Equal("/2025/12", january.QuerySelector(".wp-calendar-nav-prev a")!.GetAttribute("href"));
            Assert.Equal("/2026/03", january.QuerySelector(".wp-calendar-nav-next a")!.GetAttribute("href"));
            Assert.Equal(new[] { "/2026/01/01", "/2026/01/04", "/2026/01/05" }, january.QuerySelectorAll("tbody a").Select(static value => value.GetAttribute("href")));
            Assert.Contains("color:#123456", january.QuerySelector("table")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.Contains("background-color:#abcdef", january.QuerySelector("table")!.GetAttribute("style"), StringComparison.Ordinal);
            Assert.DoesNotContain("#123456", january.QuerySelector(".wp-block-calendar")!.GetAttribute("style") ?? "", StringComparison.Ordinal);
        }

        // 公开迁移只保存动态配置；五种对齐、未知属性及样式残余原样往返。
        var dynamicBlocks = new List<Block>();
        foreach (var type in new[] { "archives", "calendar" })
        {
            foreach (var align in new[] { "left", "center", "right", "wide", "full" })
            {
                var attrs = JsonSerializer.Serialize(new
                {
                    align,
                    type = "weekly",
                    displayAsDropdown = true,
                    showPostCounts = true,
                    future = new { keep = 7 },
                    metadata = new { name = "归档日历迁移" },
                    style = new { color = new { text = "#123456", future = "kept" }, future = new { keep = 8 } },
                });
                var block = Assert.Single(new HtmlBlockConverter().Convert("<!-- wp:" + type + " " + attrs + " /-->").Blocks);
                Assert.Equal(align, block.GetString("align"));
                dynamicBlocks.Add(block);
                using var aligned = Parse((await renderer.RenderBlockAsync(block, new BlockRenderOptions { Preview = true }, Ct)).Html.Value);
                Assert.Contains("align" + align, aligned.QuerySelector(".np-block-" + type)!.ClassList);
            }
        }
        var migrated = await contents.SaveAsync(new ContentDraft("page")
        {
            Title = "日期动态块迁移",
            Slug = "archive-calendar-transfer",
            Status = ContentStatus.Published,
            Body = new BlockTree { Blocks = dynamicBlocks },
        }, Ct);
        Assert.False(migrated.Vetoed);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 编辑器临时日期只影响本次预览；外层文章上下文不能被查询循环当前项替代。
        var editedPost = (await contents.FindAsync("post", "year-head", Ct))!;
        var editedPage = (await contents.FindAsync("page", "page-only", Ct))!;
        var editedCalendar = new Block { Type = "core/calendar", Attrs = JsonSerializer.SerializeToElement(new { year = 2025, month = 6 }) };
        var originalCalendarAttrs = editedCalendar.Attrs!.Value.GetRawText();
        var originalPermalinks = services.GetRequiredService<PermalinkSettingsProvider>().Current;
        await SetStructureAsync("/%year%/%monthnum%/%postname%/");
        using (var configured = await PreviewAsync(editedCalendar))
            Assert.Equal("/2025/06/01", Assert.Single(configured.QuerySelectorAll("tbody a")).GetAttribute("href"));
        var editedDate = new DateTimeOffset(2026, 2, 28, 16, 30, 0, TimeSpan.Zero);
        var postContext = new { contentId = editedPost.Id, contentType = "post", draft = new { publishedAt = editedDate } };
        using (var unsaved = await PreviewAsync(editedCalendar, postContext))
            Assert.Equal("/2026/03/01", Assert.Single(unsaved.QuerySelectorAll("tbody a")).GetAttribute("href"));
        using (var pageContext = await PreviewAsync(editedCalendar, new { contentId = editedPage.Id, contentType = "page", draft = new { publishedAt = editedDate } }))
            Assert.Equal("/2025/06/01", Assert.Single(pageContext.QuerySelectorAll("tbody a")).GetAttribute("href"));
        var nestedCalendar = new Block
        {
            Type = "core/query",
            Attrs = JsonSerializer.SerializeToElement(new { perPage = 1, order = "desc", orderBy = "date" }),
            Children = [new Block { Type = "core/post-template", Children = [new Block { Type = "core/post-title" }, editedCalendar] }],
        };
        using (var nested = await PreviewAsync(nestedCalendar, postContext))
        {
            Assert.Contains("december", nested.QuerySelector(".np-post-title")!.TextContent, StringComparison.Ordinal);
            Assert.Equal("/2026/03/01", Assert.Single(nested.QuerySelectorAll("tbody a")).GetAttribute("href"));
        }
        foreach (var structure in new[] { "/%postname%/", "/%year%/%postname%/", "/%monthnum%/%postname%/" })
        {
            await SetStructureAsync(structure);
            using var ignored = await PreviewAsync(editedCalendar, postContext);
            Assert.Equal("1", ignored.QuerySelector("#today")!.TextContent);
            Assert.Empty(ignored.QuerySelectorAll("tbody a"));
        }
        Assert.Equal(originalCalendarAttrs, editedCalendar.Attrs!.Value.GetRawText());
        var unchangedPost = (await contents.GetAsync(editedPost.Id, Ct))!;
        Assert.Equal(editedPost.PublishedAt, unchangedPost.PublishedAt);
        Assert.Equal(editedPost.Body.ToJson(), unchangedPost.Body.ToJson());
        await site.Settings.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(originalPermalinks), null, Ct);
        services.GetRequiredService<PermalinkSettingsProvider>().Refresh();

        using var export = new MemoryStream();
        await services.GetRequiredService<IWxrExporter>().ExportAsync(export, new WxrExportOptions(), Ct);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(export.ToArray()));
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var exported = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == "archive-calendar-transfer");
        xml.Descendants("item").Where(item => item != exported).Remove();
        var markup = exported.Element(content + "encoded")!.Value;
        Assert.Equal(10, markup.Split("/-->", StringSplitOptions.None).Length - 1);
        foreach (var runtime in new[] { "<table", "<select", "<option", "<ul", "np-archives-", "wp-calendar-nav" })
            Assert.DoesNotContain(runtime, markup, StringComparison.Ordinal);
        foreach (var keepPrivate in new[] { true, false })
        {
            var restoredXml = new XDocument(xml);
            var item = Assert.Single(restoredXml.Descendants("item"));
            if (!keepPrivate)
                item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
            var slug = keepPrivate ? "dates-private-restored" : "dates-public-restored";
            item.Element(wp + "post_id")!.Value = "0";
            item.Element(wp + "post_name")!.Value = slug;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(restoredXml.ToString()));
            var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value }, Ct);
            Assert.Empty(report.Problems);
            Assert.Equal(1, report.Contents);
            var restored = (await contents.FindAsync("page", slug, Ct))!;
            Assert.Equal(dynamicBlocks.Count, restored.Body.Blocks.Count);
            for (var index = 0; index < dynamicBlocks.Count; index++)
            {
                Assert.Equal(dynamicBlocks[index].Type, restored.Body.Blocks[index].Type);
                foreach (var attr in dynamicBlocks[index].Attrs!.Value.EnumerateObject())
                    Assert.True(restored.Body.Blocks[index].Attrs!.Value.TryGetProperty(attr.Name, out var value) && JsonElement.DeepEquals(attr.Value, value), slug + ": " + attr.Name);
            }
        }

        async Task SaveAsync(string slug, string at, string status = ContentStatus.Published, string type = "post")
        {
            var result = await contents.SaveAsync(new ContentDraft(type) { Title = slug, Slug = slug, Status = status, PublishedAt = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), Body = BlockTree.FromText(slug) }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }
        async Task<IHtmlDocument> RenderAsync(string type, object? attrs = null, bool preview = false) => Parse((await renderer.RenderBlockAsync(new Block { Type = type, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs) }, new BlockRenderOptions { Preview = preview }, Ct)).Html.Value);
        async Task<string[]> QueryAsync(ContentQuery query)
        {
            capture.Commands.Clear();
            capture.Active = true;
            try
            {
                await using var queryScope = site.CreateScope();
                var result = await queryScope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(query with { NoCache = true, PageSize = 100 }, Ct);
                Assert.Contains(capture.Commands, static sql => sql.Contains("contents", StringComparison.OrdinalIgnoreCase));
                return result.Items.Select(static value => value.Slug).Order().ToArray();
            }
            finally { capture.Active = false; }
        }
        RouteValues Match(string url)
        {
            var parts = url.Split('?', 2);
            return router.Match(parts[0], new QueryCollection(QueryHelpers.ParseQuery(parts.Length == 2 ? parts[1] : "")));
        }
        string ArchiveUrl(DateOnly date, string type) => type switch
        {
            "yearly" => router.DateArchiveFor(new DateArchive(date.Year)),
            "monthly" => router.DateArchiveFor(new DateArchive(date.Year, date.Month)),
            "weekly" => router.WeekArchiveFor(date.Year, DateArchive.WeekNumberFor(date, DayOfWeek.Sunday)!.Value),
            _ => router.DateArchiveFor(new DateArchive(date.Year, date.Month, date.Day)),
        };
        async Task SetStructureAsync(string structure)
        {
            await site.Settings.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(new PermalinkSettings(structure, null, null)), null, Ct);
            services.GetRequiredService<PermalinkSettingsProvider>().Refresh();
        }
        async Task<IHtmlDocument> PreviewAsync(Block block, object? context = null)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block, context }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return Parse(ApiClient.Json(response).GetProperty("html").GetString()!);
        }
    }

    private static DateOnly LocalDate(DateTimeOffset at, string zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
    private static IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private sealed class ArchiveProvider(IDatabaseProvider inner, SqlCapture capture) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString)
        {
            inner.Configure(options, connectionString);
            options.AddInterceptors(capture);
        }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
        {
            inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly);
            options.AddInterceptors(capture);
        }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
