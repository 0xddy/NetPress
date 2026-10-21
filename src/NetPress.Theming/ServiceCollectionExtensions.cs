using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Theming;

/// <summary>注册主题子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册模板解析器、Fluid 渲染器、设计令牌与资源队列（阶段 2 第 4 周补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressTheming(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
