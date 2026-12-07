using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Sites;

namespace NetPress.Localization;

/// <summary>翻译子系统的注册。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 接入翻译子系统：PO 翻译表（程序集自带 + 插件目录 + 数据目录 <c>languages/</c>）、按请求解析语言的 <see cref="IStringLocalizer"/>（Shell 单例）、
    /// 请求管线里的语言中间件（设环境语言与区域性）、给客户端的翻译 JSON（<see cref="IClientTranslations"/>）。
    /// </summary>
    /// <param name="services">宿主服务。</param>
    /// <param name="configure">配置。</param>
    /// <returns>同一个集合。</returns>
    public static IServiceCollection AddNetPressLocalization(this IServiceCollection services, Action<LocalizationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpContextAccessor();
        services.AddOptions<LocalizationOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(static provider => provider.GetRequiredService<IOptions<LocalizationOptions>>().Value);
        services.AddSingleton<IShellPipelineContributor, LocalePipeline>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, context) =>
        {
            var options = host.GetRequiredService<LocalizationOptions>();
            var plugins = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var plugin in context.Plugins)
            {
                plugins[plugin.Id] = plugin.Directory;
            }

            var catalog = host.GetService<IPluginCatalog>();
            Func<string, string?>? fallbackPluginDirectory = catalog is null
                ? null
                : id => catalog.Find(id) is { Count: > 0 } candidates ? candidates[0].Directory : null;

            var resourceDomains = context.Plugins.Zip(context.PluginAssemblies, static (plugin, assembly) => (Plugin: plugin, Assembly: assembly))
                .GroupBy(static pair => pair.Assembly)
                .Where(static group => group.Count() == 1 || group.All(static pair => pair.Plugin.IsBuiltIn))
                .ToDictionary(static group => group.Key, static group => group.First().Plugin.IsBuiltIn ? TextDomains.Core : group.First().Plugin.Id);
            shell.AddSingleton(options);
            shell.AddSingleton(provider => new TranslationCatalogs(
                options,
                plugins,
                provider.GetRequiredService<ILoggerFactory>().CreateLogger("NetPress.Localization"),
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                fallbackPluginDirectory));
            shell.AddSingleton<IStringLocalizerFactory>(provider => new PoLocalizerFactory(
                provider.GetRequiredService<TranslationCatalogs>(), provider.GetService<ISiteInfo>(), options,
                context.Plugins.Where(static plugin => plugin.IsBuiltIn).Select(static plugin => plugin.Id).ToHashSet(StringComparer.Ordinal), host.GetRequiredService<IHttpContextAccessor>(), resourceDomains));
            shell.AddTransient(typeof(IStringLocalizer<>), typeof(StringLocalizer<>));
            shell.AddSingleton<IStringLocalizer>(provider => provider.GetRequiredService<IStringLocalizerFactory>().Create(TextDomains.Core, string.Empty));
            shell.AddSingleton<IClientTranslations, ClientTranslations>();
        }));
        return services;
    }
}
