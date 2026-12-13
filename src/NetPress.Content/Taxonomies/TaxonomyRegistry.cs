using Microsoft.Extensions.Logging;
using NetPress.Contents.Fields;
using NetPress.Kernel.Shells;

namespace NetPress.Contents.Taxonomies;

/// <summary>核心的分类法注册表，每个 Shell 一份。记录每个分类法由谁注册；冻结后只读。</summary>
public sealed class TaxonomyRegistry : ITaxonomyRegistry, IFreezableRegistry, IPluginScopedRegistry, IModelExtensionRegistry, ITaxonomyFieldExtender
{
    private readonly List<TaxonomyDefinition> _definitions = [];
    private readonly ILogger _logger;
    private bool _modelExtensionPhase;

    /// <summary>创建注册表。</summary>
    /// <param name="logger">日志。</param>
    public TaxonomyRegistry(ILogger<TaxonomyRegistry> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "taxonomies";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<TaxonomyDefinition> All => _definitions;

    /// <inheritdoc />
    public void Add(string name, Action<TaxonomyBuilder> configure) => Add(name, configure, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public void Modify(string name, Action<TaxonomyBuilder> configure) => Modify(name, configure, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public TaxonomyDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _definitions.Find(d => d.Name == name);
    }

    /// <inheritdoc />
    public TaxonomyDefinition Get(string name) => Find(name) ?? throw new KeyNotFoundException($"分类法 {name} 没有注册");

    /// <inheritdoc />
    public IReadOnlyList<TaxonomyDefinition> ForContentType(ContentTypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return [.. _definitions.Where(d => d.AppliesTo(type))];
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public void EnterModelExtensionPhase() => _modelExtensionPhase = true;

    /// <inheritdoc />
    public IReadOnlyList<TaxonomyDefinition> SnapshotTaxonomies() => [.. _definitions];

    /// <inheritdoc />
    public TaxonomyDefinition? FindTaxonomy(string name) => Find(name);

    /// <inheritdoc />
    public void AddTaxonomyFields(string taxonomy, Action<FieldsBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(configure);
        if (IsFrozen)
        {
            throw new InvalidOperationException("分类法注册表已冻结，只能在 Shell 构建期扩展字段");
        }

        var index = _definitions.FindIndex(d => d.Name == taxonomy);
        if (index < 0)
        {
            throw new KeyNotFoundException($"分类法 {taxonomy} 没有注册");
        }

        var builder = new TaxonomyBuilder(_definitions[index]);
        builder.Fields(configure);
        _definitions[index] = builder.Definition with { Name = taxonomy, PluginId = _definitions[index].PluginId };
    }

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string name, Action<TaxonomyBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        if (!ContentTypeNames.IsValid(name))
        {
            throw new ArgumentException($"分类法名「{name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(name));
        }

        if (Find(name) is { } existing)
        {
            throw new InvalidOperationException($"分类法 {name} 已由插件 {existing.PluginId} 注册；要改它请用 Modify");
        }

        var builder = new TaxonomyBuilder(new TaxonomyDefinition { Name = name, Label = name, PluginId = pluginId });
        configure(builder);
        _definitions.Add(builder.Definition with { Name = name, PluginId = pluginId });
    }

    private void Modify(string name, Action<TaxonomyBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        var index = _definitions.FindIndex(d => d.Name == name);
        if (index < 0)
        {
            ContentLog.ModifyTaxonomyMissing(_logger, pluginId, name);
            return;
        }

        var builder = new TaxonomyBuilder(_definitions[index]);
        configure(builder);
        _definitions[index] = builder.Definition with { Name = name, PluginId = _definitions[index].PluginId };
    }

    private void EnsureOpen()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("分类法注册表已冻结，只能在 Shell 构建期（Plugin.Configure）注册");
        }

        if (_modelExtensionPhase)
        {
            throw new InvalidOperationException("内容模型结构已锁定，扩展阶段只能通过 IContentModelExtensionBuilder 追加字段");
        }
    }

    private sealed class PluginView(TaxonomyRegistry core, string pluginId) : ITaxonomyRegistry, ITaxonomyFieldExtender
    {
        public string Name => core.Name;

        public IReadOnlyList<TaxonomyDefinition> All => core.All;

        public void Add(string name, Action<TaxonomyBuilder> configure) => core.Add(name, configure, pluginId);

        public void Modify(string name, Action<TaxonomyBuilder> configure) => core.Modify(name, configure, pluginId);

        public TaxonomyDefinition? Find(string name) => core.Find(name);

        public TaxonomyDefinition Get(string name) => core.Get(name);

        public IReadOnlyList<TaxonomyDefinition> ForContentType(ContentTypeDefinition type) => core.ForContentType(type);

        public IReadOnlyList<TaxonomyDefinition> SnapshotTaxonomies() => core.SnapshotTaxonomies();

        public TaxonomyDefinition? FindTaxonomy(string name) => core.FindTaxonomy(name);

        public void AddTaxonomyFields(string taxonomy, Action<FieldsBuilder> configure, string _) =>
            core.AddTaxonomyFields(taxonomy, configure, pluginId);
    }
}
