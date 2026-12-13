using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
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

    [Fact]
    public async Task ExtendContentModel在全部Configure之后执行且锁定结构修改()
    {
        Assert.False(ContentTypeNames.IsValid("work-region\n"));
        Assert.False(ContentTypeNames.IsValidSegment("work-region\n"));
        Assert.False(FieldNames.IsValid("seo_primary_a\n"));

        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(
            plugins:
            [
                TestPlugin.Of<LateContentPlugin>(origin: PluginOrigin.Development),
                TestPlugin.Of<EarlyModelExtenderPlugin>(origin: PluginOrigin.Development),
            ],
            hostServices: static services => services.AddSingleton<IShellRegistryContributor, ContentModelTestContributor>(),
            cancellationToken: Ct);

        Assert.Null(site.ShellHost.SafeMode);
        Assert.Contains(site.Shell.Registries.Entries, static e => e.DeclaredType == typeof(IContentTypeRegistry));
        var types = site.Shell.Services.GetRequiredService<IContentTypeRegistry>();
        var taxonomies = site.Shell.Services.GetRequiredService<ITaxonomyRegistry>();
        var lists = site.Shell.Services.GetRequiredService<NetPress.Admin.IAdminListRegistry>();
        Assert.NotNull(types.Get("late-item").Field("ext_flag"));
        Assert.NotNull(taxonomies.Get("late-tax").Field("ext_tax_note"));
        Assert.Contains(lists.Find("late-item")!.Columns, static c => c.Id == "ext_flag");

        var bypassContent = await site.ReloadAsync([TestPlugin.Of<LateContentPlugin>(origin: PluginOrigin.Development), TestPlugin.Of<BypassAddTypeInExtendPlugin>(origin: PluginOrigin.Development)], Ct);
        Assert.False(bypassContent.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, bypassContent.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<BypassAddTypeInExtendPlugin>(), bypassContent.Error.PluginId);
        Assert.IsType<InvalidOperationException>(bypassContent.Error.InnerException);

        var bypassTax = await site.ReloadAsync([TestPlugin.Of<LateContentPlugin>(origin: PluginOrigin.Development), TestPlugin.Of<BypassModifyTaxInExtendPlugin>(origin: PluginOrigin.Development)], Ct);
        Assert.False(bypassTax.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, bypassTax.Error!.Step);
        Assert.Equal(TestPlugin.IdOf<BypassModifyTaxInExtendPlugin>(), bypassTax.Error.PluginId);
        Assert.IsType<InvalidOperationException>(bypassTax.Error.InnerException);

        var missingContent = await site.ReloadAsync([TestPlugin.Of<MissingContentTargetPlugin>(origin: PluginOrigin.Development)], Ct);
        Assert.False(missingContent.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, missingContent.Error!.Step);
        Assert.IsType<KeyNotFoundException>(missingContent.Error.InnerException);

        var missingTax = await site.ReloadAsync([TestPlugin.Of<MissingTaxonomyTargetPlugin>(origin: PluginOrigin.Development)], Ct);
        Assert.False(missingTax.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, missingTax.Error!.Step);
        Assert.IsType<KeyNotFoundException>(missingTax.Error.InnerException);

        var missingList = await site.ReloadAsync([TestPlugin.Of<MissingListTargetPlugin>(origin: PluginOrigin.Development)], Ct);
        Assert.False(missingList.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, missingList.Error!.Step);
        Assert.IsType<KeyNotFoundException>(missingList.Error.InnerException);
    }

    private sealed class ContentModelTestContributor(ILoggerFactory loggerFactory) : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            registries.Add(typeof(IContentTypeRegistry), new ContentTypeRegistry(loggerFactory.CreateLogger<ContentTypeRegistry>()), RegistrySet.CorePluginId);
            registries.Add(typeof(ITaxonomyRegistry), new TaxonomyRegistry(loggerFactory.CreateLogger<TaxonomyRegistry>()), RegistrySet.CorePluginId);
        }
    }

    private sealed class EarlyModelExtenderPlugin : Plugin
    {
        public override void ExtendContentModel(IContentModelExtensionBuilder model)
        {
            foreach (var type in model.ContentTypes)
            {
                model.AddContentFields(type.Name, static f => f.Boolean("ext_flag", "Extended"));
                model.ConfigureAdminList(type.Name, static list => list.Column("ext_flag", "Extended"));
            }

            foreach (var taxonomy in model.Taxonomies)
            {
                model.AddTaxonomyFields(taxonomy.Name, static f => f.Text("ext_tax_note", "Note"));
            }
        }
    }

    private sealed class LateContentPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Taxonomies.Add("late-tax", static t => t.Label("Late tax").Public("late-tax"));
            shell.ContentTypes.Add("late-item", static t => t.Label("Late item").Public("/late/{slug}").Taxonomies("late-tax"));
        }
    }

    private sealed class BypassAddTypeInExtendPlugin : Plugin
    {
        private IContentTypeRegistry? _types;

        public override void Configure(IShellBuilder shell) => _types = shell.ContentTypes;

        public override void ExtendContentModel(IContentModelExtensionBuilder model) =>
            _types!.Add("illegal-type", static t => t.Label("Illegal"));
    }

    private sealed class BypassModifyTaxInExtendPlugin : Plugin
    {
        private ITaxonomyRegistry? _taxonomies;

        public override void Configure(IShellBuilder shell) => _taxonomies = shell.Taxonomies;

        public override void ExtendContentModel(IContentModelExtensionBuilder model) =>
            _taxonomies!.Modify("late-tax", static t => t.Label("Mutated"));
    }

    private sealed class MissingContentTargetPlugin : Plugin
    {
        public override void ExtendContentModel(IContentModelExtensionBuilder model) =>
            model.AddContentFields("missing-type", static f => f.Text("a", "A"));
    }

    private sealed class MissingTaxonomyTargetPlugin : Plugin
    {
        public override void ExtendContentModel(IContentModelExtensionBuilder model) =>
            model.AddTaxonomyFields("missing-tax", static f => f.Text("a", "A"));
    }

    private sealed class MissingListTargetPlugin : Plugin
    {
        public override void ExtendContentModel(IContentModelExtensionBuilder model) =>
            model.ConfigureAdminList("missing-type", static list => list.Column("a", "A"));
    }
}
