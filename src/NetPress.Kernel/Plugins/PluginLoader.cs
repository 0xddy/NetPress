using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.IO;
using NetPress.Plugins;

namespace NetPress.Kernel.Plugins;

/// <summary>加载失败：程序集缺失、入口类缺失、SDK 主版本不兼容。</summary>
public sealed class PluginLoadException : Exception
{
    /// <summary>创建异常。</summary>
    public PluginLoadException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public PluginLoadException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public PluginLoadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>已加载进程的插件：程序集、入口类、所在的加载上下文。同一份被多个 Shell 共用，由 <see cref="PluginLoader"/> 计数。</summary>
public sealed class LoadedPlugin
{
    internal LoadedPlugin(PluginDescriptor descriptor, Assembly assembly, Type entryType, AssemblyLoadContext? context, string directory, string cacheKey)
    {
        Descriptor = descriptor;
        Assembly = assembly;
        EntryType = entryType;
        Context = context;
        Directory = directory;
        CacheKey = cacheKey;
    }

    /// <summary>插件描述。</summary>
    public PluginDescriptor Descriptor { get; }

    /// <summary>主程序集。</summary>
    public Assembly Assembly { get; }

    /// <summary>入口类。</summary>
    public Type EntryType { get; }

    /// <summary>所在的加载上下文；内置模块为 <see langword="null"/>（默认上下文）。</summary>
    public AssemblyLoadContext? Context { get; }

    /// <summary>实际加载的目录（开发目录的影子副本）。</summary>
    public string Directory { get; }

    /// <summary>是否在可回收上下文里。</summary>
    public bool IsCollectible => Context?.IsCollectible == true;

    internal string CacheKey { get; }

    internal FileStream? ShadowLease { get; init; }

    internal int RefCount { get; set; }

    /// <summary>创建入口类实例。入口类是密封类，要求有公开的无参构造函数。</summary>
    /// <returns>插件实例。</returns>
    /// <exception cref="PluginLoadException">无法实例化。</exception>
    public Plugin CreateInstance()
    {
        try
        {
            return (Plugin)Activator.CreateInstance(EntryType)!;
        }
        catch (Exception ex) when (ex is MissingMethodException or MemberAccessException or TargetInvocationException)
        {
            throw new PluginLoadException($"无法实例化插件 {Descriptor.Id} 的入口类 {EntryType.FullName}：{(ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public override string ToString() => Descriptor.Key;
}

/// <summary>一个已卸载的上下文及其回收情况。</summary>
/// <param name="Name">上下文名。</param>
/// <param name="UnloadedAt">卸载时间。</param>
/// <param name="IsAlive">是否仍未被回收。</param>
public sealed record UnloadedContextInfo(string Name, DateTimeOffset UnloadedAt, bool IsAlive)
{
    /// <summary>卸载后已经历的完整（Gen2）GC 次数；外部直接构造快照时默认视为已完成两轮完整 GC。</summary>
    internal int FullCollectionsSinceUnload { get; init; } = 2;
}

/// <summary>加载器的诊断快照。</summary>
/// <param name="Loaded">当前在用的动态加载插件。</param>
/// <param name="Unloaded">已卸载的上下文；回收判定要等 <see cref="PluginLoader.LeakGracePeriod"/> 且至少经历两轮完整 GC（STJ 缓存滑窗 + LoaderAllocator 终结器）。</param>
public sealed record PluginLoaderDiagnostics(IReadOnlyList<string> Loaded, IReadOnlyList<UnloadedContextInfo> Unloaded)
{
    /// <summary>卸载超过 <paramref name="minAge"/> 且经历至少两轮完整（Gen2）GC 后仍未回收的上下文数，与旧 Shell 的 <c>RetiredLingering</c> 口径一致。</summary>
    /// <param name="now">当前时间。</param>
    /// <param name="minAge">至少卸载了多久。</param>
    /// <returns>疑似泄漏的个数。</returns>
    public int CountLeaked(DateTimeOffset now, TimeSpan minAge) =>
        Unloaded.Count(u => u.IsAlive && now - u.UnloadedAt >= minAge && u.FullCollectionsSinceUnload >= 2);
}

/// <summary>
/// 把目录里的插件加载进进程。内置模块直接用默认上下文里的程序集；开发目录的插件进可回收的 <see cref="PluginLoadContext"/>，
/// 加载前先复制到影子目录。同一个插件文件被多个 Shell 共用时只加载一次，最后一个 Shell 释放后卸载。
/// </summary>
public sealed class PluginLoader : IDisposable
{
    /// <summary>卸载后多久再判定是否泄漏。原型 S1 实测 STJ 反射缓存在 11.5 秒后才释放。</summary>
    public static readonly TimeSpan LeakGracePeriod = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, LoadedPlugin> _cache = new(StringComparer.Ordinal);
    // 用非泛型 WeakReference.IsAlive 判断：WeakReference<T>.TryGetTarget 会把目标取到一个临时变量里，Debug 下 JIT 让它活到方法结束，判断本身就能钉住上下文
    private readonly List<(string Name, WeakReference Context, DateTimeOffset UnloadedAt, int Collections)> _unloaded = [];
    private readonly Lock _lock = new();
    private readonly IOptions<PluginOptions> _options;
    private readonly ILogger<PluginLoader> _logger;
    private readonly TimeProvider _time;

    /// <summary>创建加载器。</summary>
    /// <param name="options">插件选项。</param>
    /// <param name="logger">日志。</param>
    /// <param name="timeProvider">时钟。</param>
    public PluginLoader(IOptions<PluginOptions> options, ILogger<PluginLoader> logger, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _options = options;
        _logger = logger;
        _time = timeProvider;
    }

    /// <summary>宿主的 SDK 程序集名。</summary>
    private static AssemblyName HostSdk { get; } = typeof(Plugin).Assembly.GetName();

    /// <summary>
    /// 取得（必要时加载）一个插件。每次调用都要配对一次 <see cref="Release"/>。
    /// </summary>
    /// <param name="descriptor">插件描述。</param>
    /// <param name="dependencies">已加载的依赖插件，用于解析它们导出的契约程序集。</param>
    /// <returns>已加载的插件。</returns>
    /// <exception cref="PluginLoadException">加载失败。</exception>
    public LoadedPlugin Acquire(PluginDescriptor descriptor, IReadOnlyList<LoadedPlugin> dependencies)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(dependencies);

        if (descriptor.Assembly is { } preloaded)
        {
            var entry = descriptor.EntryType ?? ReadEntryType(descriptor, preloaded);
            return new LoadedPlugin(descriptor, preloaded, entry, null, descriptor.Directory, "");
        }

        var assemblyPath = descriptor.AssemblyPath ?? throw new PluginLoadException($"插件 {descriptor.Key} 既没有已加载的程序集也没有程序集路径");
        if (!File.Exists(assemblyPath))
        {
            throw new PluginLoadException($"插件 {descriptor.Key} 的主程序集不存在：{assemblyPath}");
        }

        // 缓存键带上依赖的键：依赖插件换了文件（新上下文），依赖方也要重新加载，否则它还指着旧上下文里的契约类型
        var dependencyKeys = dependencies.Count == 0 ? "" : "|deps:" + string.Join(",", dependencies.Select(static d => d.CacheKey.Length == 0 ? d.Descriptor.Key : d.CacheKey));
        var fingerprint = LoadFingerprint(descriptor.Directory);
        var cacheKey = string.Create(CultureInfo.InvariantCulture, $"{descriptor.Key}|{assemblyPath}|{File.GetLastWriteTimeUtc(assemblyPath).Ticks}|{fingerprint}{dependencyKeys}");
        lock (_lock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                cached.RefCount++;
                return cached;
            }

            var loaded = Load(descriptor, assemblyPath, fingerprint, cacheKey, dependencies);
            loaded.RefCount = 1;
            _cache[cacheKey] = loaded;
            return loaded;
        }
    }

    /// <summary>释放一次引用；最后一个引用释放后卸载可回收上下文。</summary>
    /// <param name="plugin">已加载的插件。</param>
    public void Release(LoadedPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (plugin.Context is null)
        {
            return;
        }

        lock (_lock)
        {
            if (--plugin.RefCount > 0 || !_cache.Remove(plugin.CacheKey))
            {
                return;
            }

            plugin.ShadowLease?.Dispose();
            if (plugin.Context.IsCollectible)
            {
                plugin.Context.Unload();
                if (_unloaded.Count >= 256)
                {
                    _unloaded.RemoveAll(static u => !u.Context.IsAlive);
                }

                _unloaded.Add((plugin.Context.Name ?? plugin.Descriptor.Key, new WeakReference(plugin.Context), _time.GetUtcNow(), GC.CollectionCount(GC.MaxGeneration)));
                PluginLog.Unloaded(_logger, plugin.Context.Name ?? plugin.Descriptor.Key, LeakGracePeriod);
            }
        }

        CleanShadowCopies(plugin.Descriptor.Id);
    }

    /// <summary>诊断快照。</summary>
    /// <returns>在用与已卸载的上下文。</returns>
    public PluginLoaderDiagnostics Diagnostics()
    {
        lock (_lock)
        {
            var collections = GC.CollectionCount(GC.MaxGeneration);
            return new PluginLoaderDiagnostics(
                [.. _cache.Values.Select(static p => p.Descriptor.Key)],
                [.. _unloaded.Select(u => new UnloadedContextInfo(u.Name, u.UnloadedAt, u.Context.IsAlive) { FullCollectionsSinceUnload = collections - u.Collections })]);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        string[] shadowIds;
        lock (_lock)
        {
            shadowIds = _cache.Values.Where(static plugin => plugin.ShadowLease is not null)
                .Select(static plugin => plugin.Descriptor.Id).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var plugin in _cache.Values)
            {
                plugin.ShadowLease?.Dispose();
                if (plugin.Context?.IsCollectible == true)
                {
                    plugin.Context.Unload();
                }
            }

            _cache.Clear();
        }
        foreach (var id in shadowIds)
            CleanShadowCopies(id);
    }

    private static Type ReadEntryType(PluginDescriptor descriptor, Assembly assembly)
    {
        var entry = assembly.GetCustomAttribute<PluginEntryAttribute>()
            ?? throw new PluginLoadException($"插件 {descriptor.Key} 的程序集没有 [PluginEntry] 特性：找不到 Plugin 子类，或者没有启用 SDK 的源生成器");
        if (entry.PluginType.IsAbstract || !typeof(Plugin).IsAssignableFrom(entry.PluginType))
        {
            throw new PluginLoadException($"插件 {descriptor.Key} 的入口类 {entry.PluginType} 不是 Plugin 的非抽象子类（SDK 版本不一致？）");
        }

        return entry.PluginType;
    }

    private LoadedPlugin Load(PluginDescriptor descriptor, string assemblyPath, string fingerprint, string cacheKey, IReadOnlyList<LoadedPlugin> dependencies)
    {
        var directory = descriptor.Directory;
        var mainPath = assemblyPath;
        FileStream? lease = null;
        PluginLoadContext? context = null;
        try
        {
            if (_options.Value.ShadowCopy)
            {
                var root = ShadowRoot(descriptor.Id);
                var relativeRoot = Path.GetRelativePath(descriptor.Directory, root);
                if (!Path.IsPathRooted(relativeRoot) && relativeRoot != ".." &&
                    !relativeRoot.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new PluginLoadException($"插件 {descriptor.Key} 的影子目录不能位于源目录内");
                }
                Directory.CreateDirectory(root);
                directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
                // 租约覆盖从复制到最后一个 Shell 释放的整个周期。
                lease = new FileStream(directory + ".lease", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                CopyDirectory(descriptor.Directory, directory);
                if (LoadFingerprint(directory) != fingerprint)
                    throw new PluginLoadException($"复制插件 {descriptor.Key} 时程序集或依赖发生变化");
                mainPath = Path.Combine(directory, Path.GetRelativePath(descriptor.Directory, assemblyPath));
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.dll"))
            {
                var simple = Path.GetFileNameWithoutExtension(file);
                if (SharedAssemblies.IsShared(simple))
                {
                    PluginLog.SharedCopyIgnored(_logger, descriptor.Key, simple);
                }
            }

            var exporters = dependencies.Where(static d => d.Descriptor.Manifest.Exports.Count > 0).ToArray();
            Func<AssemblyName, Assembly?>? resolveExport = exporters.Length == 0 ? null : name =>
            {
                foreach (var exporter in exporters)
                {
                    if (name.Name is { } simple && exporter.Descriptor.Manifest.Exports.Contains(simple, StringComparer.OrdinalIgnoreCase))
                    {
                        // 导出者在自己的上下文里加载过的契约就是那一份；内置模块（没有独立上下文）的契约在默认上下文里
                        return exporter.Context is { } exporterContext ? exporterContext.LoadFromAssemblyName(name) : AssemblyLoadContext.Default.LoadFromAssemblyName(name);
                    }
                }

                return null;
            };

            context = new PluginLoadContext($"plugin:{descriptor.Key}", mainPath, resolveExport, collectible: true);
            var assembly = context.LoadFromAssemblyPath(mainPath);
            CheckReferences(descriptor, assembly, exporters);
            var entry = ReadEntryType(descriptor, assembly);
            PluginLog.Loaded(_logger, descriptor.Key, context.Name ?? "", directory);
            return new LoadedPlugin(descriptor, assembly, entry, context, directory, cacheKey) { ShadowLease = lease };
        }
        catch (Exception ex)
        {
            context?.Unload();
            if (lease is not null)
            {
                lease.Dispose();
                CleanShadowCopies(descriptor.Id);
            }
            if (ex is PluginLoadException)
            {
                throw;
            }
            throw new PluginLoadException($"加载插件 {descriptor.Key} 的程序集 {mainPath} 失败：{ex.Message}", ex);
        }
    }

    private static void CheckReferences(PluginDescriptor descriptor, Assembly assembly, LoadedPlugin[] exporters)
    {
        HashSet<string>? allowedExports = null;
        if (exporters.Length > 0 || descriptor.Manifest.Exports.Count > 0)
        {
            allowedExports = new HashSet<string>(descriptor.Manifest.Exports, StringComparer.OrdinalIgnoreCase);
            foreach (var exporter in exporters)
            {
                allowedExports.UnionWith(exporter.Descriptor.Manifest.Exports);
            }
        }

        foreach (var reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is not { } name)
            {
                continue;
            }

            if (string.Equals(name, HostSdk.Name, StringComparison.Ordinal) && reference.Version is not null && HostSdk.Version is not null)
            {
                if (reference.Version.Major != HostSdk.Version.Major || reference.Version > HostSdk.Version)
                {
                    throw new PluginLoadException($"插件 {descriptor.Key} 是用 NetPress.Sdk {reference.Version} 编译的，宿主的 SDK 是 {HostSdkVersionString()}：主版本必须相同且不高于宿主");
                }

                continue;
            }

            if (name.StartsWith("NetPress.", StringComparison.Ordinal)
                && !SharedAssemblies.IsShared(reference)
                && !(allowedExports?.Contains(name) == true || name.EndsWith(".Contracts", StringComparison.Ordinal)))
            {
                throw new PluginLoadException($"插件 {descriptor.Key} 引用了未允许的 NetPress 内部程序集 {name}");
            }
        }

        static Version HostSdkVersionString() => HostSdk.Version!;
    }

    private static string LoadFingerprint(string directory)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // 安装记录含整个包的哈希；开发目录还要识别具有相同时间戳的程序集替换。
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(static path => Path.GetExtension(path).ToLowerInvariant() is ".dll" or ".so" or ".dylib" ||
                Path.GetFileName(path).Contains(".so.", StringComparison.Ordinal) ||
                Path.GetFileName(path) is "plugin.json" or "install.json" ||
                path.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, path) + "\0"));
            using var file = File.OpenRead(path);
            hash.AppendData(SHA256.HashData(file));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private string ShadowRoot(string pluginId) =>
        Path.Combine(_options.Value.ShadowCopyDirectory ?? Path.Combine(Path.GetTempPath(), "netpress", "shadow"), pluginId);

    private void CleanShadowCopies(string pluginId)
    {
        if (!_options.Value.ShadowCopy)
        {
            return;
        }

        var root = ShadowRoot(pluginId);
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var marker in Directory.EnumerateFiles(root, "*.lease"))
        {
            var name = Path.GetFileNameWithoutExtension(marker);
            if (!Guid.TryParseExact(name, "N", out _))
                continue;
            var directory = Path.Combine(root, name);
            FileStream lease;
            try
            {
                lease = new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                continue; // 快照仍在使用，或已被其他加载器回收。
            }
            catch (UnauthorizedAccessException ex)
            {
                PluginLog.ShadowCleanupFailed(_logger, directory, ex.Message);
                continue;
            }
            try
            {
                using (lease)
                {
                    FileCleanup.TryDeleteDirectory(directory, _logger);
                }
                FileCleanup.TryDeleteFile(marker, _logger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PluginLog.ShadowCleanupFailed(_logger, directory, ex.Message);
            }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
