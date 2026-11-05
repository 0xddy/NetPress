using System.Text.RegularExpressions;
using NetPress.Icons;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks.Icons;

/// <summary>每个 Shell 的图标目录，登记时清洗 SVG；冻结后不再接受插件改动。</summary>
public sealed partial class IconRegistry : IIconRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<IconCollectionDefinition> _collections = [];
    private readonly List<IconDefinition> _icons = [];

    /// <inheritdoc />
    public string Name => "icons";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<IconCollectionDefinition> Collections => _collections.AsReadOnly();

    /// <inheritdoc />
    public IReadOnlyList<IconDefinition> All => _icons.AsReadOnly();

    /// <inheritdoc />
    public IconCollectionDefinition? FindCollection(string slug) => _collections.Find(value => value.Slug == slug);

    /// <inheritdoc />
    public IconDefinition? Find(string name) => _icons.Find(value => value.Name == name);

    /// <inheritdoc />
    public void AddCollection(IconCollectionDefinition collection) => AddCollection(RegistrySet.CorePluginId, collection);

    /// <inheritdoc />
    public void Add(IconDefinition icon) => Add(RegistrySet.CorePluginId, icon);

    /// <inheritdoc />
    public bool Remove(string name)
    {
        EnsureOpen();
        return _icons.RemoveAll(value => value.Name == name) > 0;
    }

    /// <inheritdoc />
    public bool RemoveCollection(string slug)
    {
        EnsureOpen();
        if (_collections.RemoveAll(value => value.Slug == slug) == 0)
            return false;
        _icons.RemoveAll(value => value.Collection == slug);
        return true;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void AddCollection(string pluginId, IconCollectionDefinition collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        EnsureOpen();
        if (collection.Slug is null || collection.Slug.Length > 100 || !Slug().IsMatch(collection.Slug))
            throw new ArgumentException("图标集合标识不合法", nameof(collection)); // i18n: ignore
        ArgumentException.ThrowIfNullOrWhiteSpace(collection.Label);
        if (collection.Slug == "core" && pluginId != RegistrySet.CorePluginId)
            throw new ArgumentException("core 图标集合保留给核心", nameof(collection)); // i18n: ignore
        if (FindCollection(collection.Slug) is not null)
            throw new ArgumentException("图标集合已登记", nameof(collection)); // i18n: ignore
        _collections.Add(collection with { PluginId = pluginId });
    }

    private void Add(string pluginId, IconDefinition icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        EnsureOpen();
        var parts = icon.Name?.Split('/');
        if (parts is not { Length: 2 } || parts.Any(static value => value.Length > 100 || !Slug().IsMatch(value)))
            throw new ArgumentException("图标名称须为集合/名称", nameof(icon)); // i18n: ignore
        ArgumentException.ThrowIfNullOrWhiteSpace(icon.Label);
        if (FindCollection(parts[0]) is null)
            throw new ArgumentException("请先登记图标所属集合", nameof(icon)); // i18n: ignore
        if (parts[0] == "core" && pluginId != RegistrySet.CorePluginId)
            throw new ArgumentException("core 图标名称保留给核心", nameof(icon)); // i18n: ignore
        if (Find(icon.Name!) is not null)
            throw new ArgumentException("图标名称已登记", nameof(icon)); // i18n: ignore
        var safe = IconSvg.Markup(icon.Content) ?? throw new ArgumentException("图标内容不是有效的安全 SVG", nameof(icon)); // i18n: ignore
        _icons.Add(icon with { Content = safe, PluginId = pluginId });
    }

    private void EnsureOpen()
    {
        if (IsFrozen)
            throw new InvalidOperationException("图标注册表已冻结，只能在 Shell 构建期改动"); // i18n: ignore
    }

    [GeneratedRegex(@"\A[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?\z")]
    private static partial Regex Slug();

    private sealed class PluginView(IconRegistry core, string pluginId) : IIconRegistry
    {
        public string Name => core.Name;
        public IReadOnlyList<IconCollectionDefinition> Collections => core.Collections;
        public IReadOnlyList<IconDefinition> All => core.All;
        public IconCollectionDefinition? FindCollection(string slug) => core.FindCollection(slug);
        public IconDefinition? Find(string name) => core.Find(name);
        public void AddCollection(IconCollectionDefinition collection) => core.AddCollection(pluginId, collection);
        public void Add(IconDefinition icon) => core.Add(pluginId, icon);
        public bool Remove(string name) => core.Remove(name);
        public bool RemoveCollection(string slug) => core.RemoveCollection(slug);
    }
}
