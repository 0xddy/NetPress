using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Data.Sqlite;
using NetPress.Plugins.MemcachedCache;
using NetPress.Plugins.RedisCache;
using NetPress.Sites;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>通过部署用的真实 Memcached 验证两节点共用对象与页面，同一缓存服务中的站点各自清理。</summary>
public sealed class MemcachedStorageTests
{
    private const string Api = "/api/netpress.memcached-cache/v1";
    private static readonly ObjectCacheGroup<string> Feed = new("scenario", "memcached-feed", ObjectCacheScope.SiteShared, TimeSpan.FromMinutes(5));

    [Fact]
    public async Task 两节点共享缓存并按站点组与页面标签清理()
    {
        var token = TestContext.Current.CancellationToken;
        var endpoint = Environment.GetEnvironmentVariable("NETPRESS_TEST_MEMCACHED");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(endpoint), "设 NETPRESS_TEST_MEMCACHED 才运行真实 Memcached 存储场景。");
        var instance = Guid.NewGuid().ToString("N");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:memcached"] = endpoint,
            ["ObjectCache:Instance"] = instance,
        }).Build();
        await using var factory = new SiteFactory();
        await using var first = await CreateAsync(factory);
        await using var otherNode = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={first.DatabasePath}");
        await using var second = await CreateAsync(otherNode);
        await using var otherFactory = new SiteFactory();
        await using var otherSite = await CreateAsync(otherFactory);
        var groups = first.Services.GetRequiredService<IGroupedObjectCache>();
        var secondGroups = second.Services.GetRequiredService<IGroupedObjectCache>();
        var isolatedGroups = otherSite.Services.GetRequiredService<IGroupedObjectCache>();
        Assert.True(groups.SharedEnabled);
        Assert.True(secondGroups.SharedEnabled);
        Assert.Equal(first.Services.GetRequiredService<ISiteInfo>().Current.Uid, second.Services.GetRequiredService<ISiteInfo>().Current.Uid);
        var key = "订阅与页面/" + new string('文', 300);
        await groups.SetAsync(Feed, key, "会员无关的快照", cancellationToken: token);
        var remoteLookup = await secondGroups.TryGetAsync(Feed, key, token);
        Assert.True(remoteLookup.Found);
        Assert.Equal("会员无关的快照", await secondGroups.GetOrCreateAsync(Feed, key, token));
        Assert.False((await isolatedGroups.TryGetAsync(Feed, key, token)).Found);
        await isolatedGroups.SetAsync(Feed, key, "第二站", cancellationToken: token);
        await second.Services.GetRequiredService<ISharedObjectCacheControl>().InvalidateAsync(token);
        Assert.False((await groups.TryGetAsync(Feed, key, token)).Found);
        Assert.Equal("第二站", (await isolatedGroups.TryGetAsync(Feed, key, token)).Value);

        var pages = first.Services.GetRequiredKeyedService<IOutputCacheStore>("memcached");
        var remote = second.Services.GetRequiredKeyedService<IOutputCacheStore>("memcached");
        var isolated = otherSite.Services.GetRequiredKeyedService<IOutputCacheStore>("memcached");
        var lifetime = TimeSpan.FromMinutes(5);
        byte[] content = [0, 27, 255];
        await pages.SetAsync(key, content, ["theme", "article:42"], lifetime, token);
        await pages.SetAsync("archive", content, ["theme"], lifetime, token);
        Assert.Equal(content, await remote.GetAsync(key, token));
        Assert.Null(await isolated.GetAsync(key, token));
        await isolated.SetAsync(key, [], ["article:42"], lifetime, token);
        await remote.EvictByTagAsync("article:42", token);
        Assert.Null(await pages.GetAsync(key, token));
        await pages.SetAsync("rewarm", content, ["article:42"], lifetime, token);
        Assert.Null(await remote.GetAsync(key, token));
        Assert.Equal(content, await remote.GetAsync("rewarm", token));
        Assert.Equal(content, await remote.GetAsync("archive", token));
        Assert.Empty(Assert.IsType<byte[]>(await isolated.GetAsync(key, token)));
        await pages.SetAsync("短期页面", content, [], TimeSpan.FromMilliseconds(250), token);
        factory.Fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Null(await pages.GetAsync("短期页面", token));

        var store = first.Services.GetRequiredKeyedService<IDistributedCache>("core.memcached");
        var directKey = instance + ":sliding";
        store.Set(directKey, content, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(10),
            SlidingExpiration = TimeSpan.FromSeconds(6),
        });
        Assert.Null(await otherSite.Services.GetRequiredKeyedService<IDistributedCache>("core.memcached").GetAsync(directKey, token));
        factory.Fixture.Clock.Advance(TimeSpan.FromSeconds(4));
        store.Refresh(directKey);
        factory.Fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(content, await store.GetAsync(directKey, token));
        factory.Fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Null(store.Get(directKey));
        await store.RemoveAsync(directKey, token);
        store.Remove(directKey);
        var priorObject = instance + ":prior-namespace";
        await store.SetAsync(priorObject, content, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime }, token);

        const string settings = Api + "/settings";
        var users = await TestUsers.CreateAsync(first, token);
        var configured = ApiClient.Json(await ApiClient.GetAsync(first, settings, users.Admin, cancellationToken: token));
        var live = new { host = configured.GetProperty("host").GetString(), port = configured.GetProperty("port").GetInt32(), enabled = true };
        using var unused = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        unused.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var unavailable = new { host = (string?)"127.0.0.1", port = ((IPEndPoint)unused.LocalEndPoint!).Port, enabled = true };
        Assert.True(ApiClient.Json(await ApiClient.SendAsync(first, "POST", Api + "/test", live, users.Admin, cancellationToken: token)).GetProperty("success").GetBoolean());
        Assert.False(ApiClient.Json(await ApiClient.SendAsync(first, "POST", Api + "/test", unavailable, users.Admin, cancellationToken: token)).GetProperty("success").GetBoolean());
        Assert.Equal(content, await pages.GetAsync("archive", token));
        Assert.Equal(content, await store.GetAsync(priorObject, token));

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(first, "PUT", settings, live with { enabled = false }, users.Admin, cancellationToken: token)).StatusCode);
        Assert.False(groups.SharedEnabled);
        Assert.Equal("重新加载", await groups.GetOrCreateAsync(Feed, "停用后回源", token));
        await WaitForRemoteAsync(() => !secondGroups.SharedEnabled);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(first, "PUT", settings, live, users.Admin, cancellationToken: token)).StatusCode);
        Assert.True(groups.SharedEnabled);
        Assert.Null(await pages.GetAsync("archive", token));
        Assert.Null(await store.GetAsync(priorObject, token));
        await WaitForRemoteAsync(() => secondGroups.SharedEnabled);
        Assert.Null(await remote.GetAsync("archive", token));
        await pages.SetAsync("archive", content, ["theme"], lifetime, token);
        Assert.Equal(content, await remote.GetAsync("archive", token));

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(first, "DELETE", settings, user: users.Admin, cancellationToken: token)).StatusCode);
        Assert.True(groups.SharedEnabled);
        Assert.Null(await pages.GetAsync("archive", token));

        Task<TestSite> CreateAsync(SiteFactory builder) => builder.CreateAsync([typeof(MemcachedCachePlugin)],
            kernel => kernel.AddShellServices((shell, _) => shell.AddObjectCacheGroup<string, FeedLoader>(Feed)),
            null, null, true, token, hostServices: host => host.AddSingleton<IConfiguration>(configuration));

        async Task WaitForRemoteAsync(Func<bool> condition)
        {
            otherNode.Fixture.Clock.Advance(TimeSpan.FromSeconds(5));
            for (var attempt = 0; attempt < 80 && !condition(); attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
            }
            Assert.True(condition(), "另一个节点没有读取已提交的 Memcached 设置。");
        }
    }

    [Fact]
    public async Task 断连时普通读取回源而存储和显式清理报告失败()
    {
        var token = TestContext.Current.CancellationToken;
        // 保留本机端口但不监听，使连接必定失败且不影响其它夹具。
        using var port = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        port.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:memcached"] = port.LocalEndPoint!.ToString(),
            ["ObjectCache:Provider"] = "core.memcached",
        }).Build();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(MemcachedCachePlugin), typeof(RedisCachePlugin)],
            kernel => kernel.AddShellServices((shell, _) => shell.AddObjectCacheGroup<string, FeedLoader>(Feed)),
            null, null, true, token, hostServices: host => host.AddSingleton<IConfiguration>(configuration));
        var groups = site.Services.GetRequiredService<IGroupedObjectCache>();
        Assert.True(groups.SharedEnabled);
        Assert.Equal("重新加载", await groups.GetOrCreateAsync(Feed, "断连", token));
        await Assert.ThrowsAsync<IOException>(() => groups.InvalidateGroupAsync(Feed, token).AsTask());
        var pages = site.Services.GetRequiredKeyedService<IOutputCacheStore>("memcached");
        await Assert.ThrowsAsync<IOException>(() => pages.GetAsync("首页", token).AsTask());
        await Assert.ThrowsAsync<IOException>(() => pages.SetAsync("首页", [], [], TimeSpan.FromMinutes(1), token).AsTask());
        await Assert.ThrowsAsync<IOException>(() => pages.EvictByTagAsync("主题", token).AsTask());
    }

    private sealed class FeedLoader : IObjectCacheLoader<string>
    {
        public ValueTask<string> LoadAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult("重新加载");
    }
}
