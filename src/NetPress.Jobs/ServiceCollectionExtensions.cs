using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Jobs;

/// <summary>注册任务子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册任务队列、租约、重试与 Cron 调度（阶段 3 补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
