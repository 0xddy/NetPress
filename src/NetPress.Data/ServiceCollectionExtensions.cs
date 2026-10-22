using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Data.Shells;
using NetPress.Kernel.Shells;

namespace NetPress.Data;

/// <summary>把核心数据层注册到组合根。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册核心 <see cref="NetPressDbContext"/>、数据库提供者与站点描述存储。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="provider">数据库提供者。</param>
    /// <param name="connectionString">连接串。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressData(this IServiceCollection services, IDatabaseProvider provider, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider);
        services.AddSingleton(provider.Features);
        services.AddDbContext<NetPressDbContext>(options => provider.Configure(options, connectionString));
        services.TryAddSingleton<IShellDescriptorStore, ShellDescriptorStore>();
        return services;
    }
}
