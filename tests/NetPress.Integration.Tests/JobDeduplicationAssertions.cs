using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Jobs;

namespace NetPress.Integration.Tests;

/// <summary>在真实数据库上验证同一站点的任务去重；有历史迁移的提供者也验证旧数据升级。</summary>
internal static class JobDeduplicationAssertions
{
    private const string RecurringType = "dedup.tick";
    private const string OneShotType = "dedup.once";
    private const string ScheduleKey = "recurring:dedup.tick:202601010000";
    private const string OrdinaryKey = "dedup.once";
    private const string CompletedWinnerKey = "dedup.winner-completes";

    public static async Task 并发入队保留唯一任务并释放终态占位(IDatabaseProvider provider, string connectionString,
        CancellationToken cancellationToken, bool verifyLegacyUpgrade = true)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var scheduleRace = new InsertBarrier(ScheduleKey);
        var ordinaryRace = new InsertBarrier(OrdinaryKey);
        var completionRace = new InsertBarrier(CompletedWinnerKey, pauseOnConflict: true);
        var rejectPayload = new RejectPayload();
        var registry = new JobRegistry();
        registry.AddRecurring<TickJob>(RecurringType, "* * * * *");
        registry.Add<OneShotHandler, bool>(OneShotType, maxAttempts: 1);
        registry.Freeze();

        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton(provider)
            .AddSingleton<IJobRegistry>(registry)
            .AddSingleton(new JobsOptions { Worker = false })
            .AddSingleton<JobJson>()
            .AddTransient<IJobRunner, JobRunner>()
            .AddScoped<IJobQueue, JobQueue>()
            .AddDbContext<NetPressDbContext>(options =>
            {
                provider.Configure(options, connectionString);
                options.AddInterceptors(scheduleRace, ordinaryRace, completionRace, rejectPayload);
            })
            .BuildServiceProvider();

        await using (var upgrade = services.CreateAsyncScope())
        {
            var db = upgrade.ServiceProvider.GetRequiredService<NetPressDbContext>();
            if (verifyLegacyUpgrade)
                await VerifyUpgradeAsync(db, clock.GetUtcNow().UtcDateTime, cancellationToken);
            else
                await provider.MigrateAsync(db, cancellationToken);
        }

        async Task<List<JobRecord>> ReadAsync(string key)
        {
            await using var read = services.CreateAsyncScope();
            return await read.ServiceProvider.GetRequiredService<NetPressDbContext>().Jobs.AsNoTracking()
                .Where(j => j.UniqueKey == key).OrderBy(j => j.Id).ToListAsync(cancellationToken);
        }

        var runner = services.GetRequiredService<IJobRunner>();
        var otherRunner = services.GetRequiredService<IJobRunner>();
        var scheduled = await scheduleRace.RunAsync(
            () => runner.ScheduleDueAsync(cancellationToken),
            () => otherRunner.ScheduleDueAsync(cancellationToken),
            cancellationToken,
            // 让胜出任务先完成，第二次写入只能由周期历史身份拦截。
            async () => Assert.Equal(1, await runner.RunPendingAsync(1, cancellationToken)));
        Assert.Equal((1, 0), scheduled);
        var recurring = Assert.Single(await ReadAsync(ScheduleKey));
        Assert.Equal(JobStatus.Succeeded, recurring.Status);
        Assert.Null(recurring.ActiveKey);
        Assert.Equal(ScheduleKey, recurring.ScheduleKey);
        Assert.Equal(0, await runner.ScheduleDueAsync(cancellationToken));

        await using var firstScope = services.CreateAsyncScope();
        await using var secondScope = services.CreateAsyncScope();
        var firstQueue = firstScope.ServiceProvider.GetRequiredService<IJobQueue>();
        var secondQueue = secondScope.ServiceProvider.GetRequiredService<IJobQueue>();
        var keyed = new JobEnqueueOptions { UniqueKey = OrdinaryKey };
        var (first, duplicate) = await ordinaryRace.RunAsync(
            () => firstQueue.EnqueueAsync(OneShotType, false, keyed, cancellationToken),
            () => secondQueue.EnqueueAsync(OneShotType, true, keyed, cancellationToken),
            cancellationToken);
        Assert.Equal(first.Id, duplicate.Id);
        Assert.Equal(first.Id, Assert.Single(await ReadAsync(OrdinaryKey)).Id);

        // 两次空键写入复用冲突方的作用域，验证失败的 Added 实体已解除跟踪。
        var emptyKey = new JobEnqueueOptions { UniqueKey = "", RunAt = clock.GetUtcNow().AddDays(1) };
        var emptyOne = await secondQueue.EnqueueAsync(OneShotType, false, emptyKey, cancellationToken);
        var emptyTwo = await secondQueue.EnqueueAsync(OneShotType, false, emptyKey, cancellationToken);
        Assert.NotEqual(emptyOne.Id, emptyTwo.Id);
        Assert.Collection(await ReadAsync(""),
            row => Assert.Equal(emptyOne.Id, row.Id),
            row => Assert.Equal(emptyTwo.Id, row.Id));

        Assert.Equal(1, await runner.RunPendingAsync(1, cancellationToken));
        var deadCandidate = await secondQueue.EnqueueAsync(OneShotType, true, keyed, cancellationToken);
        Assert.NotEqual(first.Id, deadCandidate.Id);
        Assert.Equal(1, await runner.RunPendingAsync(1, cancellationToken));
        var replacement = await secondQueue.EnqueueAsync(OneShotType, false, keyed with { RunAt = emptyKey.RunAt }, cancellationToken);
        Assert.NotEqual(deadCandidate.Id, replacement.Id);
        Assert.Equal(replacement.Id, (await firstQueue.RetryAsync(first.Id, cancellationToken))?.Id);
        Assert.Equal(replacement.Id, (await firstQueue.RetryAsync(deadCandidate.Id, cancellationToken))?.Id);

        Assert.Collection(await ReadAsync(OrdinaryKey),
            row => AssertState(row, first.Id, JobStatus.Succeeded, null),
            row => AssertState(row, deadCandidate.Id, JobStatus.Dead, null),
            row => AssertState(row, replacement.Id, JobStatus.Pending, OrdinaryKey));

        // 胜出任务可能在数据库拒绝第二次插入之后、冲突方读取之前完成。
        var completesDuringConflict = new JobEnqueueOptions { UniqueKey = CompletedWinnerKey };
        var (winner, recovered) = await completionRace.RunAsync(
            () => firstQueue.EnqueueAsync(OneShotType, false, completesDuringConflict, cancellationToken),
            () => secondQueue.EnqueueAsync(OneShotType, true, completesDuringConflict, cancellationToken),
            cancellationToken,
            afterConflict: async () => Assert.Equal(1, await runner.RunPendingAsync(1, cancellationToken)));
        Assert.Equal(winner.Id, recovered.Id);
        AssertState(Assert.Single(await ReadAsync(CompletedWinnerKey)), winner.Id, JobStatus.Succeeded, null);

        // 同键历史行存在时，非唯一约束错误也必须正常向外传播。
        rejectPayload.Enabled = true;
        var invalidSave = await Assert.ThrowsAsync<DbUpdateException>(
            () => secondQueue.EnqueueAsync(OneShotType, false, completesDuringConflict, cancellationToken));
        Assert.False(provider.IsUniqueViolation(invalidSave));
        Assert.Equal(winner.Id, Assert.Single(await ReadAsync(CompletedWinnerKey)).Id);
    }

    private static async Task VerifyUpgradeAsync(NetPressDbContext db, DateTime now, CancellationToken cancellationToken)
    {
        const string oldActive = "dedup.old-active";
        const string oldSchedule = "recurring:dedup.tick:202512312359";
        await db.Database.MigrateAsync("EditorNotes", cancellationToken);
        // 按迁移前的表结构写入，复现旧版可能留下的活动重复行及周期历史重复行。
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO jobs (plugin_id, type, payload, unique_key, run_at, attempts, max_attempts, status, created_at)
            VALUES ('dedup', 'dedup.old', '{}', {{oldActive}}, {{now}}, 0, 2, 'pending', {{now}}),
                   ('dedup', 'dedup.old', '{}', {{oldActive}}, {{now}}, 1, 2, 'failed', {{now}}),
                   ('dedup', {{RecurringType}}, '{}', {{oldSchedule}}, {{now}}, 1, 2, 'succeeded', {{now}}),
                   ('dedup', {{RecurringType}}, '{}', {{oldSchedule}}, {{now}}, 1, 2, 'succeeded', {{now}});
            """, cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);

        var oldRows = await db.Jobs.AsNoTracking().OrderBy(j => j.Id).ToListAsync(cancellationToken);
        Assert.Collection(oldRows,
            row => AssertLegacy(row, oldActive, JobStatus.Pending, oldActive, null),
            row => AssertLegacy(row, oldActive, JobStatus.Failed, null, null),
            row => AssertLegacy(row, oldSchedule, JobStatus.Succeeded, null, oldSchedule),
            row => AssertLegacy(row, oldSchedule, JobStatus.Succeeded, null, null));
    }

    private static void AssertLegacy(JobRecord row, string key, string status, string? activeKey, string? scheduleKey)
    {
        Assert.Equal(key, row.UniqueKey);
        Assert.Equal(status, row.Status);
        Assert.Equal(activeKey, row.ActiveKey);
        Assert.Equal(scheduleKey, row.ScheduleKey);
    }

    private static void AssertState(JobRecord row, long id, string status, string? activeKey)
    {
        Assert.Equal(id, row.Id);
        Assert.Equal(status, row.Status);
        Assert.Equal(activeKey, row.ActiveKey);
        Assert.Null(row.ScheduleKey);
    }

    /// <summary>等两个独立上下文都走过预查，再顺序放行写入，使 SQLite 也确实走到唯一约束冲突。</summary>
    private sealed class InsertBarrier(string key, bool pauseOnConflict = false) : SaveChangesInterceptor
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
        private readonly TaskCompletionSource _firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allowSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _conflicted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allowFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public async Task<(T First, T Second)> RunAsync<T>(Func<Task<T>> runFirst, Func<Task<T>> runSecond, CancellationToken cancellationToken, Func<Task>? afterFirst = null, Func<Task>? afterConflict = null)
        {
            Task<T>? second = null;
            var first = runFirst();
            try
            {
                await _firstEntered.Task.WaitAsync(Timeout, cancellationToken);
                second = runSecond();
                var result = await first.WaitAsync(Timeout, cancellationToken);
                if (afterFirst is not null)
                    await afterFirst().WaitAsync(Timeout, cancellationToken);
                _allowSecond.TrySetResult();
                if (afterConflict is not null)
                {
                    await _conflicted.Task.WaitAsync(Timeout, cancellationToken);
                    await afterConflict().WaitAsync(Timeout, cancellationToken);
                    _allowFailure.TrySetResult();
                }
                return (result, await second.WaitAsync(Timeout, cancellationToken));
            }
            finally
            {
                _bothEntered.TrySetResult();
                _allowSecond.TrySetResult();
                _allowFailure.TrySetResult();
                _ = await Record.ExceptionAsync(() => first.WaitAsync(Timeout));
                if (second is not null)
                    _ = await Record.ExceptionAsync(() => second.WaitAsync(Timeout));
            }
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!HasCandidate(eventData.Context))
                return result;

            switch (Interlocked.Increment(ref _arrivals))
            {
                case 1:
                    _firstEntered.TrySetResult();
                    await _bothEntered.Task.WaitAsync(Timeout, cancellationToken);
                    break;
                case 2:
                    _bothEntered.TrySetResult();
                    await _allowSecond.Task.WaitAsync(Timeout, cancellationToken);
                    break;
            }
            return result;
        }

        public override async Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (pauseOnConflict && eventData.Exception is DbUpdateException && HasCandidate(eventData.Context))
            {
                _conflicted.TrySetResult();
                await _allowFailure.Task.WaitAsync(Timeout, cancellationToken);
            }
        }

        private bool HasCandidate(DbContext? context) => context?.ChangeTracker.Entries<JobRecord>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.UniqueKey == key) == true;
    }

    /// <summary>让写入触发任务负载列的非空约束。</summary>
    private sealed class RejectPayload : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled)
            {
                var candidate = eventData.Context!.ChangeTracker.Entries<JobRecord>().Single(entry => entry.State == EntityState.Added);
                candidate.Entity.Payload = null!;
            }
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>总是成功的周期任务。</summary>
    public sealed class TickJob : IJob
    {
        public Task RunAsync(JobContext context) => Task.CompletedTask;
    }

    /// <summary>按负载决定成功或进入死信的一次性任务。</summary>
    public sealed class OneShotHandler : IJobHandler<bool>
    {
        public Task HandleAsync(bool payload, JobContext context) =>
            payload ? Task.FromException(new InvalidOperationException("验证死信状态")) : Task.CompletedTask;
    }
}
