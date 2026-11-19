using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Caching;
using NetPress.Data.Sqlite;
using NetPress.Jobs;
using NetPress.Modules.Posts;
using NetPress.Plugins.TotalCache;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>管理员调整整站对象清理计划，两台工作节点按站点时区执行，并在后端写入结果不明时恢复。</summary>
public sealed class TotalCacheObjectPurgeScheduleTests
{
    private const string Api = "/api/netpress.total-cache/v1";
    private const string Provider = "test.catalogue-redis";
    private const string JobType = "total-cache.object-purge";
    private static readonly ObjectCacheGroup<int> Catalogue = new("market", "catalogue", ObjectCacheScope.SiteShared, TimeSpan.FromHours(2));
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员调整清理时刻后_双节点按新计划续排且重试和重放保留已回填目录()
    {
        var backend = new CatalogueCache();
        var source = new CatalogueSource();
        var deployment = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ObjectCache:Provider"] = Provider,
        }).Build();
        await using var firstFactory = new SiteFactory();
        await using var first = await OpenAsync(firstFactory);
        var users = await TestUsers.CreateAsync(first, Ct);
        const string zone = "Asia/Kolkata";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(first, "PUT", "/api/v1/settings/site",
            new { timeZone = zone }, users.Admin, cancellationToken: Ct)).StatusCode);
        await using var secondFactory = new SiteFactory(new SqliteDatabaseProvider(), $"Data Source={first.DatabasePath}");
        await using var second = await OpenAsync(secondFactory);
        await using var scope = second.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
        var firstWorker = first.Shell.Services.GetRequiredService<IJobRunner>();
        var secondWorker = second.Shell.Services.GetRequiredService<IJobRunner>();
        var midnightUtc = firstFactory.Fixture.Clock.GetUtcNow(); // 当地 05:30。

        var legacy = JsonSerializer.SerializeToElement(new { enabled = true, lifetimeSeconds = 7200, nonPersistentGroups = Array.Empty<string>() });
        await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync("netpress.total-cache.object-cache", legacy, "netpress.total-cache", Ct);
        var defaults = await ViewAsync();
        var schedule = defaults.GetProperty("purgeSchedule");
        Assert.False(schedule.GetProperty("enabled").GetBoolean());
        Assert.Equal("00:00", schedule.GetProperty("time").GetString());
        Assert.Equal("daily", schedule.GetProperty("interval").GetString());
        Assert.Equal(zone, defaults.GetProperty("timeZone").GetString());
        Assert.Equal(JsonValueKind.Null, defaults.GetProperty("nextPurgeAt").ValueKind);
        Assert.Empty(await PendingAsync());

        // 今日 05:00 已过。相同设置再次保存后，另一个节点仍看到同一条明日作业。
        await SaveScheduleAsync(true, "05:00", "weekly");
        var tomorrow = Assert.Single(await PendingAsync());
        Assert.Equal(midnightUtc.AddHours(23.5), tomorrow.RunAt);
        await SaveScheduleAsync(true, "05:00", "weekly");
        Assert.Equal(tomorrow.Id, Assert.Single(await PendingAsync()).Id);
        Assert.Equal(tomorrow.RunAt, (await ViewAsync()).GetProperty("nextPurgeAt").GetDateTimeOffset());

        await SaveScheduleAsync(true, "06:00", "twicedaily");
        var cancelled = Assert.Single(await PendingAsync());
        Assert.NotEqual(tomorrow.Id, cancelled.Id);
        Assert.Equal(midnightUtc.AddMinutes(30), cancelled.RunAt);
        await SaveScheduleAsync(false, "06:00", "twicedaily");
        Assert.Empty(await PendingAsync());
        Assert.Equal(JsonValueKind.Null, (await ViewAsync()).GetProperty("nextPurgeAt").ValueKind);
        await SaveScheduleAsync(true, "06:30", "hourly");
        var beforeStop = Assert.Single(await PendingAsync());
        await SaveAsync(new { enabled = false });
        Assert.Empty(await PendingAsync());
        await SaveAsync(new { enabled = true });
        var active = Assert.Single(await PendingAsync());
        Assert.NotEqual(beforeStop.Id, active.Id);
        Assert.Equal(midnightUtc.AddHours(1), active.RunAt);

        // 模拟旧工作者在撤销后送达原负载。即便当时已重开计划，旧轮也不能清理或另开一条续排链。
        await using (var request = first.CreateScope())
            await request.ServiceProvider.GetRequiredService<IGroupedObjectCache>().SetAsync(Catalogue, "prices", 42, cancellationToken: Ct);
        AdvanceTo(cancelled.RunAt);
        var stale = await queue.EnqueueJsonAsync(cancelled.Type, cancelled.Payload, cancellationToken: Ct);
        await secondWorker.RunPendingAsync(cancellationToken: Ct);
        Assert.Equal(JobStatus.Succeeded, (await GetJobAsync(stale.Id)).Status);
        Assert.Equal(42, await ReadCatalogueAsync(second));
        Assert.Equal(active.Id, Assert.Single(await PendingAsync()).Id);

        AdvanceTo(active.RunAt.AddMinutes(4)); // 工作者晚醒，续排仍从计划时刻算起。
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(first, "PUT", Api + "/settings",
            new { enabled = true, lifetimeSeconds = 600 }, users.Admin, cancellationToken: Ct)).StatusCode);
        var renders = await HomeRendersAsync();
        Assert.Equal(renders, await HomeRendersAsync());

        // A 正在写入，B 同时领取；只有 A 得到本轮。第一次模拟断线前写入失败。
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.BeforeWrite = async token =>
        {
            writing.TrySetResult();
            await release.Task.WaitAsync(Timeout, token);
            throw new IOException("模拟 Redis 连接断开，版本尚未写入");
        };
        var racing = firstWorker.RunPendingAsync(cancellationToken: Ct);
        try
        {
            await writing.Task.WaitAsync(Timeout, Ct);
            Assert.Equal(JobStatus.Running, (await GetJobAsync(active.Id)).Status);
            Assert.Equal(0, await secondWorker.RunPendingAsync(cancellationToken: Ct));
        }
        finally
        {
            release.TrySetResult();
            await racing.WaitAsync(Timeout, Ct);
        }
        backend.BeforeWrite = null;
        var failed = await GetJobAsync(active.Id);
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.True(failed.RunAt > firstFactory.Fixture.Clock.GetUtcNow());
        Assert.Equal(42, await ReadCatalogueAsync(second));

        // 第二次写入已生效，Redis 的成功应答丢失。期间读者回填的价格须经历自动重试和手工重放。
        AdvanceTo(failed.RunAt);
        backend.LoseReply = true;
        await secondWorker.RunPendingAsync(cancellationToken: Ct);
        backend.LoseReply = false;
        var unacknowledged = await GetJobAsync(active.Id);
        Assert.Equal(JobStatus.Failed, unacknowledged.Status);
        Assert.Equal(2, unacknowledged.Attempts);
        backend.DataWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Equal(1, await ReadCatalogueAsync(first));
        await backend.DataWritten.Task.WaitAsync(Timeout, Ct);
        Assert.Equal(1, await ReadCatalogueAsync(second));

        AdvanceTo(unacknowledged.RunAt);
        await firstWorker.RunPendingAsync(cancellationToken: Ct);
        var completed = await GetJobAsync(active.Id);
        Assert.Equal(JobStatus.Succeeded, completed.Status);
        Assert.Equal(3, completed.Attempts);
        var next = Assert.Single(await PendingAsync());
        Assert.Equal(active.RunAt.AddHours(1), next.RunAt);
        Assert.Equal(1, await ReadCatalogueAsync(first));
        Assert.Equal(active.Id, (await queue.RetryAsync(active.Id, Ct))?.Id);
        await secondWorker.RunPendingAsync(cancellationToken: Ct);
        Assert.Equal(JobStatus.Succeeded, (await GetJobAsync(active.Id)).Status);
        Assert.Equal(next.Id, Assert.Single(await PendingAsync()).Id);
        Assert.Equal(next.RunAt, (await ViewAsync()).GetProperty("nextPurgeAt").GetDateTimeOffset());
        Assert.Equal(1, await ReadCatalogueAsync(second));
        Assert.Equal(renders, await HomeRendersAsync());

        Task<TestSite> OpenAsync(SiteFactory factory) => factory.CreateAsync(
            [typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(CataloguePlugin), typeof(PageCacheProbePlugin)],
            kernel => kernel.AddShellServices((services, _) =>
            {
                services.AddSingleton(source);
                services.AddKeyedSingleton<IDistributedCache>(Provider, backend);
            }), null, null, true, Ct, hostServices: services => services.AddSingleton<IConfiguration>(deployment));

        async Task<JsonElement> ViewAsync()
        {
            var response = await ApiClient.GetAsync(second, Api + "/object-cache", users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return ApiClient.Json(response);
        }

        async Task SaveAsync(object body) => Assert.Equal(StatusCodes.Status200OK,
            (await ApiClient.SendAsync(first, "PUT", Api + "/object-cache", body, users.Admin, cancellationToken: Ct)).StatusCode);

        Task SaveScheduleAsync(bool enabled, string time, string interval) =>
            SaveAsync(new { enabled = true, purgeSchedule = new { enabled, time, interval } });

        async Task<IReadOnlyList<Job>> PendingAsync() =>
            (await queue.QueryAsync(new JobQuery { Type = JobType, Statuses = [JobStatus.Pending] }, Ct)).Items;

        async Task<Job> GetJobAsync(long id) => Assert.IsType<Job>(await queue.GetAsync(id, Ct));

        void AdvanceTo(DateTimeOffset at)
        {
            firstFactory.Fixture.Clock.Advance(at - firstFactory.Fixture.Clock.GetUtcNow());
            secondFactory.Fixture.Clock.Advance(at - secondFactory.Fixture.Clock.GetUtcNow());
        }

        async Task<int> HomeRendersAsync()
        {
            Assert.Equal(StatusCodes.Status200OK, (await first.SendAsync("/", Ct)).StatusCode);
            var count = firstFactory.Recorder.Events.Count(static e => e == "page-render");
            Assert.True(count > 0);
            return count;
        }
    }

    private static async Task<int> ReadCatalogueAsync(TestSite site)
    {
        await using var request = site.CreateScope();
        return await request.ServiceProvider.GetRequiredService<IGroupedObjectCache>().GetOrCreateAsync(Catalogue, "prices", Ct);
    }

    public sealed class CataloguePlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddObjectCacheGroup<int, CatalogueLoader>(Catalogue);
    }

    private sealed class CatalogueSource
    {
        private int _reads;
        public int Read() => Interlocked.Increment(ref _reads);
    }

    private sealed class CatalogueLoader(CatalogueSource source) : IObjectCacheLoader<int>
    {
        public ValueTask<int> LoadAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult(source.Read());
    }

    private sealed class CatalogueCache() : MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), IDistributedCache
    {
        public Func<CancellationToken, Task>? BeforeWrite { get; set; }
        public bool LoseReply { get; set; }
        public TaskCompletionSource? DataWritten { get; set; }

        async Task IDistributedCache.SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token)
        {
            if (options.AbsoluteExpirationRelativeToNow.HasValue)
            {
                await base.SetAsync(key, value, options, token);
                DataWritten?.TrySetResult();
                return;
            }
            if (BeforeWrite is { } before)
                await before(token);
            await base.SetAsync(key, value, options, token);
            if (LoseReply)
                throw new IOException("模拟 Redis 版本已写入，应答丢失");
        }
    }
}
