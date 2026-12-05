using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Data.Documents;
using NetPress.Data.Plugins;
using NetPress.Data.Shells;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Plugins;

namespace NetPress.Data;

/// <summary>把核心数据层注册到组合根。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册核心 <see cref="NetPressDbContext"/>、数据库提供者、站点描述存储与启动迁移。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="provider">数据库提供者。</param>
    /// <param name="connectionString">连接串。</param>
    /// <param name="configuration">配置；给出时绑定 <c>Data</c> 节（<c>MigrateOnStartup</c>）。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressData(this IServiceCollection services, IDatabaseProvider provider, string connectionString, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<LocalDatabaseWriteTracker>();
        var auditOptionsBuilder = new DbContextOptionsBuilder<NetPressDbContext>();
        provider.Configure(auditOptionsBuilder, connectionString);
        auditOptionsBuilder.DisableDatabaseRevisionTracking();
        var auditDbOptions = auditOptionsBuilder.Options;
        services.AddSingleton(sp => new AuditLog(
            auditDbOptions,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ILogger<AuditLog>>()));
        services.AddSingleton<Audit.IAuditLog>(static sp => sp.GetRequiredService<AuditLog>());
        services.AddSingleton(provider);
        services.AddSingleton(provider.Features);
        services.AddDbContext<NetPressDbContext>((sp, options) =>
        {
            provider.Configure(options, connectionString);
            options.WithLocalWriteTracker(sp.GetRequiredService<LocalDatabaseWriteTracker>());
        });
        services.TryAddSingleton<IShellDescriptorStore, ShellDescriptorStore>();
        services.TryAddSingleton<IPluginStateStore, PluginStateStore>();
        services.TryAddSingleton<IPluginDataEraser, PluginDataEraser>();
        services.TryAddSingleton<IPluginPackageStore, PluginPackageStore>();
        services.TryAddSingleton<IDistributedLock>(provider.CreateLock(connectionString) ?? new InProcessLock());
        services.TryAddSingleton<SiteStore>();
        services.TryAddSingleton(new DatabaseTarget(provider.Name, connectionString));
        services.TryAddSingleton<SiteInstaller>();
        services.AddOptions<DataOptions>();
        if (configuration is not null)
        {
            services.Configure<DataOptions>(configuration.GetSection(DataOptions.SectionName));
        }

        services.AddHostedService<CoreMigrator>();
        var trackWrites = configuration?.GetValue<bool>("Caching:TrackDatabaseWrites") == true
            || configuration?.GetValue<bool>("Caching:Pages:Enabled") == true;
        var replica = configuration?.GetConnectionString("netpressReplica");
        var replicaTimeout = configuration?.GetValue<int?>("Data:ReadReplicaTimeoutSeconds") ?? 1;
        // 每个 Shell 的容器里也要有 DbContext（请求作用域）与数据库提供者
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, context) =>
        {
            var writeTracker = context.HostServices.GetService<LocalDatabaseWriteTracker>() ?? new LocalDatabaseWriteTracker();
            shell.AddSingleton(writeTracker);
            shell.AddSingleton(provider);
            shell.AddSingleton(provider.Features);
            if (trackWrites && provider is IDatabaseCacheRevisionProvider revisionProvider)
                shell.AddSingleton(_ => revisionProvider.CreateCacheRevision(connectionString));
            if (provider is IPublicPageRevisionProvider pageRevision)
                shell.AddKeyedSingleton<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider), (_, _) => pageRevision.CreatePageRevision(connectionString));
            shell.AddSingleton<Caching.IPublicOutputRevision>(sp => new PublicOutputRevisionAdapter(
                sp.GetKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider)),
                writeTracker));
            shell.AddDbContext<NetPressDbContext>(options =>
            {
                provider.Configure(options, connectionString);
                options.WithLocalWriteTracker(writeTracker);
                if (!string.IsNullOrWhiteSpace(replica))
                    options.AddInterceptors(PrimaryCommandInterceptor.Instance);
            });
            if (!string.IsNullOrWhiteSpace(replica))
                ReplicaQuery.Register(shell, provider, replica, replicaTimeout);
            if (provider is IContentIdReservation contentIds)
                shell.AddSingleton(contentIds);
            shell.AddSingleton(static sp => new SiteSnapshotProvider(sp.GetRequiredService<IServiceScopeFactory>()));
            shell.AddScoped<PublicReadCache>();
            shell.AddScoped<Caching.IPublicReadCache>(static sp => sp.GetRequiredService<PublicReadCache>());
            shell.AddSingleton<DefaultTermSeeder>();
            shell.AddSingleton<IHostedService>(static sp => sp.GetRequiredService<DefaultTermSeeder>());
            shell.AddSingleton<PermalinkSettingsProvider>();
            shell.AddSingleton(new DatabaseTarget(provider.Name, connectionString));
            shell.AddScoped<SiteInstaller>();
            shell.AddSingleton<Sites.ISiteInfo, SiteInfoAdapter>();
            shell.AddScoped(static sp => new SettingStore(sp.GetRequiredService<NetPressDbContext>(),
                sp.GetRequiredService<IHooks>(), sp.GetService<IHttpContextAccessor>(), sp.GetService<IDatabaseProvider>()));
            shell.AddScoped<Settings.ISettingStore>(static sp => sp.GetRequiredService<SettingStore>());
            shell.AddScoped<Settings.ISettingBatch>(static sp => sp.GetRequiredService<SettingStore>());
            shell.AddScoped<Settings.IGeneralSettings>(static sp => new GeneralSettingsStore(
                sp.GetRequiredService<Settings.ISettingStore>(),
                sp.GetService<Sites.ISiteInfo>(),
                sp.GetService<SiteSnapshotProvider>(),
                sp.GetService<Caching.IObjectCache>()));
            shell.AddScoped<Settings.ISiteOptions, SiteOptionsStore>();
            if (context.HostServices.GetService<AuditLog>() is { } hostAudit)
            {
                shell.AddSingleton<Audit.IAuditLog>(hostAudit);
            }
            else
            {
                shell.AddSingleton<Audit.IAuditLog>(sp => new AuditLog(
                    auditDbOptions,
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetService<ILogger<AuditLog>>()));
            }
            shell.AddSingleton<IPluginDatabase>(_ => new PluginDatabase(provider, connectionString, writeTracker, replica));
            shell.AddScoped<NetPress.Documents.IDocumentStoreFactory>(static sp =>
                new DocumentStoreFactory(sp.GetRequiredService<NetPressDbContext>(), sp.GetService<IDatabaseProvider>()));
        }));
        return services;
    }
}
