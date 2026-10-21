using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Identity;

/// <summary>注册身份子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册用户、角色、能力与资源授权（阶段 3 补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressIdentity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
