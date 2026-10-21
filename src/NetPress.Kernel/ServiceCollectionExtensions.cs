using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace NetPress.Kernel;

/// <summary>把内核的宿主级服务注册到组合根。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册宿主级服务：时钟、Shell 管理器、插件加载（阶段 2 补全）。</summary>
    /// <param name="services">宿主服务集合。</param>
    /// <returns>同一个服务集合，便于链式调用。</returns>
    public static IServiceCollection AddNetPressKernel(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }
}
