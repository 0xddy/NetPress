using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Media;

/// <summary>Shell 构建时核对文件存储的注册，按记录解析原始服务，实例由容器释放。</summary>
internal sealed class FileStoreResolver : IFileStoreResolver
{
    private readonly IReadOnlyDictionary<string, IFileStore> _stores;
    private readonly string _defaultName;

    internal FileStoreResolver(IFileStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _stores = new Dictionary<string, IFileStore>(StringComparer.Ordinal) { [store.Name] = store };
        _defaultName = store.Name;
    }

    private FileStoreResolver(IReadOnlyDictionary<string, IFileStore> stores, string defaultName)
    {
        _stores = stores;
        _defaultName = defaultName;
    }

    public IFileStore Default => GetRequired(_defaultName);

    public IFileStore GetRequired(string name) => _stores.TryGetValue(name, out var store) ? store :
        throw new InvalidOperationException($"本站未注册文件使用的存储「{name}」。");

    internal static FileStoreResolver Build(IServiceProvider provider, IServiceCollection services, MediaOptions options, bool requireDefault)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in services.Where(static descriptor => descriptor.ServiceType == typeof(IFileStore) && descriptor.IsKeyedService))
        {
            if (service is not { ServiceKey: string name, Lifetime: ServiceLifetime.Singleton } || !IsValidName(name))
                throw new InvalidOperationException("文件存储须通过 AddKeyedSingleton 使用有效的存储名进行注册。");
            if (!names.Add(name))
                throw new InvalidOperationException($"文件存储「{name}」已注册。");
        }

        var defaultName = options.Storage?.Trim().ToLowerInvariant() ?? "";
        if (requireDefault && !names.Contains(defaultName))
            throw new InvalidOperationException($"Media:Storage 指定的存储「{options.Storage}」未注册。已注册的存储为 {string.Join(", ", names.Order(StringComparer.Ordinal))}。");

        var stores = new Dictionary<string, IFileStore>(names.Count, StringComparer.Ordinal);
        foreach (var name in names)
        {
            var store = provider.GetRequiredKeyedService<IFileStore>(name);
            if (store.Name != name)
                throw new InvalidOperationException($"文件存储的注册名「{name}」与 IFileStore.Name「{store.Name}」不一致。");
            stores.Add(name, store);
        }
        return new FileStoreResolver(stores, defaultName);
    }

    private static bool IsValidName(string name) => name.Length is > 0 and <= 50 &&
        char.IsAsciiLetterOrDigit(name[0]) && name.All(static character => char.IsAsciiLetterLower(character) ||
            char.IsAsciiDigit(character) || character is '.' or '-' or '_');
}

/// <summary>直接注入 IFileStore 的调用使用默认存储，避免把已有单例重复交给 DI 释放。</summary>
internal class DefaultFileStore(IFileStore store) : IFileStore
{
    internal static IFileStore For(IFileStore store) => store is IAtomicFileStore atomic
        ? new AtomicDefaultFileStore(atomic) : new DefaultFileStore(store);

    public string Name => store.Name;
    public Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default) => store.SaveAsync(path, content, cancellationToken);
    public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default) => store.OpenReadAsync(path, cancellationToken);
    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => store.ExistsAsync(path, cancellationToken);
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => store.DeleteAsync(path, cancellationToken);
    public string PublicUrl(string path) => store.PublicUrl(path);

    private sealed class AtomicDefaultFileStore(IAtomicFileStore store) : DefaultFileStore(store), IAtomicFileStore
    {
        public Task<bool> TryCreateAsync(string path, Stream content, CancellationToken cancellationToken = default) =>
            store.TryCreateAsync(path, content, cancellationToken);
    }
}
