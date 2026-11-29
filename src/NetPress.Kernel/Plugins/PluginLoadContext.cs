using System.Reflection;
using System.Runtime.Loader;

namespace NetPress.Kernel.Plugins;

/// <summary>
/// 每个动态加载的插件一个加载上下文。解析规则只有三条：共享程序集回落默认上下文（类型统一）；
/// 依赖插件导出的契约交给那个插件的上下文；其余用 <see cref="AssemblyDependencyResolver"/> 从插件自己的目录私有加载。
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly Func<AssemblyName, Assembly?>? _resolveExport;

    public PluginLoadContext(string name, string mainAssemblyPath, Func<AssemblyName, Assembly?>? resolveExport, bool collectible)
        : base(name, collectible)
    {
        _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        _resolveExport = resolveExport;
        if (collectible)
        {
            Unloading += static context => CollectibleCacheCleanup.Evict(context);
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (SharedAssemblies.IsShared(assemblyName))
        {
            return null;
        }

        if (_resolveExport?.Invoke(assemblyName) is { } exported)
        {
            return exported;
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        if (path is not null)
        {
            return LoadFromAssemblyPath(path);
        }

        if (assemblyName.Name is { } simple && simple.StartsWith("NetPress.", StringComparison.Ordinal))
        {
            throw new FileLoadException($"插件上下文拒绝加载未共享的宿主内部程序集：{simple}");
        }

        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}
