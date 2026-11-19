using NetPress.Kernel.Shells;

namespace NetPress.Blocks.Shortcodes;

/// <summary>插件有归属的简码登记；只允许 Shell 构建期修改。</summary>
public sealed class ShortcodeRegistry : IShortcodeRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<ShortcodeDefinition> _definitions = [];
    private readonly IReadOnlyList<ShortcodeDefinition> _all;

    /// <summary>创建空注册表。</summary>
    public ShortcodeRegistry() => _all = _definitions.AsReadOnly();
    /// <inheritdoc />
    public string Name => "shortcodes";
    /// <inheritdoc />
    public bool IsFrozen { get; private set; }
    /// <inheritdoc />
    public IReadOnlyList<ShortcodeDefinition> All => _all;
    /// <inheritdoc />
    public ShortcodeDefinition? Find(string tag) => _definitions.Find(value => value.Tag == tag);
    /// <inheritdoc />
    public void Add(string tag, ShortcodeHandler handler) => Add(tag, handler, RegistrySet.CorePluginId);
    /// <inheritdoc />
    public bool Remove(string tag)
    {
        EnsureOpen();
        return _definitions.RemoveAll(value => value.Tag == tag) > 0;
    }
    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;
    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin) => new PluginView(this, plugin.Id);

    private void Add(string tag, ShortcodeHandler handler, string owner)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(handler);
        if (tag.Any(static value => value <= ' ' || "<>&/[]=".Contains(value, StringComparison.Ordinal)))
            throw new ArgumentException("简码标签不能包含空白或保留标点。", nameof(tag)); // i18n: ignore
        if (Find(tag) is { } existing)
            throw new InvalidOperationException($"简码 {tag} 已由 {existing.PluginId} 登记，替换前先移除。"); // i18n: ignore
        _definitions.Add(new ShortcodeDefinition(tag, handler, owner));
    }

    private void EnsureOpen()
    {
        if (IsFrozen)
            throw new InvalidOperationException("简码注册表已冻结，只能在 Shell 构建期修改。"); // i18n: ignore
    }

    private sealed class PluginView(ShortcodeRegistry registry, string owner) : IShortcodeRegistry
    {
        public string Name => registry.Name;
        public IReadOnlyList<ShortcodeDefinition> All => registry.All;
        public ShortcodeDefinition? Find(string tag) => registry.Find(tag);
        public void Add(string tag, ShortcodeHandler handler) => registry.Add(tag, handler, owner);
        public bool Remove(string tag) => registry.Remove(tag);
    }
}

internal sealed class ShortcodeRegistryContributor : IShellRegistryContributor
{
    public void AddRegistries(RegistrySet registries, ShellBuildContext context) =>
        registries.Add(typeof(IShortcodeRegistry), BuiltinShortcodes.CreateRegistry(), RegistrySet.CorePluginId);
}
