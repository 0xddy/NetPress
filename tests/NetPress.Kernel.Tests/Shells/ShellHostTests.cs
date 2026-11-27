using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>
/// Shell 宿主：切换后旧 Shell 等在途请求归零才释放、排空超时则强制释放并记下在途数；持续请求下反复切换零失败；
/// 启动时构建失败退回安全模式（默认描述是全部内置模块加默认主题）、安全模式也失败时启动抛出；
/// 描述版本号变大时轮询器重建 Shell、停机后当前 Shell 释放且不可再进入；中间件把未匹配宿主端点的请求交给当前 Shell、未就绪时返回 503。
/// </summary>
public sealed class ShellHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 旧运行时正常等待不告警_持续引用需排查_解除引用后自动回收()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);
        var (holder, weak) = Hold(site.ShellHost);
        var result = await site.ReloadAsync([typeof(BetaPlugin)], Ct);
        fixture.Clock.Advance(PluginLoader.LeakGracePeriod);
        Collect();
        Assert.Equal(1, site.ShellHost.Diagnostics().RetiredAlive);
        Assert.Equal(0, site.ShellHost.Diagnostics().RetiredLingering);

        ReleaseRequest(holder);
        await result.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Collect();
        Assert.Equal(0, site.ShellHost.Diagnostics().RetiredLingering);
        fixture.Clock.Advance(PluginLoader.LeakGracePeriod);
        Assert.Equal(1, site.ShellHost.Diagnostics().RetiredLingering);

        holder.Value = null;
        for (var i = 0; i < 10 && weak.IsAlive; i++)
        {
            Collect();
            await Task.Delay(10, Ct);
        }
        Assert.False(weak.IsAlive);
        Assert.Equal(0, site.ShellHost.Diagnostics().RetiredAlive);
        Assert.Equal(0, site.ShellHost.Diagnostics().RetiredLingering);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (StrongBox<ShellContext?> Holder, WeakReference Weak) Hold(ShellHost host)
    {
        var old = host.Enter();
        return (new StrongBox<ShellContext?>(old), new WeakReference(old));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReleaseRequest(StrongBox<ShellContext?> holder) => holder.Value!.Exit();

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [Fact]
    public async Task 切换后旧Shell等在途请求归零才释放_排空超时则强制释放()
    {
        await using var fixture = new ShellFixture();

        // —— 步骤：旧 Shell 等在途请求归零才释放 ——
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);

        var old = site.ShellHost.Enter();
        var result = await site.ReloadAsync([typeof(BetaPlugin)], Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.NotSame(old, site.Shell);
        Assert.True(old.IsRetired);
        Assert.False(old.TryEnter());
        Assert.False(result.Retirement!.IsCompleted);

        old.Exit();
        var retirement = await result.Retirement.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(1, retirement.ActiveAtRetire);
        Assert.False(retirement.DrainTimedOut);
        Assert.Equal(2, site.Shell.Descriptor.Version);
        Assert.Same(site.Shell, site.ShellHost.Enter());
        site.Shell.Exit();

        // —— 步骤：排空超时后强制释放并记下在途数（超时走可控时钟） ——
        await using var impatient = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: static k => k.ConfigureShell(static o => o.DrainTimeout = TimeSpan.FromMilliseconds(50)),
            cancellationToken: Ct);

        var stuck = impatient.ShellHost.Enter();
        var timedOut = await impatient.ReloadAsync([typeof(BetaPlugin)], Ct);

        for (var i = 0; i < 500 && !timedOut.Retirement!.IsCompleted; i++)
        {
            fixture.Clock.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(10, Ct);
        }

        var forced = await timedOut.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(forced.DrainTimedOut);
        Assert.Equal(1, forced.ActiveAtRetire);
        stuck.Exit();
    }

    [Fact]
    public async Task 持续请求下反复切换零失败()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: static k => k.ConfigureShell(static o => o.ConfigurePipeline = static (app, ctx) => app.Run(http => http.Response.WriteAsync($"shell {ctx.Descriptor.Version}", http.RequestAborted))),
            cancellationToken: Ct);

        var retirements = new List<Task<ShellRetireReport>>();
        var requestsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloads = Task.Run(
            async () =>
            {
                // 先启动请求，避免线程池在工作任务开始前就跑完全部切换。
                await requestsStarted.Task.WaitAsync(Ct);
                for (var i = 0; i < 20; i++)
                {
                    var result = await site.ReloadAsync(i % 2 == 0 ? [typeof(BetaPlugin)] : [typeof(AlphaPlugin), typeof(BetaPlugin)], Ct);
                    Assert.True(result.Succeeded, result.Error?.Message);
                    retirements.Add(result.Retirement!);
                }
            },
            Ct);

        var served = 0;
        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(
            async () =>
            {
                while (!reloads.IsCompleted)
                {
                    requestsStarted.TrySetResult();
                    var response = await site.SendAsync("/anything", Ct);
                    Assert.Equal(200, response.StatusCode);
                    Assert.StartsWith("shell ", response.Body, StringComparison.Ordinal);
                    Interlocked.Increment(ref served);
                }
            },
            Ct)).ToArray();

        await reloads;
        await Task.WhenAll(workers);
        var reports = await Task.WhenAll(retirements);

        Assert.True(served > 0);
        Assert.Equal(21, site.Shell.Descriptor.Version);
        Assert.All(reports, static r => Assert.False(r.DrainTimedOut));
        var response = await site.SendAsync("/", Ct);
        Assert.Equal("shell 21", response.Body);
    }

    [Fact]
    public async Task 启动时构建失败退回安全模式_默认描述是全部内置模块_安全模式也失败则抛出()
    {
        await using var fixture = new ShellFixture();

        // —— 步骤：启动时构建失败退回安全模式（只剩内置模块） ——
        await using var site = await fixture.CreateSiteAsync(
            plugins:
            [
                typeof(AlphaPlugin),
                TestPlugin.Of<BetaPlugin>(origin: PluginOrigin.Development),
                TestPlugin.Of<ThrowingConfigurePlugin>(origin: PluginOrigin.Development),
            ],
            cancellationToken: Ct);

        Assert.True(site.Shell.IsSafeMode);
        Assert.NotNull(site.ShellHost.SafeMode);
        Assert.Equal(ShellBuildStep.Configure, site.ShellHost.SafeMode.Error.Step);
        Assert.Equal(TestPlugin.IdOf<ThrowingConfigurePlugin>(), site.ShellHost.SafeMode.Error.PluginId);
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(1, site.Shell.Descriptor.Version);
        Assert.True(site.ShellHost.Diagnostics().IsSafeMode);

        // —— 步骤：安全模式下 ShellChanges 基于持久化目标描述停用故障插件，保留健康第三方插件与主题 ——
        await site.Store.SaveAsync(site.ShellHost.SafeMode.Requested with { Theme = "custom-theme" }, Ct);
        await using (var safeScope = site.CreateScope())
        {
            var changes = new ShellChanges(site.ShellHost, site.Store, site.Catalog, new FakeThemes().Add("custom-theme"));
            var effective = await changes.EffectiveDescriptorAsync(Ct);
            Assert.Equal("custom-theme", effective.Theme);
            Assert.Contains(effective.Plugins, p => p.Id == TestPlugin.IdOf<BetaPlugin>());
            Assert.Contains(effective.Plugins, p => p.Id == TestPlugin.IdOf<ThrowingConfigurePlugin>());

            var recovered = await changes.DisablePluginAsync(TestPlugin.IdOf<ThrowingConfigurePlugin>(), withDependents: false, Ct);
            Assert.Equal(ShellChangeKind.Applied, recovered.Kind);
            Assert.False(site.Shell.IsSafeMode);
            Assert.Null(site.ShellHost.SafeMode);
            Assert.Equal("custom-theme", site.Shell.Descriptor.Theme);
            Assert.Equal([TestPlugin.IdOf<AlphaPlugin>(), TestPlugin.IdOf<BetaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
        }

        // —— 步骤：默认描述是全部内置模块（按 ID 排序）加默认主题，不含开发目录里的插件 ——
        var descriptor = await site.ShellHost.CreateDefaultDescriptorAsync(7, Ct);

        Assert.Equal(7, descriptor.Version);
        Assert.Equal("twentytwentyfive", descriptor.Theme);
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>()], descriptor.Plugins.Select(static p => p.Id));

        // —— 步骤：已安装插件单版本也不静默越过描述符版本锁 ——
        await using var pinnedSite = await fixture.CreateSiteAsync(
            plugins: [TestPlugin.Of<AlphaPlugin>(static m => m.Version = "2.0.0", PluginOrigin.Installed)],
            cancellationToken: Ct);
        var mismatched = pinnedSite.Shell.Descriptor with
        {
            Version = pinnedSite.Shell.Descriptor.Version + 1,
            Plugins = [new NetPress.Shells.PluginRef(TestPlugin.IdOf<AlphaPlugin>(), NuGet.Versioning.SemanticVersion.Parse("1.0.0"))],
        };
        var pinResult = await pinnedSite.ShellHost.ReloadAsync(mismatched, Ct);
        Assert.False(pinResult.Succeeded);
        Assert.Equal(ShellBuildStep.Resolve, pinResult.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<AlphaPlugin>(), pinResult.Error.PluginId);

        // —— 步骤：安全模式也失败时启动抛出 ——
        var ex = await Assert.ThrowsAsync<ShellNotReadyException>(() => fixture.CreateSiteAsync(plugins: [typeof(ThrowingConfigurePlugin)], cancellationToken: Ct));

        Assert.IsType<ShellBuildException>(ex.InnerException);
    }

    [Fact]
    public async Task 描述版本号变大时轮询器重建Shell_停机后当前Shell释放且不可再进入()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);
        using var watcher = new ShellDescriptorWatcher(site.ShellHost, Options.Create(new ShellOptions()), NullLogger<ShellDescriptorWatcher>.Instance, fixture.Clock, site.Store);

        // —— 步骤：描述版本号变大时轮询器重建 Shell ——
        await site.Store.SaveAsync(site.DescriptorFor([typeof(AlphaPlugin)], version: 1), Ct);
        Assert.False(await watcher.CheckAsync(Ct));

        await site.Store.SaveAsync(site.DescriptorFor([typeof(BetaPlugin)], version: 2), Ct);
        Assert.True(await watcher.CheckAsync(Ct));

        Assert.Equal(2, site.Shell.Descriptor.Version);
        Assert.Equal([TestPlugin.IdOf<BetaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
        await Assert.ThrowsAsync<ShellDescriptorConflictException>(() => site.Store.SaveAsync(site.DescriptorFor([typeof(BetaPlugin)], version: 2), Ct));

        // —— 步骤：停机后当前 Shell 释放且不可再进入 ——
        var shell = site.Shell;

        await site.ShellHost.ShutdownAsync(Ct);

        Assert.False(site.ShellHost.IsReady);
        Assert.True(shell.IsRetired);
        Assert.Throws<ShellNotReadyException>(() => site.ShellHost.Enter());
    }

    [Fact]
    public async Task 中间件把未匹配宿主端点的请求交给当前Shell_未就绪时返回503()
    {
        // —— 步骤：未匹配宿主端点的请求交给当前 Shell，匹配了的放行 ——
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);

        var fallback = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(404, fallback.StatusCode);
        Assert.Contains("前端控制器", fallback.Body, StringComparison.Ordinal);

        var nextCalled = false;
        var middleware = new ShellMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, site.ShellHost);
        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(null, null, "host"));
        await middleware.InvokeAsync(context);
        Assert.True(nextCalled);
        Assert.Equal(0, site.Shell.ActiveRequests);

        // —— 步骤：Shell 未就绪时返回 503 并带 Retry-After ——
        await using var host = new ServiceCollection().AddLogging().AddNetPressKernel().BuildServiceProvider();
        var notReady = new ShellMiddleware(static _ => Task.CompletedTask, host.GetRequiredService<ShellHost>());
        var pending = new DefaultHttpContext();
        pending.Response.Body = new MemoryStream();

        await notReady.InvokeAsync(pending);

        Assert.Equal(503, pending.Response.StatusCode);
        Assert.Equal("2", pending.Response.Headers.RetryAfter);
    }
}
