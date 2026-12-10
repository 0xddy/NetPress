using System.Data.Common;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Plugins;

namespace NetPress.Data;

/// <summary>由数据层提供：按站点的数据库提供者配置插件的 <see cref="PluginDbContext"/>（连接串、独立的迁移历史表、迁移所在的程序集、关闭内部容器缓存）。</summary>
public interface IPluginDatabase
{
    /// <summary>配置。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="migrationsAssembly">迁移所在的程序集（通常就是插件主程序集）。</param>
    void Configure(DbContextOptionsBuilder options, string pluginId, Assembly migrationsAssembly);

    /// <summary>配置只读副本查询用的上下文选项（关闭跟踪；若站点未配置读副本则透明回落主库）。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="migrationsAssembly">模型所在程序集。</param>
    void ConfigureReadOnly(DbContextOptionsBuilder options, string pluginId, Assembly migrationsAssembly)
    {
        Configure(options, pluginId, migrationsAssembly);
        options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }

    /// <summary>执行插件迁移及数据库提供者所需的初始化。</summary>
    /// <param name="database">插件上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default) =>
        database.Database.MigrateAsync(cancellationToken);

    /// <summary>判断数据库命令异常是否属于当前提供者的唯一约束冲突；其他失败不得当作重复写入吞掉。</summary>
    /// <param name="exception">数据库驱动异常。</param>
    /// <returns>是否唯一约束冲突；未知提供者默认返回 <see langword="false"/>。</returns>
    bool IsUniqueViolation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return false;
    }

    /// <summary>判断 EF 保存异常是否属于当前提供者的唯一约束冲突；其他保存失败不得当作重复写入吞掉。</summary>
    /// <param name="exception">保存异常。</param>
    /// <returns>是否唯一约束冲突；默认仅当直接内层为 <see cref="DbException"/> 时转交判断。</returns>
    bool IsUniqueViolation(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.InnerException is DbException dbException && IsUniqueViolation(dbException);
    }
}

/// <summary>把插件 ID 带进 <see cref="DbContextOptions"/>，<see cref="PluginDbContext"/> 据此算表名前缀。</summary>
public sealed class PluginDbContextOptionsExtension(string pluginId) : IDbContextOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    /// <summary>插件 ID。</summary>
    public string PluginId { get; } = pluginId;

    /// <inheritdoc />
    public DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);

    /// <inheritdoc />
    public void ApplyServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public void Validate(IDbContextOptions options)
    {
    }

    private sealed class ExtensionInfo(PluginDbContextOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;

        public override string LogFragment => "PluginId=" + extension.PluginId + " ";

        public override int GetServiceProviderHashCode() => 0;

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            ArgumentNullException.ThrowIfNull(debugInfo);
            debugInfo["NetPress:PluginId"] = extension.PluginId;
        }
    }
}

/// <summary>插件 <see cref="DbContext"/> 的迁移执行者：Shell 构建时 <c>Database.MigrateAsync</c>。</summary>
/// <typeparam name="TContext">上下文类型。</typeparam>
/// <param name="pluginId">所属插件。</param>
public sealed class PluginDbContextMigrator<TContext>(string pluginId) : IPluginMigrator
    where TContext : PluginDbContext
{
    /// <inheritdoc />
    public string PluginId { get; } = pluginId;

    /// <inheritdoc />
    public async Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var context = services.GetRequiredService<TContext>();
        await services.GetRequiredService<IPluginDatabase>().MigrateAsync(context, cancellationToken);
    }
}

/// <summary>在 <see cref="Plugin.ConfigureServices"/> 里登记插件自己的 <see cref="PluginDbContext"/>。</summary>
public static class PluginDbContextServiceCollectionExtensions
{
    /// <summary>
    /// 登记 <typeparamref name="TContext"/>（请求作用域）并登记它的迁移：
    /// <c>services.AddPluginDbContext&lt;EventsDbContext&gt;(context)</c>。迁移从 <typeparamref name="TContext"/> 所在程序集读。
    /// </summary>
    /// <typeparam name="TContext">上下文类型。</typeparam>
    /// <param name="services">服务集合。</param>
    /// <param name="plugin">当前插件。</param>
    /// <returns>服务集合。</returns>
    public static IServiceCollection AddPluginDbContext<TContext>(this IServiceCollection services, PluginContext plugin)
        where TContext : PluginDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plugin);
        services.AddDbContext<TContext>((provider, options) =>
        {
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new PluginDbContextOptionsExtension(plugin.Id));
            provider.GetRequiredService<IPluginDatabase>().Configure(options, plugin.Id, typeof(TContext).Assembly);
        });
        services.AddSingleton<IPluginMigrator>(new PluginDbContextMigrator<TContext>(plugin.Id));
        return services;
    }

    /// <summary>
    /// 登记只读查询用的 <typeparamref name="TContext"/>（请求作用域、默认 <c>NoTracking</c>、禁止写入且不注册迁移器）：
    /// 站点配置了只读副本时指向读库，未配置时透明回落主库只读。注意读副本可能存在主从复制延迟，适用于可容忍短暂延迟的高频列表/搜索查询；
    /// 写后立即可见或需要回填共享整页公开缓存的强一致渲染请继续读取主库插件上下文。
    /// </summary>
    /// <typeparam name="TContext">只读上下文类型。</typeparam>
    /// <param name="services">服务集合。</param>
    /// <param name="plugin">当前插件。</param>
    /// <returns>服务集合。</returns>
    public static IServiceCollection AddPluginReadOnlyDbContext<TContext>(this IServiceCollection services, PluginContext plugin)
        where TContext : PluginDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plugin);
        services.AddDbContext<TContext>((provider, options) =>
        {
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new PluginDbContextOptionsExtension(plugin.Id));
            provider.GetRequiredService<IPluginDatabase>().ConfigureReadOnly(options, plugin.Id, typeof(TContext).Assembly);
        });
        return services;
    }

    /// <summary>
    /// 不经容器注册直接配好 <typeparamref name="TContext"/> 的选项：卸载回调（<c>OnUninstallingAsync</c>）里插件已不在 Shell 里、自己注册的服务拿不到，
    /// 用它从 <paramref name="services"/>（回调给的作用域）里取站点的数据库配置，再 <c>new TContext(options)</c> 删自己的表。
    /// </summary>
    /// <typeparam name="TContext">上下文类型。</typeparam>
    /// <param name="services">能解析 <see cref="IPluginDatabase"/> 的服务提供者。</param>
    /// <param name="plugin">插件。</param>
    /// <returns>选项。</returns>
    public static DbContextOptions<TContext> CreatePluginDbContextOptions<TContext>(this IServiceProvider services, PluginContext plugin)
        where TContext : PluginDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plugin);
        var options = new DbContextOptionsBuilder<TContext>();
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new PluginDbContextOptionsExtension(plugin.Id));
        services.GetRequiredService<IPluginDatabase>().Configure(options, plugin.Id, typeof(TContext).Assembly);
        return options.Options;
    }
}
