using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using AngleSharp.Html.Parser;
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

/// <summary>同站验证评论数据库分页、完整回复、公开内容边界与请求缓存；PostgreSQL 显式开启。</summary>
public sealed class CommentThreadQueryTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 评论分页只读取本页完整回复并在计数分页前过滤公开内容()
    {
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_COMMENT_THREAD_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        var capture = new ThreadCapture();
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new CaptureProvider(provider, capture), container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var noiseCount = int.TryParse(Environment.GetEnvironmentVariable("NETPRESS_COMMENT_THREAD_ROWS"), CultureInfo.InvariantCulture, out var requested) ? requested : 2000;
        Assert.InRange(noiseCount, 100, 1_000_000);
        var contents = new[] { ContentRow("thread"), ContentRow("other"), ContentRow("draft", ContentStatus.Draft),
            ContentRow("private", ContentStatus.Private), ContentRow("trash", ContentStatus.Trashed), ContentRow("internal", type: "internal-thread") };
        var roots = new List<CommentRecord>();
        var rows = new List<CommentRecord>();
        var empty = ContentRow("empty");
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        await using (var seed = site.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Contents.AddRange(contents.Append(empty));
            await db.SaveChangesAsync(Ct);
            roots.AddRange(Enumerable.Range(0, 6).Select(i => Row(contents[0].Id, $"root-{i}", now.AddMinutes(i))));
            db.Comments.AddRange(roots);
            await db.SaveChangesAsync(Ct);
            rows.AddRange(roots);
            // 同一时刻用 ID 打破并列；每页都含回复，第一根另含长链。
            foreach (var root in roots)
            {
                rows.Add(Row(root.ContentId, $"reply-{root.Id}-a", now.AddHours(1), root.Id));
                rows.Add(Row(root.ContentId, $"reply-{root.Id}-b", now.AddHours(1), root.Id));
            }
            var pending = Row(contents[0].Id, "pending", now, roots[0].Id, CommentStatus.Pending);
            rows.Add(pending);
            rows.Add(Row(contents[0].Id, "spam", now, roots[0].Id, CommentStatus.Spam));
            rows.Add(Row(contents[0].Id, "trash", now, roots[0].Id, CommentStatus.Trashed));
            rows.Add(Row(contents[1].Id, "cross-content", now, roots[0].Id));
            var cycle = new[] { Row(contents[0].Id, "cycle-a", now), Row(contents[0].Id, "cycle-b", now) };
            rows.AddRange(cycle);
            db.Comments.AddRange(rows.Except(roots));
            await db.SaveChangesAsync(Ct);
            cycle[0].ParentId = cycle[1].Id;
            cycle[1].ParentId = cycle[0].Id;
            var orphan = Row(contents[0].Id, "approved-under-pending", now, pending.Id);
            rows.Add(orphan);
            db.Comments.Add(orphan);
            // 不禁用外键或触发器：先插入链，再更新成有合法父键的深链。
            var deep = Enumerable.Range(0, 4096).Select(i => Row(contents[0].Id, $"deep-{i}", now.AddHours(2).AddSeconds(i))).ToArray();
            db.Comments.AddRange(deep);
            await db.SaveChangesAsync(Ct);
            deep[0].ParentId = roots[0].Id;
            for (var i = 1; i < deep.Length; i++)
                deep[i].ParentId = deep[i - 1].Id;
            await db.SaveChangesAsync(Ct);
            rows.AddRange(deep);
            db.ChangeTracker.Clear();
            for (var start = 0; start < noiseCount; start += 2000)
            {
                db.Comments.AddRange(Enumerable.Range(start, Math.Min(2000, noiseCount - start))
                    .Select(i => Row(contents[2 + i % 4].Id, $"hidden-noise-{i}", now.AddDays(1).AddSeconds(i))));
                await db.SaveChangesAsync(Ct);
                db.ChangeTracker.Clear();
            }
        }
        await using var scope = site.CreateScope();
        var store = Assert.IsAssignableFrom<ICommentThreadStore>(scope.ServiceProvider.GetRequiredService<ICommentStore>());
        var approved = rows.Count(row => row.ContentId == contents[0].Id && row.Status == CommentStatus.Approved);
        var watch = Stopwatch.StartNew();
        for (var page = 1; page <= 3; page++)
        {
            var query = new CommentThreadQuery(contents[0].Id, page, 2);
            var result = await Read(query);
            Check(result, roots.Skip((page - 1) * 2).Take(2), page, 2);
            Assert.Same(result, await Read(query, 0));
        }
        watch.Stop();
        output.WriteLine($"{provider.Name} hidden-noise={noiseCount}, depth=4096, three pages={watch.Elapsed.TotalMilliseconds:F2}ms; cold SQL=2, warm SQL=0");
        for (var page = 1; page <= 3; page++)
            Check(await Read(new(contents[0].Id, page, 2, CommentOrder.NewestFirst)), roots.AsEnumerable().Reverse().Skip((page - 1) * 2).Take(2), page, 2);
        Check(await Read(new(contents[0].Id, int.MaxValue, 2)), roots.Skip(4), 3, 2);
        Check(await Read(new(contents[0].Id, int.MinValue, 2), 0), roots.Take(2), 1, 2, checkBodies: false);
        Check(await Read(new(contents[0].Id, 9, int.MaxValue)), roots, 1, 500);
        var unpaged = await Read(new(contents[0].Id));
        Check(unpaged, roots, 1, 0);
        capture.Start();
        try
        {
            Assert.Same(unpaged.Items, await store.TreeAsync(contents[0].Id, Ct));
            Assert.Empty(capture.Commands);
        }
        finally { capture.Active = false; }
        Check(await Read(new(contents[0].Id, -5, -1), 0), roots, 1, 0, checkBodies: false);
        var absent = await Read(new(empty.Id, int.MaxValue, 3), 1);
        Assert.Empty(absent.Items);
        Assert.Equal((1, 3, 0, 0), (absent.Page, absent.PageSize, absent.Total, absent.ApprovedCount));

        // 隐藏内容的较新评论数量远超页额，不能挤走公开内容，也不能进入 total。
        var publicQuery = new CommentQuery
        {
            Statuses = [CommentStatus.Approved],
            ContentStatuses = [ContentStatus.Published],
            ContentTypes = ["post"],
            Order = CommentOrder.NewestFirst,
            PageSize = 7
        };
        var publicExpected = rows.Where(row => row.Status == CommentStatus.Approved)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).ToArray();
        var publicPage = await store.QueryAsync(publicQuery, Ct);
        Assert.Equal(publicExpected.Length, publicPage.Total);
        Assert.Equal(publicExpected.Take(7).Select(row => row.Id), publicPage.Items.Select(comment => comment.Id));
        var second = await store.QueryAsync(publicQuery with { Page = 2 }, Ct);
        Assert.Equal(publicExpected.Skip(7).Take(7).Select(row => row.Id), second.Items.Select(comment => comment.Id));
        Assert.Equal(approved, (await store.QueryAsync(publicQuery with { ContentId = contents[0].Id }, Ct)).Total);
        var nonpublicTypeCount = Enumerable.Range(0, noiseCount).Count(i => i % 4 == 3);
        Assert.Equal(publicExpected.Length + nonpublicTypeCount, (await store.QueryAsync(publicQuery with { ContentTypes = [] }, Ct)).Total);
        Assert.Equal(publicExpected.Length + noiseCount - nonpublicTypeCount, (await store.QueryAsync(publicQuery with { ContentStatuses = [] }, Ct)).Total);
        var admin = await store.QueryAsync(publicQuery with { ContentStatuses = [], ContentTypes = [] }, Ct);
        Assert.Equal(publicExpected.Length + noiseCount, admin.Total);
        Assert.All(admin.Items, comment => Assert.StartsWith("hidden-noise-", comment.Body, StringComparison.Ordinal));

        // 同作用域实际写入口必须使已有分页任务失效。
        var saved = await store.SaveAsync(new CommentDraft(contents[0].Id)
        {
            Imported = true,
            Status = CommentStatus.Approved,
            Body = "新增缓存评论",
            AuthorName = "缓存作者",
            AuthorEmail = "cache@example.com"
        }, Ct);
        Assert.False(saved.Vetoed);
        var changed = await Read(new(contents[0].Id), checkBodies: false);
        Assert.NotSame(unpaged, changed);
        Assert.Equal(approved + 1, changed.ApprovedCount);
        Assert.Equal(7, changed.Total);
        await store.SetStatusAsync(saved.Comment!.Id, CommentStatus.Pending, Ct);
        var moderated = await Read(new(contents[0].Id), checkBodies: false);
        Assert.NotSame(changed, moderated);
        Assert.Equal(approved, moderated.ApprovedCount);
        Assert.Equal(6, moderated.Total);
        Assert.True(await store.DeleteAsync(saved.Comment.Id, Ct));
        var deleted = await Read(new(contents[0].Id), checkBodies: false);
        Assert.NotSame(moderated, deleted);
        Assert.Equal(approved, deleted.ApprovedCount);

        // 真实主题视图把超出讨论嵌套上限的深链平铺，保留本页全部正文。
        await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(
            new DiscussionSettings { Paginate = true, DefaultLastPage = false, CommentsPerPage = 2, ThreadDepth = 2 }, Ct);
        var currentPage = await Read(new(contents[0].Id, 1, 2) { ChronologicalPages = true, IncludeOwnPending = true, IncludeOrphans = true });
        var currentNodes = Flatten(currentPage.Items).ToArray();
        var views = scope.ServiceProvider.GetRequiredService<ContentViewFactory>();
        capture.Start();
        try
        {
            var firstView = await views.CommentsAsync(contents[0].Id, "/thread", cancellationToken: Ct);
            var repeatedView = await views.CommentsAsync(contents[0].Id, "/thread", cancellationToken: Ct);
            CheckView(firstView);
            CheckView(repeatedView);
            // 视图与相同本人可见范围的 size=2 查询共享；Tree 仍命中默认已通过的 size=0。
            Assert.Same(deleted.Items, await store.TreeAsync(contents[0].Id, Ct));
            Assert.Empty(capture.Materialized);
            Assert.DoesNotContain(capture.Commands, sql => sql.Contains("comments", StringComparison.OrdinalIgnoreCase));
        }
        finally { capture.Active = false; }
        // 4102 条模板评论超过默认执行步数预算；Fluid 对该预算也使用递归异常文案。
        // 保留此边界，避免把完整存储/视图能力误报成默认预算下巨页 HTTP 可呈现。
        var oversized = await site.SendAsync("/thread?cpage=1", Ct);
        Assert.Equal(500, oversized.StatusCode);
        Assert.Contains(factory.Logs.Entries, entry => entry.Exception is InvalidOperationException
            && entry.Exception.Message.Contains("The maximum level of recursion has been reached.", StringComparison.Ordinal));
        output.WriteLine($"{provider.Name} HTTP page1: 500 at existing template execution budget; view retains {currentNodes.Length} comments, depth<=2");
        for (var httpPage = 2; httpPage <= 3; httpPage++)
        {
            var expectedPage = await Read(new(contents[0].Id, httpPage, 2) { ChronologicalPages = true, IncludeOwnPending = true, IncludeOrphans = true, ClampPage = false });
            var expectedNodes = Flatten(expectedPage.Items).ToArray();
            var response = await site.SendAsync($"/thread?cpage={httpPage}", Ct);
            Assert.Equal(200, response.StatusCode);
            using var document = new HtmlParser().ParseDocument(response.Body);
            var renderedBodies = document.QuerySelectorAll(".comment-body").Select(element => element.TextContent).ToArray();
            Assert.Equal(expectedNodes.Select(node => node.Comment.Body).Order(StringComparer.Ordinal), renderedBodies.Order(StringComparer.Ordinal));
            Assert.DoesNotContain(renderedBodies, body => body.StartsWith("deep-", StringComparison.Ordinal));
            Assert.DoesNotContain("root-0", renderedBodies);
            Assert.DoesNotContain("root-1", renderedBodies);
            output.WriteLine($"{provider.Name} HTTP page{httpPage}: 200, exact page comments={renderedBodies.Length}, no other-page/deep bodies");
        }
        // API 树独立于 Liquid 步数预算，深链应迭代映射并按讨论层数平铺，不丢评论。
        var apiTree = await site.SendAsync($"/api/v1/content/{contents[0].Type}/{contents[0].Id}/comments", Ct);
        Assert.Equal(200, apiTree.StatusCode);
        using (var json = JsonDocument.Parse(apiTree.Body))
        {
            var pendingJson = new Stack<(JsonElement Node, int Depth)>(json.RootElement.EnumerateArray().Select(node => (node, 1)));
            var apiIds = new List<long>();
            while (pendingJson.TryPop(out var item))
            {
                Assert.InRange(item.Depth, 1, 2);
                apiIds.Add(item.Node.GetProperty("id").GetInt64());
                Assert.False(item.Node.TryGetProperty("authorEmail", out _));
                foreach (var reply in item.Node.GetProperty("replies").EnumerateArray())
                    pendingJson.Push((reply, item.Depth + 1));
            }
            Assert.Equal(Flatten(deleted.Items).Select(node => node.Comment.Id).Order(), apiIds.Order());
        }

        void CheckView(CommentsView view)
        {
            Assert.Equal(1, view.Pagination!.Page);
            Assert.Equal(2, view.Pagination.PageSize);
            var pending = new Stack<(CommentView View, int Depth)>(view.Items.Select(item => (item, 1)));
            var ids = new List<long>();
            while (pending.TryPop(out var item))
            {
                Assert.InRange(item.Depth, 1, 2);
                Assert.Equal(item.Depth, item.View.Depth);
                ids.Add(item.View.Id);
                foreach (var reply in item.View.Replies)
                    pending.Push((reply, item.Depth + 1));
            }
            Assert.Equal(currentNodes.Select(node => node.Comment.Id).Order(), ids.Order());
        }

        async Task<CommentThreadPage> Read(CommentThreadQuery query, int commands = 2, bool checkBodies = true)
        {
            capture.Start();
            try
            {
                var result = await store.QueryThreadAsync(query, Ct);
                Assert.Equal(commands, capture.Commands.Count);
                if (commands > 0)
                {
                    Assert.Contains("COUNT", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("body", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
                }
                if (commands == 2)
                {
                    var sql = capture.Commands[1];
                    Assert.Contains("WITH RECURSIVE", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("UNION", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("UNION ALL", sql, StringComparison.OrdinalIgnoreCase);
                    // 所属与状态限制可以放在共享元数据 CTE；验证实际可见集合而非某个 SQL 别名。
                    Assert.All(Flatten(result.Items), node =>
                    {
                        Assert.Equal(query.ContentId, node.Comment.ContentId);
                        Assert.Equal(CommentStatus.Approved, node.Comment.Status);
                    });
                    if (checkBodies)
                        Assert.Equal(Flatten(result.Items).Select(node => node.Comment.Id).Order(), capture.Materialized.Order());
                }
                return result;
            }
            finally { capture.Active = false; }
        }

        void Check(CommentThreadPage actual, IEnumerable<CommentRecord> expectedRoots, int page, int size, bool checkBodies = true)
        {
            var expected = expectedRoots.ToArray();
            Assert.Equal((page, size, 6, approved), (actual.Page, actual.PageSize, actual.Total, actual.ApprovedCount));
            Assert.Equal(expected.Select(row => row.Id), actual.Items.Select(node => node.Comment.Id));
            var reachable = expected.Select(row => row.Id).ToHashSet();
            var lookup = rows.Where(row => row.ContentId == contents[0].Id && row.Status == CommentStatus.Approved && row.ParentId is not null)
                .ToLookup(row => row.ParentId!.Value);
            var queue = new Queue<long>(reachable);
            while (queue.TryDequeue(out var parent))
            {
                foreach (var child in lookup[parent])
                {
                    if (reachable.Add(child.Id))
                        queue.Enqueue(child.Id);
                }
            }
            var flat = Flatten(actual.Items).ToArray();
            Assert.Equal(reachable.Order(), flat.Select(node => node.Comment.Id).Order());
            Assert.All(flat, node => Assert.Equal(node.Replies.OrderBy(reply => reply.Comment.CreatedAt).ThenBy(reply => reply.Comment.Id).Select(reply => reply.Comment.Id), node.Replies.Select(reply => reply.Comment.Id)));
            if (checkBodies)
                Assert.All(flat, node => Assert.Equal(rows.Single(row => row.Id == node.Comment.Id).Body, node.Comment.Body));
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

    private static ContentRecord ContentRow(string slug, string status = ContentStatus.Published, string type = "post") => new()
    {
        Uid = Guid.CreateVersion7(),
        Type = type,
        Status = status,
        Slug = slug,
        Title = slug,
        Body = BlockTree.Empty.ToJson(),
        Fields = "{}",
        Locale = "zh-CN",
        AuthorId = 7,
        CreatedAt = TimeProvider.System.GetUtcNow().UtcDateTime,
    };

    private static CommentRecord Row(long contentId, string body, DateTime createdAt, long? parent = null, string status = CommentStatus.Approved) => new()
    {
        ContentId = contentId,
        Body = body,
        ParentId = parent,
        Status = status,
        AuthorName = "测试作者",
        Fields = "{}",
        CreatedAt = createdAt,
    };

    private sealed class CaptureProvider(IDatabaseProvider inner, ThreadCapture capture) : IDatabaseProvider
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

    private sealed class ThreadCapture : DbCommandInterceptor, IMaterializationInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public List<long> Materialized { get; } = [];
        public void Start()
        {
            Commands.Clear();
            Materialized.Clear();
            Active = true;
        }
        public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
        {
            if (Active && entity is CommentRecord row)
                Materialized.Add(row.Id);
            return entity;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
