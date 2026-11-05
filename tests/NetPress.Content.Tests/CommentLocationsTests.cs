using System.Data.Common;
using System.Reflection;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Theming.Views;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>同站贯通批量定位、原生页号、讨论设置和朴素评论链接。</summary>
public sealed class CommentLocationsTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 批量定位与实际评论页一致且朴素链接保留文章和回复目标()
    {
        var capture = new LocationCapture();
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_COMMENT_LOCATIONS_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new CaptureProvider(provider, capture), container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var article = ContentRow("locations");
        var other = ContentRow("other-locations");
        var deepArticle = ContentRow("deep-locations");
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var roots = new List<CommentRecord>();
        var all = new List<CommentRecord>();
        CommentRecord reply, pending, orphan, cross, cycleA, cycleB;
        CommentRecord[] deep;
        await using (var seed = site.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Contents.AddRange(article, other, deepArticle);
            await db.SaveChangesAsync(Ct);
            // 时间相同，必须以 ID 确定跨页边界。
            roots.AddRange(Enumerable.Range(0, 6).Select(i => Row(article.Id, $"root-{i}", now)));
            var deepRoot = Row(deepArticle.Id, "deep-root", now);
            db.Comments.AddRange(roots.Append(deepRoot));
            await db.SaveChangesAsync(Ct);
            reply = Row(article.Id, "reply", now.AddMinutes(1), roots[0].Id);
            pending = Row(article.Id, "pending", now, status: CommentStatus.Pending);
            cycleA = Row(article.Id, "cycle-a", now);
            cycleB = Row(article.Id, "cycle-b", now);
            cross = Row(other.Id, "cross-content", now, roots[0].Id);
            deep = Enumerable.Range(0, 4096).Select(i => Row(deepArticle.Id, $"deep-{i}", now.AddSeconds(i + 1))).ToArray();
            db.Comments.AddRange(new[] { reply, pending, cycleA, cycleB, cross }.Concat(deep));
            await db.SaveChangesAsync(Ct);
            cycleA.ParentId = cycleB.Id;
            cycleB.ParentId = cycleA.Id;
            deep[0].ParentId = deepRoot.Id;
            for (var i = 1; i < deep.Length; i++)
                deep[i].ParentId = deep[i - 1].Id;
            orphan = Row(article.Id, "under-pending", now, pending.Id);
            db.Comments.Add(orphan);
            await db.SaveChangesAsync(Ct);
            all.AddRange(roots.Concat([reply, pending, orphan, cycleA, cycleB, cross]));
        }
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var comments = services.GetRequiredService<ICommentStore>();
        var locations = Assert.IsAssignableFrom<ICommentLocationStore>(comments);
        var threads = Assert.IsAssignableFrom<ICommentThreadStore>(comments);
        var settings = services.GetRequiredService<ISiteOptions>();
        var views = services.GetRequiredService<ContentViewFactory>();
        Assert.True(new DiscussionSettings().Threaded);
        Assert.True(new DiscussionSettings().DefaultLastPage);
        Assert.Empty(await Read(new([-1, 0]), 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => locations.LocateAsync(new(Enumerable.Range(1, 501).Select(i => (long)i).ToArray()), Ct));
        var ids = all.Select(row => row.Id).Append(deep[^1].Id).Append(long.MaxValue).ToArray();
        var query = new CommentLocationQuery(ids, 2);
        var found = await Read(query);
        Assert.Equal(8, found.Count);
        Assert.Equal(new CommentLocation(reply.Id, article.Id, 1), found[reply.Id]);
        Assert.Equal(1, found[deep[^1].Id].Page);
        foreach (var invalid in new[] { pending.Id, orphan.Id, cycleA.Id, cycleB.Id, cross.Id, long.MaxValue })
            Assert.False(found.ContainsKey(invalid));
        Assert.Same(found, await Read(query with { CommentIds = ids.Reverse().Concat([reply.Id, -4, 0]).ToArray() }, 0));
        Assert.All((await Read(query with { PageSize = 0 })).Values, location => Assert.Equal(1, location.Page));
        Assert.All((await Read(query with { PageSize = int.MaxValue })).Values, location => Assert.Equal(1, location.Page));
        Assert.Same(await Read(query with { PageSize = 500 }, 0), await Read(query with { PageSize = int.MaxValue }, 0));
        var maximumBatch = Enumerable.Range(1, 499).Select(index => long.MaxValue - index).Append(reply.Id).ToArray();
        Assert.Equal(reply.Id, Assert.Single(await Read(new(maximumBatch, 2))).Key);

        // 同一定位规则必须落在 QueryThread 真正返回的页，兼顾旧 SDK 的全局倒序。
        foreach (var threaded in new[] { true, false })
        {
            foreach (var chronological in new[] { false, true })
            {
                foreach (var order in new[] { CommentOrder.OldestFirst, CommentOrder.NewestFirst })
                {
                    var intent = new CommentLocationQuery(all.Select(row => row.Id).ToArray(), 2, order) { Threaded = threaded, ChronologicalPages = chronological };
                    var map = await Read(intent);
                    var candidates = all.Where(row => row.ContentId == article.Id && row.Status == CommentStatus.Approved && (!threaded || row.ParentId is null)).ToArray();
                    var ordered = order == CommentOrder.NewestFirst && !chronological ? candidates.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).ToArray() : candidates.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).ToArray();
                    for (var page = 1; page <= (ordered.Length + 1) / 2; page++)
                    {
                        var actual = await threads.QueryThreadAsync(new(article.Id, page, 2, order) { Threaded = threaded, ChronologicalPages = chronological }, Ct);
                        var expected = ordered.Skip((page - 1) * 2).Take(2).ToArray();
                        if (chronological && order == CommentOrder.NewestFirst)
                            Array.Reverse(expected);
                        Assert.Equal(expected.Select(row => row.Id), actual.Items.Select(node => node.Comment.Id));
                        foreach (var node in Flatten(actual.Items))
                            Assert.Equal(page, map[node.Comment.Id].Page);
                        if (!threaded)
                            Assert.All(actual.Items, node => Assert.Empty(node.Replies));
                    }
                }
            }
        }

        // 实际写入、审核与删除均使同作用域的批量缓存失效。
        var cacheQuery = new CommentLocationQuery([roots[^1].Id], 2);
        var before = await Read(cacheQuery);
        var saved = await comments.SaveAsync(new CommentDraft(article.Id) { Imported = true, Status = CommentStatus.Approved, Body = "saved-location", AuthorName = "作者" }, Ct);
        Assert.False(saved.Vetoed);
        var afterSave = await Read(cacheQuery);
        Assert.NotSame(before, afterSave);
        var savedQuery = new CommentLocationQuery([saved.Comment!.Id], 2);
        Assert.True((await Read(savedQuery)).ContainsKey(saved.Comment.Id));
        await comments.SetStatusAsync(saved.Comment.Id, CommentStatus.Pending, Ct);
        Assert.Empty(await Read(savedQuery));
        var afterModerate = await Read(cacheQuery);
        Assert.NotSame(afterSave, afterModerate);
        Assert.True(await comments.DeleteAsync(saved.Comment.Id, Ct));
        Assert.NotSame(afterModerate, await Read(cacheQuery));

        const string baseLink = "/?p=73&tag=a&tag=b&cpage=9&replytocom=8#old";
        CheckLink(CommentLinks.PageFor(baseLink), 0, null, "comments");
        CheckLink(CommentLinks.PageFor(baseLink, 1), 1, null, "comments");
        CheckLink(CommentLinks.ReplyFor(baseLink, 42, 2), 2, 42, "respond");
        CheckLink(CommentLinks.ForComment(baseLink, 42, 1), 1, null, "comment-42");
        Assert.Equal("/article?cpage=2#comments", CommentLinks.PageFor("/article#old", 2));
        Assert.Equal("/article", CommentLinks.PageFor("/article#old", 0, ""));

        const string api = "/api/v1/settings/discussion";
        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, api, users.Admin, cancellationToken: Ct));
        Assert.True(defaults.GetProperty("threaded").GetBoolean());
        Assert.True(defaults.GetProperty("defaultLastPage").GetBoolean());
        var updated = await ApiClient.SendAsync(site, "PUT", api, new { threaded = false, threadDepth = 7, defaultLastPage = false, paginate = true, commentsPerPage = 2 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, updated.StatusCode);
        CheckSettings(ApiClient.Json(updated), false, false);
        CheckSettings(ApiClient.Json(await ApiClient.GetAsync(site, api, users.Admin, cancellationToken: Ct)), false, false);
        await using (var fresh = site.CreateScope())
        {
            var persisted = await fresh.ServiceProvider.GetRequiredService<ISiteOptions>().DiscussionAsync(Ct);
            Assert.False(persisted.Threaded);
            Assert.False(persisted.DefaultLastPage);
            Assert.Equal(7, persisted.ThreadDepth);
        }
        var invalidSettings = await ApiClient.SendAsync(site, "PUT", api, new { threadDepth = 11 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(400, invalidSettings.StatusCode);
        var restored = await ApiClient.SendAsync(site, "PUT", api, new { threaded = true, defaultLastPage = true }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, restored.StatusCode);
        CheckSettings(ApiClient.Json(restored), true, true);

        foreach (var newest in new[] { false, true })
        {
            foreach (var last in new[] { false, true })
            {
                await settings.SaveDiscussionAsync(new DiscussionSettings { Paginate = true, CommentsPerPage = 2, ThreadDepth = 7, DefaultLastPage = last, NewestFirst = newest }, Ct);
                var defaultView = await views.CommentsAsync(article.Id, "/locations", cancellationToken: Ct);
                Assert.Equal(last ? 3 : 1, defaultView.Pagination!.Page);
                for (var page = 1; page <= 3; page++)
                {
                    var view = await views.CommentsAsync(article.Id, "/locations", page, cancellationToken: Ct);
                    var expected = roots.Skip((page - 1) * 2).Take(2).Select(row => row.Id);
                    var visible = (newest ? expected.Reverse() : expected).ToList();
                    if (page == (newest ? 1 : 3))
                        visible.AddRange([cycleA.Id, cycleB.Id, orphan.Id]);
                    Assert.Equal(visible, view.Items.Select(item => item.Id));
                    await CheckHttp($"/locations?cpage={page}", view);
                }
                await CheckHttp("/locations", defaultView);
            }
        }

        await settings.SaveDiscussionAsync(new DiscussionSettings { Threaded = false, ThreadDepth = 7, Paginate = true, CommentsPerPage = 2, DefaultLastPage = false }, Ct);
        var flatView = await views.CommentsAsync(article.Id, "/locations", cancellationToken: Ct);
        Assert.Equal(10, flatView.Pagination!.Total);
        Assert.All(flatView.Items, item => Assert.Empty(item.Replies));
        Assert.Equal(7, (await settings.DiscussionAsync(Ct)).ThreadDepth);

        // 通过已有固定链接设置切换朴素结构；翻页和回复均须仍指向原文章。
        await site.Settings.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(new PermalinkSettings("", null, null)), null, Ct);
        services.GetRequiredService<PermalinkSettingsProvider>().Refresh();
        await settings.SaveDiscussionAsync(new DiscussionSettings { Paginate = true, CommentsPerPage = 2, DefaultLastPage = true }, Ct);
        var plain = $"/?p={article.Id}";
        foreach (var newest in new[] { false, true })
        {
            foreach (var last in new[] { false, true })
            {
                await settings.SaveDiscussionAsync(new DiscussionSettings { Paginate = true, CommentsPerPage = 2, DefaultLastPage = last, NewestFirst = newest }, Ct);
                await CheckHttp(plain, await views.CommentsAsync(article.Id, plain, cancellationToken: Ct));
                await CheckHttp(plain + "&cpage=1", await views.CommentsAsync(article.Id, plain, 1, cancellationToken: Ct));
                await CheckHttp(plain + "&cpage=2", await views.CommentsAsync(article.Id, plain, 2, cancellationToken: Ct));
            }
        }
        await settings.SaveDiscussionAsync(new DiscussionSettings { Paginate = true, CommentsPerPage = 2, DefaultLastPage = true }, Ct);
        var plainView = await views.CommentsAsync(article.Id, plain, 1, cancellationToken: Ct);
        await CheckHttp(plain + "&cpage=1", plainView);
        var response = await site.SendAsync(plain + "&cpage=1", Ct);
        using (var document = new HtmlParser().ParseDocument(response.Body))
        {
            var next = document.QuerySelector(".comment-pagination .next")!.GetAttribute("href")!;
            output.WriteLine("plain next=" + next);
            Assert.Contains("?p=" + article.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), next, StringComparison.Ordinal);
            await CheckHttp(next.Split('#')[0], await views.CommentsAsync(article.Id, plain, 2, cancellationToken: Ct));
            var replyUrl = document.QuerySelector(".comment-reply-link")!.GetAttribute("href")!;
            var replyResponse = await site.SendAsync(replyUrl.Split('#')[0], Ct);
            Assert.Equal(200, replyResponse.StatusCode);
            using var replyDocument = new HtmlParser().ParseDocument(replyResponse.Body);
            Assert.Equal(article.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), replyDocument.QuerySelector("input[name=contentId]")!.GetAttribute("value"));
            Assert.Equal(roots[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture), replyDocument.QuerySelector("input[name=parentId]")!.GetAttribute("value"));
            var returnUrl = replyDocument.QuerySelector("input[name=returnUrl]")!.GetAttribute("value")!;
            var returnQuery = QueryHelpers.ParseQuery(returnUrl.Split('?', 2)[1]);
            Assert.Equal(article.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), returnQuery["p"].ToString());
            Assert.Equal("1", returnQuery["cpage"].ToString());
        }
        output.WriteLine($"{provider.Name}: depth=4096; cold location SQL=1, reordered warm SQL=0; chronological and legacy pages, cache invalidation, settings API, pretty/plain HTTP verified.");

        async Task<IReadOnlyDictionary<long, CommentLocation>> Read(CommentLocationQuery intent, int commands = 1)
        {
            capture.Start();
            try
            {
                var result = await locations.LocateAsync(intent, Ct);
                Assert.Equal(commands, capture.Commands.Count);
                Assert.All(capture.Commands, sql =>
                {
                    Assert.DoesNotContain("body", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("fields", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("email", sql, StringComparison.OrdinalIgnoreCase);
                });
                return result;
            }
            finally { capture.Active = false; }
        }
        async Task CheckHttp(string url, CommentsView expected)
        {
            var response = await site.SendAsync(url, Ct);
            Assert.Equal(200, response.StatusCode);
            using var doc = new HtmlParser().ParseDocument(response.Body);
            var actual = doc.QuerySelectorAll("li.comment").Select(element => long.Parse(element.Id![8..], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Assert.Equal(FlattenViews(expected.Items), actual);
        }
    }

    private static void CheckSettings(System.Text.Json.JsonElement json, bool threaded, bool last)
    {
        Assert.Equal(threaded, json.GetProperty("threaded").GetBoolean());
        Assert.Equal(last, json.GetProperty("defaultLastPage").GetBoolean());
        Assert.Equal(7, json.GetProperty("threadDepth").GetInt32());
    }

    private static void CheckLink(string link, int page, long? reply, string fragment)
    {
        Assert.Equal(1, link.Count(character => character == '?'));
        var query = QueryHelpers.ParseQuery(link.Split('#')[0].Split('?')[1]);
        Assert.Equal("73", query["p"].ToString());
        Assert.Equal(new[] { "a", "b" }, query["tag"].ToArray());
        Assert.Equal(page == 0 ? "" : page.ToString(System.Globalization.CultureInfo.InvariantCulture), (query.TryGetValue("cpage", out var cpage) ? cpage.ToString() : ""));
        Assert.Equal(reply?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", (query.TryGetValue("replytocom", out var target) ? target.ToString() : ""));
        Assert.EndsWith("#" + fragment, link, StringComparison.Ordinal);
    }

    private static IEnumerable<long> FlattenViews(IReadOnlyList<CommentView> roots)
    {
        var stack = new Stack<CommentView>(roots.Reverse());
        while (stack.TryPop(out var node))
        {
            yield return node.Id;
            foreach (var reply in node.Replies.AsEnumerable().Reverse())
                stack.Push(reply);
        }
    }

    private static IEnumerable<CommentNode> Flatten(IReadOnlyList<CommentNode> roots)
    {
        var stack = new Stack<CommentNode>(roots);
        while (stack.TryPop(out var node))
        {
            yield return node;
            foreach (var reply in node.Replies)
                stack.Push(reply);
        }
    }

    private static ContentRecord ContentRow(string slug) => new()
    {
        Uid = Guid.CreateVersion7(),
        Type = "post",
        Status = ContentStatus.Published,
        Slug = slug,
        Title = slug,
        Body = BlockTree.Empty.ToJson(),
        Fields = "{}",
        Locale = "zh-CN",
        CreatedAt = TimeProvider.System.GetUtcNow().UtcDateTime,
    };

    private static CommentRecord Row(long contentId, string body, DateTime createdAt, long? parent = null, string status = CommentStatus.Approved) => new()
    {
        ContentId = contentId,
        Body = body,
        ParentId = parent,
        Status = status,
        AuthorName = "定位作者",
        Fields = "{}",
        CreatedAt = createdAt,
    };

    private sealed class CaptureProvider(IDatabaseProvider inner, LocationCapture capture) : IDatabaseProvider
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

    private sealed class LocationCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public void Start() { Commands.Clear(); Active = true; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
