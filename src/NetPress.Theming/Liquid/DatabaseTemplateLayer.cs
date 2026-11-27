using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace NetPress.Theming.Liquid;

/// <summary>五层查找的第一层：用户保存在数据库里的模板覆盖。内容是一份内存快照，<see cref="Reload"/> 整体替换；主题链里子主题的覆盖优先于父主题的。</summary>
public sealed class DatabaseTemplateLayer : IFileProvider
{
    private Dictionary<string, OverrideFile> _files = new(StringComparer.Ordinal);

    /// <summary>当前快照里的路径数。</summary>
    public int Count => Volatile.Read(ref _files).Count;

    /// <summary>替换快照。</summary>
    /// <param name="files">路径 → 内容与时间，前面的优先。</param>
    public void Reload(IEnumerable<(string Path, string Content, DateTimeOffset Stamp)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var next = new Dictionary<string, OverrideFile>(StringComparer.Ordinal);
        foreach (var (path, content, stamp) in files)
        {
            var normalized = LayeredFileProvider.Normalize(path);
            if (!next.ContainsKey(normalized))
            {
                next[normalized] = new OverrideFile(normalized, System.Text.Encoding.UTF8.GetBytes(content), stamp);
            }
        }

        Volatile.Write(ref _files, next);
    }

    /// <summary>当前快照里的全部路径。</summary>
    /// <returns>路径。</returns>
    public IReadOnlyCollection<string> Paths => Volatile.Read(ref _files).Keys;

    /// <summary>当前快照里是否包含指定的归一化路径。</summary>
    internal bool Contains(string normalizedPath) => Volatile.Read(ref _files).ContainsKey(normalizedPath);

    /// <inheritdoc />
    public IFileInfo GetFileInfo(string subpath)
    {
        var path = LayeredFileProvider.Normalize(subpath);
        return Volatile.Read(ref _files).TryGetValue(path, out var file) ? file : new NotFoundFileInfo(path);
    }

    /// <inheritdoc />
    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

    /// <inheritdoc />
    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    private sealed class OverrideFile(string path, byte[] bytes, DateTimeOffset stamp) : IFileInfo
    {
        public bool Exists => true;

        public long Length => bytes.Length;

        public string? PhysicalPath => null;

        public string Name => System.IO.Path.GetFileName(path);

        public DateTimeOffset LastModified => stamp;

        public bool IsDirectory => false;

        public Stream CreateReadStream() => new MemoryStream(bytes, writable: false);
    }
}
