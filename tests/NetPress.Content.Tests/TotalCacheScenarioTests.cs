using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data.Sqlite;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Plugins.TotalCache;
using NetPress.Rendering;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>经过真实站点的插件配置、请求渲染、内容失效、任务和停用流程。</summary>
public sealed class TotalCacheScenarioTests
{
    private const string Settings = "/api/netpress.total-cache/v1/settings";
    private const string Purge = "/api/netpress.total-cache/v1/purge";
    private const string Article = "/cache-fixture";
    private const string WarmJob = "scenario.total-cache.warm";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 后台配置启用首页和详情_编辑与并发清理失效_任务预热与停用()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(PageCacheProbePlugin), typeof(ScenarioPlugin)], cancellationToken: Ct);
        var control = site.Shell.Services.GetRequiredService<ScenarioControl>();
        var users = await TestUsers.CreateAsync(site, Ct);
        var post = await SeedAsync(site, "缓存原文");

        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var auth = ApiClient.Cookie(login, "np_auth");
        var cookie = ApiClient.Headers(("Cookie", auth));
        var defaults = await ApiClient.GetAsync(site, Settings, headers: cookie, cancellationToken: Ct);
        AssertSettings(defaults, enabled: false, lifetimeSeconds: 3600);

        var desired = new { enabled = true, lifetimeSeconds = 90 };
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "PUT", Settings, desired, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", Purge, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Settings, desired, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", Purge, user: users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Settings, desired, headers: cookie, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", Purge, headers: cookie, cancellationToken: Ct)).StatusCode);

        var first = await PageAsync(Article);
        var second = await PageAsync(Article);
        Assert.NotEqual(RenderMarker(first), RenderMarker(second));
        Assert.Equal(2, RenderCount(factory));

        var csrf = await ApiClient.GetAsync(site, "/api/v1/account/csrf", headers: cookie, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, csrf.StatusCode);
        var admin = ApiClient.Headers(("Cookie", auth + "; " + ApiClient.Cookie(csrf, "np_csrf")),
            ("X-CSRF-Token", ApiClient.Json(csrf).GetProperty("token").GetString()!));
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Settings, new { enabled = true, lifetimeSeconds = 0 }, headers: admin, cancellationToken: Ct)).StatusCode);
        AssertSettings(await ApiClient.SendAsync(site, "PUT", Settings, desired, headers: admin, cancellationToken: Ct), enabled: true, lifetimeSeconds: 90);
        AssertSettings(await ApiClient.GetAsync(site, Settings, headers: cookie, cancellationToken: Ct), enabled: true, lifetimeSeconds: 90);

        var home = await AssertHitAsync("/", "缓存原文");
        var article = await AssertHitAsync(Article, "缓存原文");
        var rendered = RenderCount(factory);
        var signedIn = await PageAsync(Article, cookie);
        var withCookie = await PageAsync(Article, ApiClient.Headers(("Cookie", "scenario=1")));
        var qmBypass = await PageAsync(Article, ApiClient.Headers(("Cookie", "np.query-monitor=1")));
        Assert.Equal(rendered + 3, RenderCount(factory));
        Assert.NotEqual(RenderMarker(article), RenderMarker(signedIn));
        Assert.NotEqual(RenderMarker(article), RenderMarker(withCookie));
        Assert.NotEqual(RenderMarker(article), RenderMarker(qmBypass));
        Assert.Equal(RenderMarker(article), RenderMarker(await PageAsync(Article)));
        Assert.Equal(rendered + 3, RenderCount(factory));

        // 同一 Cookie 组下不同取值必须隔离分区，防止串读不同响应。
        const string ReadCacheEndpoint = "/api/netpress.total-cache/v1/read-cache";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", ReadCacheEndpoint, new
        {
            lifetimeSeconds = 180,
            storage = "memory",
            groups = new[] { new { name = "currency", source = "cookie", patterns = new[] { "currency=(usd|eur)" }, enabled = true, cache = true } },
        }, headers: admin, cancellationToken: Ct)).StatusCode);
        var usd = await PageAsync(Article, ApiClient.Headers(("Cookie", "currency=usd")));
        var eur = await PageAsync(Article, ApiClient.Headers(("Cookie", "currency=eur")));
        Assert.NotEqual(RenderMarker(usd), RenderMarker(eur));
        Assert.Equal(RenderMarker(usd), RenderMarker(await PageAsync(Article, ApiClient.Headers(("Cookie", "currency=usd")))));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", ReadCacheEndpoint,
            new { lifetimeSeconds = 180, storage = "memory", groups = Array.Empty<object>() }, headers: admin, cancellationToken: Ct)).StatusCode);

        var edited = await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{post.Id}", new { title = "缓存新文" }, headers: admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, edited.StatusCode);
        var editedHome = await AssertHitAsync("/", "缓存新文");
        var editedArticle = await AssertHitAsync(Article, "缓存新文");
        Assert.DoesNotContain("缓存原文", editedHome.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("缓存原文", editedArticle.Body, StringComparison.Ordinal);
        Assert.NotEqual(RenderMarker(home), RenderMarker(editedHome));
        Assert.NotEqual(RenderMarker(article), RenderMarker(editedArticle));

        // 先造出一次冷渲染，在它生成候选响应前清理，再完成新世代的请求。
        await PurgeAsync();
        var pause = control.PauseNextRender();
        var inFlight = PageAsync(Article);
        TestResponse current;
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
            await PurgeAsync();
            current = await PageAsync(Article);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }

        var stale = await inFlight;
        Assert.NotEqual(RenderMarker(stale), RenderMarker(current));
        rendered = RenderCount(factory);
        Assert.Equal(RenderMarker(current), RenderMarker(await PageAsync(Article)));
        Assert.Equal(rendered, RenderCount(factory));

        // 真实队列处理器从匿名入口预热。任务入队和成功回写均不得轮换整页世代。
        await PurgeAsync();
        control.Request = token => site.SendAsync(Article, token);
        rendered = RenderCount(factory);
        await using (var scope = site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var job = await queue.EnqueueAsync(WarmJob, cancellationToken: Ct);
            Assert.Equal(JobStatus.Pending, job.Status);
            var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
            Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
            var completed = await queue.GetAsync(job.Id, Ct);
            Assert.NotNull(completed);
            Assert.Equal(JobStatus.Succeeded, completed.Status);
            Assert.NotNull(completed.CompletedAt);
        }

        Assert.NotNull(control.WarmedResponse);
        Assert.Equal(rendered + 1, RenderCount(factory));
        Assert.Equal(RenderMarker(control.WarmedResponse), RenderMarker(await PageAsync(Article)));
        Assert.Equal(rendered + 1, RenderCount(factory));

        // 延迟背景先注入后再执行 HTML/内联压缩，一次解析即可压缩完整文档。
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/netpress.total-cache/v1/assets",
            new { minifyEnabled = true, minifyHtml = true, minifyInlineCss = true, minifyInlineJavaScript = true }, headers: admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/netpress.total-cache/v1/delivery",
            new { lazyBackgrounds = true }, headers: admin, cancellationToken: Ct)).StatusCode);
        var minifiedWithLazy = await PageAsync(Article);
        Assert.Contains("data-np-deferred-background", minifiedWithLazy.Body, StringComparison.Ordinal);
        Assert.Contains("lazy-background.js", minifiedWithLazy.Body, StringComparison.Ordinal);
        Assert.Contains("<span>lazy</span>", minifiedWithLazy.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<span>  lazy  </span>", minifiedWithLazy.Body, StringComparison.Ordinal);

        AssertSettings(await ApiClient.SendAsync(site, "PUT", Settings, new { enabled = false, lifetimeSeconds = 90 }, headers: admin, cancellationToken: Ct), enabled: false, lifetimeSeconds: 90);
        Assert.NotEqual(RenderMarker(await PageAsync(Article)), RenderMarker(await PageAsync(Article)));
        var reload = await site.ReloadAsync([typeof(PostsPlugin), typeof(PageCacheProbePlugin)], Ct);
        Assert.True(reload.Succeeded, reload.Error?.Message);
        await reload.Retirement!;
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, Settings, cancellationToken: Ct)).StatusCode);
        var uncached = await PageAsync(Article);
        Assert.Contains("缓存新文", uncached.Body, StringComparison.Ordinal);
        Assert.NotEqual(RenderMarker(uncached), RenderMarker(await PageAsync(Article)));

        async Task<TestResponse> PageAsync(string path, IReadOnlyDictionary<string, string>? headers = null)
        {
            var response = await ApiClient.GetAsync(site, path, headers: headers, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return response;
        }

        async Task<TestResponse> AssertHitAsync(string path, string title)
        {
            var before = RenderCount(factory);
            var miss = await PageAsync(path);
            Assert.Contains(title, miss.Body, StringComparison.Ordinal);
            Assert.Equal(before + 1, RenderCount(factory));
            var hit = await PageAsync(path);
            Assert.Equal(RenderMarker(miss), RenderMarker(hit));
            Assert.Equal(before + 1, RenderCount(factory));
            return miss;
        }

        async Task PurgeAsync() => Assert.Equal(StatusCodes.Status204NoContent,
            (await ApiClient.SendAsync(site, "POST", Purge, headers: admin, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 共用存储可跨同站Shell命中并隔离不同站点()
    {
        var cache = new SharedPageStore();
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(PageCacheProbePlugin)];
        await using var firstFactory = new SiteFactory();
        await using var first = await CreateAsync(firstFactory);
        var firstUsers = await TestUsers.CreateAsync(first, Ct);
        var firstPost = await SeedAsync(first, "甲站夹具");
        await EnableAsync(first, firstUsers);

        await using var siblingFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={first.DatabasePath}");
        await using var sibling = await CreateAsync(siblingFactory);
        Assert.Equal(first.Shell.Descriptor.Version, sibling.Shell.Descriptor.Version);
        var firstPage = await first.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, firstPage.StatusCode);
        var siblingPage = await sibling.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, siblingPage.StatusCode);
        Assert.Equal(RenderMarker(firstPage), RenderMarker(siblingPage));
        Assert.Equal(1, RenderCount(firstFactory));
        Assert.Equal(0, RenderCount(siblingFactory));

        await using var otherFactory = new SiteFactory();
        await using var other = await CreateAsync(otherFactory);
        var otherUsers = await TestUsers.CreateAsync(other, Ct);
        var otherPost = await SeedAsync(other, "乙站夹具");
        Assert.Equal(firstPost.Id, otherPost.Id);
        Assert.Equal(firstPost.Version, otherPost.Version);
        await EnableAsync(other, otherUsers);
        var otherPage = await other.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, otherPage.StatusCode);
        Assert.Contains("乙站夹具", otherPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("甲站夹具", otherPage.Body, StringComparison.Ordinal);
        Assert.NotEqual(RenderMarker(firstPage), RenderMarker(otherPage));
        Assert.Equal(RenderMarker(otherPage), RenderMarker(await other.SendAsync(Article, Ct)));
        Assert.Equal(1, RenderCount(otherFactory));
        Assert.Equal(2, cache.Count);

        Task<TestSite> CreateAsync(SiteFactory factory) => factory.CreateAsync(plugins, null, null, null, true, Ct,
            hostServices: services => services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(
                (shell, _) => shell.AddSingleton<IOutputCacheStore>(cache))));

        static async Task EnableAsync(TestSite site, TestUsers users) => AssertSettings(
            await ApiClient.SendAsync(site, "PUT", Settings, new { enabled = true, lifetimeSeconds = 90 }, users.Admin, cancellationToken: Ct),
            enabled: true, lifetimeSeconds: 90);
    }

    [Fact]
    public async Task 磁盘缓存跨Shell命中_清理和路径规则即时生效()
    {
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(PageCacheProbePlugin)];
        await using var factory = new SiteFactory();
        var disk = Path.Combine(factory.Uploads, "page-output");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Caching:Pages:DiskPath"] = disk,
        }).Build();
        await using var first = await factory.CreateAsync(plugins, null, null, null, true, Ct, configuration: configuration);
        var users = await TestUsers.CreateAsync(first, Ct);
        _ = await SeedAsync(first, "磁盘夹具");
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(first, "PUT", Settings,
            new { enabled = true, lifetimeSeconds = 120, storage = "redis" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(first, "PUT", Settings,
            new { enabled = true, lifetimeSeconds = 120, excludedPaths = new[] { "//invalid" } }, users.Admin, cancellationToken: Ct)).StatusCode);
        await SetRulesAsync([]);

        await using var sibling = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={first.DatabasePath}");
        await using var second = await sibling.CreateAsync(plugins, null, null, null, true, Ct, configuration: configuration);
        var miss = await first.SendAsync(Article, Ct);
        Assert.Equal(StatusCodes.Status200OK, miss.StatusCode);
        Assert.Single(Directory.EnumerateFiles(disk, "*.entry", SearchOption.AllDirectories));
        Assert.Equal(RenderMarker(miss), RenderMarker(await second.SendAsync(Article, Ct)));
        Assert.Equal(0, RenderCount(sibling));

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(first, "POST", Purge,
            user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Empty(Directory.EnumerateFiles(disk, "*.entry", SearchOption.AllDirectories));
        var regenerated = RenderMarker(await second.SendAsync(Article, Ct));
        Assert.NotEqual(RenderMarker(miss), regenerated);
        Assert.Equal(regenerated, RenderMarker(await first.SendAsync(Article, Ct)));

        await SetRulesAsync([Article + "/*"]);
        var excluded = RenderMarker(await second.SendAsync(Article, Ct));
        Assert.NotEqual(excluded, RenderMarker(await second.SendAsync(Article, Ct)));
        await SetRulesAsync([Article]);
        Assert.NotEqual(RenderMarker(await second.SendAsync(Article + "/", Ct)), RenderMarker(await second.SendAsync(Article + "/", Ct)));
        var home = RenderMarker(await second.SendAsync("/", Ct));
        Assert.Equal(home, RenderMarker(await first.SendAsync("/", Ct)));

        // 磁盘输出缓存支持超过 512 KB 的媒体与资源派生表示，并可跨 Shell 命中与按标签驱逐。
        var largePayload = new byte[600 * 1024];
        largePayload[0] = 42;
        largePayload[^1] = 99;
        var secondDisk = second.Shell.Services.GetRequiredKeyedService<IOutputCacheStore>("disk");
        var firstDisk = first.Shell.Services.GetRequiredKeyedService<IOutputCacheStore>("disk");
        await secondDisk.SetAsync("large-asset-entry", largePayload, ["large-tag"], TimeSpan.FromMinutes(5), Ct);
        var cachedLarge = await firstDisk.GetAsync("large-asset-entry", Ct);
        Assert.NotNull(cachedLarge);
        Assert.Equal(largePayload, cachedLarge);
        await firstDisk.EvictByTagAsync("large-tag", Ct);
        Assert.Null(await secondDisk.GetAsync("large-asset-entry", Ct));

        async Task SetRulesAsync(string[] excludedPaths)
        {
            var saved = await ApiClient.SendAsync(first, "PUT", Settings,
                new { enabled = true, lifetimeSeconds = 120, storage = "disk", excludedPaths }, users.Admin, cancellationToken: Ct);
            AssertSettings(saved, enabled: true, lifetimeSeconds: 120);
            Assert.Equal("disk", ApiClient.Json(saved).GetProperty("storage").GetString());
        }
    }

    private static async Task<Content> SeedAsync(TestSite site, string title)
    {
        await using var scope = site.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
        {
            Slug = "cache-fixture",
            Title = title,
            Body = BlockTree.FromText("缓存正文"),
            Status = ContentStatus.Published,
        }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        return Assert.IsType<Content>(saved.Content);
    }

    private static void AssertSettings(TestResponse response, bool enabled, int lifetimeSeconds)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var json = ApiClient.Json(response);
        Assert.Equal(enabled, json.GetProperty("enabled").GetBoolean());
        Assert.Equal(lifetimeSeconds, json.GetProperty("lifetimeSeconds").GetInt32());
        Assert.True(json.GetProperty("canConfigure").GetBoolean());
        Assert.True(json.GetProperty("canPurge").GetBoolean());
    }

    private static int RenderCount(SiteFactory factory) => factory.Recorder.Events.Count(static item => item == "page-render");

    private static string RenderMarker(TestResponse response)
    {
        const string prefix = "<meta name=\"cache-render\" content=\"";
        var start = response.Body.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(start >= 0, "页面必须含实际渲染标记。");
        start += prefix.Length;
        return response.Body[start..response.Body.IndexOf('"', start)];
    }

    /// <summary>登记可暂停的真实渲染与经过站点请求入口的预热处理器。</summary>
    public sealed class ScenarioPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton<ScenarioControl>();

        public override void Configure(IShellBuilder shell)
        {
            shell.Hooks.FilterAsync(RenderHooks.Head, static async (html, _, context) =>
            {
                var pause = context.Services.GetRequiredService<ScenarioControl>().TakePause();
                if (pause is not null)
                {
                    pause.Entered.TrySetResult();
                    await pause.Resume.Task.WaitAsync(context.CancellationToken);
                }

                return html;
            }, id: "pause-render");
            shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, _) =>
                ValueTask.FromResult(new Html(html.Value + "<div style=\"background-image:url('/bg.jpg')\">   <span>  lazy  </span>   </div>")), id: "lazy-sample");
            shell.Jobs.AddRecurring<WarmPageJob>(WarmJob, "*/5 * * * *");
        }
    }

    /// <summary>保存单次渲染会合点与任务发起的匿名响应。</summary>
    public sealed class ScenarioControl
    {
        private RenderPause? _pause;

        internal Func<CancellationToken, Task<TestResponse>>? Request { get; set; }

        internal TestResponse? WarmedResponse { get; set; }

        internal RenderPause PauseNextRender()
        {
            var pause = new RenderPause();
            Interlocked.Exchange(ref _pause, pause);
            return pause;
        }

        internal RenderPause? TakePause() => Interlocked.Exchange(ref _pause, null);
    }

    internal sealed class RenderPause
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>用实际匿名请求回填页面缓存。</summary>
    public sealed class WarmPageJob(ScenarioControl control) : IJob
    {
        public async Task RunAsync(JobContext context)
        {
            var request = control.Request ?? throw new InvalidOperationException("缺少预热请求。");
            var response = await request(context.CancellationToken);
            if (response.StatusCode != StatusCodes.Status200OK)
                throw new InvalidOperationException($"预热请求返回 {response.StatusCode}。");

            control.WarmedResponse = response;
        }
    }

    private sealed class SharedPageStore : IOutputCacheStore
    {
        private readonly ConcurrentDictionary<string, (byte[] Value, string[] Tags)> _entries = new(StringComparer.Ordinal);

        internal int Count => _entries.Count;

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_entries.TryGetValue(key, out var entry) ? entry.Value : null);

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            _entries[key] = (value, tags ?? []);
            return ValueTask.CompletedTask;
        }

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
        {
            foreach (var entry in _entries)
            {
                if (entry.Value.Tags.Contains(tag, StringComparer.Ordinal))
                    _entries.TryRemove(entry.Key, out _);
            }

            return ValueTask.CompletedTask;
        }
    }
}
