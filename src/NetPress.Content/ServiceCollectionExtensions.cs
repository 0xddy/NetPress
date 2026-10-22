using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Comments;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Shells;
using NetPress.Menus;

namespace NetPress.Contents;

/// <summary>注册内容子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册内容类型、字段类型、内容状态、分类法四个注册表（每个 Shell 一份，核心条目先进）、字段校验器、内容 / 术语 / 评论 / 菜单存储（请求作用域）；
    /// 查询缓存随阶段 3 后几周补全。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressContent(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellRegistryContributor, ContentRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, _) =>
        {
            shell.AddSingleton<ISlugGenerator, DefaultSlugGenerator>();
            shell.AddSingleton<FieldValidator>();
            shell.AddScoped<IContentStore, ContentStore>();
            shell.AddScoped<ITermStore, TermStore>();
            shell.AddScoped<ICommentStore, CommentStore>();
            shell.AddScoped<IMenuStore, MenuStore>();
        }));
        return services;
    }

    private sealed class ContentRegistryContributor(ILoggerFactory loggerFactory) : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            registries.Add(typeof(IContentTypeRegistry), new ContentTypeRegistry(loggerFactory.CreateLogger<ContentTypeRegistry>()), RegistrySet.CorePluginId);

            var fieldTypes = new FieldTypeRegistry();
            foreach (var fieldType in CoreFieldTypes.Create())
            {
                fieldTypes.Add(fieldType);
            }

            registries.Add(typeof(IFieldTypeRegistry), fieldTypes, RegistrySet.CorePluginId);

            var statuses = new ContentStatusRegistry();
            foreach (var status in ContentStatusRegistry.CoreStatuses())
            {
                statuses.Add(status with { PluginId = RegistrySet.CorePluginId });
            }

            registries.Add(typeof(IContentStatusRegistry), statuses, RegistrySet.CorePluginId);
            registries.Add(typeof(ITaxonomyRegistry), new TaxonomyRegistry(loggerFactory.CreateLogger<TaxonomyRegistry>()), RegistrySet.CorePluginId);
        }
    }
}
