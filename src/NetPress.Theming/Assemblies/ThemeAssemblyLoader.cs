using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Themes;

namespace NetPress.Theming.Assemblies;

/// <summary>
/// 主题程序集的加载器（宿主级单例）：<c>theme.json</c> 的 <c>assembly</c> 指向主题目录下的程序集，先影子复制
/// （<c>{Plugins:ShadowCopyDirectory}/_themes/{id}/…</c>，同插件：Windows 上加载的程序集文件被锁，不复制的话主题目录删不掉、换不了），
/// 再进自己的可卸载加载上下文（共享程序集回落到宿主，其余私有加载），入口是其中唯一的 <see cref="Theme"/> 非抽象子类；
/// 主程序集引用的 NetPress.Sdk 主版本必须与宿主相同且不高于宿主。文件变了就换一个上下文重新加载，旧的不当场卸载
/// （旧 Shell 可能还在用它），等 <see cref="Release"/>：主题被删、或换了版本且旧 Shell 已回收时由主题安装器调用。
/// 内置或测试里的主题可以用 <see cref="ThemingOptions.AssemblyTypes"/> 直接给类型，不读文件。
/// </summary>
/// <param name="options">主题选项。</param>
/// <param name="logger">日志。</param>
/// <param name="plugins">插件选项（影子复制的开关与目录，与插件共用）；没有时影子复制到系统临时目录。</param>
public sealed class ThemeAssemblyLoader(IOptions<ThemingOptions> options, ILogger<ThemeAssemblyLoader> logger, IOptions<PluginOptions>? plugins = null)
{
    private static readonly AssemblyName HostSdk = typeof(Plugin).Assembly.GetName();
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase) { ".dll", ".pdb", ".so", ".dylib" };

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Loaded> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Loaded> _superseded = [];

    /// <summary>找主题的入口类型；主题没有程序集为 <see langword="null"/>。</summary>
    /// <param name="theme">主题。</param>
    /// <returns>入口类型。</returns>
    /// <exception cref="InvalidOperationException">程序集不在主题目录里、SDK 主版本不兼容、没有或有多个入口类。</exception>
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
        lock (_lock)
        {
            if (_loaded.TryGetValue(path, out var existing) && existing.LastWrite == lastWrite)
            {
                return existing.EntryType;
            }

            var loaded = Load(theme, root, path, lastWrite);
            if (existing is not null)
            {
                // 同一路径的文件变了（开发时就地重新编译）：旧上下文留给还没回收的旧 Shell，Release 时再卸
                _superseded.Add(existing);
            }

            _loaded[path] = loaded;
            return loaded.EntryType;
        }
    }

    /// <summary>
    /// 卸载某个主题的程序集上下文（被替换下来的，以及不是从 <paramref name="keepDirectory"/> 加载的），再清掉没人用的影子副本。
    /// 删除主题时不给 <paramref name="keepDirectory"/>（全部卸载）；换版本时给新版本目录（当前 Shell 正用着它）。调用方保证用旧上下文的 Shell 已经回收。
    /// </summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="keepDirectory">保留从这个主题目录加载的上下文；<see langword="null"/> 全部卸载。</param>
    /// <returns>卸载了几个上下文。</returns>
    public int Release(string themeId, string? keepDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var keep = keepDirectory is null ? null : Path.GetFullPath(keepDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        List<Loaded> released;
        HashSet<string> inUse;
        lock (_lock)
        {
            released = [.. _superseded.Where(l => l.ThemeId == themeId)];
            _superseded.RemoveAll(l => l.ThemeId == themeId);
            foreach (var (path, loaded) in _loaded.ToList())
            {
                if (loaded.ThemeId == themeId && (keep is null || !string.Equals(loaded.ThemeDirectory, keep, StringComparison.OrdinalIgnoreCase)))
                {
                    _loaded.Remove(path);
                    released.Add(loaded);
                }
            }

            inUse = [.. _loaded.Values.Concat(_superseded).Where(l => l.ThemeId == themeId && l.ShadowDirectory is not null).Select(static l => l.ShadowDirectory!)];
        }

        foreach (var loaded in released)
        {
            loaded.Context.Unload();
            ThemingLog.ThemeAssemblyReleased(logger, themeId, loaded.SourcePath);
        }

        CleanShadowCopies(themeId, inUse);
        return released.Count;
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

    /// <summary>同插件加载器：主程序集引用的 NetPress.Sdk 主版本必须相同且不高于宿主。</summary>
    private static void CheckSdkVersion(string themeId, Assembly assembly)
    {
        foreach (var reference in assembly.GetReferencedAssemblies())
        {
            if (!string.Equals(reference.Name, HostSdk.Name, StringComparison.Ordinal) || reference.Version is null || HostSdk.Version is null)
            {
                continue;
            }

            if (reference.Version.Major != HostSdk.Version.Major || reference.Version > HostSdk.Version)
            {
                throw new InvalidOperationException($"主题 {themeId} 的程序集是用 NetPress.Sdk {reference.Version} 编译的，宿主的 SDK 是 {HostSdk.Version}：主版本必须相同且不高于宿主");
            }
        }
    }

    private Loaded Load(ThemeInfo theme, string root, string path, DateTime lastWrite)
    {
        var shadow = ShadowCopy(theme.Id, path, lastWrite);
        var mainPath = shadow is null ? path : Path.Combine(shadow, Path.GetFileName(path));
        var context = new ThemeLoadContext(theme.Id, mainPath);
        try
        {
            var assembly = context.LoadFromAssemblyPath(mainPath);
            CheckSdkVersion(theme.Id, assembly);
            var entry = FindEntry(assembly, theme.Id);
            ThemingLog.ThemeAssemblyLoaded(logger, theme.Id, mainPath, entry.FullName ?? entry.Name);
            return new Loaded(theme.Id, root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), path, lastWrite, context, entry, shadow);
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    /// <summary>把程序集所在目录里的二进制文件（含子目录：<c>runtimes/</c>、附属程序集）连同 deps.json 复制到影子目录；关了影子复制返回 <see langword="null"/>（就地加载）。</summary>
    private string? ShadowCopy(string themeId, string assemblyPath, DateTime lastWrite)
    {
        if (plugins?.Value.ShadowCopy == false)
        {
            return null;
        }

        var source = Path.GetDirectoryName(assemblyPath)!;
        var stamp = string.Create(CultureInfo.InvariantCulture, $"{StableHash(source):x8}-{lastWrite.Ticks:x}-{Environment.ProcessId}");
        var target = Path.Combine(ShadowRoot(themeId), stamp);
        if (Directory.Exists(target))
        {
            return target;
        }

        var temp = target + ".tmp";
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, recursive: true);
        }

        CopyBinaries(source, temp);
        Directory.Move(temp, target);
        return target;
    }

    private string ShadowRoot(string themeId) =>
        Path.Combine(plugins?.Value.ShadowCopyDirectory is { Length: > 0 } configured ? configured : Path.Combine(Path.GetTempPath(), "netpress", "shadow"), "_themes", themeId);

    /// <summary>删掉这个主题没在用的影子副本（上下文真正回收前文件仍被锁着，删不掉的下次再清）。</summary>
    private void CleanShadowCopies(string themeId, HashSet<string> inUse)
    {
        var root = ShadowRoot(themeId);
        if (!Directory.Exists(root))
        {
            return;
        }

        var suffix = string.Create(CultureInfo.InvariantCulture, $"-{Environment.ProcessId}");
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (inUse.Contains(directory) || !directory.EndsWith(suffix, StringComparison.Ordinal))
            {
                continue;
            }

            if (!Kernel.IO.FileCleanup.TryDeleteDirectory(directory))
            {
                ThemingLog.ThemeShadowCleanupFailed(logger, directory, "无法删除影子副本目录");
            }
        }
    }

    private static void CopyBinaries(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            if (BinaryExtensions.Contains(Path.GetExtension(name)) || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(file, Path.Combine(target, name), overwrite: true);
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (!name.StartsWith('.') && Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any(static f => BinaryExtensions.Contains(Path.GetExtension(f))))
            {
                CopyBinaries(directory, Path.Combine(target, name));
            }
        }
    }

    /// <summary>路径的稳定哈希（FNV-1a，不随进程变）：同一主题不同版本目录的影子副本分开放。</summary>
    private static uint StableHash(string value)
    {
        var hash = 2166136261u;
        foreach (var c in value.ToUpperInvariant())
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }

    private sealed record Loaded(string ThemeId, string ThemeDirectory, string SourcePath, DateTime LastWrite, ThemeLoadContext Context, Type EntryType, string? ShadowDirectory);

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
