using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Plugins;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>过滤器里必定抛异常的插件：钩子表按隔离策略计一次错误，够阈值就熔断。</summary>
public sealed class FaultyFilterPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.Filter(TestHooks.Title, static (_, _) => throw new InvalidOperationException("过滤器炸了"), id: "boom");
    }
}

/// <summary>依赖 <see cref="FaultyFilterPlugin"/> 的插件：被依赖者熔断时它要跟着停用。</summary>
public sealed class DependentPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.Filter(TestHooks.Title, static (v, _) => v + "|dependent", id: "suffix");
    }
}

/// <summary>
/// 熔断与自动暂停：钩子里连续出错达到阈值就把插件（连同依赖它的插件）从站点描述里拿掉并重建 Shell、
/// 内置模块只记严重日志、关掉自动暂停只告警、钩子之外上报的错误一样算、恢复加回描述、更新后的观察期内改为回滚。
/// </summary>
public sealed class PluginCircuitBreakerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 连续出错达到阈值时停用插件并改站点描述()
    {
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        var sink = new LogSink();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, [typeof(AlphaPlugin), Installed<FaultyFilterPlugin>()], sink);
        var breaker = await BreakerAsync(site);

        Fault(site, 3);

        await WaitForLogAsync(sink, "已被熔断停用");
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>()], site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(2, site.ShellHost.Current.Descriptor.Version);
        Assert.Equal(2, site.Store.Current!.Version);
        Assert.DoesNotContain(site.Store.Current.Plugins, p => p.Id == id);
        Assert.Equal(1, breaker.Trips);

        var state = (await StatesAsync(site))[id];
        Assert.True(state.IsSuspended);
        Assert.Equal(fixture.Clock.GetUtcNow(), state.SuspendedAt);
        Assert.Contains("达到阈值", state.SuspendedReason!, StringComparison.Ordinal);
        Assert.False(state.IsActive);

        var suspended = Assert.Single(sink.Entries, static e => e.Message.Contains("已被熔断停用", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, suspended.Level);
        Assert.Contains(id, suspended.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 熔断时连带停用依赖它的插件()
    {
        var faulty = TestPlugin.IdOf<FaultyFilterPlugin>();
        var dependent = TestPlugin.IdOf<DependentPlugin>();
        var sink = new LogSink();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(
            fixture,
            [typeof(AlphaPlugin), Installed<FaultyFilterPlugin>(), DependsOnFaulty()],
            sink);
        await BreakerAsync(site);
        Assert.Contains(site.Shell.Plugins, p => p.Context.Id == dependent);

        Fault(site, 3);

        await WaitForLogAsync(sink, "已被熔断停用");
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>()], site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(2, site.Store.Current!.Version);

        var states = await StatesAsync(site);
        Assert.Contains("达到阈值", states[faulty].SuspendedReason!, StringComparison.Ordinal);
        Assert.True(states[dependent].IsSuspended);
        Assert.Contains(faulty, states[dependent].SuspendedReason!, StringComparison.Ordinal);
        Assert.Contains("连带停用 1 个", Assert.Single(sink.Entries, static e => e.Message.Contains("已被熔断停用", StringComparison.Ordinal)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 内置模块达到阈值不停用只记严重日志()
    {
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        var sink = new LogSink();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, [typeof(AlphaPlugin), typeof(FaultyFilterPlugin)], sink);
        var breaker = await BreakerAsync(site);

        Fault(site, 3);

        await WaitForLogAsync(sink, "内置模块不自动停用");
        var critical = Assert.Single(sink.Entries, static e => e.Level == LogLevel.Critical);
        Assert.Contains(id, critical.Message, StringComparison.Ordinal);
        Assert.Contains(id, site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(1, site.ShellHost.Current.Descriptor.Version);
        Assert.Equal(1, site.Store.Current!.Version);
        Assert.Equal(0, breaker.Trips);
        Assert.False((await StatesAsync(site))[id].IsSuspended);
    }

    [Fact]
    public async Task 关掉自动暂停时只告警()
    {
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        var sink = new LogSink();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, [typeof(AlphaPlugin), Installed<FaultyFilterPlugin>()], sink, static options => options.AutoSuspend = false);
        var breaker = await BreakerAsync(site);

        Fault(site, 3);

        await WaitForLogAsync(sink, "自动暂停已关闭");
        var warning = Assert.Single(sink.Entries, static e => e.Message.Contains("自动暂停已关闭", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(id, site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(1, site.Store.Current!.Version);
        Assert.Equal(0, breaker.Trips);
        Assert.False((await StatesAsync(site))[id].IsSuspended);
    }

    [Fact]
    public async Task 钩子之外上报的错误达到阈值一样熔断()
    {
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        var sink = new LogSink();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, [typeof(AlphaPlugin), Installed<FaultyFilterPlugin>()], sink);
        var breaker = await BreakerAsync(site);

        for (var i = 0; i < 3; i++)
        {
            breaker.Report(id, new InvalidOperationException("任务里炸了"));
        }

        await WaitForLogAsync(sink, "已被熔断停用");
        Assert.DoesNotContain(id, site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(2, site.Store.Current!.Version);
        Assert.Equal(3, sink.Entries.Count(static e => e.Message.Contains("上报错误", StringComparison.Ordinal)));

        // 上报的错误也记进当前 Shell 的故障窗口，所以原因仍是「故障窗口内出错 N 次」
        // （熔断器已经挂在故障追踪器上，先收到它的事件；Report 里再调一次 OnFaulted 会被 _inFlight 挡住）
        Assert.Contains("达到阈值", (await StatesAsync(site))[id].SuspendedReason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 手动熔断再恢复加回描述并清掉标记()
    {
        var id = TestPlugin.IdOf<FaultyFilterPlugin>();
        await using var fixture = new ShellFixture();
        await using var site = await CreateAsync(fixture, [typeof(AlphaPlugin), Installed<FaultyFilterPlugin>()]);
        var breaker = await BreakerAsync(site);
        var states = site.HostServices.GetRequiredService<IPluginStateStore>();

        var never = await breaker.ResumeAsync(id, Ct);
        Assert.False(never.Succeeded);
        Assert.Equal("not-suspended", never.Code);
        Assert.Contains("没有被熔断", never.Message!, StringComparison.Ordinal);

        var suspended = await breaker.SuspendAsync(id, "诊断页手动停用", Ct);

        Assert.True(suspended.Succeeded, suspended.Message);
        Assert.Equal("suspended", suspended.Code);
        Assert.DoesNotContain(id, site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal("诊断页手动停用", (await StatesAsync(site))[id].SuspendedReason);
        Assert.Equal(1, breaker.Trips);

        var resumed = await breaker.ResumeAsync(id, Ct);

        Assert.True(resumed.Succeeded, resumed.Message);
        Assert.Equal("resumed", resumed.Code);
        Assert.Equal("1.0.0", resumed.To!.ToNormalizedString());
        Assert.Contains(id, site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(3, site.Store.Current!.Version);
        Assert.Contains(site.Store.Current.Plugins, p => p.Id == id);
        var state = (await StatesAsync(site))[id];
        Assert.False(state.IsSuspended);
        Assert.Null(state.SuspendedReason);
        Assert.False(site.ShellHost.Current.Hooks.Faults.IsFaulted(id));

        // 还在描述里却带着暂停标记（手动改过描述）：只清标记，不动描述
        await states.SaveAsync(state with { SuspendedAt = fixture.Clock.GetUtcNow(), SuspendedReason = "手改的" }, Ct);

        var cleared = await breaker.ResumeAsync(id, Ct);

        Assert.True(cleared.Succeeded, cleared.Message);
        Assert.Contains("已经在站点描述里", cleared.Message!, StringComparison.Ordinal);
        Assert.Equal(3, site.Store.Current.Version);
        Assert.False((await StatesAsync(site))[id].IsSuspended);
    }

    [Fact]
    public async Task 更新后的观察期内熔断回滚到上一版本()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var feed = TestFeed.WriteFeed(root, "1.0.0", "1.1.0");
            var sink = new LogSink();
            await using var fixture = new ShellFixture();
            await using var site = await TestFeed.CreateSiteAsync(
                fixture,
                root,
                options => options.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }),
                services => services.AddLogSink(sink),
                static kernel => kernel.ConfigureShell(static shell =>
                {
                    shell.Hooks.FaultThreshold = 3;
                    shell.Hooks.FaultWindow = TimeSpan.FromHours(1);
                }));
            var installer = site.HostServices.GetRequiredService<IPluginInstaller>();
            Assert.True((await installer.InstallAsync(TestFeed.PluginId, "1.0.0", cancellationToken: Ct)).Succeeded);
            await TestFeed.EnableAsync(site, TestFeed.PluginId, "1.0.0");
            var updater = site.HostServices.GetRequiredService<IPluginUpdater>();
            Assert.True((await updater.UpdateAsync(TestFeed.PluginId, "1.1.0", Ct)).Succeeded);
            Assert.NotNull(updater.FindObservation(TestFeed.PluginId));
            var breaker = await BreakerAsync(site);

            // 新版本在钩子里连抛三次（包里的插件没有会抛的钩子，直接记进故障窗口）
            for (var i = 0; i < 3; i++)
            {
                site.ShellHost.Current.Hooks.Faults.Record(TestFeed.PluginId);
            }

            // 「回滚到」那条日志在回滚开始前就写了：等回滚做完（RollbackAsync 成功返回后 Trips 才加一）再看结果
            await WaitForLogAsync(sink, "回滚到 1.0.0");
            await TestFeed.WaitAsync(() => breaker.Trips == 1, () => $"熔断回滚做完；实际日志：{string.Join(" / ", sink.Entries.Select(static e => e.Message))}");
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            Assert.Contains(TestFeed.PluginId, site.ShellHost.Current.Plugins.Select(static p => p.Context.Id));
            Assert.Null(updater.FindObservation(TestFeed.PluginId));
            Assert.Equal(4, site.Store.Current!.Version);
            Assert.Equal(1, breaker.Trips);

            var state = (await StatesAsync(site))[TestFeed.PluginId];
            Assert.Equal("1.0.0", state.Version.ToNormalizedString());
            Assert.Null(state.PreviousVersion);   // 回滚之后没有「上一版本」了
            Assert.False(state.IsSuspended);
            Assert.True(state.IsActive);
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    /// <summary>类型插件当作已安装的插件：熔断只对非内置模块生效。</summary>
    private static TypePluginSource.Entry Installed<TPlugin>()
        where TPlugin : Plugin
        => TestPlugin.Of<TPlugin>(origin: PluginOrigin.Installed);

    /// <summary>清单里声明依赖 <see cref="FaultyFilterPlugin"/> 的插件。</summary>
    private static TypePluginSource.Entry DependsOnFaulty() =>
        TestPlugin.Of<DependentPlugin>(
            static manifest => manifest.Dependencies = new Dictionary<string, string>(StringComparer.Ordinal) { [TestPlugin.IdOf<FaultyFilterPlugin>()] = "*" },
            PluginOrigin.Installed);

    /// <summary>阈值 3、时间窗一小时（假时钟不走，三次就够）的站点，站点描述同步写进存储。</summary>
    private static async Task<TestSite> CreateAsync(ShellFixture fixture, IReadOnlyList<TypePluginSource.Entry> plugins, LogSink? sink = null, Action<PluginOptions>? configure = null)
    {
        var site = await fixture.CreateSiteAsync(
            plugins: plugins,
            configure: kernel =>
            {
                kernel.ConfigureShell(static shell =>
                {
                    shell.Hooks.FaultThreshold = 3;
                    shell.Hooks.FaultWindow = TimeSpan.FromHours(1);
                });
                kernel.ConfigurePlugins(options => configure?.Invoke(options));
            },
            hostServices: services =>
            {
                if (sink is not null)
                {
                    services.AddLogSink(sink);
                }
            },
            cancellationToken: Ct);
        try
        {
            await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
            return site;
        }
        catch
        {
            await site.DisposeAsync();
            throw;
        }
    }

    /// <summary>取宿主里的熔断器并订阅当前 Shell（测试夹具不跑后台服务）。</summary>
    private static async Task<PluginCircuitBreaker> BreakerAsync(TestSite site)
    {
        var breaker = site.HostServices.GetRequiredService<PluginCircuitBreaker>();
        await breaker.StartAsync(Ct);
        return breaker;
    }

    /// <summary>让当前 Shell 的钩子出错若干次。</summary>
    private static void Fault(TestSite site, int times)
    {
        for (var i = 0; i < times; i++)
        {
            site.ShellHost.Current.Hooks.Apply(TestHooks.Title, "", 0);
        }
    }

    private static Task<IReadOnlyDictionary<string, PluginState>> StatesAsync(TestSite site) =>
        site.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(Ct);

    /// <summary>熔断在后台任务里跑：轮询日志等它跑完。</summary>
    private static Task WaitForLogAsync(LogSink sink, string contains) =>
        TestFeed.WaitAsync(
            () => sink.Entries.Any(e => e.Message.Contains(contains, StringComparison.Ordinal)),
            () => $"日志里出现「{contains}」；实际日志：{string.Join(" / ", sink.Entries.Select(static e => e.Message))}");
}
