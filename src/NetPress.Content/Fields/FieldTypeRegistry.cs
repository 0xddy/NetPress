using NetPress.Kernel.Shells;

namespace NetPress.Contents.Fields;

/// <summary>核心的字段类型注册表，每个 Shell 一份；核心类型先注册，插件再加自己的。冻结后只读。</summary>
public sealed class FieldTypeRegistry : IFieldTypeRegistry, IFreezableRegistry
{
    private readonly List<IFieldType> _types = [];

    /// <inheritdoc />
    public string Name => "field-types";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<IFieldType> All => _types;

    /// <inheritdoc />
    public void Add(IFieldType fieldType)
    {
        ArgumentNullException.ThrowIfNull(fieldType);
        if (IsFrozen)
        {
            throw new InvalidOperationException("字段类型注册表已冻结，只能在 Shell 构建期（Plugin.Configure）注册");
        }

        if (string.IsNullOrWhiteSpace(fieldType.Name))
        {
            throw new ArgumentException("字段类型名不能为空", nameof(fieldType));
        }

        if (Find(fieldType.Name) is not null)
        {
            throw new InvalidOperationException($"字段类型 {fieldType.Name} 已注册");
        }

        _types.Add(fieldType);
    }

    /// <inheritdoc />
    public IFieldType? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _types.Find(t => t.Name == name);
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;
}

/// <summary>核心的内容状态注册表，每个 Shell 一份。记录每个状态由谁注册；冻结后只读。</summary>
public sealed class ContentStatusRegistry : IContentStatusRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<ContentStatusDefinition> _statuses = [];

    /// <inheritdoc />
    public string Name => "content-statuses";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<ContentStatusDefinition> All => _statuses;

    /// <inheritdoc />
    public IReadOnlyList<string> PublicStatuses => [.. _statuses.Where(static s => s.IsPublic).Select(static s => s.Name)];

    /// <inheritdoc />
    public void Add(ContentStatusDefinition definition) => Add(definition, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public ContentStatusDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _statuses.Find(s => s.Name == name);
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    /// <summary>核心预置的状态（17「状态与工作流」）。</summary>
    /// <returns>定义。</returns>
    public static IReadOnlyList<ContentStatusDefinition> CoreStatuses() =>
    [
        new(ContentStatus.Draft, "草稿", IsPublic: false),
        new(ContentStatus.Pending, "待审核", IsPublic: false),
        new(ContentStatus.Scheduled, "定时发布", IsPublic: false),
        new(ContentStatus.Published, "已发布", IsPublic: true),
        new(ContentStatus.Private, "私密", IsPublic: false),
        new(ContentStatus.Trashed, "回收站", IsPublic: false),
    ];

    private void Add(ContentStatusDefinition definition, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (IsFrozen)
        {
            throw new InvalidOperationException("内容状态注册表已冻结，只能在 Shell 构建期（Plugin.Configure）注册");
        }

        if (!ContentTypeNames.IsValid(definition.Name))
        {
            throw new ArgumentException($"状态名「{definition.Name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(definition));
        }

        if (Find(definition.Name) is { } existing)
        {
            throw new InvalidOperationException($"状态 {definition.Name} 已由 {existing.PluginId} 注册，{pluginId} 不能再注册");
        }

        _statuses.Add(definition with { PluginId = pluginId });
    }

    private sealed class PluginView(ContentStatusRegistry inner, string pluginId) : IContentStatusRegistry
    {
        public string Name => inner.Name;

        public IReadOnlyList<ContentStatusDefinition> All => inner.All;

        public IReadOnlyList<string> PublicStatuses => inner.PublicStatuses;

        public void Add(ContentStatusDefinition definition) => inner.Add(definition, pluginId);

        public ContentStatusDefinition? Find(string name) => inner.Find(name);
    }
}
