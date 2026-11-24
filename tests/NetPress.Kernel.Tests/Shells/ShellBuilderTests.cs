using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>
/// Shell 构建：插件在 Configure 里注册的钩子经 Shell 容器的作用域调度（内置模块同层按 ID 排序）、生命周期钩子与回调按顺序触发；
/// Configure / ConfigureServices 抛异常、消费没人开放的注册表、容器校验失败（冻结步）都让构建失败并指出步骤与插件，旧 Shell 继续服务；
/// 单个插件替换核心服务只告警，两个插件替换同一核心服务时失败，除非恰好一方在清单的 replaces 里声明；插件开放的注册表供依赖它的插件登记并可注入。
/// </summary>
public sealed class ShellBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 钩子经Shell作用域调度_生命周期钩子与回调按顺序触发()
    {
        await using var fixture = new ShellFixture();
        var recorder = new Recorder();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(BetaPlugin), typeof(AlphaPlugin)],
            configure: static k => k.ConfigureShell(static o => o.ForwardedServices.Add(typeof(Recorder))),
            hostServices: s => s.AddSingleton(recorder),
            cancellationToken: Ct);

        // —— 步骤：Configure 里注册的钩子经 Shell 容器的作用域调度，内置模块同层按 ID 排序 ——
        await using (var scope = site.CreateScope())
        {
            var hooks = scope.ServiceProvider.GetRequiredService<IHooks>();

            Assert.Equal("t|alpha|beta", hooks.Apply(TestHooks.Title, "t", 0));
            await hooks.DoAsync(TestHooks.Ping, "x", Ct);
            Assert.Equal(["alpha:x"], recorder.Events);
            Assert.Equal([TestPlugin.IdOf<AlphaPlugin>(), TestPlugin.IdOf<BetaPlugin>()], site.Shell.Plugins.Select(static p => p.Context.Id));
            Assert.Equal(site.Shell.Plugins.Select(static p => p.Context.Id), site.Shell.Descriptor.Plugins.Select(static p => p.Id));
            Assert.Equal(
                [ShellBuildStep.Resolve, ShellBuildStep.Load, ShellBuildStep.ConfigureServices, ShellBuildStep.Configure, ShellBuildStep.Theme, ShellBuildStep.Freeze, ShellBuildStep.Migrate, ShellBuildStep.Ready],
                site.Shell.Report.Steps.Select(static s => s.Step));
            Assert.Same(site.Shell.Descriptor, scope.ServiceProvider.GetRequiredService<NetPress.Shells.ShellDescriptor>());
            Assert.Same(site.Shell.Hooks, scope.ServiceProvider.GetRequiredService<HookTable>());
        }

        // —— 步骤：启用时生命周期钩子、托管服务与回调按顺序触发 ——
        var enabled = await site.ReloadAsync([typeof(AlphaPlugin), typeof(LifecyclePlugin), typeof(HostedServicePlugin)], Ct);
        Assert.True(enabled.Succeeded, enabled.Error?.Message);
        await enabled.Retirement!;
        Assert.Equal(["plugins-configured:2", "ready:2", "ticker:start", "activated:2", "on-activated"], recorder.Events.Skip(1));

        // —— 步骤：停用时回调、下线钩子与托管服务停止按顺序触发 ——
        var disabled = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(disabled.Succeeded, disabled.Error?.Message);
        var retirement = await disabled.Retirement!;

        Assert.Equal(["on-deactivating", "retiring:2", "ticker:stop"], recorder.Events.Skip(6));
        Assert.Equal(0, retirement.ActiveAtRetire);
        Assert.False(retirement.DrainTimedOut);
    }

    [Fact]
    public async Task 构建失败时指出步骤与插件且旧Shell继续服务()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(plugins: [typeof(AlphaPlugin)], cancellationToken: Ct);
        var before = site.Shell;

        // —— 步骤：Configure 抛异常 ——
        var configure = await site.ReloadAsync([typeof(AlphaPlugin), TestPlugin.Of<ThrowingConfigurePlugin>(origin: PluginOrigin.Development)], Ct);

        Assert.False(configure.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, configure.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<ThrowingConfigurePlugin>(), configure.Error.PluginId);
        Assert.Contains("Configure 炸了", configure.Error.Message, StringComparison.Ordinal);
        Assert.Same(before, site.Shell);
        Assert.False(before.IsRetired);

        // —— 步骤：ConfigureServices 抛异常 ——
        var services = await site.ReloadAsync([typeof(AlphaPlugin), typeof(ThrowingServicesPlugin)], Ct);

        Assert.Equal(ShellBuildStep.ConfigureServices, services.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<ThrowingServicesPlugin>(), services.Error.PluginId);

        // —— 步骤：没有插件开放注册表时 Configure 失败并指出消费方 ——
        var registry = await site.ReloadAsync([typeof(RegistryConsumerPlugin)], Ct);

        Assert.Equal(ShellBuildStep.Configure, registry.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<RegistryConsumerPlugin>(), registry.Error.PluginId);
        Assert.Contains("IColorRegistry", registry.Error.Message, StringComparison.Ordinal);

        // —— 步骤：容器校验失败时构建失败在冻结步骤 ——
        var freeze = await site.ReloadAsync([typeof(BrokenDependencyPlugin)], Ct);

        Assert.Equal(ShellBuildStep.Freeze, freeze.Error!.Step);
        Assert.Contains("IMissing", freeze.Error.Message, StringComparison.Ordinal);
        Assert.Same(before, site.Shell);
    }

    [Fact]
    public async Task 单个插件替换核心服务只告警_两个插件替换同一核心服务时失败除非恰好一方声明()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(ReplacingPlugin)],
            configure: static k => k.AddShellServices(static (services, _) => services.AddSingleton<IGreeting, CoreGreeting>()),
            cancellationToken: Ct);

        // —— 步骤：单个插件替换核心服务只告警 ——
        await using (var scope = site.CreateScope())
        {
            Assert.Equal("plugin", scope.ServiceProvider.GetRequiredService<IGreeting>().Say());
            Assert.Single(site.Shell.Report.ReplacedServices);
            Assert.Single(site.Shell.Report.Warnings);
        }

        // —— 步骤：两个插件都替换时构建失败 ——
        var conflict = await site.ReloadAsync([typeof(ReplacingPlugin), typeof(AnotherReplacingPlugin)], Ct);
        Assert.Equal(ShellBuildStep.ConfigureServices, conflict.Error!.Step);
        Assert.Contains("都替换了核心服务", conflict.Error.Message, StringComparison.Ordinal);

        // —— 步骤：恰好一方在清单里声明了 replaces 就通过，没声明的那方告警 ——
        var declared = await site.ReloadAsync(
            [TestPlugin.Of<ReplacingPlugin>(static m => m.Replaces = [typeof(IGreeting).FullName!]), typeof(AnotherReplacingPlugin)],
            Ct);
        Assert.True(declared.Succeeded, declared.Error?.Message);
        await using var replaced = site.CreateScope();
        Assert.Equal("plugin", replaced.ServiceProvider.GetRequiredService<IGreeting>().Say());
        Assert.Collection(
            site.Shell.Report.ReplacedServices.OrderBy(static r => r.PluginId, StringComparer.Ordinal),
            r => Assert.False(r.Declared),
            r => Assert.True(r.Declared));
        Assert.Contains(site.Shell.Report.Warnings, static w => w.Contains("没有在清单的 replaces 里声明", StringComparison.Ordinal));

        // —— 步骤：多注册文档变换接口即使核心先登记，多插件同时追加也不误报替换 ——
        await using var transformFixture = new ShellFixture();
        await using var transformSite = await transformFixture.CreateSiteAsync(
            plugins: [typeof(DocumentTransformPluginA), typeof(DocumentTransformPluginB)],
            configure: static k => k.AddShellServices(static (services, _) => services.AddSingleton<NetPress.Assets.IPublicDocumentTransform, DummyDocumentTransform>()),
            cancellationToken: Ct);
        Assert.Empty(transformSite.Shell.Report.ReplacedServices);
        Assert.Empty(transformSite.Shell.Report.Warnings);
        await using var transformScope = transformSite.CreateScope();
        Assert.Equal(3, transformScope.ServiceProvider.GetServices<NetPress.Assets.IPublicDocumentTransform>().Count());
    }

    private sealed class DummyDocumentTransform : NetPress.Assets.IPublicDocumentTransform
    {
        public ValueTask<string?> TransformAsync(Microsoft.AspNetCore.Http.HttpContext http, string html, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(null);
    }

    private sealed class DocumentTransformPluginA : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddScoped<NetPress.Assets.IPublicDocumentTransform, DummyDocumentTransform>();
    }

    private sealed class DocumentTransformPluginB : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddScoped<NetPress.Assets.IPublicDocumentTransform, DummyDocumentTransform>();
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
}
