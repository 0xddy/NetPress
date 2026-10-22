using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Shells;

namespace NetPress.Contents;

/// <summary>注册内容子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册内容类型注册表（每个 Shell 一份）与内容存储（请求作用域）；字段、分类法、修订、查询缓存随阶段 3 补全。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressContent(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellRegistryContributor, ContentRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, _) =>
        {
            shell.AddSingleton<ISlugGenerator, DefaultSlugGenerator>();
            shell.AddScoped<IContentStore, ContentStore>();
        }));
        return services;
    }

    private sealed class ContentRegistryContributor(ILoggerFactory loggerFactory) : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context) =>
            registries.Add(typeof(IContentTypeRegistry), new ContentTypeRegistry(loggerFactory.CreateLogger<ContentTypeRegistry>()), RegistrySet.CorePluginId);
    }
}
