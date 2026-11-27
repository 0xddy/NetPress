using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Jobs;
using NetPress.Testing;

namespace NetPress.Integration.Tests;

internal static class JobLeaseAssertions
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task 旧租约结束不能覆盖已被其他执行者领取的任务(IDatabaseProvider provider, string connectionString, string outcome, int maxAttempts)
    {
        var signals = new LeaseSignals();
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(LeasePlugin)],
            configure: static kernel => kernel.ConfigureShell(static options => options.ForwardedServices.Add(typeof(LeaseSignals))),
            hostServices: services => services.AddSingleton(signals).AddNetPressData(provider, connectionString).AddNetPressJobs(),
            cancellationToken: Ct);
        long id;
        await using (var scope = site.CreateScope())
        {
            await provider.MigrateAsync(scope.ServiceProvider.GetRequiredService<NetPressDbContext>(), Ct);
            id = (await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync("acme.lease", new LeasePayload(outcome), new JobEnqueueOptions { MaxAttempts = maxAttempts }, Ct)).Id;
        }

        async Task<JobRecord> ReadAsync()
        {
            await using var scope = site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<NetPressDbContext>().Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
        }

        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        using var firstCancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var first = runner.RunPendingAsync(1, firstCancellation.Token);
        Task<int>? second = null;
        try
        {
            await signals.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var original = await ReadAsync();
            fixture.Clock.Advance(TimeSpan.FromMinutes(6));
            Assert.True(signals.FirstToken.IsCancellationRequested);
            if (maxAttempts <= 1)
            {
                // 租约过期时 Attempts (1) >= MaxAttempts (1)：直接转死信，不再执行第 2 次；旧执行者随后结束也不得覆盖 Dead。
                Assert.Equal(0, await runner.RunPendingAsync(1, Ct));
                Assert.False(signals.SecondEntered.Task.IsCompleted);
                var dead = await ReadAsync();
                Assert.Equal(JobStatus.Dead, dead.Status);
                Assert.Equal(1, dead.Attempts);
                Assert.Null(dead.LeaseId);
                Assert.Null(dead.LeaseUntil);
                Assert.Null(dead.ActiveKey);
                Assert.NotNull(dead.CompletedAt);

                signals.FirstRelease.SetResult();
                Assert.Equal(1, await first);
                var afterOld = await ReadAsync();
                Assert.Equal(JobStatus.Dead, afterOld.Status);
                Assert.Equal(1, afterOld.Attempts);
                Assert.Equal(dead.CompletedAt, afterOld.CompletedAt);
                Assert.Equal(dead.LastError, afterOld.LastError);
                return;
            }

            second = runner.RunPendingAsync(1, Ct);
            await signals.SecondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var replacement = await ReadAsync();
            Assert.NotNull(replacement.LeaseId);
            Assert.NotEqual(original.LeaseId, replacement.LeaseId);
            if (outcome == "cancel")
            {
                firstCancellation.Cancel();
            }

            signals.FirstRelease.SetResult();
            if (outcome == "cancel")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            }
            else
            {
                Assert.Equal(1, await first);
            }

            var running = await ReadAsync();
            Assert.Equal(JobStatus.Running, running.Status);
            Assert.Equal(replacement.LeaseId, running.LeaseId);
            Assert.Equal(replacement.LeaseUntil, running.LeaseUntil);
            Assert.Null(running.LastError);
            Assert.Null(running.CompletedAt);
            Assert.Equal(2, running.Attempts);

            signals.SecondRelease.SetResult();
            Assert.Equal(1, await second);
            var completed = await ReadAsync();
            Assert.Equal(JobStatus.Succeeded, completed.Status);
            Assert.Null(completed.LeaseId);
            Assert.Null(completed.LeaseUntil);
        }
        finally
        {
            signals.FirstRelease.TrySetResult();
            signals.SecondRelease.TrySetResult();
            _ = await Record.ExceptionAsync(() => first);
            if (second is not null)
            {
                _ = await Record.ExceptionAsync(() => second);
            }
        }
    }
}

public sealed class LeaseSignals
{
    public TaskCompletionSource FirstEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource SecondEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource FirstRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource SecondRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CancellationToken FirstToken { get; set; }
}

public sealed record LeasePayload(string Outcome);

public sealed class LeaseHandler(LeaseSignals signals) : IJobHandler<LeasePayload>
{
    public async Task HandleAsync(LeasePayload payload, JobContext context)
    {
        if (context.Attempt == 1)
        {
            signals.FirstToken = context.CancellationToken;
            signals.FirstEntered.SetResult();
            // 模拟无法取消的外部调用：租约过期后，旧处理器仍可能返回成功或失败。
            await signals.FirstRelease.Task;
            if (payload.Outcome == "failure")
            {
                throw new InvalidOperationException("旧执行者失败");
            }

            if (payload.Outcome == "cancel")
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }
        }
        else
        {
            signals.SecondEntered.SetResult();
            await signals.SecondRelease.Task;
        }
    }
}

public sealed class LeasePlugin : Plugin
{
    public override void Configure(IShellBuilder shell) => shell.Jobs.Add<LeaseHandler, LeasePayload>("acme.lease");
}
