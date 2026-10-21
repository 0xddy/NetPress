using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Content;

/// <summary>注册内容子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册内容类型、字段、分类法、修订、查询服务（阶段 2 起补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressContent(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
