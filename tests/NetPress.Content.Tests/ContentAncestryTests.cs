using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Modules.Posts;
using NetPress.Users;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>同站验证祖先路径、过滤断层、异常父链、查询形状与身份缓存；PostgreSQL 显式开启。</summary>
public sealed class ContentAncestryTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 祖先投影保留查询边界并以固定次数读取有界父链()
    {
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_ANCESTRY_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        var capture = new AncestrySqlCapture();
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new AncestryProvider(provider, capture), container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ContentAncestryFilterPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var noiseCount = int.TryParse(Environment.GetEnvironmentVariable("NETPRESS_ANCESTRY_ROWS"), CultureInfo.InvariantCulture, out var requested) ? requested : 2000;
        Assert.InRange(noiseCount, 100, 1_000_000);
        var normal = new[] { Row("root"), Row("private", ContentStatus.Private, author: 8), Row("draft", ContentStatus.Draft, "ancestry-field"), Row("hidden"), Row("start") };
        var deep = Enumerable.Range(0, 258).Select(i => Row($"deep-{i}")).ToArray();
        var blocked = Row("blocked");
        var blockedStart = Row("blocked-start");
        var self = Row("self");
        var cycle = new[] { Row("cycle-a"), Row("cycle-b"), Row("cycle-start") };
        var missing = Row("missing");
        var zero = Row("zero");
        long termId;
        await using (var scope = site.CreateScope())
        {
            termId = (await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(new TermDraft("category") { Name = "祖先分类", Slug = "ancestry-scene" }, Ct)).Term!.Id;
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var allRows = normal.Concat(deep).Concat([blocked, blockedStart, self, missing, zero]).Concat(cycle).ToArray();
            db.Contents.AddRange(allRows);
            await db.SaveChangesAsync(Ct);
            for (var i = 1; i < normal.Length; i++)
                normal[i].ParentId = normal[i - 1].Id;
            for (var i = 1; i < deep.Length; i++)
                deep[i].ParentId = deep[i - 1].Id;
            blocked.ParentId = normal[0].Id;
            blockedStart.ParentId = blocked.Id;
            self.ParentId = self.Id;
            cycle[0].ParentId = cycle[1].Id;
            cycle[1].ParentId = cycle[0].Id;
            cycle[2].ParentId = cycle[1].Id;
            missing.ParentId = long.MaxValue;
            zero.ParentId = 0;
            db.ContentFieldIndex.Add(new ContentFieldIndexRecord { ContentId = normal[2].Id, Type = "ancestry-field", Field = "marker", ValueText = "include" });
            db.ContentTerms.Add(new ContentTermRecord { ContentId = normal[0].Id, TermId = termId });
            await db.SaveChangesAsync(Ct);
            db.ChangeTracker.Clear();
            // 噪声只进入测试自有站点，分批写入小正文以便显式放大到十万行观察。
            for (var start = 0; start < noiseCount; start += 2000)
            {
                db.Contents.AddRange(Enumerable.Range(start, Math.Min(2000, noiseCount - start)).Select(i => Row($"noise-{i}")));
                await db.SaveChangesAsync(Ct);
                db.ChangeTracker.Clear();
            }
        }
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        var all = new ContentQuery { NoCache = true };
        try
        {
            SetIdentity("read:restricted");
            var watch = Stopwatch.StartNew();
            Check(await Read(normal[^1].Id, all), true, normal[..^1]);
            watch.Stop();
            output.WriteLine($"{provider.Name} noise={noiseCount} depth=4 elapsed={watch.Elapsed.TotalMilliseconds:F2}ms contents SQL=2，无正文");
            Check(await Read(normal[^1].Id, all with { Page = 999, PageSize = 1, Offset = 999999, Order = ContentOrder.TitleDescending, OrderByField = new FieldOrder("ignored", true) }), true, normal[..^1]);
            Check(await Read(deep[256].Id, all), true, deep[..256]);
            Check(await Read(deep[257].Id, all), false, deep[1..257]);
            Check(await Read(self.Id, all, 1), false);
            Check(await Read(cycle[2].Id, all), false, cycle[..2]);
            Check(await Read(missing.Id, all, 1), false);
            Check(await Read(long.MaxValue - 1, all, 1), false);
            Check(await Read(0, all, 0), false);
            Check(await Read(-1, all, 0), false);
            Check(await Read(normal[0].Id, all, 1), true);
            Check(await Read(zero.Id, all, 1), true);
            Check(await Read(blockedStart.Id, all), false, normal[0]);

            Check(await Read(normal[^1].Id, all.WithStatus(ContentStatus.Published)), false, normal[0], normal[3]);
            Check(await Read(normal[^1].Id, all.WithStatus(ContentStatus.Private)), false, normal[1]);
            Check(await Read(normal[^1].Id, all.WithStatus(ContentStatus.Draft)), false, normal[2]);
            Check(await Read(normal[^1].Id, all with { PrivateAuthorId = 7 }), false, normal[0], normal[2], normal[3]);
            Check(await Read(normal[^1].Id, all with { Types = ["ancestry-field"] }), false, normal[2]);
            Check(await Read(normal[^1].Id, all with { AuthorId = 8 }), false, normal[1]);
            Check(await Read(normal[^1].Id, all with { Ids = [normal[0].Id, normal[2].Id] }), false, normal[0], normal[2]);
            Check(await Read(normal[^1].Id, all with { ExcludeIds = [normal[1].Id] }), false, normal[0], normal[2], normal[3]);
            Check(await Read(normal[^1].Id, all.InTermIds("category", termId)), false, normal[0]);
            Check(await Read(normal[^1].Id, all.InTerm("category", "ancestry-scene")), false, normal[0]);
            Check(await Read(normal[^1].Id, all with { ParentId = normal[0].Id }), false, normal[1]);
            Check(await Read(normal[^1].Id, all with { Search = "root" }), false, normal[0]);
            Check(await Read(normal[^1].Id, all with { Slug = "draft" }), false, normal[2]);
            Check(await Read(normal[^1].Id, all with { Sticky = true }), false);
            Check(await Read(normal[^1].Id, ContentQuery.For("ancestry-field").WhereField("marker", FieldOp.Equal, "include") with { NoCache = true }), false, normal[2]);
            // 表达式钩子丢弃原查询并替换成全表后，最终路径约束仍排除噪声与起点。
            Check(await Read(normal[^1].Id, all with { Search = "replace-query" }), true, normal[..^1]);

            var cached = all with { NoCache = false };
            var broad = await Read(normal[^1].Id, cached);
            Check(broad, true, normal[..^1]);
            Assert.Same(broad, await Read(normal[^1].Id, cached, 0));
            SetIdentity("read:public");
            var narrow = await Read(normal[^1].Id, cached);
            Check(narrow, false, normal[..3]);
            Assert.Same(narrow, await Read(normal[^1].Id, cached, 0));
            SetIdentity("read:restricted");
            Assert.Same(broad, await Read(normal[^1].Id, cached, 0));
            Assert.NotSame(broad, await Read(normal[^1].Id, all));
            Check(await Read(normal[^1].Id, all), true, normal[..^1]);

            // 生产失效通过存储保存验证；前面的损坏父链只使用 NoCache，避免绕过缓存标签。
            accessor.HttpContext = null;
            var root = await site.Content.SaveAsync(new ContentDraft("page") { Title = "保存根", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId() }, Ct);
            var other = await site.Content.SaveAsync(new ContentDraft("page") { Title = "替换根", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId() }, Ct);
            var leaf = await site.Content.SaveAsync(new ContentDraft("page") { Title = "保存子", ParentId = root.Content!.Id, Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId() }, Ct);
            Assert.False(root.Vetoed);
            Assert.False(other.Vetoed);
            Assert.False(leaf.Vetoed);
            var before = await Read(leaf.Content!.Id, cached);
            Assert.Equal("保存根", Assert.Single(before.Items).Title);
            Assert.True(before.IsComplete);
            Assert.Same(before, await Read(leaf.Content.Id, cached, 0));
            SetIdentity("read:restricted");
            var broadSaved = await Read(leaf.Content.Id, cached);
            SetIdentity("read:public");
            var narrowSaved = await Read(leaf.Content.Id, cached);
            accessor.HttpContext = null;
            var renamed = await site.Content.SaveAsync(root.Content.ToDraft() with { Title = "保存根改名" }, Ct);
            Assert.False(renamed.Vetoed);
            var after = await Read(leaf.Content.Id, cached);
            Assert.NotSame(before, after);
            Assert.Equal("保存根改名", Assert.Single(after.Items).Title);
            SetIdentity("read:restricted");
            var renamedBroad = await Read(leaf.Content.Id, cached);
            Assert.NotSame(broadSaved, renamedBroad);
            Assert.Equal("保存根改名", Assert.Single(renamedBroad.Items).Title);
            SetIdentity("read:public");
            var renamedNarrow = await Read(leaf.Content.Id, cached);
            Assert.NotSame(narrowSaved, renamedNarrow);
            Assert.Equal("保存根改名", Assert.Single(renamedNarrow.Items).Title);
            accessor.HttpContext = null;
            var moved = await site.Content.SaveAsync(leaf.Content.ToDraft() with { ParentId = other.Content!.Id }, Ct);
            Assert.False(moved.Vetoed);
            after = await Read(leaf.Content.Id, cached);
            Assert.True(after.IsComplete);
            Assert.Equal(other.Content.Id, Assert.Single(after.Items).Id);
            await CheckTerms();
        }
        finally { capture.Active = false; accessor.HttpContext = null; }

        async Task CheckTerms()
        {
            var chain = Enumerable.Range(0, 258).Select(i => TermRow($"term-depth-{i}")).ToArray();
            var bad = new[] { TermRow("term-self"), TermRow("term-cycle-a"), TermRow("term-cycle-b"), TermRow("term-cycle-start"), TermRow("term-cross"), TermRow("term-tag", "tag") };
            await using (var scope = site.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                db.Terms.AddRange(chain.Concat(bad));
                await db.SaveChangesAsync(Ct);
                for (var i = 1; i < chain.Length; i++)
                    chain[i].ParentId = chain[i - 1].Id;
                bad[0].ParentId = bad[0].Id;
                bad[1].ParentId = bad[2].Id;
                bad[2].ParentId = bad[1].Id;
                bad[3].ParentId = bad[2].Id;
                bad[4].ParentId = bad[5].Id;
                // 术语父级受外键保护，不能写入缺失父级或 0；不绕过约束构造损坏数据。
                await db.SaveChangesAsync(Ct);
            }
            CheckTerm(await ReadTerm(chain[3].Id, noCache: true), true, chain[..3]);
            CheckTerm(await ReadTerm(chain[256].Id, noCache: true), true, chain[..256]);
            CheckTerm(await ReadTerm(chain[257].Id, noCache: true), false, chain[1..257]);
            CheckTerm(await ReadTerm(chain[0].Id, noCache: true), true);
            CheckTerm(await ReadTerm(bad[0].Id, noCache: true), false);
            CheckTerm(await ReadTerm(bad[3].Id, noCache: true), false, bad[1], bad[2]);
            CheckTerm(await ReadTerm(bad[4].Id, noCache: true), false);
            CheckTerm(await ReadTerm(long.MaxValue - 1, noCache: true), false);
            CheckTerm(await ReadTerm(chain[3].Id, "tag", true), false);
            CheckTerm(await ReadTerm(chain[3].Id, "absent", true, 0), false);
            CheckTerm(await ReadTerm(0, noCache: true, expectedCommands: 0), false);
            CheckTerm(await ReadTerm(-1, noCache: true, expectedCommands: 0), false);
            var cachedTerm = await ReadTerm(chain[3].Id);
            CheckTerm(cachedTerm, true, chain[..3]);
            Assert.Same(cachedTerm, await ReadTerm(chain[3].Id, expectedCommands: 0));
            Assert.NotSame(cachedTerm, await ReadTerm(chain[3].Id, noCache: true));
            CheckTerm(await ReadTerm(chain[3].Id, noCache: true), true, chain[..3]);

            await using var saveScope = site.CreateScope();
            var terms = saveScope.ServiceProvider.GetRequiredService<ITermStore>();
            var root = (await terms.SaveAsync(new TermDraft("category") { Name = "保存术语根" }, Ct)).Term!;
            var other = (await terms.SaveAsync(new TermDraft("category") { Name = "替换术语根" }, Ct)).Term!;
            var leaf = (await terms.SaveAsync(new TermDraft("category") { Name = "保存术语子", ParentId = root.Id }, Ct)).Term!;
            var before = await ReadTerm(leaf.Id);
            Assert.True(before.IsComplete);
            Assert.Equal(root.Name, Assert.Single(before.Items).Name);
            Assert.Same(before, await ReadTerm(leaf.Id, expectedCommands: 0));
            var renamed = await terms.SaveAsync(root.ToDraft() with { Name = "术语改名" }, Ct);
            Assert.False(renamed.Vetoed);
            var changed = await ReadTerm(leaf.Id);
            Assert.NotSame(before, changed);
            Assert.Equal("术语改名", Assert.Single(changed.Items).Name);
            var moved = await terms.SaveAsync(leaf.ToDraft() with { ParentId = other.Id }, Ct);
            Assert.False(moved.Vetoed);
            changed = await ReadTerm(leaf.Id);
            Assert.True(changed.IsComplete);
            Assert.Equal(other.Id, Assert.Single(changed.Items).Id);
            output.WriteLine($"{provider.Name} 术语深度=3/256/257，contents SQL=0，terms SQL=1，热缓存SQL=0");
        }

        async Task<TermAncestorPath> ReadTerm(long id, string taxonomy = "category", bool noCache = false, int expectedCommands = 1)
        {
            capture.Commands.Clear();
            capture.Active = true;
            try
            {
                await using var scope = site.CreateScope();
                var store = Assert.IsAssignableFrom<ITermAncestryStore>(scope.ServiceProvider.GetRequiredService<ITermStore>());
                var result = await store.QueryAncestorsAsync(id, taxonomy, noCache, Ct);
                Assert.Equal(expectedCommands, capture.Commands.Count);
                Assert.All(capture.Commands, static sql =>
                {
                    Assert.Contains("WITH RECURSIVE", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("UNION", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("UNION ALL", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
                    Assert.False(Regex.IsMatch(sql, @"\b(description|fields|count|contents)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), sql);
                });
                return result;
            }
            finally { capture.Active = false; }
        }

        void SetIdentity(string permission) => accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(NetPressClaims.UserId, "7"), new Claim(NetPressClaims.TokenScopes, permission)], "token")),
        };

        async Task<ContentAncestorPath> Read(long id, ContentQuery query, int expectedCommands = 2)
        {
            capture.Commands.Clear();
            capture.Active = true;
            try
            {
                await using var scope = site.CreateScope();
                var store = Assert.IsAssignableFrom<IContentAncestryStore>(scope.ServiceProvider.GetRequiredService<IContentStore>());
                var result = await store.QueryAncestorsAsync(id, query, Ct);
                var commands = capture.Commands.Where(static sql => Regex.IsMatch(sql, "\\b(?:FROM|JOIN)\\s+\"?contents\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
                Assert.Equal(expectedCommands, commands.Length);
                Assert.All(commands, static sql => Assert.False(Regex.IsMatch(sql, @"\b(body|fields|excerpt)\b(?=[^;]*\bFROM\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), sql));
                if (expectedCommands > 0)
                {
                    Assert.Contains("WITH RECURSIVE", commands[0], StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("UNION", commands[0], StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("UNION ALL", commands[0], StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("LIMIT", commands[0], StringComparison.OrdinalIgnoreCase);
                    Assert.False(Regex.IsMatch(commands[0], @"\b(title|slug|type|status|author_id|excerpt)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), commands[0]);
                }
                if (expectedCommands == 0)
                    Assert.Empty(capture.Commands);
                return result;
            }
            finally { capture.Active = false; }
        }
    }

    private static ContentRecord Row(string slug, string status = ContentStatus.Published, string type = "post", long author = 7) => new()
    {
        Uid = Guid.CreateVersion7(),
        Type = type,
        Status = status,
        Slug = slug,
        Title = slug,
        Body = "[]",
        Fields = "{}",
        Locale = "zh-CN",
        AuthorId = author,
        CreatedAt = TimeProvider.System.GetUtcNow().UtcDateTime,
    };

    private static TermRecord TermRow(string slug, string taxonomy = "category") => new()
    {
        Uid = Guid.CreateVersion7(),
        Taxonomy = taxonomy,
        Slug = slug,
        Name = slug,
        Fields = "{}",
        Description = "不得投影的描述",
        CreatedAt = TimeProvider.System.GetUtcNow().UtcDateTime,
    };

    private static void CheckTerm(TermAncestorPath actual, bool complete, params TermRecord[] expected)
    {
        Assert.Equal(complete, actual.IsComplete);
        Assert.Equal(expected.Select(static row => new TermOutline(row.Id, row.ParentId, row.Taxonomy, row.Slug, row.Name)), actual.Items);
        Assert.InRange(actual.Items.Count, 0, 256);
    }

    private static void Check(ContentAncestorPath actual, bool complete, params ContentRecord[] expected)
    {
        Assert.Equal(complete, actual.IsComplete);
        Assert.Equal(expected.Select(static row => new ContentOutline(row.Id, row.ParentId, row.Type, row.Slug, row.Title)), actual.Items);
        Assert.InRange(actual.Items.Count, 0, 256);
    }

    private sealed class AncestryProvider(IDatabaseProvider inner, AncestrySqlCapture capture) : IDatabaseProvider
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

    private sealed class AncestrySqlCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

/// <summary>祖先测试的权限与替换查询钩子；宽权限仍屏蔽固定禁读行。</summary>
public sealed class ContentAncestryFilterPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("ancestry-field", type => type.Label("祖先字段").Supports(ContentFeature.Title)
            .Fields(fields => fields.Text("marker", "标记", indexed: true)));
        shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, context) =>
        {
            if (context.Query.Search == "replace-query")
            {
                var root = rows.Expression;
                while (root is MethodCallExpression call)
                    root = call.Arguments[0];
                rows = rows.Provider.CreateQuery<IContentRow>(root);
            }
            return context.User.HasClaim(NetPressClaims.TokenScopes, "read:restricted") || context.User.IsSystem()
                ? rows.Where(static row => row.Title != "blocked")
                : rows.Where(static row => row.Title != "blocked" && row.Title != "hidden");
        }, id: "ancestry-permissions");
    }
}
