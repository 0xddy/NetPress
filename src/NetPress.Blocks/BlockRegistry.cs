using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks;

/// <summary>核心的区块注册表，每个 Shell 一份：名字 → 定义；同名登记两次报错；核心区块也能被插件或主题移除。冻结后只读。</summary>
public sealed partial class BlockRegistry : IBlockRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly Dictionary<string, BlockDefinition> _byName = new(StringComparer.Ordinal);
    private readonly List<BlockDefinition> _ordered = [];
    private readonly Dictionary<string, string[]> _assetHandles = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "blocks";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<BlockDefinition> All => _ordered;

    /// <inheritdoc />
    public BlockDefinition? Find(string name) => name is not null && _byName.TryGetValue(name, out var definition) ? definition : null;

    /// <inheritdoc />
    public void Add(BlockDefinition definition) => Add(RegistrySet.CorePluginId, definition);

    /// <inheritdoc />
    public bool Remove(string name)
    {
        EnsureOpen();
        if (name is null || !_byName.Remove(name, out var removed))
        {
            return false;
        }

        _ordered.Remove(removed);
        _assetHandles.Remove(name);
        return true;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <summary>构建末期补齐核心的依赖注册表变体，保持原登记位置与归属。</summary>
    internal void SetVariations(string name, IReadOnlyList<BlockVariation> variations)
    {
        EnsureOpen();
        var original = _byName[name];
        var updated = original with { Variations = variations, Supports = original.Supports with { Inserter = variations.Count > 0 } };
        _byName[name] = updated;
        _ordered[_ordered.IndexOf(original)] = updated;
    }

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    /// <summary>区块名是否合法：<c>命名空间/名字</c>，小写字母开头；命名空间可含小写字母、数字、点、连字符（插件 ID 可直接用），名字只能含小写字母、数字、连字符。</summary>
    /// <param name="name">区块名。</param>
    /// <returns>是否合法。</returns>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>
    /// 这个区块的前台资源句柄（<see cref="BlockDefinition.Style"/> 的样式表在前、<see cref="BlockDefinition.ViewModule"/> 的模块在后），
    /// 渲染管线第七步按它往本次请求的资源队列里排队；没有前台资源的区块是空。
    /// </summary>
    /// <param name="name">区块名。</param>
    /// <returns>句柄。</returns>
    internal IReadOnlyList<string> AssetHandles(string name) =>
        name is not null && _assetHandles.TryGetValue(name, out var handles) ? handles : [];

    /// <summary>记下某个区块的前台资源句柄（Shell 构建期由 <see cref="BlockAssetContributor"/> 调用）。</summary>
    /// <param name="name">区块名。</param>
    /// <param name="handles">句柄。</param>
    internal void SetAssetHandles(string name, string[] handles) => _assetHandles[name] = handles;

    /// <summary>属性名是否合法：小写字母开头，只能含字母、数字、下划线。</summary>
    /// <param name="name">属性名。</param>
    /// <returns>是否合法。</returns>
    public static bool IsValidAttributeName(string? name) => name is not null && AttributePattern().IsMatch(name);

    private void Add(string pluginId, BlockDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureOpen();
        if (!IsValidName(definition.Name))
        {
            throw new ArgumentException($"区块名「{definition.Name}」不合法：要写成「命名空间/名字」，小写字母开头；命名空间可含点与连字符（插件 ID 可直接用），名字只能含小写字母、数字、连字符", nameof(definition));  // i18n: ignore
        }

        if (string.IsNullOrWhiteSpace(definition.Title))
        {
            throw new ArgumentException($"区块「{definition.Name}」没有标题", nameof(definition));  // i18n: ignore
        }

        if (definition.Version < 1)
        {
            throw new ArgumentException($"区块「{definition.Name}」的版本要 ≥ 1", nameof(definition));  // i18n: ignore
        }

        var duplicateAttribute = definition.Attributes.GroupBy(static a => a.Name, StringComparer.Ordinal).FirstOrDefault(static g => g.Count() > 1);
        if (duplicateAttribute is not null)
        {
            throw new ArgumentException($"区块「{definition.Name}」的属性「{duplicateAttribute.Key}」声明了两次", nameof(definition));  // i18n: ignore
        }

        foreach (var attribute in definition.Attributes)
        {
            if (!AttributePattern().IsMatch(attribute.Name))
            {
                throw new ArgumentException($"区块「{definition.Name}」的属性名「{attribute.Name}」不合法：小写字母开头，只能含字母、数字、下划线", nameof(definition));  // i18n: ignore
            }

            if (attribute.Type == BlockAttributeType.Enum && attribute.Values.Count == 0)
            {
                throw new ArgumentException($"区块「{definition.Name}」的枚举属性「{attribute.Name}」没有取值", nameof(definition));  // i18n: ignore
            }
        }

        if (definition.Content.Kind is BlockContentKind.Inline or BlockContentKind.TextBlocks)
        {
            var content = definition.Content.Attribute is { } attributeName ? definition.Attribute(attributeName) : null;
            if (content is null || content.Type != BlockAttributeType.RichText)
            {
                throw new ArgumentException($"区块「{definition.Name}」的内容属性「{definition.Content.Attribute}」必须是一个已声明的 richtext 属性", nameof(definition));  // i18n: ignore
            }
        }

        if (definition.Render.Kind == BlockRenderKind.Renderer && definition.Render.RendererType is not { } type)
        {
            throw new ArgumentException($"区块「{definition.Name}」声明了 C# 渲染器但没有给类型", nameof(definition));  // i18n: ignore
        }

        if (_byName.TryGetValue(definition.Name, out var existing))
        {
            throw new InvalidOperationException($"区块「{definition.Name}」已由 {existing.PluginId} 登记");  // i18n: ignore
        }

        var stored = definition with { PluginId = pluginId };
        _byName[definition.Name] = stored;
        _ordered.Add(stored);
    }

    private void EnsureOpen()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("区块注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记或移除");  // i18n: ignore
        }
    }

    // 命名空间可以含点（插件 ID 就是 netpress.samples.events 这种），名字部分不行
    [GeneratedRegex("^[a-z][a-z0-9.-]*/[a-z][a-z0-9-]*$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[a-z][A-Za-z0-9_]*$")]
    private static partial Regex AttributePattern();

    private sealed class PluginView(BlockRegistry core, string pluginId) : IBlockRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<BlockDefinition> All => core.All;

        public BlockDefinition? Find(string name) => core.Find(name);

        public void Add(BlockDefinition definition) => core.Add(pluginId, definition);

        public bool Remove(string name) => core.Remove(name);
    }
}

/// <summary>
/// 把区块注册表交给每个 Shell：先登记核心区块（插件之后可以 <c>Remove</c> 掉不想要的），再扫每个插件目录下的
/// <c>blocks/*/block.json</c>，按清单登记到该插件名下。某个清单坏了只记日志并跳过，不影响建站。
/// </summary>
internal sealed class BlockRegistryContributor : IShellRegistryContributor
{
    public void AddRegistries(RegistrySet registries, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(registries);
        ArgumentNullException.ThrowIfNull(context);
        var registry = new BlockRegistry();
        registries.Add(typeof(IBlockRegistry), registry, RegistrySet.CorePluginId);
        CoreBlocks.Register(registry);

        var log = context.HostServices.GetService<ILoggerFactory>()?.CreateLogger<BlockRegistry>();
        foreach (var plugin in context.Plugins)
        {
            ScanPlugin(registry, plugin, log);
        }
    }

    private static void ScanPlugin(BlockRegistry registry, PluginContext plugin, ILogger? log)
    {
        if (plugin.Directory is not { Length: > 0 } root)
        {
            return;
        }

        var blocks = Path.Combine(root, BlockManifestReader.BlocksFolder);
        if (!Directory.Exists(blocks))
        {
            return;
        }

        var view = (IBlockRegistry)registry.ForPlugin(plugin);
        foreach (var manifest in Directory.EnumerateFiles(blocks, BlockManifestReader.FileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            try
            {
                var definition = BlockManifestReader.ReadFile(manifest);
                view.Add(definition);
                BlocksLog.ManifestRegistered(log, definition.Name, plugin.Id);
            }
            catch (BlockManifestException ex)
            {
                BlocksLog.ManifestSkipped(log, manifest, ex.Message);
            }
            catch (ArgumentException ex)
            {
                BlocksLog.ManifestSkipped(log, manifest, ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                BlocksLog.ManifestSkipped(log, manifest, ex.Message);
            }
        }
    }
}
