using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Themes;

namespace NetPress.Theming.Assemblies;

/// <summary>
/// 主题程序集的加载器（宿主级单例）：<c>theme.json</c> 的 <c>assembly</c> 指向主题目录下的程序集，进自己的可卸载加载上下文
/// （共享程序集回落到宿主，其余私有加载），入口是其中唯一的 <see cref="Theme"/> 非抽象子类。文件变了就换一个上下文重新加载，旧的卸载。
/// 内置或测试里的主题可以用 <see cref="ThemingOptions.AssemblyTypes"/> 直接给类型，不读文件。
/// </summary>
public sealed class ThemeAssemblyLoader(IOptions<ThemingOptions> options, ILogger<ThemeAssemblyLoader> logger)
{
    private readonly ConcurrentDictionary<string, Loaded> _loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>找主题的入口类型；主题没有程序集为 <see langword="null"/>。</summary>
    /// <param name="theme">主题。</param>
    /// <returns>入口类型。</returns>
    /// <exception cref="InvalidOperationException">程序集不在主题目录里、没有或有多个入口类。</exception>
    /// <exception cref="FileNotFoundException">程序集文件不存在。</exception>
    public Type? FindEntryType(ThemeInfo theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (options.Value.AssemblyTypes.TryGetValue(theme.Id, out var registered))
        {
            if (registered.IsAbstract || !typeof(Theme).IsAssignableFrom(registered))
            {
                throw new InvalidOperationException($"主题 {theme.Id} 登记的类型 {registered.FullName} 不是 Theme 的非抽象子类");
            }

            return registered;
        }

        if (theme.Manifest.Assembly is not { Length: > 0 } relative)
        {
            return null;
        }

        var root = Path.GetFullPath(theme.Directory);
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"主题 {theme.Id} 的程序集「{relative}」必须在主题目录里");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"主题 {theme.Id} 的程序集「{relative}」不存在", path);
        }

        var lastWrite = File.GetLastWriteTimeUtc(path);
        var loaded = _loaded.AddOrUpdate(
            path,
            _ => Load(theme, path, lastWrite),
            (_, existing) => existing.LastWrite == lastWrite ? existing : Reload(existing, theme, path, lastWrite));
        return loaded.EntryType;
    }

    private static Type FindEntry(Assembly assembly, string themeId)
    {
        var candidates = assembly.GetExportedTypes().Where(static t => !t.IsAbstract && typeof(Theme).IsAssignableFrom(t)).ToList();
        return candidates.Count switch
        {
            1 => candidates[0],
            0 => throw new InvalidOperationException($"主题 {themeId} 的程序集 {assembly.GetName().Name} 里没有 Theme 的子类"),
            _ => throw new InvalidOperationException($"主题 {themeId} 的程序集 {assembly.GetName().Name} 里有多个 Theme 的子类：{string.Join("、", candidates.Select(static c => c.FullName))}"),
        };
    }

    private Loaded Load(ThemeInfo theme, string path, DateTime lastWrite)
    {
        var context = new ThemeLoadContext(theme.Id, path);
        var assembly = context.LoadFromAssemblyPath(path);
        var entry = FindEntry(assembly, theme.Id);
        ThemingLog.ThemeAssemblyLoaded(logger, theme.Id, path, entry.FullName ?? entry.Name);
        return new Loaded(lastWrite, context, entry);
    }

    private Loaded Reload(Loaded existing, ThemeInfo theme, string path, DateTime lastWrite)
    {
        existing.Context.Unload();
        return Load(theme, path, lastWrite);
    }

    private sealed record Loaded(DateTime LastWrite, ThemeLoadContext Context, Type EntryType);

    /// <summary>主题程序集的加载上下文：共享程序集（SDK、ASP.NET Core、Fluid……）回落到宿主，其余按 deps.json 私有加载。</summary>
    private sealed class ThemeLoadContext(string name, string mainAssemblyPath) : AssemblyLoadContext($"theme:{name}", isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(mainAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (SharedAssemblies.IsShared(assemblyName))
            {
                return null;
            }

            return _resolver.ResolveAssemblyToPath(assemblyName) is { } path ? LoadFromAssemblyPath(path) : null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            => _resolver.ResolveUnmanagedDllToPath(unmanagedDllName) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
