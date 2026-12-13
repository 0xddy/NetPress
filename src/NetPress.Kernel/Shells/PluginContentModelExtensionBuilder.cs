using NetPress.Admin;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;

namespace NetPress.Kernel.Shells;

/// <summary>某个插件视角的 <see cref="IContentModelExtensionBuilder"/>：按需解析核心注册表并限制为快照只读与字段/列表扩展。</summary>
internal sealed class PluginContentModelExtensionBuilder(PluginContext plugin, RegistrySet registries) : IContentModelExtensionBuilder
{
    public PluginContext Plugin => plugin;

    public IReadOnlyList<ContentTypeDefinition> ContentTypes
    {
        get
        {
            var registry = registries.Get<IContentTypeRegistry>(plugin);
            return registry is IContentTypeFieldExtender extender
                ? extender.SnapshotContentTypes()
                : [.. registry.All];
        }
    }

    public IReadOnlyList<TaxonomyDefinition> Taxonomies
    {
        get
        {
            var registry = registries.Get<ITaxonomyRegistry>(plugin);
            return registry is ITaxonomyFieldExtender extender
                ? extender.SnapshotTaxonomies()
                : [.. registry.All];
        }
    }

    public ContentTypeDefinition? FindContentType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var registry = registries.Get<IContentTypeRegistry>(plugin);
        return registry is IContentTypeFieldExtender extender
            ? extender.FindContentType(name)
            : registry.Find(name);
    }

    public TaxonomyDefinition? FindTaxonomy(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var registry = registries.Get<ITaxonomyRegistry>(plugin);
        return registry is ITaxonomyFieldExtender extender
            ? extender.FindTaxonomy(name)
            : registry.Find(name);
    }

    public void AddContentFields(string contentType, Action<FieldsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(contentType);
        ArgumentNullException.ThrowIfNull(configure);
        var registry = registries.Get<IContentTypeRegistry>(plugin);
        if (registry is IContentTypeFieldExtender extender)
        {
            extender.AddContentFields(contentType, configure, plugin.Id);
            return;
        }

        _ = registry.Get(contentType);
        registry.Modify(contentType, builder => builder.Fields(configure));
    }

    public void AddTaxonomyFields(string taxonomy, Action<FieldsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(configure);
        var registry = registries.Get<ITaxonomyRegistry>(plugin);
        if (registry is ITaxonomyFieldExtender extender)
        {
            extender.AddTaxonomyFields(taxonomy, configure, plugin.Id);
            return;
        }

        _ = registry.Get(taxonomy);
        registry.Modify(taxonomy, builder => builder.Fields(configure));
    }

    public void ConfigureAdminList(string contentType, Action<AdminListBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(contentType);
        ArgumentNullException.ThrowIfNull(configure);
        if (FindContentType(contentType) is null)
        {
            throw new KeyNotFoundException($"内容类型 {contentType} 没有注册");
        }

        registries.Get<IAdminListRegistry>(plugin).For(contentType, configure);
    }
}
