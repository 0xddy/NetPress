using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Menus;

namespace NetPress.Contents;

/// <summary>注册内容子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册内容类型、字段类型、内容状态、分类法四个注册表（每个 Shell 一份，核心条目先进）、字段校验器、对象缓存（每个 Shell 一份，进程内）、
    /// 内容 / 术语 / 评论 / 菜单存储与字段索引回填（请求作用域）。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressContent(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellRegistryContributor, ContentRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, context) =>
        {
            ObjectCacheRegistration.Register(shell, context);
            shell.AddObjectCacheGroup<TermAncestorPath, TermStore.AncestorsLoader>(TermStore.AncestorsCache);
            shell.AddSingleton<ISlugGenerator, DefaultSlugGenerator>();
            shell.AddSingleton<FieldValidator>();
            shell.AddSingleton<IObjectCache>(static sp => new MemoryObjectCache(sp.GetRequiredService<TimeProvider>(),
                sp.GetService<DatabaseCacheRevision>(), sp.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>(), null));
            shell.AddScoped<IContentStore>(static sp =>
            {
                var store = ActivatorUtilities.CreateInstance<ContentStore>(sp);
                store.Replica = sp.GetService<ReplicaQuery>();
                return store;
            });
            shell.AddScoped<IContentGroupCreator, ContentGroupCreator>();
            shell.AddScoped<IFeaturedImageResolver, FeaturedImageResolver>();
            shell.AddScoped<IContentIndexer, ContentIndexer>();
            shell.AddScoped<ITermStore, TermStore>();
            shell.AddScoped<CommentStore>();
            shell.AddScoped<ICommentStore>(static sp => sp.GetRequiredService<CommentStore>());
            shell.AddScoped<IVersionedCommentStore>(static sp => sp.GetRequiredService<CommentStore>());
            shell.AddScoped<IEditorNoteStore, EditorNoteStore>();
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
