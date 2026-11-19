using Microsoft.Extensions.DependencyInjection;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>同一队列分别经历同步和异步宿主取消，任务保留后恢复执行；自行取消属于失败。</summary>
public sealed class JobCancellationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 同步与异步取消都归还租约且不计插件故障_恢复后执行成功()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), new TypePluginSource.Entry(typeof(CancellationJobsPlugin), Origin: PluginOrigin.Installed)],
            configure: static kernel => kernel.ConfigureShell(static options => options.Hooks.FaultThreshold = 1)
                .ConfigurePlugins(static options => options.AutoSuspend = false), cancellationToken: Ct);
        var control = site.Shell.Services.GetRequiredService<JobCancellationControl>();
        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        var id = site.Shell.Plugins.Single(static plugin => plugin.Instance is CancellationJobsPlugin).Context.Id;

        foreach (var asynchronous in new[] { false, true })
        {
            await using var scope = site.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var job = await queue.EnqueueAsync("scenario.cancel", new CancellationJobInput { Asynchronous = asynchronous },
                new JobEnqueueOptions { UniqueKey = asynchronous ? "async" : "sync" }, Ct);
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            control.Cancel = stopping.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunPendingAsync(cancellationToken: stopping.Token));
            var pending = (await queue.GetAsync(job.Id, Ct))!;
            Assert.Equal(JobStatus.Pending, pending.Status);
            Assert.Equal(1, pending.Attempts);
            Assert.Null(pending.LeaseUntil);
            Assert.Null(pending.LastError);
            Assert.Null(pending.CompletedAt);
            Assert.Equal(0, site.Shell.Hooks.Faults.CountInWindow(id));
            Assert.DoesNotContain(factory.Logs.Entries, static entry => entry.Exception is OperationCanceledException);
            Assert.Equal(job.Id, (await queue.EnqueueAsync("scenario.cancel", new CancellationJobInput { Asynchronous = asynchronous },
                new JobEnqueueOptions { UniqueKey = asynchronous ? "async" : "sync" }, Ct)).Id);

            control.Cancel = null;
            Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
            var done = (await queue.GetAsync(job.Id, Ct))!;
            Assert.Equal(JobStatus.Succeeded, done.Status);
            Assert.Equal(2, done.Attempts);
            Assert.Null(done.LastError);
            Assert.Null(done.LeaseUntil);
        }

        // 没有实际宿主取消的同类异常保留为失败，不能伪装成正常停止。
        await using var failedScope = site.CreateScope();
        var failedQueue = failedScope.ServiceProvider.GetRequiredService<IJobQueue>();
        var falseCancel = await failedQueue.EnqueueAsync("scenario.cancel", new CancellationJobInput { CancelWithoutStopping = true }, cancellationToken: Ct);
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        var failed = (await failedQueue.GetAsync(falseCancel.Id, Ct))!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("OperationCanceledException", failed.LastError!, StringComparison.Ordinal);
        Assert.Equal(1, site.Shell.Hooks.Faults.CountInWindow(id));
        Assert.DoesNotContain("TargetInvocationException", failed.LastError!, StringComparison.Ordinal);
    }
}

/// <summary>声明带负载任务，使同步异常经过实际反射调用路径。</summary>
public sealed class CancellationJobsPlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton<JobCancellationControl>();

    public override void Configure(IShellBuilder shell) => shell.Jobs.Add<CancellationJobHandler, CancellationJobInput>("scenario.cancel");
}

/// <summary>控制首次运行在调用栈内触发真实停止令牌。</summary>
public sealed class JobCancellationControl
{
    public Action? Cancel { get; set; }
}

/// <summary>任务输入。</summary>
public sealed class CancellationJobInput
{
    public bool Asynchronous { get; set; }
    public bool CancelWithoutStopping { get; set; }
}

/// <summary>同步与异步实现共用同一停止信号，以区分反射包装与业务失败。</summary>
public sealed class CancellationJobHandler(JobCancellationControl control) : IJobHandler<CancellationJobInput>
{
    public Task HandleAsync(CancellationJobInput payload, JobContext context)
    {
        if (payload.CancelWithoutStopping)
            throw new OperationCanceledException("任务自行取消");
        if (payload.Asynchronous)
            return RunAsync(context);
        control.Cancel?.Invoke();
        context.CancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private async Task RunAsync(JobContext context)
    {
        await Task.Yield();
        control.Cancel?.Invoke();
        context.CancellationToken.ThrowIfCancellationRequested();
    }
}
