using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 按层叠加的文件提供者：子主题 → 父主题 → 插件默认模板 → 核心兜底，第一个命中即用。
/// 缓存查找结果（含内容快照）：Fluid 每次渲染片段都调 <c>GetFileInfo</c> 校验修改时间，不缓存整页慢 8.5 倍（原型 S3）。
/// 失效由 <see cref="Invalidate"/> 驱动，不用文件监视。
/// </summary>
public sealed class LayeredFileProvider : IFileProvider
{
    private readonly IReadOnlyList<IFileProvider> _layers;
    private readonly bool _cacheLookups;
    private ConcurrentDictionary<string, IFileInfo> _lookups = new(StringComparer.Ordinal);

    /// <summary>创建提供者。</summary>
    /// <param name="cacheLookups">是否缓存查找结果与内容快照。</param>
    /// <param name="layers">各层，优先的在前。</param>
    public LayeredFileProvider(bool cacheLookups, IReadOnlyList<IFileProvider> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        _cacheLookups = cacheLookups;
        _layers = layers;
    }

    /// <summary>层数。</summary>
    public int LayerCount => _layers.Count;

    /// <inheritdoc />
    public IFileInfo GetFileInfo(string subpath)
    {
        var path = Normalize(subpath);
        if (!_cacheLookups)
        {
            return Lookup(path);
        }

        return Volatile.Read(ref _lookups).GetOrAdd(path, static (p, self) =>
        {
            var found = self.Lookup(p);
            return found.Exists ? new SnapshotFileInfo(found) : found;
        }, this);
    }

    /// <inheritdoc />
    public IDirectoryContents GetDirectoryContents(string subpath)
    {
        var path = Normalize(subpath);
        foreach (var layer in _layers)
        {
            var contents = layer.GetDirectoryContents(path);
            if (contents.Exists)
            {
                return contents;
            }
        }

        return NotFoundDirectoryContents.Singleton;
    }

    /// <inheritdoc />
    public IChangeToken Watch(string filter) => new CompositeChangeToken([.. _layers.Select(l => l.Watch(filter))]);

    /// <summary>层版本变化时替换查找快照，在途旧加载不能重新污染新缓存。</summary>
    public void Invalidate() => Volatile.Write(ref _lookups, new(StringComparer.Ordinal));

    /// <summary>某个路径在哪一层命中（诊断用）；没有为 -1。</summary>
    /// <param name="subpath">路径。</param>
    /// <returns>层序号。</returns>
    public int LayerOf(string subpath)
    {
        var path = Normalize(subpath);
        for (var i = 0; i < _layers.Count; i++)
        {
            var info = _layers[i].GetFileInfo(path);
            if (info.Exists && !info.IsDirectory)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Fluid.ViewEngine 用 <c>Path.Combine</c> 拼布局路径，Windows 上会带反斜杠。</summary>
    /// <param name="subpath">路径。</param>
    /// <returns>归一化的相对路径。</returns>
    public static string Normalize(string subpath) =>
        (subpath ?? "").Replace('\\', '/').TrimStart('/');

    /// <summary>校验归一化后的相对路径不含空段、<c>.</c>、<c>..</c> 或盘符冒号。</summary>
    internal static bool IsSafeRelativePath(string normalized)
    {
        if (string.IsNullOrEmpty(normalized) || normalized.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    private IFileInfo Lookup(string path)
    {
        foreach (var layer in _layers)
        {
            var info = layer.GetFileInfo(path);
            if (info.Exists && !info.IsDirectory)
            {
                return info;
            }
        }

        return new NotFoundFileInfo(path);
    }

    /// <summary>命中后的内容快照：<see cref="CreateReadStream"/> 不再访问磁盘。</summary>
    private sealed class SnapshotFileInfo : IFileInfo
    {
        private readonly byte[] _bytes;

        public SnapshotFileInfo(IFileInfo source)
        {
            using var stream = source.CreateReadStream();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            _bytes = buffer.ToArray();
            Name = source.Name;
            PhysicalPath = source.PhysicalPath;
            LastModified = source.LastModified;
        }

        public bool Exists => true;

        public long Length => _bytes.Length;

        public string? PhysicalPath { get; }

        public string Name { get; }

        public DateTimeOffset LastModified { get; }

        public bool IsDirectory => false;

        public Stream CreateReadStream() => new MemoryStream(_bytes, writable: false);
    }
}

/// <summary>核心兜底模板：嵌在本程序集里的 <c>core/**/*.liquid</c>（逻辑名以 <c>core/</c> 开头）。</summary>
public sealed class EmbeddedTemplateProvider : IFileProvider
{
    private const string Prefix = "core/";

    private readonly Assembly _assembly;
    private readonly Dictionary<string, string> _resources;
    private readonly DateTimeOffset _stamp;

    /// <summary>创建提供者。</summary>
    /// <param name="assembly">含嵌入模板的程序集；缺省为本程序集。</param>
    public EmbeddedTemplateProvider(Assembly? assembly = null)
    {
        _assembly = assembly ?? typeof(EmbeddedTemplateProvider).Assembly;
        _resources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in _assembly.GetManifestResourceNames())
        {
            if (name.StartsWith(Prefix, StringComparison.Ordinal))
            {
                _resources[name[Prefix.Length..].Replace('\\', '/')] = name;
            }
        }

        _stamp = File.GetLastWriteTimeUtc(_assembly.Location is { Length: > 0 } location ? location : AppContext.BaseDirectory);
    }

    /// <summary>全部模板路径。</summary>
    public IReadOnlyCollection<string> Paths => _resources.Keys;

    /// <inheritdoc />
    public IFileInfo GetFileInfo(string subpath)
    {
        var path = LayeredFileProvider.Normalize(subpath);
        return _resources.TryGetValue(path, out var resource) ? new ResourceFileInfo(_assembly, resource, Path.GetFileName(path), _stamp) : new NotFoundFileInfo(path);
    }

    /// <inheritdoc />
    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

    /// <inheritdoc />
    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    private sealed class ResourceFileInfo(Assembly assembly, string resource, string name, DateTimeOffset stamp) : IFileInfo
    {
        public bool Exists => true;

        public long Length => assembly.GetManifestResourceInfo(resource) is not null ? CreateReadStream().Length : 0;

        public string? PhysicalPath => null;

        public string Name => name;

        public DateTimeOffset LastModified => stamp;

        public bool IsDirectory => false;

        public Stream CreateReadStream() => assembly.GetManifestResourceStream(resource) ?? throw new FileNotFoundException(resource);
    }
}
