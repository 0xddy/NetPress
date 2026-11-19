using System.Reflection;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>同一站点的熔断保存短暂失败后恢复，停止取消重试；已提交的补偿不能覆盖管理员重新启用。</summary>
public sealed class PluginFailureRecoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 熔断保存短暂失败按退避恢复_宿主停止取消后续重试()
    {
        await using var fixture = new ShellFixture();
        var time = new RetryClock(fixture.Clock);
        var store = new FailingDescriptorStore();
        var logs = new LogSink();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [TestPlugin.Of<FaultyFilterPlugin>(origin: PluginOrigin.Installed)],
            configure: static kernel => kernel.ConfigureShell(static options => options.Hooks.FaultThreshold = 1),
            hostServices: services => services.AddSingleton<TimeProvider>(time).AddSingleton<IShellDescriptorStore>(store).AddLogSink(logs),
            cancellationToken: Ct);
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        await store.SaveAsync(site.Shell.Descriptor, Ct);
        var breaker = site.HostServices.GetRequiredService<PluginCircuitBreaker>();
        await breaker.StartAsync(Ct);
        store.FailuresLeft = 2;
        var original = site.Shell;
        original.Hooks.Apply(TestHooks.Title, "页面标题", 0);

        Assert.Equal(TimeSpan.FromSeconds(1), await time.NextRetryAsync(Ct));
        Assert.Same(original, site.Shell);
        Assert.Equal(1, store.FailedSaves);
        Assert.Equal(1, (await store.LoadAsync(Ct))!.Version);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(1, store.FailedSaves);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(TimeSpan.FromSeconds(2), await time.NextRetryAsync(Ct));
        Assert.Equal(2, store.FailedSaves);
        Assert.Same(original, site.Shell);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await WaitAsync(() => logs.Entries.Any(static entry => entry.Message.Contains("已被熔断停用", StringComparison.Ordinal)));
        Assert.Equal(2, site.Shell.Descriptor.Version);
        Assert.Equal(2, (await store.LoadAsync(Ct))!.Version);
        Assert.DoesNotContain(site.Shell.Plugins, plugin => plugin.Context.Id == id);
        Assert.Equal(1, breaker.Trips);
        var states = site.HostServices.GetRequiredService<IPluginStateStore>();
        Assert.True((await states.LoadAsync(Ct))[id].IsSuspended);

        var resumed = await breaker.ResumeAsync(id, Ct);
        Assert.True(resumed.Succeeded, resumed.Message);
        Assert.Contains(site.Shell.Plugins, plugin => plugin.Context.Id == id);
        Assert.False((await states.LoadAsync(Ct))[id].IsSuspended);
        Assert.Equal(3, site.Shell.Descriptor.Version);

        // 下一次故障的持久化仍失败，但停止必须结束待重试任务，而不是等假时钟推进。
        store.FailuresLeft = int.MaxValue;
        site.Shell.Hooks.Apply(TestHooks.Title, "再次失败", 0);
        Assert.Equal(TimeSpan.FromSeconds(1), await time.NextRetryAsync(Ct));
        var failures = store.FailedSaves;
        await breaker.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        fixture.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(failures, store.FailedSaves);
        Assert.Equal(3, site.Shell.Descriptor.Version);
        Assert.Contains(site.Shell.Plugins, plugin => plugin.Context.Id == id);
        Assert.Equal(1, breaker.Trips);
    }

    [Fact]
    public async Task 暂停记录等待写入时管理员重新启用_旧故障补偿不覆盖新状态()
    {
        await using var fixture = new ShellFixture();
        var time = new RetryClock(fixture.Clock);
        var states = new DelayedSuspensionStore();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [TestPlugin.Of<FaultyFilterPlugin>(origin: PluginOrigin.Installed)],
            hostServices: services => services.AddSingleton<TimeProvider>(time).AddSingleton<IPluginStateStore>(states),
            cancellationToken: Ct);
        await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        var breaker = site.HostServices.GetRequiredService<PluginCircuitBreaker>();
        var suspended = breaker.SuspendAsync(id, "后台服务出错", Ct);
        await states.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(2, site.Shell.Descriptor.Version);
        Assert.DoesNotContain(site.Shell.Plugins, plugin => plugin.Context.Id == id);

        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var descriptor = site.DescriptorFor([TestPlugin.Of<FaultyFilterPlugin>(origin: PluginOrigin.Installed)]);
        var enabled = await ShellSwitch.ApplyAsync(site.ShellHost, site.Store, descriptor, Ct);
        Assert.True(enabled.Succeeded, enabled.Message);
        var active = (await states.LoadAsync(Ct))[id];
        Assert.True(active.IsActive);
        Assert.False(active.IsSuspended);

        states.Continue.TrySetResult();
        Assert.Equal(TimeSpan.FromSeconds(1), await time.NextRetryAsync(Ct));
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await suspended.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(states.StaleWriteSucceeded);
        Assert.Equal(active, (await states.LoadAsync(Ct))[id]);
        Assert.Equal(3, site.Shell.Descriptor.Version);
        Assert.Contains(site.Shell.Plugins, plugin => plugin.Context.Id == id);
        Assert.Equal(1, breaker.Trips);
    }

    [Fact]
    public async Task 同一旧Shell排队的故障动作不能停用已经换代的新插件实例()
    {
        await using var fixture = new ShellFixture();
        var store = new BlockingDescriptorStore();
        var firstId = TestPlugin.IdOf<FaultyFilterPlugin>();
        var secondId = TestPlugin.IdOf<QueuedFailurePlugin>();
        BarrierUpdater? updater = null;
        await using var site = await fixture.CreateSiteAsync(
            plugins: [TestPlugin.Of<FaultyFilterPlugin>(origin: PluginOrigin.Installed), TestPlugin.Of<QueuedFailurePlugin>(origin: PluginOrigin.Installed)],
            configure: static kernel => kernel.ConfigureShell(static options => options.Hooks.FaultThreshold = 1),
            hostServices: services =>
            {
                services.AddSingleton<IShellDescriptorStore>(store);
                services.AddSingleton<PluginUpdater>();
                services.AddSingleton<IPluginUpdater>(services => updater = new BarrierUpdater(services.GetRequiredService<PluginUpdater>(), secondId));
            }, cancellationToken: Ct);
        await store.SaveAsync(site.Shell.Descriptor, Ct);
        var breaker = site.HostServices.GetRequiredService<PluginCircuitBreaker>();
        await breaker.StartAsync(Ct);
        Assert.NotNull(updater);
        var original = site.Shell;
        try
        {
            breaker.Report(firstId, new InvalidOperationException("第一个插件故障"));
            await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Same(original, site.Shell);
            breaker.Report(secondId, new InvalidOperationException("同一旧实例中的第二个插件故障"));
            await updater.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            // 只取后台任务快照来等待完成，不检查私有计数或以停止取消掩盖第二动作。
            var pending = Assert.IsType<List<Task>>(typeof(PluginCircuitBreaker)
                .GetField("_pending", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(breaker)).ToArray();
            store.Continue.TrySetResult();
            await WaitAsync(() => site.Shell.Descriptor.Version == 2);
            Assert.NotSame(original, site.Shell);
            updater.Continue.TrySetResult();
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.Equal(2, site.Shell.Descriptor.Version);
            Assert.Equal(2, (await store.LoadAsync(Ct))!.Version);
            Assert.DoesNotContain(site.Shell.Plugins, plugin => plugin.Context.Id == firstId);
            Assert.Contains(site.Shell.Plugins, plugin => plugin.Context.Id == secondId);
            Assert.Equal(0, site.Shell.Hooks.Faults.CountInWindow(secondId));
            var states = await site.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(Ct);
            Assert.True(states[firstId].IsSuspended);
            Assert.True(states[secondId].IsActive);
            Assert.False(states[secondId].IsSuspended);
            Assert.Equal(1, breaker.Trips);
        }
        finally
        {
            store.Continue.TrySetResult();
            updater.Continue.TrySetResult();
        }
        await breaker.StopAsync(Ct);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    /// <summary>仅观察退避计时器的创建，确保推进假时钟时等待已经建立。</summary>
    private sealed class RetryClock(TimeProvider inner) : TimeProvider
    {
        private readonly Channel<TimeSpan> _retries = Channel.CreateUnbounded<TimeSpan>();

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();
        public override long GetTimestamp() => inner.GetTimestamp();
        public override long TimestampFrequency => inner.TimestampFrequency;
        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            if (period == Timeout.InfiniteTimeSpan && (dueTime == TimeSpan.FromSeconds(1) || dueTime == TimeSpan.FromSeconds(2)))
                _retries.Writer.TryWrite(dueTime);
            return timer;
        }

        public Task<TimeSpan> NextRetryAsync(CancellationToken cancellationToken) =>
            _retries.Reader.ReadAsync(cancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
    }

    private sealed class FailingDescriptorStore : IShellDescriptorStore
    {
        private readonly InMemoryShellDescriptorStore _inner = new();
        private int _failedSaves;

        public int FailuresLeft { get; set; }
        public int FailedSaves => Volatile.Read(ref _failedSaves);

        public Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);
        public Task<long?> GetVersionAsync(CancellationToken cancellationToken = default) => _inner.GetVersionAsync(cancellationToken);

        public Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                Interlocked.Increment(ref _failedSaves);
                throw new IOException("描述存储短暂不可写");
            }
            return _inner.SaveAsync(descriptor, cancellationToken);
        }
    }

    private sealed class DelayedSuspensionStore : IPluginStateStore
    {
        private readonly MemoryPluginStateStore _inner = new();

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool StaleWriteSucceeded { get; private set; }

        public Task<IReadOnlyDictionary<string, PluginState>> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);
        public Task SaveAsync(PluginState state, CancellationToken cancellationToken = default) => _inner.SaveAsync(state, cancellationToken);
        public Task<bool> RemoveAsync(string pluginId, CancellationToken cancellationToken = default) => _inner.RemoveAsync(pluginId, cancellationToken);

        public async Task<bool> TrySuspendAsync(PluginState expected, DateTimeOffset suspendedAt, string reason, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            StaleWriteSucceeded = await _inner.TrySuspendAsync(expected, suspendedAt, reason, cancellationToken);
            return StaleWriteSucceeded;
        }
    }

    private sealed class BlockingDescriptorStore : IShellDescriptorStore
    {
        private readonly InMemoryShellDescriptorStore _inner = new();

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);
        public Task<long?> GetVersionAsync(CancellationToken cancellationToken = default) => _inner.GetVersionAsync(cancellationToken);

        public async Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default)
        {
            if (descriptor.Version > 1)
            {
                Entered.TrySetResult();
                await Continue.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            await _inner.SaveAsync(descriptor, cancellationToken);
        }
    }

    /// <summary>第二动作已读取原 Shell 后停在更新观察检查，让第一个动作先发布新 Shell。</summary>
    private sealed class BarrierUpdater(IPluginUpdater inner, string blockedId) : IPluginUpdater
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<PluginUpdateInfo> Available => inner.Available;
        public IReadOnlyList<PluginUpdateObservation> Observations => inner.Observations;

        public Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default) => inner.CheckAsync(cancellationToken);
        public Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default) => inner.UpdateAsync(pluginId, version, cancellationToken);
        public Task<PluginUpdateResult> RollbackAsync(string pluginId, CancellationToken cancellationToken = default) => inner.RollbackAsync(pluginId, cancellationToken);
        public Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default) => inner.SetAutoUpdateAsync(pluginId, enabled, cancellationToken);

        public PluginUpdateObservation? FindObservation(string pluginId)
        {
            if (pluginId == blockedId)
            {
                Entered.TrySetResult();
                if (!Continue.Task.Wait(TimeSpan.FromSeconds(10), Ct))
                    throw new TimeoutException("第二个故障动作未被放行");
            }
            return inner.FindObservation(pluginId);
        }
    }
}

/// <summary>与第一个插件独立的已安装插件，供同一旧 Shell 的排队故障场景使用。</summary>
public sealed class QueuedFailurePlugin : Plugin;
