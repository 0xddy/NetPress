using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Caching;

/// <summary>一个对象缓存组的可见范围。</summary>
public enum ObjectCacheScope
{
    /// <summary>当前请求或后台任务的服务作用域。</summary>
    Request,

    /// <summary>当前 Shell 所在进程。</summary>
    Shell,

    /// <summary>同一站点的所有节点。</summary>
    SiteShared,
}

/// <summary>纯读的结果，允许已存储的值为 <see langword="null"/>。</summary>
/// <typeparam name="T">缓存值类型。</typeparam>
/// <param name="Found">是否命中。</param>
/// <param name="Value">命中的值。</param>
public readonly record struct CacheLookup<T>(bool Found, T? Value);

/// <summary>通过依赖注入枚举已登记的缓存组，可按范围管理不同值类型的组。</summary>
public interface IObjectCacheGroup
{
    /// <summary>包含所有者和名称的稳定服务键。</summary>
    string Id { get; }

    /// <summary>登记时选择的可见范围。</summary>
    ObjectCacheScope Scope { get; }
}

/// <summary>管理本站在已选共享后端中的对象缓存。</summary>
public interface ISharedObjectCacheControl
{
    /// <summary>当前 Shell 选定的具名后端，未配置时为空。</summary>
    string? Provider { get; }

    /// <summary>切换本站全部共享组的版本，包括其它节点登记的组。后端失败时向调用方报告。</summary>
    ValueTask InvalidateAsync(CancellationToken cancellationToken = default);

    /// <summary>执行指定时刻请求的站点失效。宿主合并已被后续清理覆盖的请求，旧实现可沿用常规失效。</summary>
    ValueTask InvalidateIfOlderAsync(DateTimeOffset requestedAt, CancellationToken cancellationToken = default) => InvalidateAsync(cancellationToken);
}

/// <summary>站点共享组的最长存活时间与分区。非正期限将组限制在当前请求或任务的服务作用域。</summary>
/// <param name="MaximumLifetime">允许共享的最长时间。</param>
/// <param name="Partition">用于隔离不同设置或数据视图的稳定标识。</param>
public sealed record SharedObjectCacheRule(TimeSpan MaximumLifetime, string Partition = "");

/// <summary>为已登记的站点共享组限制持久化。宿主组合有效分区并取最短期限。</summary>
public interface ISharedObjectCachePolicy
{
    /// <summary>返回适用于此组的规则。空结果表示沿用其它规则。</summary>
    ValueTask<SharedObjectCacheRule?> EvaluateAsync(string groupId, CancellationToken cancellationToken = default);
}

/// <summary>绑定插件、名称、类型和过期规则的组句柄。</summary>
/// <typeparam name="T">组内的值类型。</typeparam>
public sealed class ObjectCacheGroup<T> : IObjectCacheGroup
{
    /// <summary>建立一个可以向 Shell 登记的缓存组。</summary>
    /// <param name="owner">所属插件的稳定 ID。</param>
    /// <param name="name">插件内的组名。</param>
    /// <param name="scope">组的可见范围。</param>
    /// <param name="defaultTtl">缺省绝对存活时间。</param>
    /// <param name="maximumTtl">单个条目的最大存活时间，缺省使用 <paramref name="defaultTtl"/>。</param>
    /// <param name="contractVersion">序列化契约版本，格式发生不兼容变更时递增。</param>
    public ObjectCacheGroup(string owner, string name, ObjectCacheScope scope, TimeSpan defaultTtl,
        TimeSpan? maximumTtl = null, int contractVersion = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (owner.Contains('/', StringComparison.Ordinal) || name.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException("Cache group names use '/' to separate the owner and group.");
        }
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope));
        }
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(defaultTtl, TimeSpan.Zero);
        var maximum = maximumTtl ?? defaultTtl;
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, defaultTtl, nameof(maximumTtl));
        ArgumentOutOfRangeException.ThrowIfLessThan(contractVersion, 1);

        Id = owner + "/" + name;
        Scope = scope;
        DefaultTtl = defaultTtl;
        MaximumTtl = maximum;
        ContractVersion = contractVersion;
    }

    /// <summary>以所属插件和组名构成的 Shell 服务键。</summary>
    public string Id { get; }

    /// <summary>组的可见范围。</summary>
    public ObjectCacheScope Scope { get; }

    /// <summary>缺省绝对存活时间。</summary>
    public TimeSpan DefaultTtl { get; }

    /// <summary>单个条目的最大存活时间。</summary>
    public TimeSpan MaximumTtl { get; }

    /// <summary>序列化契约版本。</summary>
    public int ContractVersion { get; }

    /// <summary>可选的源版本读取器。空结果表示本次旁路缓存。版本与业务数据由来源一起提交。</summary>
    public Func<IServiceProvider, CancellationToken, ValueTask<string?>>? ReadVersion { get; init; }
}

/// <summary>分组对象缓存。业务代码选择组、键和适用的回源方式。</summary>
public interface IGroupedObjectCache
{
    /// <summary>本站已配置用于共享的后端。</summary>
    bool SharedEnabled { get; }

    /// <summary>仅查询缓存。</summary>
    /// <typeparam name="T">值类型。</typeparam>
    /// <param name="group">已登记的组。</param>
    /// <param name="key">业务键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命中状态及对应值。</returns>
    ValueTask<CacheLookup<T>> TryGetAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default);

    /// <summary>读取缓存，缺失时使用组的加载器。</summary>
    /// <typeparam name="T">值类型。</typeparam>
    /// <param name="group">已登记的组。</param>
    /// <param name="key">业务键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>缓存或加载的值。</returns>
    ValueTask<T> GetOrCreateAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default);

    /// <summary>存放已经计算的值。缓存写入尽力完成，业务数据的提交由来源确认。</summary>
    /// <typeparam name="T">值类型。</typeparam>
    /// <param name="group">已登记的组。</param>
    /// <param name="key">业务键。</param>
    /// <param name="value">缓存值。</param>
    /// <param name="ttl">组上限内的单条绝对存活时间，缺省使用组默认值。</param>
    /// <param name="sourceVersion">版本组须给出计算该值时的版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask SetAsync<T>(ObjectCacheGroup<T> group, string key, T value, TimeSpan? ttl = null, string? sourceVersion = null,
        CancellationToken cancellationToken = default);

    /// <summary>删除组中当前版本的单个键。</summary>
    /// <typeparam name="T">值类型。</typeparam>
    /// <param name="group">已登记的组。</param>
    /// <param name="key">业务键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask RemoveAsync<T>(ObjectCacheGroup<T> group, string key, CancellationToken cancellationToken = default);

    /// <summary>切换组的缓存命名空间。</summary>
    /// <typeparam name="T">值类型。</typeparam>
    /// <param name="group">已登记的组。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask InvalidateGroupAsync<T>(ObjectCacheGroup<T> group, CancellationToken cancellationToken = default);
}

/// <summary>组的读穿加载器。宿主为合并后的加载建立独立服务作用域。</summary>
/// <typeparam name="T">组内的值类型。</typeparam>
public interface IObjectCacheLoader<T>
{
    /// <summary>从数据源读取指定键。</summary>
    /// <param name="key">业务键。</param>
    /// <param name="cancellationToken">共享加载的取消令牌。</param>
    /// <returns>加载的值。</returns>
    ValueTask<T> LoadAsync(string key, CancellationToken cancellationToken);
}

/// <summary>在现有 Shell 依赖注入中登记组和加载器。</summary>
public static class ObjectCacheServiceExtensions
{
    /// <summary>按组的服务键登记缓存组和作用域加载器。</summary>
    /// <typeparam name="T">组内的值类型。</typeparam>
    /// <typeparam name="TLoader">读穿加载器类型。</typeparam>
    /// <param name="services">Shell 服务集合。</param>
    /// <param name="group">缓存组。</param>
    /// <returns>原服务集合。</returns>
    public static IServiceCollection AddObjectCacheGroup<T, TLoader>(this IServiceCollection services, ObjectCacheGroup<T> group)
        where TLoader : class, IObjectCacheLoader<T>
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(group);
        if (services.Any(descriptor => descriptor.IsKeyedService && Equals(descriptor.ServiceKey, group.Id) &&
            descriptor.ServiceType.IsGenericType && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(ObjectCacheGroup<>)))
        {
            throw new InvalidOperationException($"Object cache group '{group.Id}' is already registered.");
        }

        services.AddSingleton<IObjectCacheGroup>(group);
        services.AddKeyedSingleton(group.Id, group);
        services.AddKeyedScoped<IObjectCacheLoader<T>, TLoader>(group.Id);
        return services;
    }
}
