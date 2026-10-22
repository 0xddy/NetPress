using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Rendering;

namespace NetPress.Theming;

/// <summary>注册主题子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册页面渲染器（阶段 2 第 3 周为占位实现；第 4 周换成模板层级 + Liquid）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressTheming(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, _) =>
            shell.AddScoped<IPageRenderer, PlaceholderPageRenderer>()));
        return services;
    }
}
