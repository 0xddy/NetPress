using Microsoft.Extensions.Logging;
using NetPress.Contents.Fields;
using NetPress.Kernel.Shells;

namespace NetPress.Contents;

/// <summary>核心的内容类型注册表，每个 Shell 一份。记录每个类型由谁注册、被谁覆盖；冻结后只读。</summary>
public sealed class ContentTypeRegistry : IContentTypeRegistry, IFreezableRegistry, IPluginScopedRegistry, IModelExtensionRegistry, IContentTypeFieldExtender
{
    private readonly List<ContentTypeDefinition> _definitions = [];
    private readonly List<string> _overrides = [];
    private readonly ILogger _logger;
    private bool _modelExtensionPhase;

    /// <summary>创建注册表。</summary>
    /// <param name="logger">日志。</param>
    public ContentTypeRegistry(ILogger<ContentTypeRegistry> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "content-types";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<ContentTypeDefinition> All => _definitions;

    /// <summary>覆盖记录（「page 由 acme.pages 覆盖，原由 netpress.posts 注册」），诊断页用。</summary>
    public IReadOnlyList<string> Overrides => _overrides;

    /// <inheritdoc />
    public void Add(string name, Action<ContentTypeBuilder> configure) => Add(name, configure, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public void Replace(string name, Action<ContentTypeBuilder> configure) => Replace(name, configure, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public void Modify(string name, Action<ContentTypeBuilder> configure) => Modify(name, configure, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public ContentTypeDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _definitions.Find(d => d.Name == name);
    }

    /// <inheritdoc />
    public ContentTypeDefinition Get(string name) => Find(name) ?? throw new KeyNotFoundException($"内容类型 {name} 没有注册");

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public void EnterModelExtensionPhase() => _modelExtensionPhase = true;

    /// <inheritdoc />
    public IReadOnlyList<ContentTypeDefinition> SnapshotContentTypes() => [.. _definitions];

    /// <inheritdoc />
    public ContentTypeDefinition? FindContentType(string name) => Find(name);

    /// <inheritdoc />
    public void AddContentFields(string contentType, Action<FieldsBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(contentType);
        ArgumentNullException.ThrowIfNull(configure);
        if (IsFrozen)
        {
            throw new InvalidOperationException("内容类型注册表已冻结，只能在 Shell 构建期扩展字段");
        }

        var index = _definitions.FindIndex(d => d.Name == contentType);
        if (index < 0)
        {
            throw new KeyNotFoundException($"内容类型 {contentType} 没有注册");
        }

        var builder = new ContentTypeBuilder(_definitions[index]);
        builder.Fields(configure);
        _definitions[index] = builder.Definition with { Name = contentType, PluginId = _definitions[index].PluginId };
    }

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    internal void Add(string name, Action<ContentTypeBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        ValidateName(name);
        var existing = Find(name);
        if (existing is not null)
        {
            throw new InvalidOperationException($"内容类型 {name} 已由插件 {existing.PluginId} 注册；要覆盖请用 Replace，要改它请用 Modify");
        }

        _definitions.Add(Build(name, configure, pluginId));
    }

    internal void Replace(string name, Action<ContentTypeBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        ValidateName(name);
        var index = _definitions.FindIndex(d => d.Name == name);
        if (index < 0)
        {
            ContentLog.ReplaceTargetMissing(_logger, pluginId, name);
            _definitions.Add(Build(name, configure, pluginId));
            return;
        }

        _overrides.Add($"内容类型 {name} 由插件 {pluginId} 覆盖，原由 {_definitions[index].PluginId} 注册");
        _definitions[index] = Build(name, configure, pluginId);
    }

    internal void Modify(string name, Action<ContentTypeBuilder> configure, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        var index = _definitions.FindIndex(d => d.Name == name);
        if (index < 0)
        {
            ContentLog.ModifyTargetMissing(_logger, pluginId, name);
            return;
        }

        var builder = new ContentTypeBuilder(_definitions[index]);
        configure(builder);
        _definitions[index] = builder.Definition with { Name = name, PluginId = _definitions[index].PluginId };
    }

    private static ContentTypeDefinition Build(string name, Action<ContentTypeBuilder> configure, string pluginId)
    {
        var builder = new ContentTypeBuilder(new ContentTypeDefinition { Name = name, Label = name, PluginId = pluginId });
        configure(builder);
        return builder.Definition with { Name = name, PluginId = pluginId };
    }

    private static void ValidateName(string name)
    {
        if (!ContentTypeNames.IsValid(name))
        {
            throw new ArgumentException($"内容类型名「{name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(name));
        }
    }

    private void EnsureOpen()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("内容类型注册表已冻结，只能在 Shell 构建期（Plugin.Configure）注册");
        }

        if (_modelExtensionPhase)
        {
            throw new InvalidOperationException("内容模型结构已锁定，扩展阶段只能通过 IContentModelExtensionBuilder 追加字段");
        }
    }

    /// <summary>插件视角：写入记到该插件名下。</summary>
    private sealed class PluginView(ContentTypeRegistry core, string pluginId) : IContentTypeRegistry, IContentTypeFieldExtender
    {
        public string Name => core.Name;

        public IReadOnlyList<ContentTypeDefinition> All => core.All;

        public void Add(string name, Action<ContentTypeBuilder> configure) => core.Add(name, configure, pluginId);

        public void Replace(string name, Action<ContentTypeBuilder> configure) => core.Replace(name, configure, pluginId);

        public void Modify(string name, Action<ContentTypeBuilder> configure) => core.Modify(name, configure, pluginId);

        public ContentTypeDefinition? Find(string name) => core.Find(name);

        public ContentTypeDefinition Get(string name) => core.Get(name);

        public IReadOnlyList<ContentTypeDefinition> SnapshotContentTypes() => core.SnapshotContentTypes();

        public ContentTypeDefinition? FindContentType(string name) => core.FindContentType(name);

        public void AddContentFields(string contentType, Action<FieldsBuilder> configure, string _) =>
            core.AddContentFields(contentType, configure, pluginId);
    }
}
