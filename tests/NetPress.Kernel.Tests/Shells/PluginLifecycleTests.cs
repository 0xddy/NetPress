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
/// 生命周期回调以持久化的激活状态为准（<see cref="IPluginStateStore"/>）：首次启用、重启不回调、停用与再启用、
/// 版本变化走升级、回调抛异常只记日志、状态存储读不出来时整个跳过。
/// </summary>
public sealed class PluginLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 首次启用回调带首次标记并写下状态()
    {
        var states = new MemoryPluginStateStore();
        var recorder = new Recorder();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, states, recorder, [typeof(LifecycleRecorderPlugin)]);

        Assert.Equal(["activated:1.0.0:first"], recorder.Events);

        var state = (await states.LoadAsync(Ct))[TestPlugin.IdOf<LifecycleRecorderPlugin>()];
        Assert.Equal(SemanticVersion.Parse("1.0.0"), state.Version);
        Assert.True(state.IsActive);
        Assert.Equal(fixture.Clock.GetUtcNow(), state.FirstActivatedAt);
        Assert.Equal(state.FirstActivatedAt, state.ActivatedAt);
    }

    [Fact]
    public async Task 带着状态重启时不再回调()
    {
        // 同一个状态存储换一个宿主：相当于进程重启，已启用且版本相同的插件不该再收到启用回调
        var states = new MemoryPluginStateStore();
        await using (var first = new ShellFixture())
        {
            await using var booted = await CreateAsync(first, states, new Recorder(), [typeof(LifecycleRecorderPlugin)]);
            Assert.True(booted.ShellHost.IsReady);
        }

        var recorder = new Recorder();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, states, recorder, [typeof(LifecycleRecorderPlugin)]);

        Assert.Empty(recorder.Events);
        Assert.True((await states.LoadAsync(Ct))[TestPlugin.IdOf<LifecycleRecorderPlugin>()].IsActive);
    }

    [Fact]
    public async Task 停用回调在旧Shell里再启用不算首次()
    {
        var states = new MemoryPluginStateStore();
        var recorder = new Recorder();
        var id = TestPlugin.IdOf<LifecycleRecorderPlugin>();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, states, recorder, [typeof(AlphaPlugin), typeof(LifecycleRecorderPlugin)]);

        Assert.Equal(["activated:1.0.0:first"], recorder.Events);

        var disabled = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(disabled.Succeeded, disabled.Error?.Message);
        await disabled.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(["activated:1.0.0:first", "deactivating:1.0.0"], recorder.Events);
        Assert.False((await states.LoadAsync(Ct))[id].IsActive);

        var again = await site.ReloadAsync([typeof(AlphaPlugin), typeof(LifecycleRecorderPlugin)], Ct);
        Assert.True(again.Succeeded, again.Error?.Message);

        Assert.Equal("activated:1.0.0:again", recorder.Events[^1]);
        Assert.True((await states.LoadAsync(Ct))[id].IsActive);
    }

    [Fact]
    public async Task 状态里的版本更旧时走升级回调()
    {
        var states = new MemoryPluginStateStore();
        var recorder = new Recorder();
        var id = TestPlugin.IdOf<LifecycleRecorderPlugin>();
        await using var fixture = new ShellFixture();
        var installed = fixture.Clock.GetUtcNow() - TimeSpan.FromDays(7);
        await states.SaveAsync(new PluginState(id, SemanticVersion.Parse("1.0.0"), installed, installed, true), Ct);

        await using var site = await CreateAsync(fixture, states, recorder, [TestPlugin.Of<LifecycleRecorderPlugin>(static m => m.Version = "2.0.0")]);

        Assert.Equal(["upgraded:1.0.0>2.0.0:previous=1.0.0"], recorder.Events);

        var state = (await states.LoadAsync(Ct))[id];
        Assert.Equal(SemanticVersion.Parse("2.0.0"), state.Version);
        Assert.True(state.IsActive);
        Assert.Equal(installed, state.FirstActivatedAt);
        Assert.Equal(fixture.Clock.GetUtcNow(), state.ActivatedAt);
    }

    [Fact]
    public async Task 状态里的版本更新时只改记录不回调()
    {
        // 回滚：装回旧版本（状态里记的版本更新），按设计不回调，只把记录改成现在这个版本，并清掉「上一版本」（再回滚是空操作，不来回翻）
        var states = new MemoryPluginStateStore();
        var recorder = new Recorder();
        var id = TestPlugin.IdOf<LifecycleRecorderPlugin>();
        await using var fixture = new ShellFixture();
        var upgraded = fixture.Clock.GetUtcNow() - TimeSpan.FromDays(1);
        await states.SaveAsync(
            new PluginState(id, SemanticVersion.Parse("2.0.0"), upgraded, upgraded, true) { PreviousVersion = SemanticVersion.Parse("1.0.0") },
            Ct);

        await using var site = await CreateAsync(fixture, states, recorder, [typeof(LifecycleRecorderPlugin)]);

        Assert.Empty(recorder.Events);

        var state = (await states.LoadAsync(Ct))[id];
        Assert.Equal(SemanticVersion.Parse("1.0.0"), state.Version);
        Assert.Null(state.PreviousVersion);
        Assert.True(state.IsActive);
        Assert.Equal(upgraded, state.FirstActivatedAt);
        Assert.Equal(fixture.Clock.GetUtcNow(), state.ActivatedAt);
    }

    [Fact]
    public async Task 宿主没在跑的时候被拿掉的插件只改记录()
    {
        // 记录为启用，但新 Shell 里没有：没有实例可回调，只把记录改成停用
        var states = new MemoryPluginStateStore();
        var recorder = new Recorder();
        var id = TestPlugin.IdOf<LifecycleRecorderPlugin>();
        await using var fixture = new ShellFixture();
        var before = fixture.Clock.GetUtcNow();
        await states.SaveAsync(new PluginState(id, SemanticVersion.Parse("1.0.0"), before, before, true), Ct);

        await using var site = await CreateAsync(fixture, states, recorder, [typeof(AlphaPlugin)]);

        Assert.Empty(recorder.Events);
        Assert.False((await states.LoadAsync(Ct))[id].IsActive);
    }

    [Fact]
    public async Task 回调抛异常不影响切换只记日志()
    {
        var sink = new LogSink();
        var recorder = new Recorder();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, new MemoryPluginStateStore(), recorder, [typeof(AlphaPlugin)], sink);

        var result = await site.ReloadAsync([typeof(AlphaPlugin), typeof(ThrowingLifecyclePlugin)], Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Contains(site.Shell.Plugins, static p => p.Context.Id == TestPlugin.IdOf<ThrowingLifecyclePlugin>());
        var failure = Assert.Single(sink.Entries, static e => e.Level == LogLevel.Error && e.Message.Contains("OnActivatedAsync", StringComparison.Ordinal));
        Assert.Contains(TestPlugin.IdOf<ThrowingLifecyclePlugin>(), failure.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(failure.Exception);
    }

    [Fact]
    public async Task 状态存储读不出来时整个跳过并告警()
    {
        var sink = new LogSink();
        var recorder = new Recorder();
        await using var fixture = new ShellFixture();

        await using var site = await CreateAsync(fixture, new UnavailableStateStore(), recorder, [typeof(LifecycleRecorderPlugin)], sink);

        Assert.True(site.ShellHost.IsReady);
        Assert.False(site.Shell.IsSafeMode);
        Assert.Empty(recorder.Events);
        Assert.Single(sink.Entries, static e => e.Level == LogLevel.Warning && e.Message.Contains("插件激活状态", StringComparison.Ordinal));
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
