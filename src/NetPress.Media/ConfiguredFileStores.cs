namespace NetPress.Media;

/// <summary>新上传走当前存储；已有媒体始终按记录中的存储名读写，包括恢复原图及重做派生尺寸。</summary>
internal sealed class ConfiguredFileStores(IAtomicFileStore active, IAtomicFileStore alternate) : IAtomicFileStore, IDisposable
{
    public string Name => active.Name;
    public Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default) => active.SaveAsync(path, content, cancellationToken);
    public Task<bool> TryCreateAsync(string path, Stream content, CancellationToken cancellationToken = default) => active.TryCreateAsync(path, content, cancellationToken);
    public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default) => active.OpenReadAsync(path, cancellationToken);
    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => active.ExistsAsync(path, cancellationToken);
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => active.DeleteAsync(path, cancellationToken);
    public string PublicUrl(string path) => active.PublicUrl(path);

    internal static IFileStore For(IFileStore configured, string name)
    {
        if (configured.Name == name)
            return configured;
        if (configured is ConfiguredFileStores stores && stores.Other.Name == name)
            return stores.Other;
        throw new InvalidOperationException($"本站未配置已有媒体使用的存储「{name}」。");
    }

    private IFileStore Other => alternate;

    public void Dispose()
    {
        (active as IDisposable)?.Dispose();
        (alternate as IDisposable)?.Dispose();
    }
}
