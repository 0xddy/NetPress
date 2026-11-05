using NetPress.Admin;
using NetPress.Api;
using NetPress.Assets;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Liquid;
using NetPress.Media;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Kernel.Shells;

/// <summary>某个插件视角的 <see cref="IShellBuilder"/>：所有注册自动记到它名下。</summary>
internal sealed class PluginShellBuilder(PluginContext plugin, IHookRegistrar hooks, RegistrySet registries) : IShellBuilder
{
    public PluginContext Plugin => plugin;

    public IHookRegistrar Hooks => hooks;

    public IContentTypeRegistry ContentTypes => registries.Get<IContentTypeRegistry>(plugin);

    public IFieldTypeRegistry FieldTypes => registries.Get<IFieldTypeRegistry>(plugin);

    public IContentStatusRegistry ContentStatuses => registries.Get<IContentStatusRegistry>(plugin);

    public ITaxonomyRegistry Taxonomies => registries.Get<ITaxonomyRegistry>(plugin);

    public ICapabilityRegistry Capabilities => registries.Get<ICapabilityRegistry>(plugin);

    public NetPress.Abilities.IAbilityRegistry Abilities => registries.Get<NetPress.Abilities.IAbilityRegistry>(plugin);

    public IImageSizeRegistry ImageSizes => registries.Get<IImageSizeRegistry>(plugin);

    public IJobRegistry Jobs => registries.Get<IJobRegistry>(plugin);

    /// <inheritdoc />
    public IApiRegistry Api => registries.Get<IApiRegistry>(plugin);

    /// <inheritdoc />
    public IFormRegistry Forms => registries.Get<IFormRegistry>(plugin);

    /// <inheritdoc />
    public IAssetRegistry Assets => registries.Get<IAssetRegistry>(plugin);

    /// <inheritdoc />
    public ILiquidRegistry Liquid => registries.Get<ILiquidRegistry>(plugin);

    public NetPress.Blocks.IBlockRegistry Blocks => registries.Get<NetPress.Blocks.IBlockRegistry>(plugin);

    public NetPress.Icons.IIconRegistry Icons => registries.Get<NetPress.Icons.IIconRegistry>(plugin);

    /// <inheritdoc />
    public NetPress.Blocks.IBlockPatternRegistry Patterns => registries.Get<NetPress.Blocks.IBlockPatternRegistry>(plugin);

    /// <inheritdoc />
    public NetPress.Blocks.IBlockBindingRegistry Bindings => registries.Get<NetPress.Blocks.IBlockBindingRegistry>(plugin);

    /// <inheritdoc />
    public IAdminBuilder Admin => new AdminBuilder(registries, plugin);

    public void AddRegistry<TRegistry>(TRegistry registry)
        where TRegistry : class, IRegistry
    {
        ArgumentNullException.ThrowIfNull(registry);
        registries.Add(typeof(TRegistry), registry, plugin.Id);
    }

    public TRegistry Registry<TRegistry>()
        where TRegistry : class, IRegistry
        => registries.Get<TRegistry>(plugin);

    /// <summary>某个插件视角的后台注册表入口；注册表在第一次取用时才解析（后台子系统没装时报「没有这个注册表」）。</summary>
    private sealed class AdminBuilder(RegistrySet registries, PluginContext plugin) : IAdminBuilder
    {
        public IAdminMenuRegistry Menu => registries.Get<IAdminMenuRegistry>(plugin);

        public IAdminCommandRegistry Commands => registries.Get<IAdminCommandRegistry>(plugin);

        public IAdminListRegistry Lists => registries.Get<IAdminListRegistry>(plugin);

        public IAdminFieldEditorRegistry FieldEditors => registries.Get<IAdminFieldEditorRegistry>(plugin);

        public IAdminSettingsRegistry Settings => registries.Get<IAdminSettingsRegistry>(plugin);

        public IAdminPageRegistry Pages => registries.Get<IAdminPageRegistry>(plugin);
    }
}
