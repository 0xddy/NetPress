using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Caching;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Mail;
using NetPress.Modules.Posts;
using NetPress.Search;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 登记一个带负载的任务（负载说失败就抛）与一个 5 分钟一次的周期任务；活动类型带「仅会员」与「名额」两个可索引字段；
/// 表达式钩子：非会员看不到仅会员的活动（<c>WhereField</c> 占位），标题含「秘密」的内容谁都看不到（普通 LINQ）。
/// </summary>
public sealed class JobsPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Jobs.Add<PingHandler, Ping>("acme.ping", maxAttempts: 2);
        shell.Jobs.AddRecurring<TickJob>("acme.tick", "*/5 * * * *");
        shell.ContentTypes.Add("event", t => t
            .Label("活动")
            .Supports(ContentFeature.Title)
            .Public("/events/{slug}")
            .Fields(f => f
                .Boolean("members_only", "仅会员", indexed: true, defaultValue: false)
                .Integer("capacity", "名额", indexed: true)));
        shell.Taxonomies.Add("event-region", t => t
            .Label("活动地区")
            .Public("event-region")
            .For("event")
            .Fields(f => f.Integer("rank", "排序权重", indexed: true)));
        shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, e) =>
            e.Query.Types.Contains("event", StringComparer.Ordinal) && !e.User.IsInRole("member") ? rows.WhereField("members_only", FieldOp.NotEqual, true) : rows, id: "members-only");
        shell.Hooks.Filter(ContentQueryHooks.Expression, static (rows, _) => rows.Where(r => !r.Title.Contains("秘密")), id: "no-secrets");
    }
}

public sealed record Ping(string Message, bool Fail = false);

public sealed class PingHandler(Recorder recorder) : IJobHandler<Ping>
{
    public Task HandleAsync(Ping payload, JobContext context)
    {
        recorder.Add($"ping:{payload.Message}:{context.Attempt}");
        if (payload.Fail)
        {
            throw new InvalidOperationException("故意失败");
        }

        return Task.CompletedTask;
    }
}

public sealed class TickJob(Recorder recorder) : IJob
{
    public Task RunAsync(JobContext context)
    {
        recorder.Add("tick:" + context.Job.UniqueKey);
        return Task.CompletedTask;
    }
}

/// <summary>任务队列：周期任务按 Cron 调度、核心任务（定时发布 / 回收站清理 / 索引回填）、登记入队执行重试与死信；租约回收与插件任务失败的熔断。</summary>
public sealed class JobQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 周期调度核心任务与登记入队重试死信()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(JobsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        var clock = factory.Fixture.Clock;   // 2026-01-01T00:00:00Z
        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        var registry = site.Shell.Registries.Get<IJobRegistry>();

        // —— 步骤：周期任务按 Cron 调度，同一时点只入一次，工作者跑一轮 ——
        // 00:00：每分钟的定时发布、每 5 分钟的 tick 到点；凌晨 3 点的回收站清理不到点
        Assert.Equal(2, await runner.ScheduleDueAsync(Ct));
        Assert.Equal(0, await runner.ScheduleDueAsync(Ct));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await runner.ScheduleDueAsync(Ct));
        Assert.Equal(3, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(["tick:recurring:acme.tick:202601010000"], factory.Recorder.Events);
        await using (var scope = site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var all = await queue.QueryAsync(new JobQuery(), Ct);
            Assert.Equal(3, all.Total);
            Assert.All(all.Items, static j => Assert.Equal(JobStatus.Succeeded, j.Status));
            Assert.Equal(["recurring:content.publish-scheduled:202601010001", "recurring:acme.tick:202601010000", "recurring:content.publish-scheduled:202601010000"], all.Items.Select(static j => j.UniqueKey));

            // 错过的时点只补最近一个：往前跳 30 分钟，每分钟的任务只入一个
            clock.Advance(TimeSpan.FromMinutes(30));
            Assert.Equal(2, await runner.ScheduleDueAsync(Ct));
            Assert.Equal(2, (await queue.CountsAsync(Ct))[JobStatus.Pending]);
        }

        // 宿主工作者的一轮：进入当前 Shell，先调度再执行
        var worker = new JobsWorker(site.ShellHost, new JobsOptions { BatchSize = 10 }, clock, NullLogger<JobsWorker>.Instance);
        Assert.Equal(2, await worker.TickAsync(Ct));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(2, await worker.TickAsync(Ct));
        Assert.Equal("tick:recurring:acme.tick:202601010035", factory.Recorder.Events[^1]);

        // —— 步骤：定时发布、回收站清理与字段索引回填 ——
        Content scheduled;
        Content trashed;
        Content eventItem;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            scheduled = (await contents.SaveAsync(new ContentDraft("post") { Title = "定时", Status = ContentStatus.Scheduled, PublishedAt = clock.GetUtcNow().AddMinutes(10) }, Ct)).Content!;
            trashed = (await contents.SaveAsync(new ContentDraft("post") { Title = "旧", Status = ContentStatus.Trashed }, Ct)).Content!;
            eventItem = (await contents.SaveAsync(new ContentDraft("event") { Title = "活动", Status = ContentStatus.Published, Fields = FieldTypeTests.Fields(("members_only", "false"), ("capacity", "30")) }, Ct)).Content!;
        }

        factory.Recorder.Clear();
        async Task RunCoreAsync(string type, object? payload = null)
        {
            await using var scope = site.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            // 负载按运行时类型校验与序列化：传 object 也行
            _ = payload is null ? await queue.EnqueueAsync(type, cancellationToken: Ct) : await queue.EnqueueAsync(type, payload, cancellationToken: Ct);
            Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        }

        // 没到点：不发布
        await RunCoreAsync(CoreJobs.PublishScheduled);
        Assert.Empty(factory.Recorder.Events);
        clock.Advance(TimeSpan.FromMinutes(10));
        await RunCoreAsync(CoreJobs.PublishScheduled);
        Assert.Equal(["saved:post/定时:update", "status:scheduled>published", "published:定时"], factory.Recorder.Events);
        await using (var scope = site.CreateScope())
        {
            var published = (await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(scheduled.Id, Ct))!;
            Assert.Equal(ContentStatus.Published, published.Status);
            Assert.Equal(scheduled.PublishedAt, published.PublishedAt);
        }

        // 回收站：30 天内不清；31 天后清掉旧的，新进回收站的和清理中途刚被恢复的留下
        factory.Recorder.Clear();
        await RunCoreAsync(CoreJobs.CleanupTrash);
        Assert.Empty(factory.Recorder.Events);
        Content restoredMidCleanup;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            restoredMidCleanup = (await contents.SaveAsync(new ContentDraft("post") { Title = "将恢复", Status = ContentStatus.Trashed }, Ct)).Content!;
        }
        clock.Advance(TimeSpan.FromDays(31));
        long fresh;
        await using (var scope = site.CreateScope())
        {
            fresh = (await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post") { Title = "新丢", Status = ContentStatus.Trashed }, Ct)).Content!.Id;
            // 把「将恢复」先改为草稿后，即便在查询前恢复也保留；再单独造一条回收站文章用于验证版本并发保护（DeleteVersionAsync）
            Assert.False((await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(restoredMidCleanup.ToDraft() with { Status = ContentStatus.Draft }, Ct)).Vetoed);
        }

        factory.Recorder.Clear();
        await RunCoreAsync(CoreJobs.CleanupTrash);
        Assert.Equal([$"deleted:{trashed.Id}"], factory.Recorder.Events);
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.Null(await contents.GetAsync(trashed.Id, Ct));
            Assert.NotNull(await contents.GetAsync(fresh, Ct));
            Assert.Equal(ContentStatus.Draft, (await contents.GetAsync(restoredMidCleanup.Id, Ct))!.Status);
        }

        // 字段索引回填：把索引行删光，按字段查不到；回填后查得到
        var byField = ContentQuery.For("event").WithStatus(ContentStatus.Published).WhereField("capacity", FieldOp.GreaterOrEqual, 10) with { NoCache = true };
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Equal(2, await db.ContentFieldIndex.Where(i => i.ContentId == eventItem.Id).ExecuteDeleteAsync(Ct));
            Assert.Equal(0, (await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(byField, Ct)).Total);
        }

        await RunCoreAsync(CoreJobs.ReindexFields, new ReindexFields("event"));
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Equal(2, await db.ContentFieldIndex.CountAsync(i => i.ContentId == eventItem.Id, Ct));
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(byField, Ct)).Total);
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IContentIndexer>().ReindexAsync("event", Ct));
            await Assert.ThrowsAsync<ContentException>(() => scope.ServiceProvider.GetRequiredService<IContentIndexer>().ReindexAsync("nope", Ct));
        }

        // 术语字段索引回填任务：删除索引行后查不到，执行 term.reindex-fields 任务后恢复
        Term regionTerm;
        var byTermField = TermQuery.For("event-region").WhereField("rank", FieldOp.GreaterOrEqual, 5);
        await using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            regionTerm = (await terms.SaveAsync(new TermDraft("event-region") { Name = "华东", Slug = "east", Fields = FieldTypeTests.Fields(("rank", "10")) }, Ct)).Term!;
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Equal(1, await db.TermFieldIndex.Where(i => i.TermId == regionTerm.Id).ExecuteDeleteAsync(Ct));
            Assert.Equal(0, (await terms.QueryAsync(byTermField, Ct)).Total);
        }

        await RunCoreAsync(CoreJobs.ReindexTermFields, new ReindexTermFields("event-region"));
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Equal(1, await db.TermFieldIndex.CountAsync(i => i.TermId == regionTerm.Id, Ct));
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<ITermStore>().QueryAsync(byTermField, Ct)).Total);
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ITermIndexer>().ReindexAsync("event-region", Ct));
            await Assert.ThrowsAsync<ContentException>(() => scope.ServiceProvider.GetRequiredService<ITermIndexer>().ReindexAsync("nope", Ct));
        }

        // —— 步骤：任务登记、入队、执行、重试与死信 ——
        var start = clock.GetUtcNow();
        Assert.Equal([CoreJobs.PublishScheduled, CoreJobs.CleanupTrash, CoreJobs.Prune, CoreJobs.ReindexFields, CoreJobs.ReindexTermFields, SearchJobs.Index, SearchJobs.Delete, SearchJobs.Rebuild, Media.MediaJobs.Regenerate, MailJobs.Send, "oauth.prune", "acme.ping", "acme.tick"], registry.All.Select(static d => d.Type));
        Assert.Equal(RegistrySet.CorePluginId, registry.Find(CoreJobs.PublishScheduled)!.PluginId);
        var oauthPrune = registry.Find("oauth.prune");
        Assert.NotNull(oauthPrune);
        Assert.Equal(RegistrySet.CorePluginId, oauthPrune.PluginId);
        Assert.True(oauthPrune.IsRecurring);
        Assert.Equal("20 3 * * *", oauthPrune.Cron);
        Assert.NotEqual(RegistrySet.CorePluginId, registry.Find("acme.ping")!.PluginId);
        Assert.True(registry.Find("acme.tick")!.IsRecurring);
        Assert.Throws<InvalidOperationException>(() => registry.AddRecurring<TickJob>("acme.late", "* * * * *"));
        Assert.False(JobRegistry.IsValidType("Bad Name"));
        var loose = new JobRegistry();
        Assert.Throws<ArgumentException>(() => loose.AddRecurring<TickJob>("acme.bad-cron", "every minute"));
        loose.AddRecurring<TickJob>("acme.once", "0 0 * * *");
        Assert.Throws<InvalidOperationException>(() => loose.AddRecurring<TickJob>("acme.once", "0 0 * * *"));

        Job ok;
        Job bad;
        Job later;
        await using (var scope = site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            ok = await queue.EnqueueAsync("acme.ping", new Ping("你好"), cancellationToken: Ct);
            bad = await queue.EnqueueAsync("acme.ping", new Ping("坏", Fail: true), new JobEnqueueOptions { UniqueKey = "bad" }, Ct);
            var duplicate = await queue.EnqueueAsync("acme.ping", new Ping("坏 2", Fail: true), new JobEnqueueOptions { UniqueKey = "bad" }, Ct);
            later = await queue.EnqueueAsync("acme.ping", new Ping("晚"), new JobEnqueueOptions { RunAt = start.AddHours(1) }, Ct);
            Assert.Equal(bad.Id, duplicate.Id);
            Assert.Equal(JobStatus.Pending, ok.Status);
            Assert.Equal(2, ok.MaxAttempts);
            Assert.Equal(start, ok.RunAt);
            Assert.Equal("你好", ok.Payload.GetProperty("message").GetString());
            await Assert.ThrowsAsync<ArgumentException>(() => queue.EnqueueAsync("acme.nope", new Ping("x"), cancellationToken: Ct));
            await Assert.ThrowsAsync<ArgumentException>(() => queue.EnqueueAsync("acme.ping", "不是 Ping", cancellationToken: Ct));
            await Assert.ThrowsAsync<ArgumentException>(() => queue.EnqueueAsync("acme.ping", cancellationToken: Ct));
            await Assert.ThrowsAsync<ArgumentException>(() => queue.EnqueueAsync("acme.tick", new Ping("x"), cancellationToken: Ct));
            Assert.Equal(3, (await queue.CountsAsync(Ct))[JobStatus.Pending]);
        }

        // 到点的两个执行：一个成功，一个失败后按退避（30 秒）排下次
        factory.Recorder.Clear();
        Assert.Equal(2, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(["ping:你好:1", "ping:坏:1"], factory.Recorder.Events);
        await using (var scope = site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var done = (await queue.GetAsync(ok.Id, Ct))!;
            Assert.Equal(JobStatus.Succeeded, done.Status);
            Assert.Equal(1, done.Attempts);
            Assert.Equal(start, done.CompletedAt);
            Assert.Null(done.LeaseUntil);
            var failed = (await queue.GetAsync(bad.Id, Ct))!;
            Assert.Equal(JobStatus.Failed, failed.Status);
            Assert.Equal(1, failed.Attempts);
            Assert.Contains("故意失败", failed.LastError, StringComparison.Ordinal);
            Assert.Equal(start.AddSeconds(30), failed.RunAt);
        }

        Assert.Equal(0, await runner.RunPendingAsync(cancellationToken: Ct));
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal("ping:坏:2", factory.Recorder.Events[^1]);
        await using (var scope = site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var dead = (await queue.GetAsync(bad.Id, Ct))!;
            Assert.Equal(JobStatus.Dead, dead.Status);
            Assert.Equal(2, dead.Attempts);
            Assert.Equal(clock.GetUtcNow(), dead.CompletedAt);

            // 重放：回到待执行、尝试次数清零；删除成功的；按状态查询
            var retried = (await queue.RetryAsync(bad.Id, Ct))!;
            Assert.Equal(JobStatus.Pending, retried.Status);
            Assert.Equal(0, retried.Attempts);
            Assert.True(await queue.DeleteAsync(ok.Id, Ct));
            Assert.False(await queue.DeleteAsync(ok.Id, Ct));
            Assert.Null(await queue.GetAsync(ok.Id, Ct));
            Assert.Null(await queue.RetryAsync(ok.Id, Ct));
            var pending = await queue.QueryAsync(new JobQuery { Statuses = [JobStatus.Pending] }, Ct);
            Assert.Equal([later.Id, bad.Id], pending.Items.Select(static j => j.Id));
            Assert.Single((await queue.QueryAsync(new JobQuery { Type = "acme.ping", PluginId = registry.Find("acme.ping")!.PluginId, PageSize = 1 }, Ct)).Items);
        }

        // 一小时后：延后的那个到点，重放的那个又失败一次
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(2, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(["ping:坏:1", "ping:晚:1"], factory.Recorder.Events.TakeLast(2));

        // —— 步骤：RetryAsync 不覆盖 Running 任务，PruneJobsJob 仅清理过期的终态任务 ——
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var leaseId = Guid.CreateVersion7();
            var nowUtc = clock.GetUtcNow().UtcDateTime;
            var runningRow = new JobRecord
            {
                PluginId = registry.Find("acme.ping")!.PluginId,
                Type = "acme.ping",
                Payload = """{"message":"运行中"}""",
                RunAt = nowUtc,
                Attempts = 1,
                MaxAttempts = 2,
                Status = JobStatus.Running,
                LeaseId = leaseId,
                LeaseUntil = nowUtc.AddMinutes(5),
                CreatedAt = nowUtc,
            };
            var expiredSucceeded = new JobRecord
            {
                PluginId = registry.Find("acme.ping")!.PluginId,
                Type = "acme.ping",
                Payload = """{"message":"已过期"}""",
                RunAt = nowUtc.AddDays(-10),
                CompletedAt = nowUtc.AddDays(-8),
                Attempts = 1,
                MaxAttempts = 2,
                Status = JobStatus.Succeeded,
                CreatedAt = nowUtc.AddDays(-10),
            };
            var pendingOld = new JobRecord
            {
                PluginId = registry.Find("acme.ping")!.PluginId,
                Type = "acme.ping",
                Payload = """{"message":"待重跑"}""",
                RunAt = nowUtc.AddHours(1),
                Attempts = 0,
                MaxAttempts = 2,
                Status = JobStatus.Pending,
                CreatedAt = nowUtc.AddDays(-10),
            };
            db.Jobs.AddRange(runningRow, expiredSucceeded, pendingOld);
            await db.SaveChangesAsync(Ct);

            var untouched = (await queue.RetryAsync(runningRow.Id, Ct))!;
            Assert.Equal(JobStatus.Running, untouched.Status);
            Assert.Equal(1, untouched.Attempts);
            Assert.Equal(leaseId, (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == runningRow.Id, Ct)).LeaseId);

            await RunCoreAsync(CoreJobs.Prune);
            Assert.Null(await queue.GetAsync(expiredSucceeded.Id, Ct));
            Assert.NotNull(await queue.GetAsync(runningRow.Id, Ct));
            Assert.NotNull(await queue.GetAsync(pendingOld.Id, Ct));
        }
    }

    [Fact]
    public async Task 租约到期的任务被回收重跑且插件任务失败计入熔断核心不计()
    {
        await using var factory = new SiteFactory();

        // 任务插件按「装上去的插件」算（类型插件缺省当内置模块，内置模块不熔断）；阈值 1，失败一次就标故障，但别真的停用它（否则会在后台重建 Shell）
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), new TypePluginSource.Entry(typeof(JobsPlugin), Origin: PluginOrigin.Development)],
            configure: static kernel => kernel
                .ConfigureShell(static shell => shell.Hooks.FaultThreshold = 1)
                .ConfigurePlugins(static plugins => plugins.AutoSuspend = false),
            cancellationToken: Ct);
        var clock = factory.Fixture.Clock;
        var now = clock.GetUtcNow().UtcDateTime;
        var faults = site.Shell.Hooks.Faults;
        var pluginId = site.Shell.Registries.Get<IJobRegistry>().Find("acme.ping")!.PluginId;
        Assert.NotEqual(RegistrySet.CorePluginId, pluginId);
        Assert.False(faults.IsFaulted(pluginId));
        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();

        // —— 步骤：租约到期的任务被回收重跑 ——
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Jobs.Add(new JobRecord { PluginId = pluginId, Type = "acme.ping", Payload = """{"message":"回收"}""", RunAt = now.AddMinutes(-10), Attempts = 1, MaxAttempts = 3, Status = JobStatus.Running, LeaseUntil = now.AddMinutes(-1), CreatedAt = now.AddMinutes(-10) });
            db.Jobs.Add(new JobRecord { PluginId = pluginId, Type = "acme.ping", Payload = """{"message":"在跑"}""", RunAt = now.AddMinutes(-10), Attempts = 1, MaxAttempts = 3, Status = JobStatus.Running, LeaseUntil = now.AddMinutes(4), CreatedAt = now.AddMinutes(-10) });
            db.Jobs.Add(new JobRecord { PluginId = "acme.gone", Type = "acme.unknown", Payload = "{}", RunAt = now.AddMinutes(-10), MaxAttempts = 3, Status = JobStatus.Pending, CreatedAt = now.AddMinutes(-10) });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(["ping:回收:2"], factory.Recorder.Events);
        await using (var check = site.CreateScope())
        {
            var counts = await check.ServiceProvider.GetRequiredService<IJobQueue>().CountsAsync(Ct);
            Assert.Equal(1, counts[JobStatus.Succeeded]);
            Assert.Equal(1, counts[JobStatus.Running]);
            Assert.Equal(1, counts[JobStatus.Pending]);   // 没登记的类型（插件停用）留在队列里
        }

        Assert.False(faults.IsFaulted(pluginId));

        // —— 步骤：插件任务失败计入熔断，核心任务不计 ——
        await using (var scope = site.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            _ = await queue.EnqueueAsync("acme.ping", new Ping("炸", Fail: true), cancellationToken: Ct);
            _ = await queue.EnqueueAsync(CoreJobs.ReindexFields, new ReindexFields("nope"), cancellationToken: Ct);   // 核心任务，同样会失败
        }

        Assert.Equal(2, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal("ping:炸:1", factory.Recorder.Events[^1]);
        Assert.True(faults.IsFaulted(pluginId));
        Assert.Equal([pluginId], faults.FaultedPlugins);   // 核心的任务失败不上报
    }
}

public sealed class QueryCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 查询结果按标签缓存与失效()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(JobsPlugin)], cancellationToken: Ct);
        var cache = site.Shell.Services.GetRequiredService<IObjectCache>();
        var published = ContentQuery.For("post").WithStatus(ContentStatus.Published);
        var anyType = new ContentQuery { Statuses = [ContentStatus.Published] };
        long tech;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            tech = (await terms.SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech" }, Ct)).Term!.Id;
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "一", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [tech] } }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "二", Status = ContentStatus.Published }, Ct);
        }

        cache.Clear();
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.Equal(2, (await contents.QueryAsync(published, Ct)).Total);
            Assert.Equal(2, (await contents.QueryAsync(anyType, Ct)).Total);
            Assert.Equal(1, (await contents.QueryAsync(published.InTerm("category", "tech"), Ct)).Total);
            Assert.Equal(4, cache.Count);   // 三个查询 + 一次术语解析

            // 绕过存储直接插一行：缓存的还是旧结果，NoCache 看到新的
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Contents.Add(new ContentRecord { Uid = Guid.CreateVersion7(), Type = "post", Status = ContentStatus.Published, Slug = "raw", Title = "三", Body = "{}", Fields = "{}", Locale = "zh-CN" });
            await db.SaveChangesAsync(Ct);
            Assert.Equal(2, (await contents.QueryAsync(published, Ct)).Total);
            Assert.Equal(3, (await contents.QueryAsync(published with { NoCache = true }, Ct)).Total);
            Assert.Equal(4, cache.Count);

            // 存一个页面：只有页面与不限类型的查询失效
            _ = await contents.SaveAsync(new ContentDraft("page") { Title = "关于", Status = ContentStatus.Published }, Ct);
            Assert.Equal(2, (await contents.QueryAsync(published, Ct)).Total);
            Assert.Equal(4, (await contents.QueryAsync(anyType, Ct)).Total);

            // 存一篇文章：文章查询失效
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "四", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [tech] } }, Ct);
            Assert.Equal(4, (await contents.QueryAsync(published, Ct)).Total);
            Assert.Equal(2, (await contents.QueryAsync(published.InTerm("category", "tech"), Ct)).Total);

            // 术语改 slug：解析缓存与内容查询失效；旧 slug 查不到了
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var term = (await terms.GetAsync(tech, Ct))!;
            _ = await terms.SaveAsync(term.ToDraft() with { Slug = "technology" }, Ct);
            Assert.Equal(0, (await contents.QueryAsync(published.InTerm("category", "tech"), Ct)).Total);
            Assert.Equal(2, (await contents.QueryAsync(published.InTerm("category", "technology"), Ct)).Total);

            // 删除内容也失效
            var four = (await contents.QueryAsync(published with { Slug = "四" }, Ct)).Items.Single();
            Assert.True(await contents.DeleteAsync(four.Id, Ct));
            Assert.Equal(3, (await contents.QueryAsync(published, Ct)).Total);
        }

        // 缓存键含用户：匿名与系统身份各存一份（当前用户在作用域建立时确定）
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        try
        {
            cache.Clear();
            await using (var scope = site.CreateScope())
            {
                Assert.Equal(3, (await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(published, Ct)).Total);
            }

            Assert.Equal(1, cache.Count);
            accessor.HttpContext = null;
            await using (var scope = site.CreateScope())
            {
                Assert.Equal(3, (await scope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(published, Ct)).Total);
            }

            Assert.Equal(2, cache.Count);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    [Fact]
    public async Task 表达式层钩子追加条件()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(JobsPlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var (title, membersOnly) in new[] { ("公开活动", false), ("会员活动", true), ("秘密活动", false) })
            {
                _ = await contents.SaveAsync(new ContentDraft("event") { Title = title, Status = ContentStatus.Published, Fields = FieldTypeTests.Fields(("members_only", membersOnly ? "true" : "false"), ("capacity", "10")) }, Ct);
            }

            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "秘密文章", Status = ContentStatus.Published }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "普通文章", Status = ContentStatus.Published }, Ct);
        }

        var events = ContentQuery.For("event").WithStatus(ContentStatus.Published).OrderBy(ContentOrder.TitleAscending);
        var posts = ContentQuery.For("post").WithStatus(ContentStatus.Published);
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        try
        {
            // 匿名：仅会员的与「秘密」的都看不到
            accessor.HttpContext = new DefaultHttpContext();
            await using (var scope = site.CreateScope())
            {
                var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
                Assert.Equal(["公开活动"], (await contents.QueryAsync(events, Ct)).Items.Select(static c => c.Title));
                Assert.Equal(["普通文章"], (await contents.QueryAsync(posts, Ct)).Items.Select(static c => c.Title));
                Assert.Equal(1, (await contents.QueryAsync(events.WhereField("capacity", FieldOp.Equal, 10), Ct)).Total);
            }

            // 会员：看到仅会员的活动；「秘密」仍然看不到
            accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "member"), new Claim(NetPressClaims.UserId, "7")], "test")) };
            await using (var scope = site.CreateScope())
            {
                var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
                Assert.Equal(["会员活动", "公开活动"], (await contents.QueryAsync(events, Ct)).Items.Select(static c => c.Title));
                Assert.Equal(2, (await contents.QueryAsync(events.Paged(1, 1), Ct)).Total);
            }

            // 同一个用户失去会员角色后不能命中原来的查询结果。
            accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(NetPressClaims.UserId, "7")], "test")) };
            await using (var scope = site.CreateScope())
            {
                var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
                Assert.Equal(["公开活动"], (await contents.QueryAsync(events, Ct)).Items.Select(static c => c.Title));
            }

            // 系统身份（没有 HTTP 上下文）不是会员
            accessor.HttpContext = null;
            await using (var scope = site.CreateScope())
            {
                var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
                Assert.Equal(["公开活动"], (await contents.QueryAsync(events, Ct)).Items.Select(static c => c.Title));
            }
        }
        finally
        {
            accessor.HttpContext = null;
        }

        // 占位在内存里直接调用会抛
        Assert.Throws<NotSupportedException>(() => ContentFieldMatch.Matches(null!, "x", FieldOp.Equal, "1"));
    }

    [Fact]
    public async Task 内存对象缓存按键与标签存取()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var cache = new MemoryObjectCache(clock, TimeSpan.FromMinutes(1));
        var calls = 0;
        ValueTask<string> Factory(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult("v" + calls);
        }

        Assert.Equal("v1", await cache.GetOrCreateAsync("a", Factory, [CacheTags.Contents, CacheTags.Type("post")], cancellationToken: Ct));
        Assert.Equal("v1", await cache.GetOrCreateAsync("a", Factory, [CacheTags.Contents], cancellationToken: Ct));
        Assert.Equal("v2", await cache.GetOrCreateAsync("b", Factory, [CacheTags.Type("page")], cancellationToken: Ct));
        Assert.Equal(2, cache.Count);
        cache.RemoveByTag(CacheTags.Type("post"));
        Assert.Equal(1, cache.Count);
        Assert.Equal("v3", await cache.GetOrCreateAsync("a", Factory, [CacheTags.Contents], cancellationToken: Ct));
        cache.Remove("b");
        Assert.Equal("v4", await cache.GetOrCreateAsync("b", Factory, [], ttl: TimeSpan.FromSeconds(5), cancellationToken: Ct));
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal("v5", await cache.GetOrCreateAsync("b", Factory, [], cancellationToken: Ct));
        Assert.Equal("v3", await cache.GetOrCreateAsync("a", Factory, [], cancellationToken: Ct));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, cache.Count);
        cache.RemoveByTag("nope");
        cache.Clear();

        // 慢查询已读到旧值时发生写入。先跑完的新查询不能被后来返回的旧结果覆盖。
        foreach (var invalidate in new Action[] { () => cache.Remove("page"), () => cache.RemoveByTag("page:7"), cache.Clear })
        {
            cache.Clear();
            var old = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstRead = cache.GetOrCreateAsync("page", _ => new ValueTask<string>(old.Task), ["page:7"], cancellationToken: Ct);
            invalidate();
            Assert.Equal("新版", await cache.GetOrCreateAsync("page", _ => ValueTask.FromResult("新版"), ["page:7"], cancellationToken: Ct));
            old.SetResult("旧版");
            Assert.Equal("旧版", await firstRead);
            Assert.Equal("新版", await cache.GetOrCreateAsync("page", Factory, [], cancellationToken: Ct));
        }

        cache.Remove("page");
        await cache.GetOrCreateAsync("page", _ => ValueTask.FromResult("另一标签"), ["page:8"], cancellationToken: Ct);
        cache.RemoveByTag("page:7");
        Assert.Equal("另一标签", await cache.GetOrCreateAsync("page", Factory, [], cancellationToken: Ct));

        // 同键并发未命中合并为一次建值；等待方取消不影响领跑者完成与落盘；领跑者取消时先安全中止自身工厂再由等待方接任。
        cache.Clear();
        var mergedCalls = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        async ValueTask<string> SlowFactory(CancellationToken token)
        {
            Interlocked.Increment(ref mergedCalls);
            entered.TrySetResult();
            return await gate.Task.WaitAsync(token);
        }

        using var cancelledFollower = new CancellationTokenSource();
        var leader = cache.GetOrCreateAsync("hot", SlowFactory, ["hot-tag"], cancellationToken: Ct).AsTask();
        await entered.Task.WaitAsync(Ct);
        var followerToCancel = cache.GetOrCreateAsync("hot", SlowFactory, ["hot-tag"], cancellationToken: cancelledFollower.Token).AsTask();
        var followerToStay = cache.GetOrCreateAsync("hot", SlowFactory, ["hot-tag"], cancellationToken: Ct).AsTask();
        cancelledFollower.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => followerToCancel);
        gate.SetResult("共享结果");
        Assert.Equal("共享结果", await leader);
        Assert.Equal("共享结果", await followerToStay);
        Assert.Equal(1, Volatile.Read(ref mergedCalls));
        Assert.Equal("共享结果", await cache.GetOrCreateAsync("hot", Factory, [], cancellationToken: Ct));

        // 领跑者取消时，其工厂在领跑者退出前中止（保护请求级 DbContext 不被提前释放），等待方以自身工厂无缝接任。
        var leaderEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaderFactoryAborted = false;
        using var leaderCts = new CancellationTokenSource();
        var canceledLeader = cache.GetOrCreateAsync("handover", async token =>
        {
            leaderEntered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return "unreachable";
            }
            catch (OperationCanceledException)
            {
                Volatile.Write(ref leaderFactoryAborted, true);
                throw;
            }
        }, [], cancellationToken: leaderCts.Token).AsTask();
        await leaderEntered.Task.WaitAsync(Ct);
        var takeoverFollower = cache.GetOrCreateAsync("handover", _ => ValueTask.FromResult("接任结果"), [], cancellationToken: Ct).AsTask();
        leaderCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledLeader);
        Assert.True(Volatile.Read(ref leaderFactoryAborted));
        Assert.Equal("接任结果", await takeoverFollower);
        Assert.Equal("接任结果", await cache.GetOrCreateAsync("handover", Factory, [], cancellationToken: Ct));

        // 唯一调用方取消时，底层建值令牌随之取消且后续请求可正常重建。
        var canceledStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedFactoryCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var singleCts = new CancellationTokenSource();
        var singleRead = cache.GetOrCreateAsync("cancel-only", async token =>
        {
            canceledStarted.TrySetResult();
            using var reg = token.Register(() => observedFactoryCancel.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return "unreachable";
        }, [], cancellationToken: singleCts.Token).AsTask();
        await canceledStarted.Task.WaitAsync(Ct);
        singleCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => singleRead);
        await observedFactoryCancel.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("恢复成功", await cache.GetOrCreateAsync("cancel-only", _ => ValueTask.FromResult("恢复成功"), [], cancellationToken: Ct));

        // 工厂抛异常时不缓存错误，下次读取重新建值。
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrCreateAsync<string>("boom", _ => ValueTask.FromException<string>(new InvalidOperationException("模拟故障")), [], cancellationToken: Ct).AsTask());
        Assert.Equal("故障恢复", await cache.GetOrCreateAsync("boom", _ => ValueTask.FromResult("故障恢复"), [], cancellationToken: Ct));
    }
}
