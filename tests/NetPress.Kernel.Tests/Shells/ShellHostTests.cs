using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

public sealed class ShellHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 切换后旧Shell等在途请求归零才释放()
    {
        await using var fixture = new ShellFixture();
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
    }

    [Fact]
    public async Task 排空超时后强制释放并记下在途数()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: static k => k.ConfigureShell(static o => o.DrainTimeout = TimeSpan.FromMilliseconds(50)),
            cancellationToken: Ct);

        var old = site.ShellHost.Enter();
        var result = await site.ReloadAsync([typeof(BetaPlugin)], Ct);

        // 超时走可控时钟：推进时钟直到下线流程放弃等待
        for (var i = 0; i < 500 && !result.Retirement!.IsCompleted; i++)
        {
            fixture.Clock.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(10, Ct);
        }

        var retirement = await result.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(retirement.DrainTimedOut);
        Assert.Equal(1, retirement.ActiveAtRetire);
        old.Exit();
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
        var reloads = Task.Run(
            async () =>
            {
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
    public async Task 启动时构建失败退回安全模式()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin), TestPlugin.Of<ThrowingConfigurePlugin>(origin: PluginOrigin.Development)],
            cancellationToken: Ct);

        Assert.True(site.Shell.IsSafeMode);
        Assert.NotNull(site.ShellHost.SafeMode);
        Assert.Equal(ShellBuildStep.Configure, site.ShellHost.SafeMode.Error.Step);
        Assert.Equal(TestPlugin.IdOf<ThrowingConfigurePlugin>(), site.ShellHost.SafeMode.Error.PluginId);
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(1, site.Shell.Descriptor.Version);
        Assert.True(site.ShellHost.Diagnostics().IsSafeMode);

        // 管理员停用问题插件后恢复正常
        var fixedUp = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(fixedUp.Succeeded);
        Assert.False(site.Shell.IsSafeMode);
        Assert.Null(site.ShellHost.SafeMode);
    }

    [Fact]
    public async Task 安全模式也失败时启动抛出()
    {
        await using var fixture = new ShellFixture();

        var ex = await Assert.ThrowsAsync<ShellNotReadyException>(() => fixture.CreateSiteAsync(plugins: [typeof(ThrowingConfigurePlugin)], cancellationToken: Ct));

        Assert.IsType<ShellBuildException>(ex.InnerException);
    }

    [Fact]
    public async Task 停机后当前Shell释放且不可再进入()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);
        var shell = site.Shell;

        await site.ShellHost.ShutdownAsync(Ct);

        Assert.False(site.ShellHost.IsReady);
        Assert.True(shell.IsRetired);
        Assert.Throws<ShellNotReadyException>(() => site.ShellHost.Enter());
    }

    [Fact]
    public async Task 描述版本号变大时轮询器重建Shell()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);
        using var watcher = new ShellDescriptorWatcher(site.ShellHost, Options.Create(new ShellOptions()), NullLogger<ShellDescriptorWatcher>.Instance, fixture.Clock, site.Store);

        await site.Store.SaveAsync(site.DescriptorFor([typeof(AlphaPlugin)], version: 1), Ct);
        Assert.False(await watcher.CheckAsync(Ct));

        await site.Store.SaveAsync(site.DescriptorFor([typeof(BetaPlugin)], version: 2), Ct);
        Assert.True(await watcher.CheckAsync(Ct));

        Assert.Equal(2, site.Shell.Descriptor.Version);
        Assert.Equal([TestPlugin.IdOf<BetaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
        await Assert.ThrowsAsync<ShellDescriptorConflictException>(() => site.Store.SaveAsync(site.DescriptorFor([typeof(BetaPlugin)], version: 2), Ct));
    }

    [Fact]
    public async Task 默认描述是全部内置模块加默认主题()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(BetaPlugin), typeof(AlphaPlugin), TestPlugin.Of<ThrowingConfigurePlugin>(origin: PluginOrigin.Development)],
            cancellationToken: Ct);

        var descriptor = await site.ShellHost.CreateDefaultDescriptorAsync(7, Ct);

        Assert.Equal(7, descriptor.Version);
        Assert.Equal("aurora", descriptor.Theme);
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>(), TestPlugin.IdOf<BetaPlugin>()], descriptor.Plugins.Select(static p => p.Id));
    }

    [Fact]
    public async Task 中间件把未匹配宿主端点的请求交给当前Shell()
    {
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
    }

    [Fact]
    public async Task Shell未就绪时中间件返回503()
    {
        await using var host = new ServiceCollection().AddLogging().AddNetPressKernel().BuildServiceProvider();
        var middleware = new ShellMiddleware(static _ => Task.CompletedTask, host.GetRequiredService<ShellHost>());
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(503, context.Response.StatusCode);
        Assert.Equal("2", context.Response.Headers.RetryAfter);
    }
}
