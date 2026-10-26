using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Plugins;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>把四个生命周期回调连同上下文里的首次标记、版本都写进记录器。</summary>
public sealed class LifecycleRecorderPlugin : Plugin
{
    /// <inheritdoc />
    public override Task OnActivatedAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Record(context, $"activated:{context.Plugin.Version}:{(context.IsFirstActivation ? "first" : "again")}");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task OnUpgradedAsync(PluginLifecycleContext context, SemanticVersion from, SemanticVersion to)
    {
        ArgumentNullException.ThrowIfNull(context);
        Record(context, $"upgraded:{from}>{to}:previous={context.PreviousVersion}");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task OnDeactivatingAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Record(context, "deactivating:" + context.Plugin.Version);
        return Task.CompletedTask;
    }

    private static void Record(PluginLifecycleContext context, string entry) =>
        context.Services.GetRequiredService<Recorder>().Add(entry);
}

/// <summary>启用回调里抛异常：只应当记日志，不影响切换。</summary>
public sealed class ThrowingLifecyclePlugin : Plugin
{
    /// <inheritdoc />
    public override Task OnActivatedAsync(PluginLifecycleContext context) => throw new InvalidOperationException("OnActivatedAsync 炸了");
}

/// <summary>
/// 生命周期回调以持久化的激活状态为准（<see cref="IPluginStateStore"/>）：首次启用带首次标记并写下状态、停用回调在旧 Shell 里、再启用不算首次、
/// 带着状态重启不回调；状态里的版本更旧走升级回调、更新时只改记录并清掉「上一版本」、宿主没在跑时被拿掉的插件只改记录；
/// 回调抛异常只记日志不影响切换、状态存储读不出来时整个跳过并告警。
/// </summary>
public sealed class PluginLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 首次启用带首次标记_停用再启用不算首次_带着状态重启不再回调()
    {
        var states = new MemoryPluginStateStore();
        var id = TestPlugin.IdOf<LifecycleRecorderPlugin>();

        await using (var first = new ShellFixture())
        {
            var recorder = new Recorder();
            await using var site = await CreateAsync(first, states, recorder, [typeof(AlphaPlugin), typeof(LifecycleRecorderPlugin)]);

            // —— 步骤：首次启用回调带首次标记并写下状态 ——
            Assert.Equal(["activated:1.0.0:first"], recorder.Events);

            var state = (await states.LoadAsync(Ct))[id];
            Assert.Equal(SemanticVersion.Parse("1.0.0"), state.Version);
            Assert.True(state.IsActive);
            Assert.Equal(first.Clock.GetUtcNow(), state.FirstActivatedAt);
            Assert.Equal(state.FirstActivatedAt, state.ActivatedAt);

            // —— 步骤：停用回调在旧 Shell 里，状态改成停用 ——
            var disabled = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
            Assert.True(disabled.Succeeded, disabled.Error?.Message);
            await disabled.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.Equal(["activated:1.0.0:first", "deactivating:1.0.0"], recorder.Events);
            Assert.False((await states.LoadAsync(Ct))[id].IsActive);

            // —— 步骤：再启用不算首次 ——
            var again = await site.ReloadAsync([typeof(AlphaPlugin), typeof(LifecycleRecorderPlugin)], Ct);
            Assert.True(again.Succeeded, again.Error?.Message);

            Assert.Equal("activated:1.0.0:again", recorder.Events[^1]);
            Assert.True((await states.LoadAsync(Ct))[id].IsActive);
        }

        // —— 步骤：同一个状态存储换一个宿主：相当于进程重启，已启用且版本相同的插件不该再收到启用回调 ——
        var restarted = new Recorder();
        await using var fixture = new ShellFixture();
        await using var rebooted = await CreateAsync(fixture, states, restarted, [typeof(LifecycleRecorderPlugin)]);

        Assert.True(rebooted.ShellHost.IsReady);
        Assert.Empty(restarted.Events);
        Assert.True((await states.LoadAsync(Ct))[id].IsActive);
    }

    [Fact]
    public async Task 状态里的版本更旧走升级_更新时只改记录_拿掉的插件只改记录()
    {
        var id = TestPlugin.IdOf<LifecycleRecorderPlugin>();
        await using var fixture = new ShellFixture();

        // —— 步骤：状态里的版本更旧时走升级回调 ——
        var upgrading = new MemoryPluginStateStore();
        var upgraded = new Recorder();
        var installed = fixture.Clock.GetUtcNow() - TimeSpan.FromDays(7);
        await upgrading.SaveAsync(new PluginState(id, SemanticVersion.Parse("1.0.0"), installed, installed, true), Ct);

        await using (var site = await CreateAsync(fixture, upgrading, upgraded, [TestPlugin.Of<LifecycleRecorderPlugin>(static m => m.Version = "2.0.0")]))
        {
            Assert.Equal(["upgraded:1.0.0>2.0.0:previous=1.0.0"], upgraded.Events);

            var state = (await upgrading.LoadAsync(Ct))[id];
            Assert.Equal(SemanticVersion.Parse("2.0.0"), state.Version);
            Assert.True(state.IsActive);
            Assert.Equal(installed, state.FirstActivatedAt);
            Assert.Equal(fixture.Clock.GetUtcNow(), state.ActivatedAt);
        }

        // —— 步骤：回滚：装回旧版本（状态里记的版本更新），按设计不回调，只把记录改成现在这个版本，并清掉「上一版本」（再回滚是空操作，不来回翻） ——
        var rolling = new MemoryPluginStateStore();
        var rolled = new Recorder();
        var before = fixture.Clock.GetUtcNow() - TimeSpan.FromDays(1);
        await rolling.SaveAsync(
            new PluginState(id, SemanticVersion.Parse("2.0.0"), before, before, true) { PreviousVersion = SemanticVersion.Parse("1.0.0") },
            Ct);

        await using (var site = await CreateAsync(fixture, rolling, rolled, [typeof(LifecycleRecorderPlugin)]))
        {
            Assert.Empty(rolled.Events);

            var state = (await rolling.LoadAsync(Ct))[id];
            Assert.Equal(SemanticVersion.Parse("1.0.0"), state.Version);
            Assert.Null(state.PreviousVersion);
            Assert.True(state.IsActive);
            Assert.Equal(before, state.FirstActivatedAt);
            Assert.Equal(fixture.Clock.GetUtcNow(), state.ActivatedAt);
        }

        // —— 步骤：记录为启用，但新 Shell 里没有：没有实例可回调，只把记录改成停用 ——
        var removing = new MemoryPluginStateStore();
        var removed = new Recorder();
        var now = fixture.Clock.GetUtcNow();
        await removing.SaveAsync(new PluginState(id, SemanticVersion.Parse("1.0.0"), now, now, true), Ct);

        await using var without = await CreateAsync(fixture, removing, removed, [typeof(AlphaPlugin)]);

        Assert.Empty(removed.Events);
        Assert.False((await removing.LoadAsync(Ct))[id].IsActive);
    }

    [Fact]
    public async Task 回调抛异常不影响切换只记日志_状态存储读不出来时整个跳过并告警()
    {
        await using var fixture = new ShellFixture();

        // —— 步骤：回调抛异常不影响切换，只记一条错误日志 ——
        var sink = new LogSink();
        await using var site = await CreateAsync(fixture, new MemoryPluginStateStore(), new Recorder(), [typeof(AlphaPlugin)], sink);

        var result = await site.ReloadAsync([typeof(AlphaPlugin), typeof(ThrowingLifecyclePlugin)], Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Contains(site.Shell.Plugins, static p => p.Context.Id == TestPlugin.IdOf<ThrowingLifecyclePlugin>());
        var failure = Assert.Single(sink.Entries, static e => e.Level == LogLevel.Error && e.Message.Contains("OnActivatedAsync", StringComparison.Ordinal));
        Assert.Contains(TestPlugin.IdOf<ThrowingLifecyclePlugin>(), failure.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(failure.Exception);

        // —— 步骤：状态存储读不出来时整个跳过并告警，站点照常就绪 ——
        var unavailable = new LogSink();
        var recorder = new Recorder();
        await using var skipped = await CreateAsync(fixture, new UnavailableStateStore(), recorder, [typeof(LifecycleRecorderPlugin)], unavailable);

        Assert.True(skipped.ShellHost.IsReady);
        Assert.False(skipped.Shell.IsSafeMode);
        Assert.Empty(recorder.Events);
        Assert.Single(unavailable.Entries, static e => e.Level == LogLevel.Warning && e.Message.Contains("插件激活状态", StringComparison.Ordinal));
    }

    private static Task<TestSite> CreateAsync(
        ShellFixture fixture,
        IPluginStateStore states,
        Recorder recorder,
        IReadOnlyList<TypePluginSource.Entry> plugins,
        LogSink? sink = null) =>
        fixture.CreateSiteAsync(
            plugins: plugins,
            configure: static k => k.ConfigureShell(static o => o.ForwardedServices.Add(typeof(Recorder))),
            hostServices: services =>
            {
                services.AddSingleton(recorder);
                services.AddSingleton(states);
                if (sink is not null)
                {
                    services.AddLogSink(sink);
                }
            },
            cancellationToken: Ct);

    /// <summary>没装站点、表还没建：读状态就炸。</summary>
    private sealed class UnavailableStateStore : IPluginStateStore
    {
        public Task<IReadOnlyDictionary<string, PluginState>> LoadAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("plugin_states 表不存在");

        public Task SaveAsync(PluginState state, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("plugin_states 表不存在");

        public Task<bool> RemoveAsync(string pluginId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("plugin_states 表不存在");
    }
}
