namespace NetPress.Kernel.Shells;

/// <summary>插件开放的一个注册表。</summary>
/// <param name="DeclaredType">开放时声明的类型（通常是契约接口）。</param>
/// <param name="Instance">注册表实例。</param>
/// <param name="PluginId">开放它的插件。</param>
public sealed record RegistryEntry(Type DeclaredType, IRegistry Instance, string PluginId)
{
    /// <summary>要注册进 Shell 容器的服务类型：声明类型，加上实例实现的每个 <see cref="IRegistry"/> 子接口。</summary>
    public IEnumerable<Type> ServiceTypes =>
        Instance.GetType().GetInterfaces()
            .Where(static t => t != typeof(IRegistry) && typeof(IRegistry).IsAssignableFrom(t))
            .Prepend(DeclaredType)
            .Distinct();
}

/// <summary>
/// 本 Shell 的注册表集合。核心注册表（内容类型、区块……）随后续阶段加入；现在装的是插件通过
/// <see cref="IShellBuilder.AddRegistry{TRegistry}"/> 开放的注册表。构建期可写，冻结后只读。
/// </summary>
public sealed class RegistrySet
{
    private readonly List<RegistryEntry> _entries = [];
    private bool _frozen;

    /// <summary>全部条目，诊断页用。</summary>
    public IReadOnlyList<RegistryEntry> Entries => _entries;

    /// <summary>是否已冻结。</summary>
    public bool IsFrozen => _frozen;

    /// <summary>开放一个注册表。</summary>
    /// <param name="declaredType">声明的类型。</param>
    /// <param name="instance">实例。</param>
    /// <param name="pluginId">开放它的插件。</param>
    /// <exception cref="InvalidOperationException">已冻结，或已有插件开放了同类注册表。</exception>
    public void Add(Type declaredType, IRegistry instance, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(declaredType);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (_frozen)
        {
            throw new InvalidOperationException("注册表已冻结，只能在 Shell 构建期（Plugin.Configure）开放");
        }

        var existing = _entries.FirstOrDefault(e => declaredType.IsAssignableFrom(e.Instance.GetType()) || e.DeclaredType.IsAssignableFrom(instance.GetType()));
        if (existing is not null)
        {
            throw new InvalidOperationException($"注册表 {declaredType.Name}（「{instance.Name}」）已由插件 {existing.PluginId} 开放为 {existing.DeclaredType.Name}，插件 {pluginId} 不能再开放一个");
        }

        _entries.Add(new RegistryEntry(declaredType, instance, pluginId));
    }

    /// <summary>取得某类注册表。</summary>
    /// <typeparam name="TRegistry">注册表接口。</typeparam>
    /// <returns>实例。</returns>
    /// <exception cref="KeyNotFoundException">没有插件开放它。</exception>
    /// <exception cref="InvalidOperationException">多个注册表都实现了该接口。</exception>
    public TRegistry Get<TRegistry>()
        where TRegistry : class, IRegistry
    {
        TRegistry? found = null;
        foreach (var entry in _entries)
        {
            if (entry.Instance is TRegistry match)
            {
                if (found is not null)
                {
                    throw new InvalidOperationException($"多个注册表都实现了 {typeof(TRegistry).Name}，请用更具体的接口");
                }

                found = match;
            }
        }

        return found ?? throw new KeyNotFoundException($"没有任何已启用插件开放注册表 {typeof(TRegistry).Name}；请检查清单里的 dependencies 是否声明了提供它的插件");
    }

    /// <summary>冻结。</summary>
    public void Freeze() => _frozen = true;
}
