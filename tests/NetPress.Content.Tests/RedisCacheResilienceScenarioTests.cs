using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Admin;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Diagnostics;
using NetPress.Hooks;
using NetPress.Kernel.Diagnostics;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Plugins.RedisCache;
using NetPress.Plugins.TurboCache;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>覆盖 RedisCache 异常包装、L2/L0 失效隔离、故障强暴露、显式运维 Fail-Fast、恢复防陈旧换代与严格模式。</summary>
public sealed class RedisCacheResilienceScenarioTests
{
    private const string RedisApi = "/api/netpress.redis-cache/v1";
    private const string TurboApi = "/api/netpress.turbo-cache/v1";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RedisAdapters_异常包装与严格模式一致性()
    {
        var harness = new FaultableRedisHarness();
        await using var failOpenFactory = new SiteFactory();
        await using var failOpenSite = await CreateSiteAsync(failOpenFactory, harness, strictMode: false);
        await EnableRedisAsync(failOpenSite);
        harness.FailConnection = true;

        var pages = failOpenSite.Shell.Services.GetRequiredKeyedService<IOutputCacheStore>("redis");
        var objects = failOpenSite.Shell.Services.GetRequiredKeyedService<IDistributedCache>("core.redis");

        // ZSCAN 典型聚合异常：首次真实抛 AggregateException(RedisConnectionException)，必须解包并转为 CacheStoreUnavailableException
        var evictEx = await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => pages.EvictByTagAsync("catalog:front", Ct).AsTask());
        Assert.False(evictEx.IsCircuitOpen);
        Assert.Equal("redis.connection_refused", evictEx.ErrorCode);
        Assert.Equal(1, harness.PageEvictCalls);

        // 熔断打开后，Pages 与 Objects 同步/异步读写均在 0ms 内旁路，不漏出 RedisException 或 AggregateException，且不再打底层存储
        var pageGetEx = await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => pages.GetAsync("k", Ct).AsTask());
        Assert.True(pageGetEx.IsCircuitOpen);
        var pageSetEx = await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => pages.SetAsync("k", [1], ["t"], TimeSpan.FromMinutes(1), Ct).AsTask());
        Assert.True(pageSetEx.IsCircuitOpen);

        Assert.True(Assert.Throws<CacheStoreUnavailableException>(() => objects.Get("ok")).IsCircuitOpen);
        Assert.True((await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => objects.GetAsync("ok", Ct))).IsCircuitOpen);
        Assert.True(Assert.Throws<CacheStoreUnavailableException>(() => objects.Set("ok", [1], new DistributedCacheEntryOptions())).IsCircuitOpen);
        Assert.True((await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => objects.SetAsync("ok", [1], new DistributedCacheEntryOptions(), Ct))).IsCircuitOpen);
        Assert.True(Assert.Throws<CacheStoreUnavailableException>(() => objects.Refresh("ok")).IsCircuitOpen);
        Assert.True((await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => objects.RefreshAsync("ok", Ct))).IsCircuitOpen);
        Assert.True(Assert.Throws<CacheStoreUnavailableException>(() => objects.Remove("ok")).IsCircuitOpen);
        Assert.True((await Assert.ThrowsAsync<CacheStoreUnavailableException>(() => objects.RemoveAsync("ok", Ct))).IsCircuitOpen);
        Assert.Equal(0, harness.ObjectCallCount);

        // 严格模式下，所有异常均转为 CacheStoreStrictException 上抛，且 PublicPageCacheInvalidator 先清完 L0 再上抛
        var strictHarness = new FaultableRedisHarness();
        await using var strictFactory = new SiteFactory();
        await using var strictSite = await CreateSiteAsync(strictFactory, strictHarness, strictMode: true);
        var strictAdmin = await EnableRedisAsync(strictSite);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(strictSite, "PUT", TurboApi + "/settings",
            new { enabled = true, lifetimeSeconds = 120, storage = "redis" }, strictAdmin, cancellationToken: Ct)).StatusCode);
        strictHarness.FailConnection = true;

        var strictPages = strictSite.Shell.Services.GetRequiredKeyedService<IOutputCacheStore>("redis");
        var strictObjects = strictSite.Shell.Services.GetRequiredKeyedService<IDistributedCache>("core.redis");
        await Assert.ThrowsAsync<CacheStoreStrictException>(() => strictPages.GetAsync("k", Ct).AsTask());
        await Assert.ThrowsAsync<CacheStoreStrictException>(() => strictObjects.SetAsync("ok", [1], new DistributedCacheEntryOptions(), Ct));

        var fastCache = strictSite.Shell.Services.GetRequiredService<IFastPageCache>();
        await fastCache.StoreAsync(new FastPageCacheEntry
        {
            Path = "/catalog",
            Origin = "http://localhost",
            Html = "<html>old</html>",
            Lifetime = TimeSpan.FromMinutes(5),
            Tags = ["catalog:front"],
        }, Ct);

        await Assert.ThrowsAsync<CacheStoreStrictException>(() =>
            strictSite.Shell.Services.GetRequiredService<IPublicPageCacheInvalidator>().InvalidateByTagAsync("catalog:front", Ct).AsTask());
        var probeHttp = new DefaultHttpContext { RequestServices = strictSite.HostServices, RequestAborted = Ct };
        probeHttp.Request.Method = HttpMethods.Get;
        probeHttp.Request.Scheme = "http";
        probeHttp.Request.Host = new HostString("localhost");
        probeHttp.Request.Path = "/catalog";
        Assert.False(await fastCache.TryServeAsync(probeHttp, Ct));
    }

    [Fact]
    public async Task Redis停服与恢复全生命周期_FailOpen写入_L0清理_健康告警_FailFast运维与防陈旧换代()
    {
        var harness = new FaultableRedisHarness();
        using var metrics = new RedisMetricCollector();
        await using var factory = new SiteFactory();
        await using var site = await CreateSiteAsync(factory, harness, strictMode: false);
        var admin = await EnableRedisAsync(site);

        await using (var seedScope = site.CreateScope())
        {
            var contents = seedScope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = await contents.SaveAsync(new ContentDraft("post")
            {
                Slug = "catalog-item",
                Title = "初版目录",
                Body = BlockTree.FromText("内容正文"),
                Status = ContentStatus.Published,
            }, Ct);
            Assert.False(saved.Vetoed);
        }

        var backend = site.Shell.Services.GetRequiredService<RedisBackend>();
        await backend.RunWatcherMaintenanceAsync(Ct);

        // 1. 当 TurboCache 页面存储为 memory 时，IPublicPageCacheInvalidator 跳过 Redis 驱逐，仅清理 L0
        var catalog1 = await SendRawAsync(site, "/catalog");
        Assert.Contains("data-catalog-marker=\"初版目录\"", Encoding.UTF8.GetString(catalog1.RawBytes), StringComparison.Ordinal);
        var catalog1Hit = await SendRawAsync(site, "/catalog");
        Assert.StartsWith("HIT-L0;", catalog1Hit.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        await site.Shell.Services.GetRequiredService<IPublicPageCacheInvalidator>().InvalidateByTagAsync("catalog:front", Ct);
        Assert.Equal(0, harness.PageEvictCalls);

        // 2. 切换 TurboCache 页面存储到 redis，并预热 L2 + L0
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", TurboApi + "/settings",
            new { enabled = true, lifetimeSeconds = 300, storage = "redis" }, admin, cancellationToken: Ct)).StatusCode);

        var warmedMiss = await SendRawAsync(site, "/catalog");
        Assert.Contains("data-catalog-marker=\"初版目录\"", Encoding.UTF8.GetString(warmedMiss.RawBytes), StringComparison.Ordinal);
        var warmedHit = await SendRawAsync(site, "/catalog");
        Assert.StartsWith("HIT-L0;", warmedHit.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);
        Assert.Contains(harness.StoredPages.Values, static p => p.Tags.Contains("catalog:front", StringComparer.Ordinal));

        // 3. 模拟 Redis 停服（写操作触发降级，必须保持 Fail-Open 与 L0 刷新）
        harness.FailConnection = true;
        var initialRevision = await ReadRevisionAsync(site);

        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post",
            new { title = "故障期新增文章", slug = "outage-created", status = "published", text = "ok" }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var createdId = ApiClient.Json(created).GetProperty("id").GetInt64();
        var createdEtag = created.Headers.ETag.ToString();
        Assert.Equal(1, CountErrorLogs(factory.Logs, "Redis 缓存不可达"));

        var afterCreateCatalog = await SendRawAsync(site, "/catalog");
        Assert.Contains("data-catalog-marker=\"故障期新增文章\"", Encoding.UTF8.GetString(afterCreateCatalog.RawBytes), StringComparison.Ordinal);

        // 60 秒节流窗口内连续写入（PUT 更新 + 设置保存 + GroupedObjectCache 删除与组失效）均返回 200，不刷爆日志
        factory.Fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        var updated = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{createdId}",
            new { title = "故障期终版文章", slug = "outage-created", status = "published", text = "ok2" },
            admin, ApiClient.Headers(("If-Match", createdEtag)), Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        var updatedEtag = updated.Headers.ETag.ToString();

        var savedSettings = await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/general",
            new { membership = false }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, savedSettings.StatusCode);

        await using (var objScope = site.CreateScope())
        {
            var grouped = objScope.ServiceProvider.GetRequiredService<IGroupedObjectCache>();
            await grouped.RemoveAsync(CatalogInvalidatorPlugin.SharedFeed, "home", Ct);
            await grouped.InvalidateGroupAsync(CatalogInvalidatorPlugin.SharedFeed, Ct);
        }

        Assert.Equal(1, CountErrorLogs(factory.Logs, "Redis 缓存不可达"));
        Assert.Equal(0, CountErrorLogs(factory.Logs, "Redis 缓存持续处于降级状态"));

        // 越过 60 秒窗口后再触发一次操作：产生一条聚合 LogError
        factory.Fixture.Clock.Advance(TimeSpan.FromSeconds(61));
        var afterWindowUpdate = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{createdId}",
            new { title = "故障期最终目录", slug = "outage-created", status = "published", text = "ok3" },
            admin, ApiClient.Headers(("If-Match", updatedEtag)), Ct);
        Assert.Equal(StatusCodes.Status200OK, afterWindowUpdate.StatusCode);
        Assert.Equal(1, CountErrorLogs(factory.Logs, "Redis 缓存持续处于降级状态"));

        var degradedCatalog = await SendRawAsync(site, "/catalog");
        Assert.Contains("data-catalog-marker=\"故障期最终目录\"", Encoding.UTF8.GetString(degradedCatalog.RawBytes), StringComparison.Ordinal);

        // 持久化脏版本标记已写入 RecoveryKey
        await backend.PersistDirtyRevisionIfNeededAsync(Ct);
        await using (var verifyScope = site.CreateScope())
        {
            var dirty = await verifyScope.ServiceProvider.GetRequiredService<RedisSettings>().ReadDirtyRevisionAsync(Ct);
            Assert.Equal(initialRevision, dirty);
        }

        // 4. 强暴露可观测性 + 指标 + 管理员通知 + 显式操作 Fail-Fast
        metrics.Collect();
        Assert.True(metrics.ErrorCount >= 1);
        Assert.True(metrics.BypassCount >= 1);
        Assert.Equal(0, metrics.HealthyGauge);

        var hostContributions = SiteHealthEvaluator.CollectFromHost(site.ShellHost);
        var hostRedisHealth = Assert.Single(hostContributions, static c => c.Id == "netpress.redis-cache");
        Assert.Equal(SiteHealthStatus.Degraded, hostRedisHealth.Status);

        var contributions = SiteHealthEvaluator.Collect(site.Shell.Services);
        var redisHealth = Assert.Single(contributions, static c => c.Id == "netpress.redis-cache");
        Assert.Equal(SiteHealthStatus.Degraded, redisHealth.Status);
        Assert.Equal("redis.connection_refused", redisHealth.ErrorCode);
        Assert.NotNull(redisHealth.LastFailedAt);
        Assert.True(redisHealth.ConsecutiveFailures >= 1);
        Assert.Equal("/admin/cache-connections/redis", redisHealth.ActionUrl);

        var diagHealthResp = await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/health", admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, diagHealthResp.StatusCode);
        var diagHealthJson = ApiClient.Json(diagHealthResp);
        Assert.Equal("degraded", diagHealthJson.GetProperty("status").GetString());
        Assert.Contains(diagHealthJson.GetProperty("components").EnumerateArray(),
            static c => c.GetProperty("id").GetString() == "netpress.redis-cache" && c.GetProperty("status").GetString() == "degraded");

        var diagAllResp = await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics", admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, diagAllResp.StatusCode);
        Assert.Equal("degraded", ApiClient.Json(diagAllResp).GetProperty("health").GetProperty("status").GetString());

        // 验证 AdminHooks.Notices 仅向具备 redis-cache:manage 或 site:settings 权限的用户展示告警，且无 manage 权限时不附带 Redis 设置按钮
        await using (var hookScope = site.CreateScope())
        {
            var hooks = hookScope.ServiceProvider.GetRequiredService<IHooks>();
            var principal = new System.Security.Claims.ClaimsPrincipal();
            var fullNotices = await hooks.ApplyAsync<IList<AdminNotice>, AdminMenuArgs>(
                AdminHooks.Notices, new List<AdminNotice>(),
                new AdminMenuArgs(principal, new HashSet<string>(["redis-cache:manage", "site:diagnostics"], StringComparer.Ordinal)), Ct);
            var adminNotice = Assert.Single(fullNotices, static n => n.Id == "redis-cache-degraded");
            Assert.False(adminNotice.Dismissible);
            Assert.Contains(adminNotice.Actions!, static a => a.Url == "/admin/cache-connections/redis");

            var settingsOnlyNotices = await hooks.ApplyAsync<IList<AdminNotice>, AdminMenuArgs>(
                AdminHooks.Notices, new List<AdminNotice>(),
                new AdminMenuArgs(principal, new HashSet<string>([Capabilities.SiteSettings], StringComparer.Ordinal)), Ct);
            var viewerNotice = Assert.Single(settingsOnlyNotices, static n => n.Id == "redis-cache-degraded");
            Assert.DoesNotContain(viewerNotice.Actions!, static a => a.Url == "/admin/cache-connections/redis");
        }

        // Redis 设置页返回降级健康状态
        var settingsResp = await ApiClient.GetAsync(site, RedisApi + "/settings", admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, settingsResp.StatusCode);
        Assert.Equal("degraded", ApiClient.Json(settingsResp).GetProperty("health").GetProperty("status").GetString());

        // 显式测试连接：明确返回失败原因；显式清空 Redis 与 TurboCache 手动清空均返回 503
        var testResp = await ApiClient.SendAsync(site, "POST", RedisApi + "/test",
            new { host = "127.0.0.1", port = 6379, enabled = true }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, testResp.StatusCode);
        var testJson = ApiClient.Json(testResp);
        Assert.False(testJson.GetProperty("success").GetBoolean());
        Assert.Equal("redis.connection_refused", testJson.GetProperty("errorCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(testJson.GetProperty("error").GetString()));

        var redisPurgeFail = await ApiClient.SendAsync(site, "POST", RedisApi + "/purge", new { }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, redisPurgeFail.StatusCode);

        var turboPurgeFail = await ApiClient.SendAsync(site, "POST", TurboApi + "/purge", new { }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, turboPurgeFail.StatusCode);

        // 但普通保存（如从 redis 切回 memory）在 Redis 不可达时仍允许成功保存
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", TurboApi + "/settings",
            new { enabled = true, lifetimeSeconds = 300, storage = "memory" }, admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", TurboApi + "/settings",
            new { enabled = true, lifetimeSeconds = 300, storage = "redis" }, admin, cancellationToken: Ct)).StatusCode);

        // 5. Redis 恢复后自动条件换代，绝不吐出停服前遗留在 R1 命名空间下的「初版目录」旧缓存
        harness.FailConnection = false;
        harness.CurrentStores?.SimulateConnectionRestored();
        await backend.RunWatcherMaintenanceAsync(Ct);

        var recoveredRevision = await ReadRevisionAsync(site);
        Assert.NotEqual(initialRevision, recoveredRevision);
        await using (var verifyScope = site.CreateScope())
        {
            var dirtyAfter = await verifyScope.ServiceProvider.GetRequiredService<RedisSettings>().ReadDirtyRevisionAsync(Ct);
            Assert.Null(dirtyAfter);
        }

        Assert.Contains(factory.Logs.Entries, static entry => entry.Level == LogLevel.Information && entry.Message.Contains("已恢复", StringComparison.Ordinal));
        metrics.Collect();
        Assert.Equal(1, metrics.HealthyGauge);

        var afterRecoveryDiag = await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/health", admin, cancellationToken: Ct);
        Assert.Equal("healthy", ApiClient.Json(afterRecoveryDiag).GetProperty("status").GetString());
        var recoveredHostHealth = Assert.Single(SiteHealthEvaluator.CollectFromHost(site.ShellHost), static c => c.Id == "netpress.redis-cache");
        Assert.Equal(SiteHealthStatus.Healthy, recoveredHostHealth.Status);

        await using (var hookScope = site.CreateScope())
        {
            var hooks = hookScope.ServiceProvider.GetRequiredService<IHooks>();
            var notices = await hooks.ApplyAsync<IList<AdminNotice>, AdminMenuArgs>(
                AdminHooks.Notices, new List<AdminNotice>(),
                new AdminMenuArgs(new System.Security.Claims.ClaimsPrincipal(), new HashSet<string>(["redis-cache:manage"], StringComparer.Ordinal)), Ct);
            Assert.DoesNotContain(notices, static n => n.Id == "redis-cache-degraded");
        }

        // 清空 L0 强制经过 Redis 读取：必须回源命中新版，而非旧前缀里的“初版目录”
        await site.Shell.Services.GetRequiredService<IFastPageCache>().ClearAsync(Ct);
        var freshFromRedis = await SendRawAsync(site, "/catalog");
        var freshBody = Encoding.UTF8.GetString(freshFromRedis.RawBytes);
        Assert.DoesNotContain("初版目录", freshBody, StringComparison.Ordinal);
        Assert.Contains("data-catalog-marker=\"故障期最终目录\"", freshBody, StringComparison.Ordinal);

        // 恢复后显式清空 Redis 缓存成功（200 且 health.status == healthy）
        var purgeOk = await ApiClient.SendAsync(site, "POST", RedisApi + "/purge", new { }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, purgeOk.StatusCode);
        Assert.Equal("healthy", ApiClient.Json(purgeOk).GetProperty("health").GetProperty("status").GetString());
        Assert.NotEqual(recoveredRevision, await ReadRevisionAsync(site));
    }

    private static async Task<TestSite> CreateSiteAsync(SiteFactory factory, FaultableRedisHarness harness, bool strictMode)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Caching:Redis:StrictMode"] = strictMode ? "true" : "false",
        }).Build();

        return await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(TurboCachePlugin), typeof(RedisCachePlugin), typeof(CatalogInvalidatorPlugin)],
            kernel => kernel.AddShellServices((shell, _) =>
            {
                shell.AddSingleton<RedisStoreFactory>((settings, prefix, _) => harness.CreateStores(settings.Revision, settings.Host, settings.Port, prefix));
            }),
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            configuration: config);
    }

    private static async Task<System.Security.Claims.ClaimsPrincipal> EnableRedisAsync(TestSite site)
    {
        var admin = (await TestUsers.CreateAsync(site, Ct)).Admin;
        var save = await ApiClient.SendAsync(site, "PUT", RedisApi + "/settings",
            new { host = "127.0.0.1", port = 6379, enabled = true }, admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, save.StatusCode);
        return admin;
    }

    private static async Task<Guid> ReadRevisionAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        var cfg = await scope.ServiceProvider.GetRequiredService<RedisSettings>().ReadAsync(Ct);
        return cfg?.Revision ?? Guid.Empty;
    }

    private static int CountErrorLogs(LogSink sink, string fragment) =>
        sink.Entries.Count(e => e.Level == LogLevel.Error && e.Message.Contains(fragment, StringComparison.Ordinal));

    private static async Task<(int StatusCode, byte[] RawBytes, IHeaderDictionary Headers)> SendRawAsync(TestSite site, string path)
    {
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new EmptyBodyFeature());
        context.Request.Method = HttpMethods.Get;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;

        using var body = new MemoryStream();
        context.Response.Body = body;
        var accessor = site.HostServices.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        accessor?.HttpContext = context;
        try
        {
            await new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost).InvokeAsync(context);
        }
        finally
        {
            accessor?.HttpContext = previous;
        }

        return (context.Response.StatusCode, body.ToArray(), context.Response.Headers);
    }

    private sealed class EmptyBodyFeature : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => false;
    }

    private sealed class FaultableRedisHarness
    {
        private int _pageEvictCalls;
        private int _objectCallCount;

        public volatile bool FailConnection;
        public RedisStores? CurrentStores { get; private set; }
        public int PageEvictCalls => Volatile.Read(ref _pageEvictCalls);
        public int ObjectCallCount => Volatile.Read(ref _objectCallCount);
        public ConcurrentDictionary<string, (byte[] Value, string[] Tags)> StoredPages { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, byte[]> StoredObjects { get; } = new(StringComparer.Ordinal);

        public RedisStores CreateStores(Guid revision, string host, int port, string prefix)
        {
            var stores = RedisBackend.CreateTestStores(
                revision,
                host,
                port,
                new FaultableDistributedCache(this, prefix),
                new FaultableOutputCacheStore(this, prefix),
                ProbeAsync);
            CurrentStores = stores;
            return stores;
        }

        public void RecordPageEvict() => Interlocked.Increment(ref _pageEvictCalls);
        public void RecordObjectCall() => Interlocked.Increment(ref _objectCallCount);

        public Task ProbeAsync(bool verifyWriteCapability, CancellationToken cancellationToken)
        {
            _ = verifyWriteCapability;
            cancellationToken.ThrowIfCancellationRequested();
            if (FailConnection)
                throw CreateAggregateConnectionError();
            return Task.CompletedTask;
        }

        public static Exception CreateAggregateConnectionError() =>
            RedisErrors.CreateConnectionErrorForTest(SocketError.ConnectionRefused);

        private sealed class FaultableOutputCacheStore(FaultableRedisHarness harness, string prefix) : IOutputCacheStore
        {
            public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
                return ValueTask.FromResult(harness.StoredPages.TryGetValue(prefix + key, out var entry) ? entry.Value : null);
            }

            public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _ = validFor;
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
                harness.StoredPages[prefix + key] = (value, tags ?? []);
                return ValueTask.CompletedTask;
            }

            public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                harness.RecordPageEvict();
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
                foreach (var entry in harness.StoredPages)
                {
                    if (entry.Key.StartsWith(prefix, StringComparison.Ordinal) && entry.Value.Tags.Contains(tag, StringComparer.Ordinal))
                        harness.StoredPages.TryRemove(entry.Key, out _);
                }
                return ValueTask.CompletedTask;
            }
        }

        private sealed class FaultableDistributedCache(FaultableRedisHarness harness, string prefix) : IDistributedCache
        {
            public byte[]? Get(string key)
            {
                harness.RecordObjectCall();
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
                return harness.StoredObjects.TryGetValue(prefix + key, out var value) ? value : null;
            }

            public Task<byte[]?> GetAsync(string key, CancellationToken token = default)
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(Get(key));
            }

            public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
            {
                _ = options;
                harness.RecordObjectCall();
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
                harness.StoredObjects[prefix + key] = value;
            }

            public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
            {
                token.ThrowIfCancellationRequested();
                Set(key, value, options);
                return Task.CompletedTask;
            }

            public void Refresh(string key)
            {
                _ = key;
                harness.RecordObjectCall();
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
            }

            public Task RefreshAsync(string key, CancellationToken token = default)
            {
                token.ThrowIfCancellationRequested();
                Refresh(key);
                return Task.CompletedTask;
            }

            public void Remove(string key)
            {
                harness.RecordObjectCall();
                if (harness.FailConnection)
                    throw CreateAggregateConnectionError();
                harness.StoredObjects.TryRemove(prefix + key, out _);
            }

            public Task RemoveAsync(string key, CancellationToken token = default)
            {
                token.ThrowIfCancellationRequested();
                Remove(key);
                return Task.CompletedTask;
            }
        }
    }

    private sealed class RedisMetricCollector : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _errorCount;
        private long _bypassCount;
        private int _healthyGauge = -1;

        public long ErrorCount => Volatile.Read(ref _errorCount);
        public long BypassCount => Volatile.Read(ref _bypassCount);
        public int HealthyGauge => Volatile.Read(ref _healthyGauge);

        public RedisMetricCollector()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "NetPress.Cache.Redis")
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "netpress.cache.redis.errors")
                    Interlocked.Add(ref _errorCount, measurement);
                else if (instrument.Name == "netpress.cache.redis.bypasses")
                    Interlocked.Add(ref _bypassCount, measurement);
            });
            _listener.SetMeasurementEventCallback<int>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "netpress.cache.redis.healthy")
                    Volatile.Write(ref _healthyGauge, measurement);
            });
            _listener.Start();
        }

        public void Collect() => _listener.RecordObservableInstruments();

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>模拟在保存内容或设置时调用 IPublicPageCacheInvalidator 并提供可缓存 /catalog 页面的业务插件。</summary>
    public sealed class CatalogInvalidatorPlugin : Plugin
    {
        internal static readonly ObjectCacheGroup<string?> SharedFeed = new("catalog", "feed", ObjectCacheScope.SiteShared, TimeSpan.FromMinutes(5));

        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddObjectCacheGroup<string?, CatalogFeedLoader>(SharedFeed);

        public override void Configure(IShellBuilder shell)
        {
            shell.Hooks.On(ContentHooks.Saved, static (_, context) =>
                context.Services.GetRequiredService<IPublicPageCacheInvalidator>().InvalidateByTagAsync("catalog:front", context.CancellationToken), id: "invalidate-on-save");
            shell.Hooks.On(ContentHooks.Deleted, static (_, context) =>
                context.Services.GetRequiredService<IPublicPageCacheInvalidator>().InvalidateByTagAsync("catalog:front", context.CancellationToken), id: "invalidate-on-delete");
            shell.Hooks.On(SettingsHooks.Changed.For(GeneralSettings.Key), static (_, context) =>
                context.Services.GetRequiredService<IPublicPageCacheInvalidator>().InvalidateByTagAsync("catalog:front", context.CancellationToken), id: "invalidate-on-settings");

            shell.Hooks.Takeover(RequestHooks.Starting, static (http, _) =>
                string.Equals(http.Request.Path.Value, "/catalog", StringComparison.Ordinal)
                    ? ValueTask.FromResult(Takeover.Handled<IResult>(new CatalogPageResult()))
                    : ValueTask.FromResult(Takeover.Unhandled<IResult>()), id: "catalog-page");

            shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, context) =>
            {
                var http = context.Services.GetService<IHttpContextAccessor>()?.HttpContext;
                if (http?.Items.TryGetValue("catalog.marker", out var marker) == true && marker is string text)
                    return ValueTask.FromResult(new Html(html.Value + $"<div data-catalog-marker=\"{text}\"></div>"));
                return ValueTask.FromResult(html);
            }, id: "catalog-marker");
        }

        private sealed class CatalogFeedLoader : IObjectCacheLoader<string?>
        {
            public ValueTask<string?> LoadAsync(string key, CancellationToken cancellationToken) =>
                ValueTask.FromResult<string?>("feed:" + key);
        }

        private sealed class CatalogPageResult : IResult
        {
            public async Task ExecuteAsync(HttpContext httpContext)
            {
                var services = httpContext.RequestServices;
                var contents = services.GetRequiredService<IContentStore>();
                var page = await contents.QueryAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published) with { NoCache = true }, httpContext.RequestAborted);
                var latest = page.Items.OrderByDescending(static item => item.Id).FirstOrDefault()?.Title ?? "empty";
                httpContext.Items["catalog.marker"] = latest;
                var renderer = services.GetRequiredService<IPageRenderer>();
                await renderer.RenderCustomPageAsync(
                    httpContext,
                    "index",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["catalogLatest"] = latest },
                    new PageRenderOptions
                    {
                        Cacheable = true,
                        CacheTags = ["catalog:front"],
                    },
                    httpContext.RequestAborted);
            }
        }
    }
}
