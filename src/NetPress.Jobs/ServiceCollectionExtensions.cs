using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Search;

namespace NetPress.Jobs;

/// <summary>注册任务子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册任务注册表（每个 Shell 一份，核心任务先登记：定时发布、回收站清理、字段索引回填）、队列（请求作用域）、执行器（每个 Shell 一份），
    /// 以及宿主里的工作者（<see cref="JobsOptions.Worker"/> 为真时）。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">选项。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressJobs(this IServiceCollection services, Action<JobsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new JobsOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<IShellRegistryContributor, JobRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, _) =>
        {
            shell.AddSingleton(host.GetRequiredService<JobsOptions>());
            shell.AddSingleton<JobJson>();
            shell.AddSingleton<IJobRunner, JobRunner>();
            shell.AddScoped<IJobQueue, JobQueue>();
        }));
        if (options.Worker)
        {
            services.AddSingleton<JobsWorker>();
            services.AddHostedService(static sp => sp.GetRequiredService<JobsWorker>());
        }

        return services;
    }

    private sealed class JobRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            var registry = new JobRegistry();
            registry.AddRecurring<PublishScheduledJob>(CoreJobs.PublishScheduled, "* * * * *");
            registry.AddRecurring<CleanupTrashJob>(CoreJobs.CleanupTrash, "0 3 * * *");
            registry.AddRecurring<PruneJobsJob>(CoreJobs.Prune, "15 3 * * *");
            registry.Add<ReindexFieldsHandler, ReindexFields>(CoreJobs.ReindexFields, maxAttempts: 3);
            registry.Add<ReindexTermFieldsHandler, ReindexTermFields>(CoreJobs.ReindexTermFields, maxAttempts: 3);
            registry.Add<SearchIndexJobHandler, SearchIndexJobPayload>(SearchJobs.Index, maxAttempts: 5);
            registry.Add<SearchDeleteJobHandler, SearchDeleteJobPayload>(SearchJobs.Delete, maxAttempts: 5);
            registry.Add<SearchRebuildJobHandler, SearchRebuildJobPayload>(SearchJobs.Rebuild, maxAttempts: 3);
            registries.Add(typeof(IJobRegistry), registry, RegistrySet.CorePluginId);
        }
    }
}
