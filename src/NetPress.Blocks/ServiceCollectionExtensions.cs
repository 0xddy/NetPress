using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Blocks;

/// <summary>注册区块子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册区块注册表与渲染管线（阶段 7 补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressBlocks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
