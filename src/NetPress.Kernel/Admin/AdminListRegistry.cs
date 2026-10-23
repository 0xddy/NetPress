using NetPress.Admin;
using NetPress.Contents;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Admin;

/// <summary>核心的列表声明注册表，每个 Shell 一份：按内容类型累加各插件的登记。冻结后只读。</summary>
public sealed class AdminListRegistry : IAdminListRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly Dictionary<string, AdminListDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly List<AdminListDefinition> _ordered = [];

    /// <inheritdoc />
    public string Name => "admin-lists";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AdminListDefinition> All => _ordered;

    /// <inheritdoc />
    public AdminListDefinition? Find(string contentType) => contentType is not null && _definitions.TryGetValue(contentType, out var definition) ? definition : null;

    /// <inheritdoc />
    public void For(string contentType, Action<AdminListBuilder> configure) => For(RegistrySet.CorePluginId, contentType, configure);

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void For(string pluginId, string contentType, Action<AdminListBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (IsFrozen)
        {
            throw new InvalidOperationException("列表声明注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        if (!ContentTypeNames.IsValid(contentType))
        {
            throw new ArgumentException($"内容类型名「{contentType}」不合法", nameof(contentType));
        }

        var builder = new AdminListBuilder(contentType, pluginId);
        configure(builder);
        var merged = builder.MergeInto(Find(contentType));
        var duplicate = merged.Columns.GroupBy(static c => c.Id, StringComparer.Ordinal).FirstOrDefault(static g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"内容类型「{contentType}」的列表里列「{duplicate.Key}」登记了两次（{string.Join("、", duplicate.Select(static c => c.PluginId))}）");
        }

        if (_definitions.ContainsKey(contentType))
        {
            _ordered[_ordered.FindIndex(d => d.ContentType == contentType)] = merged;
        }
        else
        {
            _ordered.Add(merged);
        }

        _definitions[contentType] = merged;
    }

    private sealed class PluginView(AdminListRegistry core, string pluginId) : IAdminListRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AdminListDefinition> All => core.All;

        public AdminListDefinition? Find(string contentType) => core.Find(contentType);

        public void For(string contentType, Action<AdminListBuilder> configure) => core.For(pluginId, contentType, configure);
    }
}
