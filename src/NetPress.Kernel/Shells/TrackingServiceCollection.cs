using System.Collections;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 交给插件 <see cref="Plugin.ConfigureServices"/> 的服务集合：记录哪个插件摘掉了核心（创建时已存在的）服务描述。
/// <c>services.Replace(...)</c>、<c>RemoveAll</c>、索引赋值都会先移除原描述，所以都能被看见。
/// </summary>
internal sealed class TrackingServiceCollection(IServiceCollection inner) : IServiceCollection
{
    private static readonly HashSet<Type> MultiRegistrationServices =
    [
        typeof(NetPress.Contents.IContentCommitParticipant),
        typeof(NetPress.Api.IExceptionProblemMapper),
        typeof(NetPress.Plugins.IPluginMigrator),
        typeof(NetPress.Kernel.Plugins.IPluginDataEraser),
        typeof(NetPress.Caching.IPublicPageCachePolicy),
        typeof(NetPress.Caching.IPublicReadCachePolicy),
        typeof(NetPress.Caching.ISharedObjectCachePolicy),
        typeof(NetPress.Assets.IPublicAssetTransformPolicy),
        typeof(NetPress.Assets.IPublicDocumentTransform),
        typeof(NetPress.Caching.IPublicResponsePolicy),
        typeof(NetPress.Caching.ICacheStoreHealthProbe),
        typeof(NetPress.Diagnostics.ISiteHealthContributor),
        typeof(NetPress.Media.IPublicImageVariantPolicy),
    ];

    private readonly HashSet<Type> _core = [.. inner.Select(static d => d.ServiceType)];
    private readonly Dictionary<Type, List<string>> _replacements = [];

    /// <summary>当前正在配置的插件。</summary>
    public string CurrentPlugin { get; set; } = "";

    /// <summary>服务类型 → 替换过它的插件（按先后）。</summary>
    public IReadOnlyDictionary<Type, List<string>> Replacements => _replacements;

    public int Count => inner.Count;

    public bool IsReadOnly => inner.IsReadOnly;

    public ServiceDescriptor this[int index]
    {
        get => inner[index];
        set
        {
            Track(inner[index]);
            inner[index] = value;
        }
    }

    public void Add(ServiceDescriptor item)
    {
        TrackImplicitOverride(item);
        inner.Add(item);
    }

    public void Clear()
    {
        foreach (var descriptor in inner)
        {
            Track(descriptor);
        }

        inner.Clear();
    }

    public bool Contains(ServiceDescriptor item) => inner.Contains(item);

    public void CopyTo(ServiceDescriptor[] array, int arrayIndex) => inner.CopyTo(array, arrayIndex);

    public IEnumerator<ServiceDescriptor> GetEnumerator() => inner.GetEnumerator();

    public int IndexOf(ServiceDescriptor item) => inner.IndexOf(item);

    public void Insert(int index, ServiceDescriptor item)
    {
        TrackImplicitOverride(item);
        inner.Insert(index, item);
    }

    public bool Remove(ServiceDescriptor item)
    {
        if (!inner.Remove(item))
        {
            return false;
        }

        Track(item);
        return true;
    }

    public void RemoveAt(int index)
    {
        Track(inner[index]);
        inner.RemoveAt(index);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void TrackImplicitOverride(ServiceDescriptor added)
    {
        if (!added.IsKeyedService
            && added.ServiceType.IsInterface
            && added.ServiceType.FullName is { } fullName
            && fullName.StartsWith("NetPress.", StringComparison.Ordinal)
            && !MultiRegistrationServices.Contains(added.ServiceType))
        {
            Track(added);
        }
    }

    private void Track(ServiceDescriptor removed)
    {
        if (!_core.Contains(removed.ServiceType))
        {
            return;
        }

        if (!_replacements.TryGetValue(removed.ServiceType, out var plugins))
        {
            plugins = [];
            _replacements[removed.ServiceType] = plugins;
        }

        if (!plugins.Contains(CurrentPlugin, StringComparer.Ordinal))
        {
            plugins.Add(CurrentPlugin);
        }
    }
}
