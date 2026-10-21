using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Api;

/// <summary>注册 REST 基础设施。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册 Problem Details、分页、OpenAPI 生成（阶段 3 补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
