using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Admin;
using NetPress.Hooks;
using NetPress.Kernel.Admin;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Shells;
using NetPress.Themes;

namespace NetPress.Kernel.Shells;

/// <summary>由站点描述构建候选 Shell。</summary>
public interface IShellContextBuilder
{
    /// <summary>构建。失败时抛 <see cref="ShellBuildException"/>，带着步骤与插件 ID。</summary>
    /// <param name="descriptor">站点描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>构建好但还没有激活的 Shell。</returns>
    Task<ShellContext> BuildAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default);

    /// <summary>按可选优先插件来源构建（用于恢复随附版本时同版本号下强制加载 <see cref="PluginOrigin.Bundled"/>）。</summary>
    /// <param name="descriptor">站点描述。</param>
    /// <param name="preferredOrigins">指定插件的优先来源映射。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>构建好但还没有激活的 Shell。</returns>
    Task<ShellContext> BuildAsync(ShellDescriptor descriptor, IReadOnlyDictionary<string, PluginOrigin>? preferredOrigins, CancellationToken cancellationToken = default) =>
        BuildAsync(descriptor, cancellationToken);

    /// <summary>构建启动回退的 Shell。自定义构建器默认沿用原有的描述构建入口。</summary>
    Task<ShellContext> BuildSafeModeAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) => BuildAsync(descriptor, cancellationToken);

    /// <summary>构建主题预览 Shell：不执行数据库 DDL 迁移。</summary>
    Task<ShellContext> BuildPreviewAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) => BuildAsync(descriptor, cancellationToken);
}

/// <summary>
/// Shell 构建流程（13「Shell 构建流程」）：解析依赖并排序 → 加载程序集 → 组装容器（转发宿主单例、核心服务、
/// 插件 <see cref="Plugin.ConfigureServices"/>、替换冲突检查）→ 插件 <see cref="Plugin.Configure"/> → 冻结钩子表与注册表、
/// 构建并校验容器 → 组装管线 → 就绪钩子。每步计时，任何一步失败都带着插件 ID 抛出，旧 Shell 继续服务。
/// 容器在冻结步骤才真正构建，这样冻结后的钩子表与插件开放的注册表都能作为普通服务注入。
/// </summary>
public sealed class ShellBuilder : IShellContextBuilder
{
    private enum ShellBuildMode
    {
        Live,
        SafeMode,
        Preview,
    }

    private static readonly InProcessLock FallbackMigrationLock = new();

    private static readonly Type[] DefaultForwarded =
    [
        typeof(ILoggerFactory),
        typeof(TimeProvider),
        typeof(IConfiguration),
        typeof(IHostEnvironment),
        typeof(IWebHostEnvironment),
        // 插件的事务外协调也使用宿主同一把跨实例锁，不在每个 Shell 重建锁服务。
        typeof(NetPress.Plugins.IDistributedLock),
    ];

    private readonly IServiceProvider _host;
    private readonly IPluginCatalog _catalog;
    private readonly PluginLoader _loader;
    private readonly IOptions<ShellOptions> _options;
    private readonly IReadOnlyList<IShellServiceContributor> _contributors;
    private readonly IReadOnlyList<IShellRegistryContributor> _registryContributors;
    private readonly IReadOnlyList<IShellPipelineContributor> _pipelineContributors;
    private readonly IReadOnlyList<IShellThemeContributor> _themeContributors;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    /// <summary>创建构建器。</summary>
    /// <param name="host">宿主容器。</param>
    /// <param name="catalog">插件目录。</param>
    /// <param name="loader">插件加载器。</param>
    /// <param name="options">Shell 选项。</param>
    /// <param name="contributors">核心服务贡献者。</param>
    /// <param name="registryContributors">核心注册表贡献者。</param>
    /// <param name="pipelineContributors">管线贡献者。</param>
    /// <param name="themeContributors">主题配置贡献者（第 7 步）。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    /// <param name="timeProvider">时钟。</param>
    public ShellBuilder(
        IServiceProvider host,
        IPluginCatalog catalog,
        PluginLoader loader,
        IOptions<ShellOptions> options,
        IEnumerable<IShellServiceContributor> contributors,
        IEnumerable<IShellRegistryContributor> registryContributors,
        IEnumerable<IShellPipelineContributor> pipelineContributors,
        IEnumerable<IShellThemeContributor> themeContributors,
        ILoggerFactory loggerFactory,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(registryContributors);
        ArgumentNullException.ThrowIfNull(pipelineContributors);
        ArgumentNullException.ThrowIfNull(themeContributors);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(contributors);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _host = host;
        _catalog = catalog;
        _loader = loader;
        _options = options;
        _contributors = [.. contributors];
        _registryContributors = [.. registryContributors.OrderBy(static c => c.Order)];
        _pipelineContributors = [.. pipelineContributors.OrderBy(static c => c.Order)];
        _themeContributors = [.. themeContributors];
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger("NetPress.Shell");
        _time = timeProvider;
    }

    /// <inheritdoc />
    public Task<ShellContext> BuildAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) =>
        BuildCoreAsync(descriptor, ShellBuildMode.Live, null, cancellationToken);

    /// <inheritdoc />
    public Task<ShellContext> BuildAsync(ShellDescriptor descriptor, IReadOnlyDictionary<string, PluginOrigin>? preferredOrigins, CancellationToken cancellationToken = default) =>
        BuildCoreAsync(descriptor, ShellBuildMode.Live, preferredOrigins, cancellationToken);

    /// <inheritdoc />
    public Task<ShellContext> BuildSafeModeAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) =>
        BuildCoreAsync(descriptor, ShellBuildMode.SafeMode, null, cancellationToken);

    /// <inheritdoc />
    public Task<ShellContext> BuildPreviewAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) =>
        BuildCoreAsync(descriptor, ShellBuildMode.Preview, null, cancellationToken);

    private async Task<ShellContext> BuildCoreAsync(ShellDescriptor descriptor, ShellBuildMode mode, IReadOnlyDictionary<string, PluginOrigin>? preferredOrigins, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var options = _options.Value;
        var timings = new List<ShellBuildStepTiming>();
        var warnings = new List<string>();
        var total = Stopwatch.GetTimestamp();
        var step = Stopwatch.GetTimestamp();

        // 1–2. 解析依赖与排序
        await _catalog.RefreshAsync(cancellationToken);
        var resolved = PluginDependencyResolver.Resolve(descriptor, _catalog, NetPressVersion.Current, warnings, preferredOrigins);
        timings.Add(new ShellBuildStepTiming(ShellBuildStep.Resolve, Stopwatch.GetElapsedTime(step)));

        // 3. 加载程序集、实例化入口类
        step = Stopwatch.GetTimestamp();
        var plugins = new List<ShellPlugin>(resolved.Count);
        var loadedById = new Dictionary<string, LoadedPlugin>(StringComparer.Ordinal);
        try
        {
            foreach (var entry in resolved)
            {
                var id = entry.Descriptor.Id;
                try
                {
                    var dependencies = entry.Dependencies.Select(d => loadedById[d.Descriptor.Id]).ToArray();
                    var loaded = _loader.Acquire(entry.Descriptor, dependencies);
                    loadedById[id] = loaded;
                    var instance = loaded.CreateInstance();
                    plugins.Add(new ShellPlugin(new PluginContext(id, entry.Descriptor.Version, loaded.Directory, entry.Descriptor.IsBuiltIn), loaded, instance));
                }
                catch (PluginLoadException ex)
                {
                    throw new ShellBuildException(ShellBuildStep.Load, id, ex.Message, ex);
                }
            }
        }
        catch
        {
            ReleaseAll(loadedById.Values);
            throw;
        }

        timings.Add(new ShellBuildStepTiming(ShellBuildStep.Load, Stopwatch.GetElapsedTime(step)));

        var final = descriptor with { Plugins = [.. plugins.Select(static p => new PluginRef(p.Context.Id, p.Context.Version))] };
        var context = new ShellBuildContext(final, [.. plugins.Select(static p => p.Context)], _host)
        {
            IsSafeMode = mode == ShellBuildMode.SafeMode,
            IsPreview = mode == ShellBuildMode.Preview,
            PluginAssemblies = [.. plugins.Select(static p => p.Loaded.Assembly)],
        };
        var hookOptions = options.Hooks;

        try
        {
            // 4. 组装容器
            step = Stopwatch.GetTimestamp();
            var services = new ServiceCollection();
            ForwardHostServices(services, options);
            services.AddSingleton(final);
            services.AddSingleton(hookOptions);
            services.AddSingleton(context);
            // 用工厂注册：内核自己的测试会在没有 ShellHost / 主题目录的容器里构建 Shell，构造函数注入会在容器校验时失败。
            // 主题包同步器与站点写锁直接问宿主容器要，安全模式下优先使用宿主级主题目录以校验恢复后的完整主题链。
            services.AddScoped(static sp =>
            {
                var host = sp.GetRequiredService<ShellBuildContext>().HostServices;
                return new ShellChanges(
                    sp.GetService<ShellHost>() ?? host.GetRequiredService<ShellHost>(),
                    sp.GetService<IShellDescriptorStore>() ?? host.GetRequiredService<IShellDescriptorStore>(),
                    sp.GetService<NetPress.Kernel.Plugins.IPluginCatalog>() ?? host.GetRequiredService<NetPress.Kernel.Plugins.IPluginCatalog>(),
                    host.GetService<IThemeCatalog>() ?? sp.GetRequiredService<IThemeCatalog>(),
                    host.GetService<NetPress.Kernel.Themes.IThemeInstaller>(),
                    host.GetService<SiteMutationLock>(),
                    host.GetServices<IPackageSynchronizer>());
            });
            services.AddSingleton<IReadOnlyList<PluginContext>>(context.Plugins);
            services.AddSingleton<NetPress.Caching.IPublicPageWarmer, ShellPublicPageWarmer>();
            services.AddScoped<IHooks>(static sp => new HookDispatcher(sp.GetRequiredService<HookTable>(), sp, sp.GetRequiredService<ShellDescriptor>()));
            foreach (var contributor in _contributors)
            {
                try
                {
                    contributor.ConfigureServices(services, context);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new ShellBuildException(ShellBuildStep.ConfigureServices, null, $"核心服务贡献者 {contributor.GetType().Name} 抛出异常：{ex.Message}", ex);
                }
            }

            var tracking = new TrackingServiceCollection(services);
            foreach (var plugin in plugins)
            {
                tracking.CurrentPlugin = plugin.Context.Id;
                try
                {
                    plugin.Instance.ConfigureServices(tracking, plugin.Context);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new ShellBuildException(ShellBuildStep.ConfigureServices, plugin.Context.Id, $"插件 {plugin.Context.Id} 的 ConfigureServices 抛出异常：{ex.Message}", ex);
                }
            }

            var replacements = CheckReplacements(tracking, plugins, warnings);
            timings.Add(new ShellBuildStepTiming(ShellBuildStep.ConfigureServices, Stopwatch.GetElapsedTime(step)));

            // 6. 插件配置：钩子与注册表。核心注册表先由各子系统加入
            step = Stopwatch.GetTimestamp();
            var hookBuilder = new HookTableBuilder(hookOptions, _loggerFactory, _time);
            var registries = new RegistrySet();
            // 内核自己的注册表先加（后台菜单与命令面板）：不依赖后台子系统是否装上、也不依赖贡献者的注册顺序，命令行与测试里插件照样能登记
            registries.Add(typeof(IAdminMenuRegistry), new AdminMenuRegistry(), RegistrySet.CorePluginId);
            registries.Add(typeof(IAdminCommandRegistry), new AdminCommandRegistry(), RegistrySet.CorePluginId);
            registries.Add(typeof(IAdminListRegistry), new AdminListRegistry(), RegistrySet.CorePluginId);
            registries.Add(typeof(IAdminFieldEditorRegistry), new AdminFieldEditorRegistry(), RegistrySet.CorePluginId);
            registries.Add(typeof(IAdminSettingsRegistry), new AdminSettingsRegistry(), RegistrySet.CorePluginId);
            registries.Add(typeof(IAdminPageRegistry), new AdminPageRegistry(), RegistrySet.CorePluginId);
            foreach (var contributor in _registryContributors)
            {
                try
                {
                    contributor.AddRegistries(registries, context);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new ShellBuildException(ShellBuildStep.Configure, null, $"核心注册表贡献者 {contributor.GetType().Name} 抛出异常：{ex.Message}", ex);
                }
            }

            foreach (var plugin in plugins)
            {
                var facade = new PluginShellBuilder(plugin.Context, hookBuilder.ForPlugin(plugin.Context), registries);
                try
                {
                    plugin.Instance.Configure(facade);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new ShellBuildException(ShellBuildStep.Configure, plugin.Context.Id, $"插件 {plugin.Context.Id} 的 Configure 抛出异常：{ex.Message}", ex);
                }
            }

            foreach (var entry in registries.Entries)
            {
                if (entry.Instance is IModelExtensionRegistry lockable)
                {
                    lockable.EnterModelExtensionPhase();
                }
            }

            foreach (var plugin in plugins)
            {
                var extension = new PluginContentModelExtensionBuilder(plugin.Context, registries);
                try
                {
                    plugin.Instance.ExtendContentModel(extension);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new ShellBuildException(ShellBuildStep.Configure, plugin.Context.Id, $"插件 {plugin.Context.Id} 的 ExtendContentModel 抛出异常：{ex.Message}", ex);
                }
            }

            timings.Add(new ShellBuildStepTiming(ShellBuildStep.Configure, Stopwatch.GetElapsedTime(step)));

            // 7. 主题配置：主题子系统执行主题程序集的 Configure（父先子后）；在插件之后、冻结之前
            step = Stopwatch.GetTimestamp();
            foreach (var contributor in _themeContributors)
            {
                try
                {
                    contributor.ConfigureTheme(context, hookBuilder, registries);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not ShellBuildException)
                {
                    throw new ShellBuildException(ShellBuildStep.Theme, final.Theme, $"主题 {final.Theme} 的配置抛出异常：{ex.Message}", ex);
                }
            }

            timings.Add(new ShellBuildStepTiming(ShellBuildStep.Theme, Stopwatch.GetElapsedTime(step)));

            // 8. 冻结：钩子表、注册表；构建并校验容器
            step = Stopwatch.GetTimestamp();
            HookTable hooks;
            try
            {
                hooks = hookBuilder.Build();
            }
            catch (HookBuildException ex)
            {
                throw new ShellBuildException(ShellBuildStep.Freeze, ex.PluginId, ex.Message, ex);
            }

            warnings.AddRange(hooks.Warnings);
            registries.Freeze();
            services.AddSingleton(hooks);
            if (_host.GetService<Plugins.IPluginFaultReporter>() is { } hostFaultReporter)
            {
                services.AddSingleton<Plugins.IPluginFaultReporter>(hostFaultReporter is Plugins.PluginCircuitBreaker breaker
                    ? new ShellPluginFaultReporter(hooks.Faults, breaker)
                    : hostFaultReporter);
            }
            services.AddSingleton(registries);
            foreach (var entry in registries.Entries)
            {
                foreach (var type in entry.ServiceTypes)
                {
                    services.AddSingleton(type, entry.Instance);
                }
            }

            ServiceProvider? provider = null;
            try
            {
                provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
                provider.GetService<IStartupValidator>()?.Validate();
            }
            catch (Exception ex)
            {
                if (provider is not null)
                    await provider.DisposeAsync();
                if (ex is OperationCanceledException)
                    throw;
                var messages = ex is AggregateException aggregate
                    ? string.Join(" ", aggregate.InnerExceptions.Select(static e => e.Message))
                    : ex.Message;
                throw new ShellBuildException(ShellBuildStep.Freeze, GuessPlugin(messages, plugins), $"Shell 容器校验失败：{messages}", ex);
            }

            timings.Add(new ShellBuildStepTiming(ShellBuildStep.Freeze, Stopwatch.GetElapsedTime(step)));

            // 8b. 迁移：插件登记的迁移（AddPluginDbContext 等）在分布式锁里依次执行；容器建好之后才解析得到它们的 DbContext
            step = Stopwatch.GetTimestamp();
            var migrators = mode == ShellBuildMode.Preview ? [] : provider.GetServices<NetPress.Plugins.IPluginMigrator>().ToList();
            var migrationReports = new List<PluginMigrationReport>(migrators.Count);
            if (migrators.Count > 0)
            {
                try
                {
                    var migrationLock = _host.GetService<NetPress.Plugins.IDistributedLock>() ?? FallbackMigrationLock;
                    await using var migrationHandle = await migrationLock.AcquireAsync("netpress:migrations", cancellationToken);
                    foreach (var migrator in migrators)
                    {
                        try
                        {
                            var migrationStart = Stopwatch.GetTimestamp();
                            await using var migrationScope = provider.CreateAsyncScope();
                            await migrator.MigrateAsync(migrationScope.ServiceProvider, cancellationToken);
                            migrationReports.Add(new PluginMigrationReport(migrator.PluginId, Stopwatch.GetElapsedTime(migrationStart)));
                            ShellLog.PluginMigrated(_logger, migrator.PluginId);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            throw new ShellBuildException(ShellBuildStep.Migrate, migrator.PluginId, $"插件 {migrator.PluginId} 的迁移失败：{ex.Message}", ex);
                        }
                    }
                }
                catch
                {
                    await provider.DisposeAsync();
                    throw;
                }
            }

            timings.Add(new ShellBuildStepTiming(ShellBuildStep.Migrate, Stopwatch.GetElapsedTime(step)));

            try
            {
                // 9. 派生结构：路由表、菜单树等随后续阶段加入；现在只组装管线
                var app = new ApplicationBuilder(provider);
                foreach (var contributor in _pipelineContributors)
                {
                    contributor.Configure(app, context);
                }

                options.ConfigurePipeline?.Invoke(app, context);
                app.Run(static http =>
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    http.Response.ContentType = "text/plain; charset=utf-8";
                    return http.Response.WriteAsync("NetPress：前端控制器尚未接入（阶段 2 第 3 周）。", http.RequestAborted);
                });
                var pipeline = app.Build();

                // 10. 就绪：生命周期钩子（钩子表冻结后才能触发，所以 PluginsConfigured 与 Ready 都在这里）
                step = Stopwatch.GetTimestamp();
                try
                {
                    await using var scope = provider.CreateAsyncScope();
                    var dispatcher = new HookDispatcher(hooks, scope.ServiceProvider, final);
                    var args = new ShellLifecycleArgs(final);
                    await dispatcher.DoAsync(ShellHooks.PluginsConfigured, args, cancellationToken);
                    await dispatcher.DoAsync(ShellHooks.ThemeConfigured, args, cancellationToken);
                    await dispatcher.DoAsync(ShellHooks.Ready, args, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new ShellBuildException(ShellBuildStep.Ready, null, $"就绪钩子抛出异常：{ex.Message}", ex);
                }

                timings.Add(new ShellBuildStepTiming(ShellBuildStep.Ready, Stopwatch.GetElapsedTime(step)));

                var report = new ShellBuildReport
                {
                    Steps = timings,
                    Total = Stopwatch.GetElapsedTime(total),
                    PluginOrder = [.. plugins.Select(static p => $"{p.Context.Id}@{p.Context.Version}")],
                    ReplacedServices = replacements,
                    Warnings = warnings,
                    Migrations = migrationReports,
                };
                foreach (var warning in warnings)
                {
                    ShellLog.BuildWarning(_logger, final.Version, warning);
                }

                ShellLog.Built(_logger, final.Version, plugins.Count, report.Total.TotalMilliseconds);
                return new ShellContext(final, provider, hooks, registries, pipeline, plugins, report, _time.GetUtcNow(), _loader, _logger,
                    provider.GetService<NetPress.Caching.IFastPageCache>());
            }
            catch
            {
                await provider.DisposeAsync();
                throw;
            }
        }
        catch
        {
            ReleaseAll(loadedById.Values);
            throw;
        }
    }

    private static string? GuessPlugin(string message, IReadOnlyList<ShellPlugin> plugins)
    {
        foreach (var plugin in plugins)
        {
            var assembly = plugin.Loaded.Assembly.GetName().Name;
            if (assembly is not null && message.Contains(assembly, StringComparison.Ordinal))
            {
                return plugin.Context.Id;
            }
        }

        return null;
    }

    private static List<ServiceReplacement> CheckReplacements(TrackingServiceCollection tracking, IReadOnlyList<ShellPlugin> plugins, List<string> warnings)
    {
        var result = new List<ServiceReplacement>();
        foreach (var (serviceType, replacers) in tracking.Replacements)
        {
            var declared = replacers.Where(id => Declares(id, serviceType)).ToArray();
            if (replacers.Count > 1 && declared.Length != 1)
            {
                throw new ShellBuildException(
                    ShellBuildStep.ConfigureServices,
                    replacers[^1],
                    $"插件 {string.Join("、", replacers)} 都替换了核心服务 {serviceType.FullName}；只有恰好一方在清单的 replaces 里声明时才允许");
            }

            foreach (var id in replacers)
            {
                var isDeclared = declared.Contains(id, StringComparer.Ordinal);
                result.Add(new ServiceReplacement(serviceType.FullName ?? serviceType.Name, id, isDeclared));
                if (!isDeclared)
                {
                    warnings.Add($"插件 {id} 替换了核心服务 {serviceType.FullName}，但没有在清单的 replaces 里声明");
                }
            }
        }

        return result;

        bool Declares(string pluginId, Type serviceType)
        {
            var manifest = plugins.First(p => p.Context.Id == pluginId).Loaded.Descriptor.Manifest;
            return manifest.Replaces.Any(r => string.Equals(r, serviceType.FullName, StringComparison.Ordinal) || string.Equals(r, serviceType.Name, StringComparison.Ordinal));
        }
    }

    private void ForwardHostServices(IServiceCollection services, ShellOptions options)
    {
        // 以实例注册而不是工厂：工厂创建的 IDisposable 归容器所有，旧 Shell 释放时会把宿主的 LoggerFactory 之类一起释放掉
        foreach (var type in DefaultForwarded.Concat(options.ForwardedServices).Distinct())
        {
            if (type == typeof(IHostApplicationLifetime))
            {
                continue;
            }

            if (_host.GetService(type) is { } instance)
            {
                services.AddSingleton(type, instance);
            }
        }

        // IHostApplicationLifetime 不能直接裸转宿主单例：中间件或插件可能往 ApplicationStopping 注册回调并捕获旧 Shell
        // 管线与 ServiceProvider，导致热重载后旧容器和插件 ALC 永久滞留。
        // 这里用归本 Shell 容器所有的桥接生命周期：随宿主停止，也在本 Shell 释放时触发清理并断开与宿主令牌的全部链接。
        if (_host.GetService(typeof(IHostApplicationLifetime)) is IHostApplicationLifetime hostLifetime)
        {
            services.AddSingleton<IHostApplicationLifetime>(_ => new ShellApplicationLifetime(hostLifetime));
        }

        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
    }

    private void ReleaseAll(IEnumerable<LoadedPlugin> loaded)
    {
        foreach (var plugin in loaded)
        {
            _loader.Release(plugin);
        }
    }

    private sealed class ShellPluginFaultReporter(Hooks.PluginFaultTracker faults, Plugins.PluginCircuitBreaker breaker) : Plugins.IPluginFaultReporter
    {
        public void Report(string pluginId, Exception exception) => breaker.Report(faults, pluginId, exception);
    }

    internal sealed class ShellApplicationLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _started;
        private readonly CancellationTokenSource _stopping;
        private readonly CancellationTokenSource _stopped;
        private IHostApplicationLifetime? _host;
        private int _stoppingSignaled;
        private int _stoppedSignaled;
        private int _disposed;

        public ShellApplicationLifetime(IHostApplicationLifetime host)
        {
            _host = host;
            _started = CancellationTokenSource.CreateLinkedTokenSource(host.ApplicationStarted);
            _stopping = CancellationTokenSource.CreateLinkedTokenSource(host.ApplicationStopping);
            _stopped = CancellationTokenSource.CreateLinkedTokenSource(host.ApplicationStopped);
        }

        public CancellationToken ApplicationStarted => _started.Token;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => _stopped.Token;

        public void StopApplication() => Volatile.Read(ref _host)?.StopApplication();

        /// <summary>仅取消本 Shell 自身的停止令牌（绝不调用宿主 StopApplication），在退役排空前触发以促使长连接与服务尽快退出。</summary>
        public void NotifyStopping()
        {
            if (Interlocked.Exchange(ref _stoppingSignaled, 1) != 0)
            {
                return;
            }

            CancelSafely(_stopping);
        }

        /// <summary>在排空结束后触发本 Shell 自身的已停止令牌。</summary>
        public void NotifyStopped()
        {
            NotifyStopping();
            if (Interlocked.Exchange(ref _stoppedSignaled, 1) != 0)
            {
                return;
            }

            CancelSafely(_stopped);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Volatile.Write(ref _host, null);
            NotifyStopping();
            NotifyStopped();
            _started.Dispose();
            _stopping.Dispose();
            _stopped.Dispose();
        }

        private static void CancelSafely(CancellationTokenSource source)
        {
            try
            {
                if (!source.IsCancellationRequested)
                {
                    source.Cancel();
                }
            }
            catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
            {
                // 个别停止回调异常不得阻断其他令牌链接的释放，否则会残留宿主根引用。
            }
        }
    }
}
