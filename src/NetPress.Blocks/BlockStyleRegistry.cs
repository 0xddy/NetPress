using System.Text.RegularExpressions;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks;

/// <summary>核心的区块样式注册表，每个 Shell 一份；冻结后只读。</summary>
public sealed partial class BlockStyleRegistry : IBlockStyleRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<BlockStyleDefinition> _styles = [];
    private readonly HashSet<(string Block, string Name)> _defaults = [];

    /// <inheritdoc />
    public string Name => "block-styles";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<BlockStyleDefinition> All => _styles;

    /// <inheritdoc />
    public IReadOnlyList<BlockStyleDefinition> For(string block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return _styles.Where(s => s.Block == block).ToList();
    }

    /// <inheritdoc />
    public void AddStyle(string block, string name, string label) => Add(RegistrySet.CorePluginId, block, name, label);

    /// <summary>核心缺省变体允许已有主题或插件以自己的登记替换一次。</summary>
    internal void AddDefault(string block, string name, string label)
    {
        AddStyle(block, name, label);
        _defaults.Add((block, name));
    }

    /// <inheritdoc />
    public bool RemoveStyle(string block, string name)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        _defaults.Remove((block, name));
        return _styles.RemoveAll(s => s.Block == block && s.Name == name) > 0;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, string block, string name, string label)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        EnsureWritable();
        if (!BlockPattern().IsMatch(block))
        {
            throw new ArgumentException($"区块名「{block}」不合法：命名空间/名字，小写字母开头，只能含小写字母、数字、连字符", nameof(block));  // i18n: ignore
        }

        if (!NamePattern().IsMatch(name))
        {
            throw new ArgumentException($"样式名「{name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(name));  // i18n: ignore
        }

        if (_styles.Find(s => s.Block == block && s.Name == name) is { } existing)
        {
            if (!_defaults.Remove((block, name)))
            {
                throw new InvalidOperationException($"区块 {block} 的样式 {name} 已由 {existing.PluginId} 登记");  // i18n: ignore
            }

            _styles.Remove(existing);
        }

        _styles.Add(new BlockStyleDefinition(block, name, label, pluginId));
    }

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("区块样式注册表已冻结，只能在 Shell 构建期（Plugin.Configure / Theme.Configure）改动");  // i18n: ignore
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*/[a-z][a-z0-9-]*$")]
    private static partial Regex BlockPattern();

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex NamePattern();

    private sealed class PluginView(BlockStyleRegistry core, string pluginId) : IBlockStyleRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<BlockStyleDefinition> All => core.All;

        public IReadOnlyList<BlockStyleDefinition> For(string block) => core.For(block);

        public void AddStyle(string block, string name, string label) => core.Add(pluginId, block, name, label);

        public bool RemoveStyle(string block, string name) => core.RemoveStyle(block, name);
    }
}

/// <summary>把区块样式注册表交给每个 Shell。</summary>
internal sealed class BlockStyleRegistryContributor : IShellRegistryContributor
{
    public void AddRegistries(RegistrySet registries, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(registries);
        var styles = new BlockStyleRegistry();
        styles.AddDefault("core/separator", "wide", NetPress.Localization.I18n.Mark("Separator.Wide"));
        styles.AddDefault("core/separator", "dots", NetPress.Localization.I18n.Mark("Separator.Dots"));
        styles.AddDefault("core/list", "checkmark-list", NetPress.Localization.I18n.Mark("ListInspector.Checkmark"));
        styles.AddDefault("core/table", "stripes", NetPress.Localization.I18n.Mark("Table.Stripes"));
        styles.AddDefault("core/quote", "default", NetPress.Localization.I18n.Mark("Common.Default"));
        styles.AddDefault("core/quote", "plain", NetPress.Localization.I18n.Mark("Quote.Plain"));
        styles.AddDefault("core/button", "fill", NetPress.Localization.I18n.Mark("Button.Fill"));
        styles.AddDefault("core/button", "outline", NetPress.Localization.I18n.Mark("Button.Outline"));
        styles.AddDefault("core/image", "default", NetPress.Localization.I18n.Mark("Common.Default"));
        styles.AddDefault("core/image", "rounded", NetPress.Localization.I18n.Mark("SiteLogo.Rounded"));
        styles.AddDefault("core/site-logo", "default", NetPress.Localization.I18n.Mark("Common.Default"));
        styles.AddDefault("core/site-logo", "rounded", NetPress.Localization.I18n.Mark("SiteLogo.Rounded"));
        styles.AddDefault("core/tag-cloud", "default", NetPress.Localization.I18n.Mark("Common.Default"));
        styles.AddDefault("core/tag-cloud", "outline", NetPress.Localization.I18n.Mark("Button.Outline"));
        styles.AddDefault("core/social-links", "default", NetPress.Localization.I18n.Mark("Common.Default"));
        styles.AddDefault("core/social-links", "logos-only", NetPress.Localization.I18n.Mark("SocialLinks.LogosOnly"));
        styles.AddDefault("core/social-links", "pill-shape", NetPress.Localization.I18n.Mark("SocialLinks.PillShape"));
        registries.Add(typeof(IBlockStyleRegistry), styles, RegistrySet.CorePluginId);
    }
}
