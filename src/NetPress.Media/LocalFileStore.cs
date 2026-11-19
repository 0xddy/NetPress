namespace NetPress.Media;

/// <summary>本地磁盘的 <see cref="IFileStore"/>：根目录下按存储内路径放文件，公开地址是 <c>{PublicPath}/{path}</c>。</summary>
public sealed class LocalFileStore : IAtomicFileStore
{
    private readonly string _root;
    private readonly string _publicPath;

    /// <summary>创建存储。</summary>
    /// <param name="root">根目录。</param>
    /// <param name="publicPath">公开路径前缀，如 <c>/media</c>。</param>
    public LocalFileStore(string root, string publicPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPath);
        _root = Path.GetFullPath(root);
        _publicPath = publicPath.TrimEnd('/');
    }

    /// <inheritdoc />
    public string Name => "local";

    /// <summary>根目录。</summary>
    public string Root => _root;

    /// <inheritdoc />
    public async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default) =>
        _ = await WriteAsync(path, content, true, cancellationToken);

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(string path, Stream content, CancellationToken cancellationToken = default) =>
        WriteAsync(path, content, false, cancellationToken);

    private async Task<bool> WriteAsync(string path, Stream content, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var full = Resolve(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await content.CopyToAsync(file, cancellationToken);
            try
            {
                File.Move(temporary, full, overwrite);
                return true;
            }
            catch (IOException) when (!overwrite && File.Exists(full))
            {
                return false;
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <inheritdoc />
    public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        return Task.FromResult<Stream?>(File.Exists(full) ? new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true) : null);
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(File.Exists(Resolve(path)));

    /// <inheritdoc />
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        if (File.Exists(full))
        {
            File.Delete(full);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public string PublicUrl(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return _publicPath + "/" + string.Join('/', Normalize(path).Split('/').Select(Uri.EscapeDataString));
    }

    /// <summary>存储内路径的规则：正斜杠分隔的相对路径，不含 <c>..</c>、不以斜杠开头。</summary>
    /// <param name="path">路径。</param>
    /// <returns>规范化后的路径。</returns>
    /// <exception cref="ArgumentException">路径不合法。</exception>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = path.Replace('\\', '/').Trim();
        if (normalized.StartsWith('/') || normalized.Split('/').Any(static s => s is "" or "." or ".."))
        {
            throw new ArgumentException($"存储路径「{path}」不合法", nameof(path));
        }

        return normalized;
    }

    private string Resolve(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, Normalize(path)));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException($"存储路径「{path}」越出了根目录", nameof(path));
        }

        return full;
    }
}
