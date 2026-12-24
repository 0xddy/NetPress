using System.Diagnostics.CodeAnalysis;

namespace NetPress.Kernel.Shells;

/// <summary>核心注册表按插件给出的视图：条目记到该插件名下。核心注册表实现它，<see cref="IShellBuilder"/> 取注册表时自动换成视图。</summary>
public interface IPluginScopedRegistry : IRegistry
{
    /// <summary>某个插件视角的注册表。</summary>
    /// <param name="plugin">插件身份。</param>
    /// <returns>视图，实现同一个注册表接口。</returns>
    IRegistry ForPlugin(PluginContext plugin);
}

/// <summary>往每个 Shell 里加核心注册表（内容类型、分类法……各子系统各一个，注册在宿主容器里）。在插件 <see cref="Plugin.Configure"/> 之前调用。</summary>
public interface IShellRegistryContributor
{
    /// <summary>调用顺序，数值越小越先执行；缺省为 0（同序按宿主服务注册顺序保持稳定）。</summary>
    int Order => 0;

    /// <summary>加注册表。</summary>
    /// <param name="registries">本 Shell 的注册表集合。</param>
    /// <param name="context">构建信息。</param>
    void AddRegistries(RegistrySet registries, ShellBuildContext context);
}

/// <summary>核心或插件开放的一个注册表。</summary>
/// <param name="DeclaredType">开放时声明的类型（通常是契约接口）。</param>
/// <param name="Instance">注册表实例。</param>
/// <param name="PluginId">开放它的插件；核心为 <c>netpress</c>。</param>
public sealed record RegistryEntry(Type DeclaredType, IRegistry Instance, string PluginId)
{
    /// <summary>要注册进 Shell 容器的服务类型：声明类型，加上实例实现的每个 <see cref="IRegistry"/> 子接口（内核自己的接口除外）。</summary>
    public IEnumerable<Type> ServiceTypes =>
        Instance.GetType().GetInterfaces()
            .Where(static t => t != typeof(IRegistry) && t != typeof(IFreezableRegistry) && t != typeof(IPluginScopedRegistry) && typeof(IRegistry).IsAssignableFrom(t))
            .Prepend(DeclaredType)
            .Distinct();
}

/// <summary>
/// 本 Shell 的注册表集合：核心注册表由各子系统的 <see cref="IShellRegistryContributor"/> 加入，插件开放的注册表通过
/// <see cref="IShellBuilder.AddRegistry{TRegistry}"/> 加入。构建期可写，冻结时把每个 <see cref="IFreezableRegistry"/> 冻结。
/// </summary>
public sealed class RegistrySet
{
    /// <summary>核心注册表的归属 ID。</summary>
    public const string CorePluginId = "netpress";

    private readonly List<RegistryEntry> _entries = [];
    private bool _frozen;

    /// <summary>全部条目，诊断页用。</summary>
    public IReadOnlyList<RegistryEntry> Entries => _entries;

    /// <summary>是否已冻结。</summary>
    public bool IsFrozen => _frozen;

    /// <summary>加入一个注册表。</summary>
    /// <param name="declaredType">声明的类型。</param>
    /// <param name="instance">实例。</param>
    /// <param name="pluginId">开放它的插件。</param>
    /// <exception cref="InvalidOperationException">已冻结，或已有同类注册表。</exception>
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
            throw new InvalidOperationException($"注册表 {declaredType.Name}（「{instance.Name}」）已由 {existing.PluginId} 开放为 {existing.DeclaredType.Name}，{pluginId} 不能再开放一个");
        }

        _entries.Add(new RegistryEntry(declaredType, instance, pluginId));
    }

    /// <summary>取得某类注册表；给出插件时核心注册表返回该插件视角的视图。</summary>
    /// <typeparam name="TRegistry">注册表接口。</typeparam>
    /// <param name="plugin">取用的插件；运行期读取可不给。</param>
    /// <returns>实例或视图。</returns>
    /// <exception cref="KeyNotFoundException">没有这个注册表。</exception>
    /// <exception cref="InvalidOperationException">多个注册表都实现了该接口。</exception>
    public TRegistry Get<TRegistry>(PluginContext? plugin = null)
        where TRegistry : class, IRegistry =>
        TryGet<TRegistry>(out var registry, plugin)
            ? registry
            : throw new KeyNotFoundException($"没有任何已启用插件开放注册表 {typeof(TRegistry).Name}；请检查清单里的 dependencies 是否声明了提供它的插件");

    /// <summary>试着取得某类注册表；没有就返回 <see langword="false"/>（可选依赖用，例如媒体子系统在有任务队列时才登记任务）。</summary>
    /// <typeparam name="TRegistry">注册表接口。</typeparam>
    /// <param name="registry">实例或视图；没有为 <see langword="null"/>。</param>
    /// <param name="plugin">取用的插件；运行期读取可不给。</param>
    /// <returns>有没有。</returns>
    /// <exception cref="InvalidOperationException">多个注册表都实现了该接口。</exception>
    public bool TryGet<TRegistry>([NotNullWhen(true)] out TRegistry? registry, PluginContext? plugin = null)
        where TRegistry : class, IRegistry
    {
        IRegistry? found = null;
        foreach (var entry in _entries)
        {
            if (entry.Instance is TRegistry)
            {
                if (found is not null)
                {
                    throw new InvalidOperationException($"多个注册表都实现了 {typeof(TRegistry).Name}，请用更具体的接口");
                }

                found = entry.Instance;
            }
        }

        if (found is null)
        {
            registry = null;
            return false;
        }

        if (plugin is not null && found is IPluginScopedRegistry scoped)
        {
            registry = scoped.ForPlugin(plugin) as TRegistry
                ?? throw new InvalidOperationException($"注册表 {found.Name} 的插件视图没有实现 {typeof(TRegistry).Name}");
            return true;
        }

        registry = (TRegistry)found;
        return true;
    }

    /// <summary>冻结：每个 <see cref="IFreezableRegistry"/> 冻结，此后不能再加入。</summary>
    public void Freeze()
    {
        foreach (var entry in _entries)
        {
            if (entry.Instance is IFreezableRegistry freezable && !freezable.IsFrozen)
            {
                freezable.Freeze();
            }
        }

        _frozen = true;
    }
}
