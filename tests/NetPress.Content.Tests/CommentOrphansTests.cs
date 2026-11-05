using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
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
using NetPress.Users;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>同站对照原生孤立评论遍历，贯通传统主题、区块隔离、批量链接定位与身份边界。</summary>
public sealed class CommentOrphansTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 孤立回复遵守原生父桶追加且循环外链接只借祖先元数据定位()
    {
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_COMMENT_ORPHANS_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        var capture = new Capture();
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new CaptureProvider(provider, capture), container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var now = factory.Fixture.Clock.GetUtcNow().UtcDateTime;
        var noiseRows = int.TryParse(Environment.GetEnvironmentVariable("NETPRESS_COMMENT_ORPHANS_ROWS"), CultureInfo.InvariantCulture, out var count) ? count : 20;
        var failures = new List<string>();
        var evidence = new List<string>();
        var pairs = new Dictionary<string, (int Id, int Parent)[]>
        {
            ["mixed"] = [(1, 0), (2, 0), (3, 0), (4, 0), (5, 0), (6, 1), (7, 6), (8, 7), (10, 99), (11, 10), (12, 99), (13, 100), (14, 13)],
            ["only-orphans"] = [(10, 99), (11, 10), (12, 99)],
            ["rootless-cycle"] = [(20, 21), (21, 20)]
        };
        var owners = pairs.Keys.ToDictionary(name => name, name => ContentRow("orphans-" + name));
        var maps = new Dictionary<string, Dictionary<int, CommentRecord>>();
        var boundary = ContentRow("orphans-boundary");
        var other = ContentRow("orphans-other");
        var locked = ContentRow("orphans-locked");
        var privatePost = ContentRow("orphans-private");
        privatePost.Status = ContentStatus.Private;
        CommentRecord hidden, child, sameDate, missing, cross, cycleA, cycleB, hiddenSpam, spamChild;
        CommentRecord[] roots, batch;
        await using (var seed = site.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Contents.AddRange(owners.Values.Concat([boundary, other, locked, privatePost]));
            await db.SaveChangesAsync(Ct);
            foreach (var (name, fixture) in pairs)
            {
                var map = fixture.ToDictionary(pair => pair.Id, pair => Row(owners[name].Id, $"native-{name}-{pair.Id}", now.AddSeconds(pair.Id)));
                foreach (var parent in fixture.Select(pair => pair.Parent).Where(id => id >= 99).Distinct())
                    map[parent] = Row(owners[name].Id, $"hidden-native-{parent}", now.AddSeconds(parent), status: CommentStatus.Pending);
                db.Comments.AddRange(map.Values);
                await db.SaveChangesAsync(Ct);
                foreach (var pair in fixture.Where(pair => pair.Parent != 0))
                    map[pair.Id].ParentId = map[pair.Parent].Id;
                await db.SaveChangesAsync(Ct);
                maps[name] = map;
            }
            roots = Enumerable.Range(0, 5).Select(i => Row(boundary.Id, "boundary-root-" + i, now.AddMinutes(i))).ToArray();
            hidden = Row(boundary.Id, "hidden-pending-body", now.AddMinutes(2), status: CommentStatus.Pending);
            hidden.UserId = users.Author.GetUserId();
            hiddenSpam = Row(boundary.Id, "hidden-spam-body", now.AddMinutes(4), status: CommentStatus.Spam);
            cycleA = Row(boundary.Id, "boundary-cycle-a", now.AddHours(1));
            cycleB = Row(boundary.Id, "boundary-cycle-b", now.AddHours(1));
            db.Comments.AddRange(roots.Concat([hidden, hiddenSpam, cycleA, cycleB]));
            await db.SaveChangesAsync(Ct);
            child = Row(boundary.Id, "boundary-child", now.AddDays(1), hidden.Id);
            sameDate = Row(boundary.Id, "same-date-child", now.AddDays(1), roots[2].Id);
            missing = Row(boundary.Id, "hidden-target", now.AddDays(1), status: CommentStatus.Pending);
            cross = Row(other.Id, "cross-owner-child", now.AddDays(4), roots[0].Id);
            spamChild = Row(boundary.Id, "spam-child-visible", now.AddDays(1), hiddenSpam.Id);
            cycleA.ParentId = cycleB.Id;
            cycleB.ParentId = cycleA.Id;
            batch = Enumerable.Range(0, 500).Select(i => Row(boundary.Id, "batch-" + i, now.AddDays(2).AddSeconds(i), hidden.Id)).ToArray();
            db.Comments.AddRange(new[] { child, sameDate, missing, cross, spamChild }.Concat(batch)
                .Concat(Enumerable.Range(0, noiseRows).Select(i => Row(privatePost.Id, "private-secret-" + i, now.AddDays(3)))));
            db.Comments.Add(Row(locked.Id, "password-secret-body", now.AddDays(3)));
            await db.SaveChangesAsync(Ct);
        }
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var comments = services.GetRequiredService<ICommentStore>();
        var threads = Assert.IsAssignableFrom<ICommentThreadStore>(comments);
        var locations = Assert.IsAssignableFrom<ICommentLocationStore>(comments);
        var settings = services.GetRequiredService<ISiteOptions>();
        var views = services.GetRequiredService<ContentViewFactory>();
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var contents = services.GetRequiredService<IContentStore>();
        var protectedContent = (await contents.GetAsync(locked.Id, Ct))!;
        await contents.SaveAsync(protectedContent.ToDraft() with { Password = "scene-secret" }, Ct);
        var discussion = new DiscussionSettings { Paginate = true, CommentsPerPage = 2, DefaultLastPage = false, ThreadDepth = 2, ShowAvatars = false };
        var root = RepositoryRoot();
        using var native = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wordpress-comment-walker.json"), Ct));
        var nativeCount = 0;
        foreach (var reference in native.RootElement.GetProperty("rows").EnumerateArray())
        {
            nativeCount++;
            var fixture = reference.GetProperty("fixture").GetString()!;
            var newest = reference.GetProperty("newestFirst").GetBoolean();
            var page = reference.GetProperty("page").GetInt32();
            var owner = owners[fixture];
            var reverseMap = maps[fixture].ToDictionary(pair => pair.Value.Id, pair => pair.Key);
            await settings.SaveDiscussionAsync(discussion with { Paginate = page > 0, NewestFirst = newest }, Ct);
            var view = await views.CommentsAsync(owner.Id, "/" + owner.Slug, page, cancellationToken: Ct);
            var actual = FlattenViews(view.Items).Select(item => $"{reverseMap[item.Id]}@{item.Depth}").ToArray();
            var expected = reference.GetProperty("idAndDepth").EnumerateArray().Select(item => item.GetString()!).ToArray();
            Check(actual.SequenceEqual(expected), $"native {fixture} newest={newest} page={page}: expected={string.Join(',', expected)} actual={string.Join(',', actual)}");
            var nativeThread = await threads.QueryThreadAsync(new(owner.Id, Math.Max(1, page), page == 0 ? 0 : 2, newest ? CommentOrder.NewestFirst : CommentOrder.OldestFirst)
            { IncludeOrphans = true, ChronologicalPages = true, ClampPage = false }, Ct);
            Check(FlattenNodes(nativeThread.Items).Select(id => reverseMap[id].ToString(CultureInfo.InvariantCulture)).SequenceEqual(expected.Select(value => value.Split('@')[0])), $"SDK 原生正页不夹取 {fixture} newest={newest} page={page}");
            Check(view.Pagination is null || view.Pagination.Total == (fixture == "mixed" ? 5 : 0), "孤立回复不占顶层页额 " + fixture);
        }
        Check(nativeCount == 24, "24 个独立原生参考均已执行");

        // 新作用域冷查询，同时核对本页正文物化集合，不能把其他页回复误当孤儿。
        foreach (var newest in new[] { false, true })
        {
            foreach (var page in new[] { 1, 2, 3 })
            {
                await using var cold = site.CreateScope();
                var reader = (ICommentThreadStore)cold.ServiceProvider.GetRequiredService<ICommentStore>();
                var query = new CommentThreadQuery(owners["mixed"].Id, page, 2, newest ? CommentOrder.NewestFirst : CommentOrder.OldestFirst)
                { ChronologicalPages = true, IncludeOrphans = true, ClampPage = false };
                var reference = native.RootElement.GetProperty("rows").EnumerateArray().Single(row => row.GetProperty("fixture").GetString() == "mixed" && row.GetProperty("newestFirst").GetBoolean() == newest && row.GetProperty("page").GetInt32() == page);
                var expectedIds = reference.GetProperty("idAndDepth").EnumerateArray().Select(value => maps["mixed"][int.Parse(value.GetString()!.Split('@')[0], CultureInfo.InvariantCulture)].Id).Order().ToArray();
                capture.Start();
                var result = await reader.QueryThreadAsync(query, Ct);
                capture.Active = false;
                Check(capture.Commands.Count == 2 && capture.Materialized.Order().SequenceEqual(expectedIds), $"cold newest={newest} page={page}: SQL={capture.Commands.Count}, exact materialized={capture.Materialized.Count}");
                Check(result.ApprovedCount == 13 && result.Total == 5, "全内容 approved 计数包含孤儿");
                Check(capture.Commands.Count == 2 && capture.Commands[1].Contains("UNION", StringComparison.Ordinal) && !capture.Commands[1].Contains("UNION ALL", StringComparison.Ordinal), "递归 UNION 防环");
                capture.Start();
                var hot = await reader.QueryThreadAsync(query, Ct);
                capture.Active = false;
                Check(ReferenceEquals(result, hot) && capture.Commands.Count == 0 && capture.Materialized.Count == 0, "热查询零 SQL 与零物化");
            }
        }
        var flatQuery = new CommentThreadQuery(owners["mixed"].Id, 2, 2) { Threaded = false, IncludeOrphans = true };
        var flat = await threads.QueryThreadAsync(flatQuery, Ct);
        Check(flat.Total == 13 && flat.Items.Count == 2 && flat.Items.All(node => node.Replies.Count == 0), "平铺每条占页额");
        Check(ReferenceEquals(flat, await threads.QueryThreadAsync(flatQuery with { IncludeOrphans = false }, Ct)), "平铺自动归一孤儿开关与缓存键");
        var clipped = await threads.QueryThreadAsync(new(owners["mixed"].Id, int.MaxValue, 2) { IncludeOrphans = true, ChronologicalPages = true }, Ct);
        Check(clipped.Page == 3 && clipped.Total == 5 && clipped.Items.Count == 6, "越界页夹取后追加末页孤儿");
        foreach (var newest in new[] { false, true })
        {
            var raw = await threads.QueryThreadAsync(new(owners["mixed"].Id, 4, 2, newest ? CommentOrder.NewestFirst : CommentOrder.OldestFirst)
            { IncludeOrphans = true, ChronologicalPages = true, ClampPage = false }, Ct);
            Check(raw.Page == 4 && raw.Items.Count == (newest ? 0 : 5), $"显式原生越界不夹页 newest={newest}");
        }

        foreach (var newest in new[] { false, true })
        {
            await settings.SaveDiscussionAsync(discussion with { NewestFirst = newest }, Ct);
            var page = newest ? 1 : 3;
            var response = await site.SendAsync($"/orphans-mixed?cpage={page}", Ct);
            using var html = new HtmlParser().ParseDocument(response.Body);
            var bodies = html.QuerySelectorAll(".comments .comment-body").Select(node => node.TextContent.Trim()).ToArray();
            var expected = newest ? new[] { 2, 1, 6, 7, 8, 10, 12, 11, 13, 14 } : [5, 10, 12, 11, 13, 14];
            Check(response.StatusCode == 200 && bodies.SequenceEqual(expected.Select(id => maps["mixed"][id].Body)), $"真实主题 HTTP newest={newest} page={page}: status={response.StatusCode} bodies={string.Join(',', bodies)}");
            var content = (await contents.GetAsync(owners["mixed"].Id, Ct))!;
            foreach (var preview in new[] { false, true })
            {
                foreach (var block in new[] { B("comments", children: [B("comment-template", children: [B("comment-content")])]), B("comments", new { legacy = true }) })
                {
                    var rendered = await renderer.RenderBlockAsync(block, Options(content, preview), Ct);
                    using var document = new HtmlParser().ParseDocument(rendered.Html.Value);
                    var text = document.Body!.TextContent;
                    Check(new[] { 10, 11, 12, 13, 14 }.All(id => !text.Contains(maps["mixed"][id].Body, StringComparison.Ordinal)), $"区块 legacy={block.GetBoolean("legacy")} preview={preview} 隔离孤儿");
                }
            }
        }

        // 原生循环外链接按隐藏终根日期定位，与实际孤儿追加页允许不同。
        var targets = new[] { child.Id, sameDate.Id, missing.Id, cross.Id, cycleA.Id, cycleB.Id, hidden.Id, spamChild.Id, long.MaxValue };
        var locationQuery = new CommentLocationQuery(targets, 2) { ChronologicalPages = true };
        var strict = await ReadLocations(locationQuery);
        Check(strict.Count == 1 && strict.GetValueOrDefault(sameDate.Id)?.Page == 2, "默认定位保持可见根链，不借隐藏祖先");
        var fallback = await ReadLocations(locationQuery with { UseAncestorDateFallback = true });
        Check(fallback.GetValueOrDefault(child.Id)?.Page == 2 && fallback.GetValueOrDefault(spamChild.Id)?.Page == 3, "祖先日期严格小于计数，同日期根不计入隐藏 marker");
        Check(fallback.GetValueOrDefault(sameDate.Id)?.Page == 2, "正常可见链优先原位置");
        Check(new[] { missing.Id, cross.Id, cycleA.Id, cycleB.Id, hidden.Id, long.MaxValue }.All(id => !fallback.ContainsKey(id)), "缺失、环、跨文章和隐藏目标无定位");
        var batchQuery = new CommentLocationQuery(batch.Select(row => row.Id).ToArray(), 2) { ChronologicalPages = true, UseAncestorDateFallback = true };
        var many = await ReadLocations(batchQuery);
        Check(many.Count == 500 && many.Values.All(value => value.Page == 2), "500 个目标共享隐藏根，单 SQL 窗口批量定位");
        capture.Start();
        Check(ReferenceEquals(many, await locations.LocateAsync(batchQuery, Ct)), "批量位置缓存复用");
        capture.Active = false;
        Check(capture.Commands.Count == 0, "批量位置热缓存零 SQL");

        await settings.SaveDiscussionAsync(discussion with { DefaultLastPage = true }, Ct);
        var recent = await renderer.RenderBlockAsync(B("latest-comments", new { commentsToShow = 100, displayContent = "full" }), cancellationToken: Ct);
        using (var html = new HtmlParser().ParseDocument(recent.Html.Value))
        {
            var batchLink = html.QuerySelector($"a[href$='#comment-{batch[^1].Id}']")?.GetAttribute("href");
            Check(batchLink?.Contains("cpage=2", StringComparison.Ordinal) == true, "最新评论循环外显式启用隐藏祖先日期回退");
            var unresolved = html.QuerySelector($"a[href$='#comment-{cross.Id}']")?.GetAttribute("href");
            Check(unresolved is not null && !unresolved.Contains("cpage=", StringComparison.Ordinal), "查无位置的最新评论链接省略 cpage，保留 canonical 与目标锚点");
            Check(!html.Body!.TextContent.Contains("private-secret-", StringComparison.Ordinal) && !html.Body.TextContent.Contains("password-secret-body", StringComparison.Ordinal), "最新评论不扩读私有和密码正文");
        }

        // 同一存储切换受信身份；待审父节点成为可见根后，子节点重新归树且缓存不串身份。
        await using var identityScope = site.CreateScope();
        var identityServices = identityScope.ServiceProvider;
        var accessor = identityServices.GetRequiredService<IHttpContextAccessor>();
        var principal = new ScenePrincipal();
        accessor.HttpContext = new DefaultHttpContext { RequestServices = identityServices, User = principal };
        var identityComments = identityServices.GetRequiredService<ICommentStore>();
        var identityThreads = (ICommentThreadStore)identityComments;
        var identityLocations = (ICommentLocationStore)identityComments;
        var identityQuery = new CommentThreadQuery(boundary.Id) { IncludeOwnPending = true };
        var anonymous = await identityThreads.QueryThreadAsync(identityQuery, Ct);
        Check(!FlattenNodes(anonymous.Items).Contains(child.Id), "匿名默认树不返回孤儿");
        principal.Reader = users.Author;
        var own = await identityThreads.QueryThreadAsync(identityQuery, Ct);
        Check(own.Total == 6 && FlattenNodes(own.Items).Contains(child.Id) && FlattenNodes(own.Items).Contains(hidden.Id), "本人待审父可见后子节点恢复根可达");
        principal.Reader = users.Admin;
        Check(!FlattenNodes((await identityThreads.QueryThreadAsync(identityQuery, Ct)).Items).Contains(child.Id), "切换他人身份不复用本人待审缓存");
        principal.Reader = new ClaimsPrincipal(new ClaimsIdentity());
        var access = identityServices.GetRequiredService<ICommentPendingAccess>();
        var pending = (await identityComments.GetAsync(hidden.Id, Ct))!;
        var token = access.Issue(pending);
        accessor.HttpContext.Request.Method = "GET";
        accessor.HttpContext.Request.QueryString = new QueryString($"?unapproved={hidden.Id}&moderation-hash={Uri.EscapeDataString(token)}");
        Check(FlattenNodes((await identityThreads.QueryThreadAsync(identityQuery, Ct)).Items).Contains(child.Id), "有效本人 proof 恢复父链");
        accessor.HttpContext.Request.QueryString = new QueryString($"?unapproved={hidden.Id}&moderation-hash=bad");
        Check(!FlattenNodes((await identityThreads.QueryThreadAsync(identityQuery, Ct)).Items).Contains(child.Id), "篡改 proof 不复用授权缓存");
        accessor.HttpContext = null;
        await identityComments.SetStatusAsync(hidden.Id, CommentStatus.Approved, Ct);
        Check(FlattenNodes((await identityThreads.QueryThreadAsync(identityQuery, Ct)).Items).Contains(child.Id), "父通过审核后缓存失效并恢复正常树");
        Check((await identityLocations.LocateAsync(locationQuery, Ct)).ContainsKey(child.Id), "审核后严格定位缓存失效");
        await identityComments.SetStatusAsync(hidden.Id, CommentStatus.Pending, Ct);
        Check(!FlattenNodes((await identityThreads.QueryThreadAsync(identityQuery, Ct)).Items).Contains(child.Id), "父转回待审后再次隔离");
        Check(!(await identityLocations.LocateAsync(locationQuery, Ct)).ContainsKey(child.Id), "转待审后严格定位再次失效");

        var log = Path.Combine(root, $"artifacts/editor-next-query-source/comment-orphans-scene-{provider.Name}-rows-{noiseRows}.log");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        await File.WriteAllLinesAsync(log, evidence, Ct);
        output.WriteLine($"native={nativeCount}; checks={evidence.Count(value => value.StartsWith("PASS ", StringComparison.Ordinal) || value.StartsWith("FAIL ", StringComparison.Ordinal))}; failures={failures.Count}; log={log}");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        void Check(bool condition, string message)
        {
            evidence.Add((condition ? "PASS " : "FAIL ") + message);
            output.WriteLine(evidence[^1]);
            if (!condition)
                failures.Add(message);
        }
        async Task<IReadOnlyDictionary<long, CommentLocation>> ReadLocations(CommentLocationQuery query)
        {
            capture.Start();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = await locations.LocateAsync(query, Ct);
            timer.Stop();
            capture.Active = false;
            if (query.CommentIds.Count == 500)
                evidence.Add(FormattableString.Invariant($"INFO provider={provider.Name}; noise-rows={noiseRows}; logical-cold targets=500; read-and-materialize-ms={timer.Elapsed.TotalMilliseconds:F3}; sample=1; not-database-only-latency"));
            Check(capture.Commands.Count == 1 && capture.Materialized.Count == 0, $"位置批量 SQL=1、正文物化=0 targets={query.CommentIds.Count}");
            Check(capture.Commands.All(sql => !sql.Contains("body", StringComparison.OrdinalIgnoreCase)), "位置 SQL 不投影隐藏正文");
            if (query.UseAncestorDateFallback)
                Check(capture.Commands.Any(sql => sql.Contains("ROWS UNBOUNDED PRECEDING", StringComparison.Ordinal)), "祖先 marker 使用前缀窗口，无逐目标相关查询");
            return result;
        }
        ContentRecord ContentRow(string slug) => new()
        {
            Uid = Guid.CreateVersion7(),
            Type = "post",
            Status = ContentStatus.Published,
            Slug = slug,
            Title = slug,
            Body = BlockTree.Empty.ToJson(),
            Fields = "{}",
            Locale = "zh-CN",
            AuthorId = users.Admin.GetUserId(),
            CreatedAt = now
        };
    }

    private static CommentRecord Row(long contentId, string body, DateTime createdAt, long? parent = null, string status = CommentStatus.Approved) => new()
    {
        ContentId = contentId,
        Body = body,
        CreatedAt = createdAt,
        ParentId = parent,
        Status = status,
        AuthorName = "孤立场景作者",
        Fields = "{}"
    };
    private static IEnumerable<CommentView> FlattenViews(IEnumerable<CommentView> roots)
    {
        foreach (var view in roots)
        {
            yield return view;
            foreach (var child in FlattenViews(view.Replies))
                yield return child;
        }
    }
    private static IEnumerable<long> FlattenNodes(IEnumerable<CommentNode> roots)
    {
        foreach (var node in roots)
        {
            yield return node.Comment.Id;
            foreach (var child in FlattenNodes(node.Replies))
                yield return child;
        }
    }
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "agent.md")))
                return directory.FullName;
        }
        throw new InvalidOperationException("未找到仓库根目录");
    }
    private static Block B(string name, object? attrs = null, Block[]? children = null) => new() { Type = "core/" + name, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs), Children = children ?? [] };
    private static BlockRenderOptions Options(Content content, bool preview) => new() { Preview = preview, Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = content.Id, [BlockContextKeys.ContentType] = content.Type, [BlockContextKeys.Content] = content } };
    private sealed class ScenePrincipal : ClaimsPrincipal
    {
        public ClaimsPrincipal Reader { get; set; } = new(new ClaimsIdentity());
        public override IEnumerable<ClaimsIdentity> Identities => Reader.Identities;
        public override System.Security.Principal.IIdentity? Identity => Reader.Identity;
        public override Claim? FindFirst(string type) => Reader.FindFirst(type);
    }
    private sealed class CaptureProvider(IDatabaseProvider inner, Capture capture) : IDatabaseProvider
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
    private sealed class Capture : DbCommandInterceptor, IMaterializationInterceptor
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
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            if (Active && command.Connection?.GetType().Name == "NpgsqlConnection" && command.Parameters.Count >= 507 &&
                Environment.GetEnvironmentVariable("NETPRESS_COMMENT_ORPHANS_PLAN") is { Length: > 0 } path)
            {
                // 显式诊断只采计划，不延长生产查询超时，也不把诊断退出当通过。
                await using var plan = command.Connection.CreateCommand();
                plan.CommandText = "EXPLAIN (FORMAT JSON) " + command.CommandText;
                plan.CommandTimeout = 15;
                plan.Transaction = command.Transaction;
                foreach (DbParameter parameter in command.Parameters)
                {
                    var copy = plan.CreateParameter();
                    copy.ParameterName = parameter.ParameterName;
                    copy.DbType = parameter.DbType;
                    copy.Value = parameter.Value;
                    plan.Parameters.Add(copy);
                }
                var json = await plan.ExecuteScalarAsync(cancellationToken);
                await File.WriteAllTextAsync(path, Convert.ToString(json, CultureInfo.InvariantCulture), cancellationToken);
                throw new InvalidOperationException("已采集 PostgreSQL 定位计划；诊断运行不继续执行原查询。");
            }
            return result;
        }
    }
}
