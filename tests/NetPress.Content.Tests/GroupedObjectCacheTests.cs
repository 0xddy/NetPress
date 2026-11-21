using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Caching;
using NetPress.Data.Sqlite;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>新闻插件在两个站点节点上共享订阅结果和带版本的头条。</summary>
public sealed class GroupedObjectCacheTests
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly ObjectCacheGroup<string?> Draft = new("news", "draft", ObjectCacheScope.Request, Lifetime);
    private static readonly ObjectCacheGroup<string?> Template = new("news", "template", ObjectCacheScope.Shell, Lifetime);
    private static readonly ObjectCacheGroup<string?> Feed = new("news", "feed", ObjectCacheScope.SiteShared, Lifetime);
    private static readonly ObjectCacheGroup<string?> Headline = new("news", "headline", ObjectCacheScope.SiteShared, Lifetime)
    {
        ReadVersion = static (services, _) => ValueTask.FromResult<string?>(services.GetRequiredService<NewsSource>().Edition),
    };
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件公布的唯一后端配置后接管共享组_未配置与停用时回源()
    {
        var backend = new SharedFeedCache();
        var source = new NewsSource();
        source.Release.TrySetResult();
        var configured = false;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(NewsPlugin)], kernel => kernel.AddShellServices((shell, _) =>
        {
            shell.AddSingleton(source);
            shell.AddKeyedSingleton<IDistributedCache>("news.provider", backend);
            shell.AddSingleton(new CacheStoreRegistration<IDistributedCache>("news.provider", () => configured));
        }), null, null, true, Ct);
        var cache = site.Services.GetRequiredService<IGroupedObjectCache>();
        var control = site.Services.GetRequiredService<ISharedObjectCacheControl>();
        Assert.False(cache.SharedEnabled);
        Assert.Null(control.Provider);
        await cache.GetOrCreateAsync(Feed, "front", Ct);
        configured = true;
        Assert.Equal("news.provider", control.Provider);
        await cache.GetOrCreateAsync(Feed, "front", Ct);
        Assert.True((await cache.TryGetAsync(Feed, "front", Ct)).Found);
        configured = false;
        Assert.False((await cache.TryGetAsync(Feed, "front", Ct)).Found);
        await cache.GetOrCreateAsync(Feed, "front", Ct);
        Assert.Equal(3, source.Loads);
    }

    [Fact]
    public async Task 同站新闻节点按作用域缓存_合并加载跨换版仍保留新头条()
    {
        var source = new NewsSource();
        var backend = new SharedFeedCache();
        var alternateBackend = new SharedFeedCache();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ObjectCache:Provider"] = "news.selected",
        }).Build();
        await using var primaryFactory = new SiteFactory();
        await using var primary = await CreateAsync(primaryFactory);
        await using var replicaFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={primary.DatabasePath}");
        await using var replica = await CreateAsync(replicaFactory);
        var primaryCache = primary.Services.GetRequiredService<IGroupedObjectCache>();
        var replicaCache = replica.Services.GetRequiredService<IGroupedObjectCache>();
        Assert.True(primaryCache.SharedEnabled);
        Assert.True(replicaCache.SharedEnabled);

        await primaryCache.SetAsync(Draft, "front", "本请求草稿", cancellationToken: Ct);
        await primaryCache.SetAsync(Template, "front", "本节点版式", ttl: TimeSpan.FromSeconds(2), cancellationToken: Ct);
        Assert.Equal("本请求草稿", (await primaryCache.TryGetAsync(Draft, "front", Ct)).Value);
        await using (var request = primary.CreateScope())
        {
            var next = request.ServiceProvider.GetRequiredService<IGroupedObjectCache>();
            Assert.False((await next.TryGetAsync(Draft, "front", Ct)).Found);
            Assert.Equal("本节点版式", (await next.TryGetAsync(Template, "front", Ct)).Value);
        }
        Assert.False((await replicaCache.TryGetAsync(Template, "front", Ct)).Found);
        primaryFactory.Fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        Assert.False((await primaryCache.TryGetAsync(Template, "front", Ct)).Found);

        Assert.False((await replicaCache.TryGetAsync(Feed, "empty", Ct)).Found);
        await primaryCache.SetAsync(Feed, "empty", null, cancellationToken: Ct);
        await primaryCache.SetAsync(Feed, "latest", "今日消息", cancellationToken: Ct);
        Assert.Equal(new CacheLookup<string?>(true, null), await replicaCache.TryGetAsync(Feed, "empty", Ct));
        await replicaCache.RemoveAsync(Feed, "empty", Ct);
        Assert.False((await primaryCache.TryGetAsync(Feed, "empty", Ct)).Found);
        Assert.Equal("今日消息", await replicaCache.GetOrCreateAsync(Feed, "latest", Ct));

        // 发起旧版加载的请求离开，其余等待者仍要拿到它看到的版本。
        Task<string?> surviving;
        try
        {
            await using (var request = primary.CreateScope())
            {
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                var first = request.ServiceProvider.GetRequiredService<IGroupedObjectCache>()
                    .GetOrCreateAsync(Headline, "front", cancel.Token).AsTask();
                await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
                surviving = primaryCache.GetOrCreateAsync(Headline, "front", Ct).AsTask();
                await cancel.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            }
            source.Edition = "2";
            await replicaCache.SetAsync(Headline, "front", "新版头条", sourceVersion: "2", cancellationToken: Ct);
            await replicaCache.SetAsync(Headline, "front", "迟到的预计算", sourceVersion: "1", cancellationToken: Ct);
            await primaryCache.InvalidateGroupAsync(Feed, Ct);
            Assert.False((await replicaCache.TryGetAsync(Feed, "latest", Ct)).Found);
        }
        finally
        {
            source.Release.TrySetResult();
        }
        Assert.Equal("第1版头条", await surviving.WaitAsync(TimeSpan.FromSeconds(15), Ct));
        Assert.Equal("新版头条", await primaryCache.GetOrCreateAsync(Headline, "front", Ct));
        Assert.Equal(1, source.Loads);

        configuration["ObjectCache:Provider"] = "news.alternate";
        await using var alternateFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={primary.DatabasePath}");
        await using var alternate = await CreateAsync(alternateFactory);
        var alternateCache = alternate.Services.GetRequiredService<IGroupedObjectCache>();
        Assert.False((await alternateCache.TryGetAsync(Headline, "front", Ct)).Found);
        await alternateCache.SetAsync(Headline, "front", "另一个后端", sourceVersion: "2", cancellationToken: Ct);
        Assert.Equal("另一个后端", (await alternateCache.TryGetAsync(Headline, "front", Ct)).Value);
        Assert.Equal("新版头条", (await primaryCache.TryGetAsync(Headline, "front", Ct)).Value);

        Task<TestSite> CreateAsync(SiteFactory factory) => factory.CreateAsync([typeof(NewsPlugin)],
            kernel => kernel.AddShellServices((shell, _) =>
            {
                shell.AddSingleton(source);
                shell.AddKeyedSingleton<IDistributedCache>("news.selected", backend);
                shell.AddKeyedSingleton<IDistributedCache>("news.alternate", alternateBackend);
                shell.AddKeyedSingleton<IDistributedCache>("news.unselected", static (_, _) =>
                    throw new InvalidOperationException("未选的后端不应被创建。"));
            }), null, null, true, Ct, hostServices: services => services.AddSingleton<IConfiguration>(configuration));
    }

    public sealed class NewsPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddObjectCacheGroup<string?, NewsLoader>(Draft);
            services.AddObjectCacheGroup<string?, NewsLoader>(Template);
            services.AddObjectCacheGroup<string?, NewsLoader>(Feed);
            services.AddObjectCacheGroup<string?, NewsLoader>(Headline);
        }
    }

    private sealed class SharedFeedCache() : MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    private sealed class NewsSource
    {
        public volatile string Edition = "1";
        public int Loads;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class NewsLoader(NewsSource source) : IObjectCacheLoader<string?>, IDisposable
    {
        private bool _disposed;

        public async ValueTask<string?> LoadAsync(string key, CancellationToken cancellationToken)
        {
            var edition = source.Edition;
            Interlocked.Increment(ref source.Loads);
            source.Started.TrySetResult();
            await source.Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            ObjectDisposedException.ThrowIf(_disposed, this);
            return $"第{edition}版头条";
        }

        public void Dispose() => _disposed = true;
    }
}
