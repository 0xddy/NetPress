using NetPress.Admin;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Admin;

/// <summary>核心的后台菜单注册表，每个 Shell 一份：分组、一级项、二级项、移除记录。冻结后只读。</summary>
public sealed class AdminMenuRegistry : IAdminMenuRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<AdminMenuGroup> _groups = [];
    private readonly List<AdminMenuItem> _items = [];
    private readonly Dictionary<string, List<AdminMenuItem>> _children = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<AdminMenuItem>> _childrenView = new(StringComparer.Ordinal);
    private readonly List<string> _removed = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "admin-menu";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AdminMenuGroup> Groups => _groups;

    /// <inheritdoc />
    public IReadOnlyList<AdminMenuItem> Items => _items;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyList<AdminMenuItem>> Children => _childrenView;

    /// <inheritdoc />
    public IReadOnlyList<string> Removed => _removed;

    /// <inheritdoc />
    public void AddGroup(string id, string label, int order = 100) => AddGroup(RegistrySet.CorePluginId, id, label, order);

    /// <inheritdoc />
    public void Add(AdminMenuItem item) => Add(RegistrySet.CorePluginId, item);

    /// <inheritdoc />
    public void AddChild(string parentId, AdminMenuItem item) => AddChild(RegistrySet.CorePluginId, parentId, item);

    /// <inheritdoc />
    public void Remove(string id)
    {
        EnsureWritable();
        if (!AdminMenuNames.IsValid(id))
        {
            throw new ArgumentException($"菜单项 ID「{id}」不合法", nameof(id));
        }

        if (!_removed.Contains(id, StringComparer.Ordinal))
        {
            _removed.Add(id);
        }
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void AddGroup(string pluginId, string id, string label, int order)
    {
        EnsureWritable();
        if (!AdminMenuNames.IsValid(id))
        {
            throw new ArgumentException($"分组 ID「{id}」不合法：小写字母开头，只能含小写字母、数字、点、冒号、下划线、连字符", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (_groups.Any(g => g.Id == id))
        {
            throw new InvalidOperationException($"后台菜单分组「{id}」已存在（{pluginId} 不能再加一个）");
        }

        _groups.Add(new AdminMenuGroup(id, label, order));
    }

    private void Add(string pluginId, AdminMenuItem item)
    {
        Validate(item);
        _items.Add(item with { PluginId = pluginId });
    }

    private void AddChild(string pluginId, string parentId, AdminMenuItem item)
    {
        if (!AdminMenuNames.IsValid(parentId))
        {
            throw new ArgumentException($"父项 ID「{parentId}」不合法", nameof(parentId));
        }

        Validate(item);
        if (!_children.TryGetValue(parentId, out var list))
        {
            list = [];
            _children[parentId] = list;
            _childrenView[parentId] = list;
        }

        list.Add(item with { PluginId = pluginId });
    }

    private void Validate(AdminMenuItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        EnsureWritable();
        if (!AdminMenuNames.IsValid(item.Id))
        {
            throw new ArgumentException($"菜单项 ID「{item.Id}」不合法：小写字母开头，只能含小写字母、数字、点、冒号、下划线、连字符", nameof(item));
        }

        if (string.IsNullOrWhiteSpace(item.Label))
        {
            throw new ArgumentException($"菜单项「{item.Id}」没有显示名", nameof(item));
        }

        if (item.Url is not null && !IsLocalUrl(item.Url))
        {
            throw new ArgumentException($"菜单项「{item.Id}」的地址「{item.Url}」不是站内路径", nameof(item));
        }

        if (!_ids.Add(item.Id))
        {
            throw new InvalidOperationException($"后台菜单项「{item.Id}」已登记过");
        }
    }

    /// <summary>只接受站内路径（防开放跳转）。</summary>
    private static bool IsLocalUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith("/\\", StringComparison.Ordinal);

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("后台菜单注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }
    }

    private sealed class PluginView(AdminMenuRegistry core, string pluginId) : IAdminMenuRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AdminMenuGroup> Groups => core.Groups;

        public IReadOnlyList<AdminMenuItem> Items => core.Items;

        public IReadOnlyDictionary<string, IReadOnlyList<AdminMenuItem>> Children => core.Children;

        public IReadOnlyList<string> Removed => core.Removed;

        public void AddGroup(string id, string label, int order = 100) => core.AddGroup(pluginId, id, label, order);

        public void Add(AdminMenuItem item) => core.Add(pluginId, item);

        public void AddChild(string parentId, AdminMenuItem item) => core.AddChild(pluginId, parentId, item);

        public void Remove(string id) => core.Remove(id);
    }
}
