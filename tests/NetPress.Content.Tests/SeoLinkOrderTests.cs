using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Plugins.SeoTools;

namespace NetPress.Contents.Tests;

public sealed class SeoLinkOrderTests
{
    private const string BaseList = "/admin/content/post?q=SortSample&pageSize=2";
    private const string Settings = "/api/netpress.seo-tools/v1/settings";
    private const string SiteUrl = "https://seo-link-order.example.test";
    private const string Out = "seo-links-out";
    private const string In = "seo-links-in";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task 后台内链数值排序先于分页且保留原筛选和计数开关(string engine)
    {
        var capture = new WindowCapture();
        await using var database = engine == "postgresql"
            ? await ContentQueryDatabase.CreateExternalPostgreSqlAsync(Ct, capture)
            : await ContentQueryDatabase.CreateAsync(engine == "mysql", "NETPRESS_SEO_LINK_ORDER_POSTGRES", capture, Ct);
        await using var factory = new SiteFactory(database.Provider, database.ConnectionString);
        factory.Fixture.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(SeoPlugin), new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("Sort workshop", SiteUrl, "en-US", "UTC", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 日期顺序与数值不同，并让两个并列项的发布时间相同、第三项 ID 更大但发布日期更早。
        var zero = await SaveAsync("zero", day: 5);
        var ten = await SaveAsync("ten", day: 3, links: 10, address: "/sort-zero");
        var two = await SaveAsync("two", day: 4, links: 2, address: "/sort-ten");
        var sameDate = await SaveAsync("same-date", day: 4, links: 2);
        var earlier = await SaveAsync("earlier", day: 1, links: 2);
        var draft = await SaveAsync("draft", day: 0, links: 20);
        _ = await SaveAsync("unrelated", day: 6, links: 25, title: "Outside the search");

        using (var ascending = await ListAsync(Out, descending: false, page: 1))
        {
            AssertRows(ascending, zero, sameDate);
            AssertCells(ascending, Out, ["0", "2"]);
            AssertOptions(ascending, visible: true);
            Assert.StartsWith("Published", ascending.QuerySelector(".np-views a[href*='status=published']")!.TextContent);
            Assert.StartsWith("Draft", ascending.QuerySelector(".np-views a[href*='status=draft']")!.TextContent);
            var head = Assert.Single(ascending.QuerySelectorAll($"thead th[data-np-col='{Out}']"));
            Assert.Equal("ascending", head.GetAttribute("aria-sort"));
            var href = head.QuerySelector("a")!.GetAttribute("href");
            Assert.Equal(href, CompactSort(ascending, Out)!.GetAttribute("href"));
            var toggle = new Uri(new Uri(SiteUrl), href!);
            var toggled = QueryHelpers.ParseQuery(toggle.Query);
            Assert.Equal("-computed:" + Out, toggled["order"].ToString());
            Assert.Equal("SortSample", toggled["q"].ToString());
            Assert.Equal("2", toggled["pageSize"].ToString());
            Assert.False(toggled.ContainsKey("page"));
        }
        using (var page = await ListAsync(Out, descending: false, page: 2))
            AssertRows(page, two, earlier);
        using (var page = await ListAsync(Out, descending: false, page: 3))
        {
            AssertRows(page, ten, draft);
            AssertCells(page, Out, ["10", "—"]);
        }
        using (var page = await ListAsync(Out, descending: true, page: 1))
        {
            AssertRows(page, ten, sameDate);
            AssertCells(page, Out, ["10", "2"]);
            var head = page.QuerySelector($"thead th[data-np-col='{Out}']")!;
            Assert.Equal("descending", head.GetAttribute("aria-sort"));
            var href = CompactSort(page, Out)!.GetAttribute("href");
            Assert.Equal(head.QuerySelector("a")!.GetAttribute("href"), href);
            Assert.Equal("computed:" + Out, QueryHelpers.ParseQuery(new Uri(new Uri(SiteUrl), href!).Query)["order"].ToString());
        }
        using (var page = await ListAsync(Out, descending: true, page: 3))
            AssertRows(page, zero, draft);

        using (var page = await ListAsync(In, descending: true, page: 1))
        {
            AssertRows(page, zero, ten);
            AssertCells(page, In, ["10", "2"]);
        }
        using (var page = await ListAsync(In, descending: true, page: 2))
            AssertRows(page, sameDate, two);
        using (var page = await ListAsync(In, descending: false, page: 2))
            AssertRows(page, earlier, ten);
        using (var page = await ListAsync(In, descending: false, page: 3))
            AssertRows(page, zero, draft);
        using (var page = await ListAsync(Out, descending: false, page: 3, publishedOnly: true))
            AssertRows(page, ten);
        using (var page = await ReadListAsync(QueryHelpers.AddQueryString(BaseList, "order", "title")))
            AssertRows(page, draft, earlier);
        using (var screen = await ReadListAsync(BaseList, ApiClient.Headers(("Cookie", "np_screen_content_post=hide=" + Out))))
        {
            Assert.True(CompactSort(screen, Out)!.HasAttribute("hidden"));
            Assert.False(CompactSort(screen, In)!.HasAttribute("hidden"));
        }

        Assert.True(capture.SawSources, "出站列表应在 SQL 分页前按来源数值排序。");
        Assert.True(capture.SawEdges, "入站列表应在 SQL 分页前按反向索引排序。");

        await SetEnabledAsync(false);
        using (var disabled = await ListAsync(Out, descending: false, page: 1))
        {
            AssertRows(disabled, draft, zero);
            AssertOptions(disabled, visible: false);
        }
        await SetEnabledAsync(true);
        using var restored = await ListAsync(Out, descending: false, page: 1);
        AssertRows(restored, zero, sameDate);
        AssertOptions(restored, visible: true);

        async Task<Content> SaveAsync(string slug, int day, int links = 0, string address = "/missing-sort-target", string? title = null)
        {
            var body = links == 0 ? BlockTree.Empty : new BlockTree
            {
                Blocks = [new Block
                {
                    Type = "core/html",
                    Attrs = JsonSerializer.SerializeToElement(new
                    {
                        html = "<p>" + string.Concat(Enumerable.Repeat($"<a href=\"{address}\">Reference</a> ", links)) + "</p>",
                    }),
                }],
            };
            var result = await site.Content.SaveAsync(new ContentDraft("post")
            {
                Title = title ?? "SortSample " + slug,
                Slug = "sort-" + slug,
                Status = day == 0 ? ContentStatus.Draft : ContentStatus.Published,
                PublishedAt = day == 0 ? null : new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero),
                AllowUnfilteredHtml = true,
                Body = body,
            }, Ct);
            return Assert.IsType<Content>(result.Content);
        }

        async Task<IHtmlDocument> ListAsync(string column, bool descending, int page, bool publishedOnly = false)
        {
            var path = QueryHelpers.AddQueryString(BaseList, "order", (descending ? "-" : "") + "computed:" + column);
            path = QueryHelpers.AddQueryString(path, "page", page.ToString(CultureInfo.InvariantCulture));
            if (publishedOnly)
                path = QueryHelpers.AddQueryString(path, "status", ContentStatus.Published);
            return await ReadListAsync(path);
        }

        async Task<IHtmlDocument> ReadListAsync(string path, IReadOnlyDictionary<string, string>? headers = null)
        {
            var response = await ApiClient.GetAsync(site, path, users.Admin, headers, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return await new HtmlParser().ParseDocumentAsync(response.Body, Ct);
        }

        async Task SetEnabledAsync(bool enabled)
        {
            var read = await ApiClient.GetAsync(site, Settings, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, read.StatusCode);
            var settings = JsonNode.Parse(read.Body)!;
            settings["features"]!["textLinkCounter"] = enabled;
            var saved = await ApiClient.SendAsync(site, "PUT", Settings, settings, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
            Assert.Equal(enabled, ApiClient.Json(saved).GetProperty("features").GetProperty("textLinkCounter").GetBoolean());
        }
    }

    private static void AssertRows(IHtmlDocument document, params Content[] expected) =>
        Assert.Equal(expected.Select(static content => content.Id.ToString(CultureInfo.InvariantCulture)),
            document.QuerySelectorAll("tr[data-np-row]").Select(static row => row.GetAttribute("data-np-row")));

    private static void AssertCells(IHtmlDocument document, string column, string[] expected) =>
        Assert.Equal(expected, document.QuerySelectorAll($"tr[data-np-row] td[data-np-col='{column}']").Select(static cell => cell.TextContent.Trim()));

    private static void AssertOptions(IHtmlDocument document, bool visible)
    {
        foreach (var column in new[] { Out, In })
        {
            Assert.Equal(visible, document.QuerySelector($"th[data-np-col='{column}']") is not null);
            Assert.Equal(visible, document.QuerySelector($"input[data-np-col-toggle][value='{column}']") is not null);
            Assert.Equal(visible, CompactSort(document, column) is not null);
        }
    }

    private static IElement? CompactSort(IHtmlDocument document, string column) =>
        document.QuerySelector($".pg-list__compact-sort a[data-np-col='{column}']");

    private sealed class WindowCapture : DbCommandInterceptor
    {
        private int _sources;
        private int _edges;

        public bool SawSources => Volatile.Read(ref _sources) != 0;
        public bool SawEdges => Volatile.Read(ref _edges) != 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText;
            if (sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase) && sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase))
            {
                if (sql.Contains("netpress_seo_tools_link_sources", StringComparison.OrdinalIgnoreCase))
                    Interlocked.Exchange(ref _sources, 1);
                if (sql.Contains("netpress_seo_tools_link_edges", StringComparison.OrdinalIgnoreCase))
                    Interlocked.Exchange(ref _edges, 1);
            }
            return ValueTask.FromResult(result);
        }
    }
}
