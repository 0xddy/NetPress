using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel;

/// <summary>内核的注册入口。</summary>
public sealed class KernelBuilder
{
    internal KernelBuilder(IServiceCollection services)
    {
        Services = services;
    }

    /// <summary>宿主服务集合。</summary>
    public IServiceCollection Services { get; }

    /// <summary>登记编译期引用的内置模块（清单嵌在程序集里）。</summary>
    /// <param name="assemblies">内置模块程序集。</param>
    /// <returns>构建器。</returns>
    public KernelBuilder AddBuiltInPlugins(params IReadOnlyList<Assembly> assemblies) => AddBuiltInPlugins(true, assemblies);

    /// <summary>登记编译期引用的内置模块并指定其初始启用状态。</summary>
    /// <param name="enabledByDefault">是否加入默认站点描述。</param>
    /// <param name="assemblies">内置模块程序集。</param>
    /// <returns>构建器。</returns>
    public KernelBuilder AddBuiltInPlugins(bool enabledByDefault, params IReadOnlyList<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        Services.AddSingleton<IPluginSource>(new AssemblyPluginSource(assemblies) { EnabledByDefault = enabledByDefault });
        return this;
    }

    /// <summary>登记一个插件来源。</summary>
    /// <param name="source">来源。</param>
    /// <returns>构建器。</returns>
    public KernelBuilder AddPluginSource(IPluginSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Services.AddSingleton(source);
        return this;
    }

    /// <summary>调整 Shell 选项。</summary>
    /// <param name="configure">调整委托。</param>
    /// <returns>构建器。</returns>
    public KernelBuilder ConfigureShell(Action<ShellOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Services.Configure(configure);
        return this;
    }

    /// <summary>调整插件选项。</summary>
    /// <param name="configure">调整委托。</param>
    /// <returns>构建器。</returns>
    public KernelBuilder ConfigurePlugins(Action<PluginOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Services.Configure(configure);
        return this;
    }

    /// <summary>往每个 Shell 的容器里注册核心服务。</summary>
    /// <param name="configure">注册委托。</param>
    /// <returns>构建器。</returns>
    public KernelBuilder AddShellServices(Action<IServiceCollection, ShellBuildContext> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(configure));
        return this;
    }
}

/// <summary>把内核的宿主级服务注册到组合根。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册宿主级服务：时钟、插件目录与加载器、Shell 构建器与管理器、启动引导、描述轮询、开发目录监视。
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration">配置；给出时绑定 <c>Plugins</c> 与 <c>Shell</c> 两节。</param>
    /// <param name="configure">登记内置模块、调整选项。</param>
    /// <returns>同一个服务集合，便于链式调用。</returns>
    public static IServiceCollection AddNetPressKernel(this IServiceCollection services, IConfiguration? configuration = null, Action<KernelBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<PluginOptions>();
        services.AddOptions<ShellOptions>();
        if (configuration is not null)
        {
            services.Configure<PluginOptions>(configuration.GetSection(PluginOptions.SectionName));
            services.Configure<ShellOptions>(configuration.GetSection(ShellOptions.SectionName));
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginSource, DirectoryPluginSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginSource, InstalledPluginSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginSource, BundledPluginSource>(static _ =>
            new BundledPluginSource(Path.Combine(AppContext.BaseDirectory, "bundled-plugins"))));
        services.TryAddSingleton<PackagePipeline>();
        services.TryAddSingleton<IPluginInstaller, PluginInstaller>();
        // 插件安装器也是一种包同步器；主题安装器照此登记（ServiceDescriptor.Singleton<IPackageSynchronizer, IThemeInstaller>），启动与描述轮询时依次同步
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPackageSynchronizer, IPluginInstaller>(static sp => sp.GetRequiredService<IPluginInstaller>()));
        services.TryAddSingleton<IPluginStateStore, MemoryPluginStateStore>();
        services.TryAddSingleton<NetPress.Plugins.IDistributedLock, InProcessLock>();
        services.TryAddSingleton<SiteMutationLock>();
        services.TryAddSingleton<IPluginCatalog, PluginCatalog>();
        services.TryAddSingleton<PluginLoader>();
        services.TryAddSingleton<IShellContextBuilder, ShellBuilder>();
        services.TryAddSingleton<ShellHost>();
        services.TryAddSingleton<IPluginUpdater, PluginUpdater>();
        services.TryAddSingleton<PluginCircuitBreaker>();
        services.TryAddSingleton<IPluginFaultReporter>(static sp => sp.GetRequiredService<PluginCircuitBreaker>());
        services.TryAddSingleton<PluginUpdateChecker>();
        services.AddHostedService<ShellBootstrapper>();
        services.AddHostedService<ShellDescriptorWatcher>();
        services.AddHostedService<DevPluginWatcher>();
        services.AddHostedService(static sp => sp.GetRequiredService<PluginCircuitBreaker>());
        services.AddHostedService(static sp => sp.GetRequiredService<PluginUpdateChecker>());

        configure?.Invoke(new KernelBuilder(services));
        return services;
    }
}
