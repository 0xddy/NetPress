using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.MySql;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Themes;
using NetPress.Modules.Posts;
using NetPress.Rendering;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Integration.Tests;

/// <summary>官方 MySQL 8.4 驱动的迁移、站点、并发编辑和任务队列集成场景。</summary>
public sealed class MySqlTests : IAsyncLifetime
{
    private const string GroupType = "mysql-group";
    private const string CacheSlug = "mysql-cache-probe";
    private const string CachePath = "/" + CacheSlug;
    private readonly MySqlTestDatabase _database = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <inheritdoc />
    public async ValueTask InitializeAsync() => await _database.InitializeAsync(Ct);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task 能力描述_迁移与设置站点描述_存储往返_内容与前台_插件自建表()
    {
        var provider = new MySqlDatabaseProvider();
        Assert.True(provider.Features.SupportsJsonContainment);
        Assert.True(provider.Features.SupportsSkipLocked);
        Assert.True(provider.Features.SupportsConcurrentWriters);

        var connectionString = _database.GetConnectionString();
        await DatabaseAssertions.迁移后能读写设置与站点描述(provider, connectionString, Ct);
        await DatabaseAssertions.站点描述存储往返(provider, connectionString, Ct);
        await DatabaseAssertions.内容保存查询与前台请求(provider, connectionString, Ct);
        await DatabaseAssertions.插件自建表的迁移与读写(provider, connectionString, Ct);
    }

    [Theory]
    [InlineData("success", 3)]
    [InlineData("failure", 3)]
    [InlineData("failure", 1)]
    [InlineData("cancel", 3)]
    public Task 旧租约结束不能覆盖已被其他执行者领取的任务(string outcome, int maxAttempts) =>
        JobLeaseAssertions.旧租约结束不能覆盖已被其他执行者领取的任务(
            new MySqlDatabaseProvider(), _database.GetConnectionString(), outcome, maxAttempts);

    [Fact]
    public Task 并发入队保留唯一任务并释放终态占位() =>
        JobDeduplicationAssertions.并发入队保留唯一任务并释放终态占位(
            new MySqlDatabaseProvider(), _database.GetConnectionString(), Ct, verifyLegacyUpgrade: false);

    [Fact]
    public async Task 双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚()
    {
        await using var dedicated = new MySqlTestDatabase();
        await dedicated.InitializeAsync(Ct);
        await PluginMarketplaceDualNodeAssertions.双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚(
            new MySqlDatabaseProvider(),
            dedicated.GetConnectionString(),
            Ct);
    }

    [Fact]
    public async Task 并发编辑与事务回滚_大JSON与精准键_跨连接缓存_主题重装与分布式锁()
    {
        var provider = new MySqlDatabaseProvider();
        var connectionString = _database.GetConnectionString();
        var probe = new SiteProbe();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Caching:Pages:Enabled"] = "true",
            ["Caching:Pages:Paths:0"] = CachePath,
        }).Build();

        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            new TestSiteOptions { Database = (provider, connectionString), Configuration = configuration },
            [typeof(PostsPlugin), typeof(ScenarioPlugin)],
            configure: static kernel => kernel.ConfigureShell(static options => options.ForwardedServices.Add(typeof(SiteProbe))),
            hostServices: services => services.AddSingleton(probe),
            cancellationToken: Ct);

        await 并发自动保存与恢复(site);
        await 整组保留实际ID且回滚不发钩子(site, probe);
        await 大JSON与区分大小写重音尾空格的唯一键(site, provider);
        await 独立连接提交或回滚时的对象及页面缓存(site, probe);
        await 主题卸载重装产生新一代(site);
        await 连接关闭后锁可再次获取(provider, connectionString);
    }

    private static async Task 并发自动保存与恢复(TestSite site)
    {
        const string name = "mysql-autosave-author";
        var user = await site.Users.SaveAsync(new UserDraft { UserName = name, Email = $"{name}@example.test", Roles = [CoreRoles.Author] }, "secret-pass-1", Ct);
        Assert.False(user.Vetoed, string.Join("；", user.Messages));
        var author = NetPressClaims.ForUser(user.User!.Id, name);

        async Task<TestResponse> Request(string method, string path, int status, string? title = null, string? etag = null)
        {
            var response = await site.SendAsync(new TestRequest(path)
            {
                Method = method,
                User = author,
                Body = title is null ? null : JsonSerializer.Serialize(new { title }, JsonSerializerOptions.Web),
                Headers = etag is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["If-Match"] = etag },
            }, Ct);
            Assert.True(response.StatusCode == status, $"{method} {path}: {response.StatusCode}, {response.Body}");
            return response;
        }

        static JsonElement Body(TestResponse response)
        {
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }

        var creation = await Request("POST", "/api/v1/content/post", StatusCodes.Status201Created, "文章原题");
        var original = Body(creation);
        var id = original.GetProperty("id").GetInt64();
        var version = original.GetProperty("version").GetInt32();
        var path = $"/api/v1/content/post/{id}";
        var etag = creation.Headers.ETag.ToString();
        Assert.NotEmpty(etag);

        // 两个请求作用域同时对同一文章、同一作者开始首次自动保存。
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<JsonElement> Autosave(string title) => Task.Run(async () =>
        {
            await start.Task.WaitAsync(Ct);
            return Body(await Request("POST", $"{path}/autosave", StatusCodes.Status200OK, title));
        }, Ct);
        var first = Autosave("自动保存甲");
        var second = Autosave("自动保存乙");
        start.SetResult();
        var ordered = (await Task.WhenAll(first, second)).OrderBy(static item => item.GetProperty("createdAt").GetDateTimeOffset()).ToArray();
        var revisionId = ordered[0].GetProperty("id").GetInt64();
        Assert.Equal(revisionId, ordered[1].GetProperty("id").GetInt64());
        var previousTime = ordered[0].GetProperty("createdAt");
        var latestTime = ordered[1].GetProperty("createdAt");
        Assert.True(latestTime.GetDateTimeOffset() > previousTime.GetDateTimeOffset());
        var latestTitle = ordered[1].GetProperty("title").GetString();
        await using (var scope = site.CreateScope())
        {
            var entries = await scope.ServiceProvider.GetRequiredService<IContentStore>().RevisionsAsync(id, includeAutosaves: true, cancellationToken: Ct);
            var autosave = Assert.Single(entries, static revision => revision.Kind == RevisionKind.Autosave);
            Assert.Equal(revisionId, autosave.Id);
            Assert.Equal(latestTitle, autosave.Title);
        }

        var restore = $"{path}/revisions/{revisionId}/restore?revisionAt=";
        await Request("POST", restore + Uri.EscapeDataString(previousTime.GetString()!), StatusCodes.Status409Conflict, etag: etag);
        var unchanged = Body(await Request("GET", path, StatusCodes.Status200OK));
        Assert.Equal("文章原题", unchanged.GetProperty("title").GetString());
        Assert.Equal(version, unchanged.GetProperty("version").GetInt32());
        await Request("POST", restore + Uri.EscapeDataString(latestTime.GetString()!), StatusCodes.Status200OK, etag: etag);
        var restored = Body(await Request("GET", path, StatusCodes.Status200OK));
        Assert.Equal(latestTitle, restored.GetProperty("title").GetString());
        Assert.True(restored.GetProperty("version").GetInt32() > version);
    }

    private static async Task 整组保留实际ID且回滚不发钩子(TestSite site, SiteProbe probe)
    {
        var groups = site.Services.GetRequiredService<IContentGroupCreator>();
        static ContentDraft Draft(string slug, long peer) => new(GroupType)
        {
            Slug = slug,
            Title = slug,
            Status = ContentStatus.Published,
            Fields = new Dictionary<string, JsonElement> { ["peer"] = JsonSerializer.SerializeToElement(new { type = GroupType, id = peer }) },
        };

        probe.GroupSlugs = ["group-a", "group-b"];
        long[] allocated = [];
        var pair = await groups.CreateGroupAsync(2, ids =>
        {
            allocated = [.. ids];
            return [Draft("group-a", ids[1]), Draft("group-b", ids[0])];
        }, Ct);
        Assert.Equal(allocated, pair.Select(static content => content.Id));
        Assert.NotEqual(pair[0].Id, pair[1].Id);
        Assert.Equal(pair[1].Id, pair[0].Fields["peer"].GetProperty("id").GetInt64());
        Assert.Equal(pair[0].Id, pair[1].Fields["peer"].GetProperty("id").GetInt64());
        var indexed = await site.Content.QueryAsync(ContentQuery.For(GroupType).WhereField("peer", FieldOp.Equal, pair[1].Id), Ct);
        Assert.Equal(pair[0].Id, Assert.Single(indexed.Items).Id);
        Assert.Equal(2, probe.Notices.Count(static notice => notice.Event == "saved"));
        Assert.Equal(2, probe.Notices.Count(static notice => notice.Event == "published"));
        Assert.All(probe.Notices, static notice => Assert.True(notice.Complete));

        probe.Notices.Clear();
        probe.GroupSlugs = ["rollback-a", "rollback-b"];
        var rejected = await Assert.ThrowsAsync<ContentException>(() => groups.CreateGroupAsync(2, ids =>
        {
            allocated = [.. ids];
            return [Draft("rollback-a", ids[1]), Draft("rollback-b", ids[0])];
        }, Ct));
        Assert.Contains("第二条草稿被否决", rejected.Message);
        Assert.Empty(probe.Notices);

        await using var read = site.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<NetPressDbContext>();
        Assert.False(await db.Contents.AnyAsync(row => allocated.Contains(row.Id) || row.Type == "__id_reservation", Ct));
        Assert.False(await db.ContentFieldIndex.AnyAsync(row => allocated.Contains(row.ContentId), Ct));
        var afterRollback = await site.Content.SaveAsync(new ContentDraft("post") { Title = "回滚后的普通文章" }, Ct);
        Assert.NotNull(afterRollback.Content);
        Assert.True(afterRollback.Content.Id > allocated.Max());
    }

    private static async Task 大JSON与区分大小写重音尾空格的唯一键(TestSite site, MySqlDatabaseProvider provider)
    {
        string[] keys = ["mysql.key", "mysql.Key", "mysql.kéy", "mysql.key "];
        var payload = new string('x', 70 * 1024) + "大字段😀";
        var json = JsonSerializer.Serialize(new { payload });
        await using (var write = site.CreateScope())
        {
            var db = write.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Settings.AddRange(keys.Select(key => new SettingRecord { Key = key, Value = key == keys[0] ? json : "{}" }));
            await db.SaveChangesAsync(Ct);
        }

        await using var read = site.CreateScope();
        var reader = read.ServiceProvider.GetRequiredService<NetPressDbContext>();
        foreach (var key in keys)
        {
            var row = await reader.Settings.AsNoTracking().SingleAsync(setting => setting.Key == key, Ct);
            Assert.Equal(key, row.Key);
            using var loaded = JsonDocument.Parse(row.Value);
            if (key == keys[0])
                Assert.Equal(payload, loaded.RootElement.GetProperty("payload").GetString());
            else
                Assert.Empty(loaded.RootElement.EnumerateObject());
        }

        reader.Settings.Add(new SettingRecord { Key = keys[0], Value = "{}" });
        Assert.True(provider.IsUniqueViolation(await Assert.ThrowsAsync<DbUpdateException>(() => reader.SaveChangesAsync(Ct))));
    }

    private static async Task 独立连接提交或回滚时的对象及页面缓存(TestSite site, SiteProbe probe)
    {
        const string original = "跨连接修改前的标题";
        const string rolledBack = "这条标题必须回滚";
        const string committed = "跨连接提交后的标题";
        var saved = await site.Content.SaveAsync(new ContentDraft("post")
        {
            Slug = CacheSlug,
            Title = original,
            Status = ContentStatus.Published,
            Body = BlockTree.FromText("匿名整页缓存"),
        }, Ct);
        Assert.NotNull(saved.Content);
        var id = saved.Content.Id;
        var revision = site.Shell.Services.GetRequiredService<DatabaseCacheRevision>();
        var cache = site.Shell.Services.GetRequiredService<IObjectCache>();
        var builds = 0;
        ValueTask<string> ObjectTitle() => cache.GetOrCreateAsync(CacheSlug, async ct =>
        {
            builds++;
            await using var scope = site.CreateScope();
            return (await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, ct))!.Title;
        }, [], cancellationToken: Ct);
        async Task AssertPage(string title)
        {
            var page = await site.SendAsync(CachePath, Ct);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            Assert.Contains($">{title}</h1>", page.Body);
        }

        await AssertPage(original);
        var renders = probe.PageRenders;
        Assert.True(renders > 0);
        await AssertPage(original);
        Assert.Equal(renders, probe.PageRenders);
        Assert.Equal(original, await ObjectTitle());
        Assert.Equal(original, await ObjectTitle());
        Assert.Equal(1, builds);
        var generation = await revision.ReadAsync(Ct);

        await using var writerScope = site.CreateScope();
        var writer = writerScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        Task<int> Update(string title) => writer.Database.ExecuteSqlInterpolatedAsync($"UPDATE contents SET title = {title} WHERE id = {id}", Ct);
        await using (var transaction = await writer.Database.BeginTransactionAsync(Ct))
        {
            Assert.Equal(1, await Update(rolledBack));
            Assert.Equal(generation, await revision.ReadAsync(Ct));
            Assert.Equal(original, await ObjectTitle());
            await AssertPage(original);
            await transaction.RollbackAsync(Ct);
        }
        Assert.Equal(generation, await revision.ReadAsync(Ct));
        Assert.Equal(original, await ObjectTitle());
        await AssertPage(original);
        Assert.Equal(renders, probe.PageRenders);
        Assert.Equal(1, builds);

        await using (var transaction = await writer.Database.BeginTransactionAsync(Ct))
        {
            Assert.Equal(1, await Update(committed));
            Assert.Equal(generation, await revision.ReadAsync(Ct));
            Assert.Equal(original, await ObjectTitle());
            await AssertPage(original);
            Assert.Equal(renders, probe.PageRenders);
            await transaction.CommitAsync(Ct);
        }
        Assert.True(await revision.ReadAsync(Ct) > generation);
        Assert.Equal(committed, await ObjectTitle());
        Assert.Equal(committed, await ObjectTitle());
        Assert.Equal(2, builds);
        await AssertPage(committed);
        Assert.Equal(renders + 1, probe.PageRenders);
        await AssertPage(committed);
        Assert.Equal(renders + 1, probe.PageRenders);
    }

    private static async Task 主题卸载重装产生新一代(TestSite site)
    {
        const string theme = "mysql-theme-probe";
        using var package = new MemoryStream();
        using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry("theme.json", $$"""{"id":"{{theme}}","name":"MySQL test theme","version":"1.0.0","author":"NetPress"}""");
            WriteEntry("templates/index.liquid", "<p>MySQL test theme</p>");

            void WriteEntry(string path, string value)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(value);
            }
        }

        var installer = site.HostServices.GetRequiredService<IThemeInstaller>();
        var store = site.HostServices.GetRequiredService<IPluginPackageStore>();
        var history = Assert.IsAssignableFrom<IThemePackageSyncHistory>(store);
        async Task<Guid> Install()
        {
            package.Position = 0;
            var result = await installer.InstallAsync(package, cancellationToken: Ct);
            Assert.True(result.Succeeded, string.Join("；", result.Errors.Select(static error => error.Message)));
            var installed = Assert.Single(installer.Installed(), item => item.Id == theme);
            var stored = Assert.Single(await store.ListAsync(Ct), item => item.Id == theme);
            Assert.Equal(installed.Sha256, stored.Sha256);
            var generation = await history.ObserveAsync(theme, stored.Sha256, Ct);
            Assert.NotNull(generation);
            return generation.Value;
        }

        var first = await Install();
        Assert.False(await history.WasRemovedAsync(theme, first, Ct));
        Assert.True((await installer.DeleteAsync(theme, cancellationToken: Ct)).Succeeded);
        Assert.DoesNotContain(installer.Installed(), item => item.Id == theme);
        Assert.DoesNotContain(await store.ListAsync(Ct), item => item.Id == theme);
        Assert.True(await history.WasRemovedAsync(theme, first, Ct));
        var second = await Install();
        Assert.NotEqual(first, second);
        Assert.False(await history.WasRemovedAsync(theme, first, Ct));
        Assert.False(await history.WasRemovedAsync(theme, second, Ct));
    }

    private static async Task 连接关闭后锁可再次获取(MySqlDatabaseProvider provider, string connectionString)
    {
        const string name = "netpress:mysql-integration-test";
        var primary = provider.CreateLock(connectionString);
        var secondary = provider.CreateLock(connectionString);
        Assert.NotNull(primary);
        Assert.NotNull(secondary);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        Task<IAsyncDisposable> contender;
        await using (await primary.AcquireAsync(name, deadline.Token))
        {
            // 独立实例在同一名字上排队，主动关闭第一条连接后即能取得。
            contender = Task.Run(() => secondary.AcquireAsync(name, deadline.Token), deadline.Token);
            if (await Task.WhenAny(contender, Task.Delay(TimeSpan.FromSeconds(1), deadline.Token)) == contender)
            {
                await using var unexpected = await contender;
                Assert.Fail("第一个连接仍持锁时，第二个连接不应取得锁。");
            }
        }
        await using var acquired = await contender.WaitAsync(deadline.Token);
    }

    private sealed class SiteProbe
    {
        public string[] GroupSlugs { get; set; } = [];
        public List<(string Event, bool Complete)> Notices { get; } = [];
        public int PageRenders { get; set; }
    }

    /// <summary>提供成组创建的必填循环引用、事务钩子观察和匿名页面渲染计数。</summary>
    public sealed class ScenarioPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            shell.ContentTypes.Add(GroupType, type => type.Label("成组创建样本").Supports(ContentFeature.Title | ContentFeature.Revisions)
                .Fields(fields => fields.Relation("peer", "同组引用", GroupType, required: true, indexed: true)));
            shell.Hooks.On(ContentHooks.Saving.For(GroupType), static (saving, _) =>
            {
                if (saving.Draft.Slug == "rollback-b")
                    saving.Veto("第二条草稿被否决");
                return ValueTask.CompletedTask;
            }, id: "group-veto");
            shell.Hooks.On(ContentHooks.Saved.For(GroupType), static (_, context) => ObserveGroupAsync("saved", context), id: "group-saved");
            shell.Hooks.On(ContentHooks.Published.For(GroupType), static (_, context) => ObserveGroupAsync("published", context), id: "group-published");
            shell.Hooks.FilterAsync(RenderHooks.Head, static (html, _, context) =>
            {
                context.Services.GetRequiredService<SiteProbe>().PageRenders++;
                return ValueTask.FromResult(html);
            }, id: "cache-renders");
        }

        private static async ValueTask ObserveGroupAsync(string kind, HookContext context)
        {
            var probe = context.Services.GetRequiredService<SiteProbe>();
            await using var read = context.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var store = read.ServiceProvider.GetRequiredService<IContentStore>();
            var complete = true;
            foreach (var slug in probe.GroupSlugs)
                complete &= await store.FindAsync(GroupType, slug, context.CancellationToken) is { Status: ContentStatus.Published };
            probe.Notices.Add((kind, complete));
        }
    }
}
