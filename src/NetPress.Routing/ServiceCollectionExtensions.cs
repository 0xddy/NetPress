using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Routing;

/// <summary>注册路由子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册固定链接路由器与前端控制器（阶段 2 第 3 周补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressRouting(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
