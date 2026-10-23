using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

public sealed class ShellBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件在Configure里注册的钩子经Shell容器的作用域调度()
    {
        await using var fixture = new ShellFixture();
        var recorder = new Recorder();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(BetaPlugin), typeof(AlphaPlugin)],
            configure: static k => k.ConfigureShell(static o => o.ForwardedServices.Add(typeof(Recorder))),
            hostServices: s => s.AddSingleton(recorder),
            cancellationToken: Ct);

        await using var scope = site.CreateScope();
        var hooks = scope.ServiceProvider.GetRequiredService<IHooks>();

        // 内置模块同层按 ID 排序：alpha-plugin 在 beta-plugin 之前
        Assert.Equal("t|alpha|beta", hooks.Apply(TestHooks.Title, "t", 0));
        await hooks.DoAsync(TestHooks.Ping, "x", Ct);
        Assert.Contains("alpha:x", recorder.Events);
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>(), TestPlugin.IdOf<BetaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
        Assert.Equal(site.Shell.Plugins.Select(static p => p.Context.Id), site.Shell.Descriptor.Plugins.Select(static p => p.Id));
        Assert.Equal(
            [ShellBuildStep.Resolve, ShellBuildStep.Load, ShellBuildStep.ConfigureServices, ShellBuildStep.Configure, ShellBuildStep.Theme, ShellBuildStep.Freeze, ShellBuildStep.Migrate, ShellBuildStep.Ready],
            site.Shell.Report.Steps.Select(static s => s.Step));
        Assert.Same(site.Shell.Descriptor, scope.ServiceProvider.GetRequiredService<NetPress.Shells.ShellDescriptor>());
        Assert.Same(site.Shell.Hooks, scope.ServiceProvider.GetRequiredService<HookTable>());
    }

    [Fact]
    public async Task Configure抛异常时构建失败并指出插件旧Shell继续服务()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);
        var before = site.Shell;

        var result = await site.ReloadAsync([typeof(AlphaPlugin), TestPlugin.Of<ThrowingConfigurePlugin>(origin: PluginOrigin.Development)], Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, result.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<ThrowingConfigurePlugin>(), result.Error.PluginId);
        Assert.Contains("Configure 炸了", result.Error.Message, StringComparison.Ordinal);
        Assert.Same(before, site.Shell);
        Assert.False(before.IsRetired);
    }

    [Fact]
    public async Task ConfigureServices抛异常时构建失败并指出插件()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);

        var result = await site.ReloadAsync([typeof(AlphaPlugin), typeof(ThrowingServicesPlugin)], Ct);

        Assert.Equal(ShellBuildStep.ConfigureServices, result.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<ThrowingServicesPlugin>(), result.Error.PluginId);
    }

    [Fact]
    public async Task 两个插件替换同一核心服务时构建失败除非恰好一方声明()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: static k => k.AddShellServices(static (services, _) => services.AddSingleton<IGreeting, CoreGreeting>()),
            cancellationToken: Ct);

        var conflict = await site.ReloadAsync([typeof(ReplacingPlugin), typeof(AnotherReplacingPlugin)], Ct);
        Assert.Equal(ShellBuildStep.ConfigureServices, conflict.Error!.Step);
        Assert.Contains("都替换了核心服务", conflict.Error.Message, StringComparison.Ordinal);

        var declared = await site.ReloadAsync(
            [TestPlugin.Of<ReplacingPlugin>(static m => m.Replaces = [typeof(IGreeting).FullName!]), typeof(AnotherReplacingPlugin)],
            Ct);
        Assert.True(declared.Succeeded, declared.Error?.Message);
        await using var scope = site.CreateScope();
        Assert.Equal("plugin", scope.ServiceProvider.GetRequiredService<IGreeting>().Say());
        Assert.Collection(
            site.Shell.Report.ReplacedServices.OrderBy(static r => r.PluginId, StringComparer.Ordinal),
            r => Assert.False(r.Declared),
            r => Assert.True(r.Declared));
        Assert.Contains(site.Shell.Report.Warnings, static w => w.Contains("没有在清单的 replaces 里声明", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 单个插件替换核心服务只告警()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(ReplacingPlugin)],
            configure: static k => k.AddShellServices(static (services, _) => services.AddSingleton<IGreeting, CoreGreeting>()),
            cancellationToken: Ct);

        await using var scope = site.CreateScope();
        Assert.Equal("plugin", scope.ServiceProvider.GetRequiredService<IGreeting>().Say());
        Assert.Single(site.Shell.Report.ReplacedServices);
        Assert.Single(site.Shell.Report.Warnings);
    }

    [Fact]
    public async Task 插件开放的注册表供依赖它的插件登记并可注入()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins:
            [
                TestPlugin.Of<RegistryConsumerPlugin>(static m => m.Dependencies = new Dictionary<string, string> { [TestPlugin.IdOf<RegistryProviderPlugin>()] = "^1.0.0" }),
                typeof(RegistryProviderPlugin),
            ],
            cancellationToken: Ct);

        var registry = site.Shell.Services.GetRequiredService<IColorRegistry>();

        Assert.Equal(["red"], registry.Colors);
        Assert.True(site.Shell.Registries.IsFrozen);
        // 内核自己带两个核心注册表（后台菜单、命令面板），插件开放的是第三个
        Assert.Equal(TestPlugin.IdOf<RegistryProviderPlugin>(), site.Shell.Registries.Entries.Single(static e => e.PluginId != RegistrySet.CorePluginId).PluginId);
        Assert.Equal([TestPlugin.IdOf<RegistryProviderPlugin>(), TestPlugin.IdOf<RegistryConsumerPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
    }

    [Fact]
    public async Task 没有插件开放注册表时Configure失败并指出消费方()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);

        var result = await site.ReloadAsync([typeof(RegistryConsumerPlugin)], Ct);

        Assert.Equal(ShellBuildStep.Configure, result.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<RegistryConsumerPlugin>(), result.Error.PluginId);
        Assert.Contains("IColorRegistry", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 容器校验失败时构建失败在冻结步骤()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);

        var result = await site.ReloadAsync([typeof(BrokenDependencyPlugin)], Ct);

        Assert.Equal(ShellBuildStep.Freeze, result.Error!.Step);
        Assert.Contains("IMissing", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 生命周期钩子与回调按顺序触发()
    {
        await using var fixture = new ShellFixture();
        var recorder = new Recorder();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: static k => k.ConfigureShell(static o => o.ForwardedServices.Add(typeof(Recorder))),
            hostServices: s => s.AddSingleton(recorder),
            cancellationToken: Ct);

        var enabled = await site.ReloadAsync([typeof(AlphaPlugin), typeof(LifecyclePlugin), typeof(HostedServicePlugin)], Ct);
        Assert.True(enabled.Succeeded, enabled.Error?.Message);
        await enabled.Retirement!;
        Assert.Equal(["plugins-configured:2", "ready:2", "ticker:start", "activated:2", "on-activated"], recorder.Events);

        var disabled = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(disabled.Succeeded, disabled.Error?.Message);
        var retirement = await disabled.Retirement!;

        Assert.Equal(["on-deactivating", "retiring:2", "ticker:stop"], recorder.Events.Skip(5));
        Assert.Equal(0, retirement.ActiveAtRetire);
        Assert.False(retirement.DrainTimedOut);
    }
}
