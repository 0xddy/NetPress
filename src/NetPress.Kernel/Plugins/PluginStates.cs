using System.Collections.Concurrent;
using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>一个插件的激活状态：首次启用时间、当前版本、是否启用。生命周期回调（首次、升级、停用）靠它判断，跨重启持久。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Version">最近一次启用 / 升级到的版本。</param>
/// <param name="FirstActivatedAt">首次启用时间。</param>
/// <param name="ActivatedAt">最近一次启用或升级时间。</param>
/// <param name="IsActive">当前是否启用。</param>
public sealed record PluginState(string Id, SemanticVersion Version, DateTimeOffset FirstActivatedAt, DateTimeOffset ActivatedAt, bool IsActive)
{
    /// <summary>升级前的版本（回滚目标）；没升级过为 <see langword="null"/>。</summary>
    public SemanticVersion? PreviousVersion { get; init; }

    /// <summary>被熔断暂停的时间；没有暂停为 <see langword="null"/>。</summary>
    public DateTimeOffset? SuspendedAt { get; init; }

    /// <summary>暂停原因。</summary>
    public string? SuspendedReason { get; init; }

    /// <summary>是否开了自动更新。</summary>
    public bool AutoUpdate { get; init; }

    /// <summary>更新观察期的回滚目标版本；不在观察期时为 <see langword="null"/>。</summary>
    public SemanticVersion? ObservationFrom { get; init; }

    /// <summary>正在被观察的新版本；不在观察期时为 <see langword="null"/>。</summary>
    public SemanticVersion? ObservationTo { get; init; }

    /// <summary>观察期截止时间（UTC）；不在观察期时为 <see langword="null"/>。</summary>
    public DateTimeOffset? ObservationUntil { get; init; }

    /// <summary>发起本次升级时的站点描述版本（仅作记录，不因其他插件/主题推进描述版本而误清观察期）。</summary>
    public long? ObservationDescriptorVersion { get; init; }

    /// <summary>曾因观察期熔断回滚而被自动更新抑制的坏版本；手动重试成功或升级到更高兼容版本成功后清除。</summary>
    public SemanticVersion? SuppressedVersion { get; init; }

    /// <summary>是否处于熔断暂停。</summary>
    public bool IsSuspended => SuspendedAt is not null;
}

/// <summary>随站点描述切换原子提交的插件更新状态变更（观察期建立、熔断回滚抑制坏版本或成功切换后解除抑制）。</summary>
public sealed record PluginUpdateStateMutation
{
    /// <summary>目标插件 ID。</summary>
    public required string PluginId { get; init; }

    /// <summary>是否改写观察期四列。</summary>
    public bool UpdateObservation { get; init; }

    /// <summary>观察期回滚目标版本（清空时为 <see langword="null"/>）。</summary>
    public SemanticVersion? ObservationFrom { get; init; }

    /// <summary>被观察的目标版本（清空时为 <see langword="null"/>）。</summary>
    public SemanticVersion? ObservationTo { get; init; }

    /// <summary>观察期截止时间（清空时为 <see langword="null"/>）。</summary>
    public DateTimeOffset? ObservationUntil { get; init; }

    /// <summary>发起本次升级的站点描述版本（清空时为 <see langword="null"/>）。</summary>
    public long? ObservationDescriptorVersion { get; init; }

    /// <summary>是否改写坏版本抑制列。</summary>
    public bool UpdateSuppression { get; init; }

    /// <summary>被抑制的坏版本（解除抑制时为 <see langword="null"/>）。</summary>
    public SemanticVersion? SuppressedVersion { get; init; }
}

/// <summary>插件状态存储（宿主级）。数据层给 EF 实现；没有数据层时用内存实现。</summary>
public interface IPluginStateStore
{
    /// <summary>全部状态，按插件 ID。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态。</returns>
    Task<IReadOnlyDictionary<string, PluginState>> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>写入（存在就覆盖）。</summary>
    /// <param name="state">状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task SaveAsync(PluginState state, CancellationToken cancellationToken = default);

    /// <summary>只更新生命周期相关列（版本、启停与暂停清除），不覆盖并发写入的自动更新、观察期与坏版本抑制字段。</summary>
    /// <param name="state">生命周期状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task SaveLifecycleAsync(PluginState state, CancellationToken cancellationToken = default) => SaveAsync(state, cancellationToken);

    /// <summary>只更新指定插件的自动更新开关，不影响其他列。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="enabled">是否开启自动更新。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插件存在状态记录则为 <see langword="true"/>。</returns>
    async Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default)
    {
        var state = (await LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        if (state is null)
        {
            return false;
        }

        await SaveAsync(state with { AutoUpdate = enabled }, cancellationToken);
        return true;
    }

    /// <summary>只清除暂停标记列，不影响其他列。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    async Task ClearSuspensionAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        var state = (await LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        if (state is not null)
        {
            await SaveAsync(state with { SuspendedAt = null, SuspendedReason = null }, cancellationToken);
        }
    }

    /// <summary>只更新观察期与坏版本抑制列（供非关系型测试存储或非事务降级路径使用）。</summary>
    /// <param name="mutation">状态变更。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    async Task ApplyUpdateMutationAsync(PluginUpdateStateMutation mutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        var state = (await LoadAsync(cancellationToken)).GetValueOrDefault(mutation.PluginId);
        if (state is null)
        {
            return;
        }

        var updated = state;
        if (mutation.UpdateObservation)
        {
            updated = updated with
            {
                ObservationFrom = mutation.ObservationFrom,
                ObservationTo = mutation.ObservationTo,
                ObservationUntil = mutation.ObservationUntil,
                ObservationDescriptorVersion = mutation.ObservationDescriptorVersion,
            };
        }

        if (mutation.UpdateSuppression)
        {
            updated = updated with { SuppressedVersion = mutation.SuppressedVersion };
        }

        await SaveAsync(updated, cancellationToken);
    }

    /// <summary>仅当记录仍等于指定的未启用状态时原子写入暂停原因；不能覆盖重新启用后的状态。</summary>
    /// <param name="expected">读取时的未启用状态。</param>
    /// <param name="suspendedAt">暂停时间。</param>
    /// <param name="reason">暂停原因。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已写入为真；状态变化或存储不支持条件写入为假。</returns>
    Task<bool> TrySuspendAsync(PluginState expected, DateTimeOffset suspendedAt, string reason, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>删除（卸载并删数据时）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并删除。</returns>
    Task<bool> RemoveAsync(string pluginId, CancellationToken cancellationToken = default);
}

/// <summary>内存实现：测试与没有数据层的宿主。</summary>
public sealed class MemoryPluginStateStore : IPluginStateStore
{
    private readonly ConcurrentDictionary<string, PluginState> _states = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, PluginState>> LoadAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<string, PluginState>>(new Dictionary<string, PluginState>(_states, StringComparer.Ordinal));

    /// <inheritdoc />
    public Task SaveAsync(PluginState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        _states[state.Id] = state;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SaveLifecycleAsync(PluginState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        _states.AddOrUpdate(
            state.Id,
            state,
            (_, existing) => existing with
            {
                Version = state.Version,
                FirstActivatedAt = state.FirstActivatedAt,
                ActivatedAt = state.ActivatedAt,
                IsActive = state.IsActive,
                PreviousVersion = state.PreviousVersion,
                SuspendedAt = state.SuspendedAt,
                SuspendedReason = state.SuspendedReason,
            });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        while (_states.TryGetValue(pluginId, out var existing))
        {
            if (_states.TryUpdate(pluginId, existing with { AutoUpdate = enabled }, existing))
            {
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }

    /// <inheritdoc />
    public Task ClearSuspensionAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        while (_states.TryGetValue(pluginId, out var existing))
        {
            if (_states.TryUpdate(pluginId, existing with { SuspendedAt = null, SuspendedReason = null }, existing))
            {
                break;
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ApplyUpdateMutationAsync(PluginUpdateStateMutation mutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        while (_states.TryGetValue(mutation.PluginId, out var existing))
        {
            var next = existing;
            if (mutation.UpdateObservation)
            {
                next = next with
                {
                    ObservationFrom = mutation.ObservationFrom,
                    ObservationTo = mutation.ObservationTo,
                    ObservationUntil = mutation.ObservationUntil,
                    ObservationDescriptorVersion = mutation.ObservationDescriptorVersion,
                };
            }

            if (mutation.UpdateSuppression)
            {
                next = next with { SuppressedVersion = mutation.SuppressedVersion };
            }

            if (_states.TryUpdate(mutation.PluginId, next, existing))
            {
                break;
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> TrySuspendAsync(PluginState expected, DateTimeOffset suspendedAt, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(!expected.IsActive && _states.TryUpdate(expected.Id,
            expected with { SuspendedAt = suspendedAt, SuspendedReason = reason }, expected));
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pluginId);
        return Task.FromResult(_states.TryRemove(pluginId, out _));
    }
}

/// <summary>卸载插件并选择删除数据时，由数据层清掉它名下的东西（文档存储、设置、状态）。</summary>
public interface IPluginDataEraser
{
    /// <summary>删除该插件的数据。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task EraseAsync(string pluginId, CancellationToken cancellationToken = default);
}

/// <summary>进程内的互斥锁：单实例或 SQLite 的缺省实现。</summary>
public sealed class InProcessLock : IDistributedLock
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var semaphore = _locks.GetOrAdd(name, static _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);
        return new Handle(semaphore);
    }

    private sealed class Handle(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}
