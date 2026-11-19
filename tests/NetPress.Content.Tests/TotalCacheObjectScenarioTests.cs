using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Caching;
using NetPress.Data.Sqlite;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Plugins.TotalCache;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>管理员在主节点管理对象缓存，订阅插件在两个节点上按同一设置取数。</summary>
public sealed class TotalCacheObjectScenarioTests
{
    private const string Api = "/api/netpress.total-cache/v1";
    private const string Provider = "test.news";
    private static readonly ObjectCacheGroup<int> Feed = new("news", "feed", ObjectCacheScope.SiteShared, TimeSpan.FromMinutes(10));
    private static readonly ObjectCacheGroup<int> Flash = new("news", "flash", ObjectCacheScope.SiteShared, TimeSpan.FromSeconds(3));
    private static readonly ObjectCacheGroup<int> Regional = new("regional", "feed", ObjectCacheScope.SiteShared, TimeSpan.FromMinutes(5));
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 对象缓存设置与清理跨节点生效_保留较短TTL并隔离清理时的旧回填()
    {
        var source = new NewsSource();
        var storage = new ObservedCache();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ObjectCache:Provider"] = Provider,
        }).Build();
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(NewsPlugin), typeof(PageCacheProbePlugin)];
        await using var primaryFactory = new SiteFactory();
        await using var primary = await CreateAsync(primaryFactory, plugins);
        var users = await TestUsers.CreateAsync(primary, Ct);
        await using var replicaFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={primary.DatabasePath}");
        await using var replica = await CreateAsync(replicaFactory, [.. plugins, typeof(RegionalNewsPlugin)]);

        var defaults = await SettingsAsync(primary);
        Assert.True(defaults.GetProperty("enabled").GetBoolean());
        Assert.Equal(180, defaults.GetProperty("lifetimeSeconds").GetInt32());
        Assert.Equal(Provider, defaults.GetProperty("provider").GetString());
        Assert.Equal("available", defaults.GetProperty("backendStatus").GetString());
        Assert.Contains(Feed.Id, GroupIds(defaults));
        Assert.DoesNotContain(Regional.Id, GroupIds(defaults));
        Assert.Contains(Regional.Id, GroupIds(await SettingsAsync(replica)));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(replica, "POST", Api + "/purge/object",
            user: users.Subscriber, cancellationToken: Ct)).StatusCode);

        // 第一次明确保存关闭后，后来配置了后端的节点也遵循这项选择。
        await using (var otherFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={primary.DatabasePath}"))
        await using (var unconfigured = await CreateAsync(otherFactory, plugins, new ConfigurationBuilder().Build()))
        {
            Assert.Equal("unconfigured", (await SettingsAsync(unconfigured)).GetProperty("backendStatus").GetString());
            Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(unconfigured, "PUT", Api + "/object-cache",
                new { enabled = true }, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(unconfigured, "PUT", Api + "/object-cache",
                new { enabled = false }, users.Admin, cancellationToken: Ct)).StatusCode);
            Assert.False((await SettingsAsync(primary)).GetProperty("enabled").GetBoolean());
        }
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(primary, "PUT", Api + "/object-cache",
            new { enabled = true }, users.Admin, cancellationToken: Ct)).StatusCode);

        // 普通组遵循插件的站点上限，短时快讯的原有三秒上限不能被配置延长。
        await AssertStoredLifetimeAsync(Feed, 180);
        await AssertStoredLifetimeAsync(Flash, 3);
        await SaveAsync(false, []);
        Assert.False((await SettingsAsync(replica)).GetProperty("enabled").GetBoolean());
        await AssertRequestOnlyAsync(Feed);
        await SaveAsync(true, [Flash.Id]);
        var edited = await SettingsAsync(replica);
        Assert.True(edited.GetProperty("enabled").GetBoolean());
        Assert.Equal(47, edited.GetProperty("lifetimeSeconds").GetInt32());
        Assert.Equal(Flash.Id, Assert.Single(edited.GetProperty("nonPersistentGroups").EnumerateArray()).GetString());
        await AssertRequestOnlyAsync(Flash);
        await AssertStoredLifetimeAsync(Feed, 47);
        await SetAsync(replica, Regional, "regional", 20);

        var pageSettings = await ApiClient.SendAsync(primary, "PUT", Api + "/settings", new { enabled = true, lifetimeSeconds = 600 },
            users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, pageSettings.StatusCode);
        var rendered = await HomeRenderCountAsync();
        Assert.Equal(rendered, await HomeRenderCountAsync());

        // 对象清理保留页面，同时作废仅在另一节点登记的组。让已经读到旧新闻的加载最后写入后端。
        await using var loading = primary.CreateScope();
        var old = loading.ServiceProvider.GetRequiredService<IGroupedObjectCache>().GetOrCreateAsync(Feed, "bulletin", Ct).AsTask();
        try
        {
            await source.Started.Task.WaitAsync(Timeout, Ct);
            await PurgeAsync("/purge/object");
            Assert.False((await LookupAsync(replica, Regional, "regional")).Found);
            Assert.Equal(rendered, await HomeRenderCountAsync());
            await SetAsync(replica, Feed, "bulletin", 900);
            var oldWrite = storage.NextEntryWrite();
            source.Release.TrySetResult();
            Assert.NotEqual(900, await old.WaitAsync(Timeout, Ct));
            await oldWrite.WaitAsync(Timeout, Ct);
            Assert.Equal(new CacheLookup<int>(true, 900), await LookupAsync(primary, Feed, "bulletin"));
        }
        finally
        {
            source.Release.TrySetResult();
        }

        // 原有页面清理接口保留对象；全部清理会同时更新对象与页面。
        await PurgeAsync("/purge");
        Assert.Equal(new CacheLookup<int>(true, 900), await LookupAsync(replica, Feed, "bulletin"));
        Assert.Equal(++rendered, await HomeRenderCountAsync());
        await SetAsync(replica, Regional, "regional", 30);
        await PurgeAsync("/purge/all");
        Assert.False((await LookupAsync(replica, Feed, "bulletin")).Found);
        Assert.False((await LookupAsync(replica, Regional, "regional")).Found);
        Assert.Equal(rendered + 1, await HomeRenderCountAsync());

        Task<TestSite> CreateAsync(SiteFactory factory, TypePluginSource.Entry[] entries, IConfiguration? deployment = null) => factory.CreateAsync(entries,
            kernel => kernel.AddShellServices((shell, _) =>
            {
                shell.AddSingleton(source);
                shell.AddKeyedSingleton<IDistributedCache>(Provider, storage);
            }), null, null, true, Ct, hostServices: services => services.AddSingleton<IConfiguration>(deployment ?? configuration));

        async Task<JsonElement> SettingsAsync(TestSite site)
        {
            var response = await ApiClient.GetAsync(site, Api + "/object-cache", users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return ApiClient.Json(response);
        }

        async Task SaveAsync(bool enabled, string[] excluded)
        {
            var response = await ApiClient.SendAsync(primary, "PUT", Api + "/object-cache",
                new { enabled, lifetimeSeconds = 47, nonPersistentGroups = excluded }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        }

        async Task AssertRequestOnlyAsync(ObjectCacheGroup<int> group)
        {
            async Task<int> ReadTwiceAsync()
            {
                await using var request = replica.CreateScope();
                var cache = request.ServiceProvider.GetRequiredService<IGroupedObjectCache>();
                var first = await cache.GetOrCreateAsync(group, "local", Ct);
                Assert.Equal(first, await cache.GetOrCreateAsync(group, "local", Ct));
                return first;
            }
            Assert.NotEqual(await ReadTwiceAsync(), await ReadTwiceAsync());
        }

        async Task AssertStoredLifetimeAsync(ObjectCacheGroup<int> group, int seconds)
        {
            var next = storage.NextEntryWrite();
            await SetAsync(primary, group, "edition", seconds);
            Assert.Equal(TimeSpan.FromSeconds(seconds), await next.WaitAsync(Timeout, Ct));
            Assert.Equal(new CacheLookup<int>(true, seconds), await LookupAsync(replica, group, "edition"));
        }

        async Task<int> HomeRenderCountAsync()
        {
            var response = await primary.SendAsync("/", Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var count = primaryFactory.Recorder.Events.Count(static entry => entry == "page-render");
            Assert.True(count > 0);
            return count;
        }

        async Task PurgeAsync(string path) => Assert.Equal(StatusCodes.Status204NoContent,
            (await ApiClient.SendAsync(primary, "POST", Api + path, user: users.Admin, cancellationToken: Ct)).StatusCode);
    }

    private static IEnumerable<string?> GroupIds(JsonElement settings) =>
        settings.GetProperty("groups").EnumerateArray().Select(static group => group.GetString());

    private static async Task SetAsync(TestSite site, ObjectCacheGroup<int> group, string key, int value)
    {
        await using var request = site.CreateScope();
        await request.ServiceProvider.GetRequiredService<IGroupedObjectCache>().SetAsync(group, key, value, cancellationToken: Ct);
    }

    private static async Task<CacheLookup<int>> LookupAsync(TestSite site, ObjectCacheGroup<int> group, string key)
    {
        await using var request = site.CreateScope();
        return await request.ServiceProvider.GetRequiredService<IGroupedObjectCache>().TryGetAsync(group, key, Ct);
    }

    public sealed class NewsPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddObjectCacheGroup<int, NewsLoader>(Feed);
            services.AddObjectCacheGroup<int, NewsLoader>(Flash);
        }
    }

    public sealed class RegionalNewsPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddObjectCacheGroup<int, NewsLoader>(Regional);
    }

    private sealed class NewsSource
    {
        public int Edition;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class NewsLoader(NewsSource source) : IObjectCacheLoader<int>
    {
        public async ValueTask<int> LoadAsync(string key, CancellationToken cancellationToken)
        {
            var edition = Interlocked.Increment(ref source.Edition);
            if (key == "bulletin")
            {
                source.Started.TrySetResult();
                await source.Release.Task.WaitAsync(Timeout, cancellationToken);
            }
            return edition;
        }
    }

    // 只观察带绝对 TTL 的数据写入，忽略命名空间初始化。HybridCache 可以在读穿返回之后才写入 L2。
    private sealed class ObservedCache() : MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), IDistributedCache
    {
        private TaskCompletionSource<TimeSpan>? _next;

        public Task<TimeSpan> NextEntryWrite()
        {
            var next = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Null(Interlocked.CompareExchange(ref _next, next, null));
            return next.Task;
        }

        async Task IDistributedCache.SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token)
        {
            await base.SetAsync(key, value, options, token);
            if (options.AbsoluteExpirationRelativeToNow is { } lifetime)
                Interlocked.Exchange(ref _next, null)?.TrySetResult(lifetime);
        }
    }
}
