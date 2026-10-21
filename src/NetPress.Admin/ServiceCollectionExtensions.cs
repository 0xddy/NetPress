using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Admin;

/// <summary>注册后台外壳。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册后台菜单注册表、声明式表单与列表（阶段 6 补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressAdmin(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
