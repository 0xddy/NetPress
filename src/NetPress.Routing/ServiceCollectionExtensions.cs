using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;

namespace NetPress.Routing;

/// <summary>注册路由子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册固定链接路由器、请求上下文与前端控制器，并把前端控制器挂为每个 Shell 管线的兜底。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressRouting(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, _) =>
        {
            shell.AddSingleton<IPermalinkRouter, PermalinkRouter>();
            shell.AddScoped<RequestContext>();
            shell.AddScoped<IRequestContext>(static sp => sp.GetRequiredService<RequestContext>());
            shell.AddScoped<FrontController>();
        }));
        services.AddSingleton<IShellPipelineContributor, FrontControllerPipeline>();
        return services;
    }

    /// <summary>兜底：没被别的中间件处理的请求都交给前端控制器。</summary>
    private sealed class FrontControllerPipeline : IShellPipelineContributor
    {
        public int Order => int.MaxValue;

        public void Configure(IApplicationBuilder app, ShellBuildContext context) =>
            app.Run(static http => http.RequestServices.GetRequiredService<FrontController>().HandleAsync(http));
    }
}
