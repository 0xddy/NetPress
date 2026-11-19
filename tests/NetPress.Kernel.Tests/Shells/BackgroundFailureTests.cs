using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Plugins;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>同一站点的后台服务延迟失败、重建恢复和下线，故障归属创建它的 Shell。</summary>
public sealed class BackgroundFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 延迟故障与伪取消被观察_重建恢复_下线期间不污染新Shell()
    {
        var logs = new LogSink();
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [TestPlugin.Of<BackgroundFailurePlugin>(origin: PluginOrigin.Installed)],
            configure: static kernel => kernel.ConfigureShell(static options => options.Hooks.FaultThreshold = 1),
            hostServices: services => services.AddLogSink(logs), cancellationToken: Ct);
        var id = TestPlugin.IdOf<BackgroundFailurePlugin>();
        var initial = site.Shell;
        var worker = initial.Services.GetRequiredService<ControlledBackgroundService>();
        await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(initial.Hooks.Faults.IsFaulted(id));

        var failure = new InvalidOperationException("服务启动成功后连接断开");
        worker.Completion.TrySetException(failure);
        await WaitAsync(() => initial.Hooks.Faults.IsFaulted(id));
        var failed = Assert.Single(logs.Entries, entry => ReferenceEquals(entry.Exception, failure));
        Assert.Equal(LogLevel.Error, failed.Level);
        Assert.Contains($"Shell {initial.Descriptor.Version}", failed.Message, StringComparison.Ordinal);
        Assert.Contains(id, failed.Message, StringComparison.Ordinal);
        Assert.Equal(1, initial.Hooks.Faults.CountInWindow(id));
        Assert.Same(initial, site.Shell);

        // 重建后的实例可以工作；没有停止请求的取消仍须观察并计入故障。
        var restarted = await site.ReloadAsync([TestPlugin.Of<BackgroundFailurePlugin>(origin: PluginOrigin.Installed)], Ct);
        Assert.True(restarted.Succeeded, restarted.Error?.Message);
        await restarted.Retirement!;
        var second = site.Shell;
        var canceledWorker = second.Services.GetRequiredService<ControlledBackgroundService>();
        await canceledWorker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.NotSame(worker, canceledWorker);
        Assert.False(second.Hooks.Faults.IsFaulted(id));
        canceledWorker.Completion.TrySetException(new OperationCanceledException("服务自行取消，宿主没有停止"));
        await WaitAsync(() => second.Hooks.Faults.IsFaulted(id));
        Assert.Equal(1, second.Hooks.Faults.CountInWindow(id));
        Assert.Single(logs.Entries, static entry => entry.Exception is OperationCanceledException);

        // 旧实例在停止时才失败：保留日志，但不能归到已接管请求的新 Shell。
        var recovered = await site.ReloadAsync([TestPlugin.Of<BackgroundFailurePlugin>(origin: PluginOrigin.Installed)], Ct);
        Assert.True(recovered.Succeeded, recovered.Error?.Message);
        await recovered.Retirement!;
        var retiring = site.Shell;
        var lateWorker = retiring.Services.GetRequiredService<ControlledBackgroundService>();
        await lateWorker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var late = new InvalidOperationException("旧服务释放连接时失败");
        lateWorker.FailureOnStop = late;
        var replacement = await site.ReloadAsync([TestPlugin.Of<BackgroundFailurePlugin>(origin: PluginOrigin.Installed)], Ct);
        Assert.True(replacement.Succeeded, replacement.Error?.Message);
        await replacement.Retirement!;
        await WaitAsync(() => logs.Entries.Any(entry => ReferenceEquals(entry.Exception, late)));
        Assert.Equal(0, retiring.Hooks.Faults.CountInWindow(id));
        Assert.Equal(0, site.Shell.Hooks.Faults.CountInWindow(id));
        Assert.Contains($"Shell {retiring.Descriptor.Version}", Assert.Single(logs.Entries, entry => ReferenceEquals(entry.Exception, late)).Message, StringComparison.Ordinal);

        // 正常停用只取消执行任务，既不多记故障日志也不留下故障标记。
        var healthy = site.Shell;
        var healthyWorker = healthy.Services.GetRequiredService<ControlledBackgroundService>();
        await healthyWorker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var before = logs.Entries.Count(static entry => entry.Exception is not null);
        var disabled = await site.ReloadAsync([], Ct);
        Assert.True(disabled.Succeeded, disabled.Error?.Message);
        await disabled.Retirement!;
        Assert.True(healthyWorker.ExecuteTask!.IsCanceled);
        Assert.Equal(before, logs.Entries.Count(static entry => entry.Exception is not null));
        Assert.Equal(0, healthy.Hooks.Faults.CountInWindow(id));
        Assert.Empty(site.Shell.Hooks.Faults.FaultedPlugins);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }
}

/// <summary>可由场景控制执行结束的插件后台服务。</summary>
public sealed class BackgroundFailurePlugin : Plugin
{
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        services.AddSingleton<ControlledBackgroundService>();
        services.AddHostedService(static services => services.GetRequiredService<ControlledBackgroundService>());
    }
}

/// <summary>启动后等待独立信号，模拟延迟故障与停止过程中才出现的故障。</summary>
public sealed class ControlledBackgroundService : BackgroundService
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception? FailureOnStop { get; set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Entered.TrySetResult();
        try
        {
            await Completion.Task.WaitAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested && FailureOnStop is not null)
        {
            throw FailureOnStop;
        }
    }
}
