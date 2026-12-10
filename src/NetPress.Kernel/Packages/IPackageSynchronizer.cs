namespace NetPress.Kernel.Packages;

/// <summary>一次包同步的可诊断结果：区分已变更条目、已确认移除的目标 ID、失败的目标 ID 与共享存储整体读取故障。</summary>
/// <param name="Changed">本次拉取或清理的包摘要（如 <c>id@version</c> 或 <c>-id@version</c>）。</param>
/// <param name="RemovedIds">已确认从共享存储卸载并应在交互启用前排除的包 ID（即便本地文件占用延后物理删除也记入）。</param>
/// <param name="FailedIds">本次未能完成确认、拉取或删除的目标包 ID。</param>
/// <param name="StoreError">共享存储不可读时的总体错误说明；正常为 <see langword="null"/>。</param>
public sealed record PackageSyncResult(
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> RemovedIds,
    IReadOnlyList<string> FailedIds,
    string? StoreError = null)
{
    /// <summary>空结果（无需同步或已禁用同步）。</summary>
    public static PackageSyncResult Empty { get; } = new([], [], []);

    /// <summary>本次同步是否可信完成（共享存储可读且所有目标项均已核实或同步）。</summary>
    public bool Succeeded => StoreError is null && FailedIds.Count == 0;
}

/// <summary>
/// 多实例同步的一种包（插件包、主题包）：启动时与站点描述版本变大时，<c>ShellBootstrapper</c> 与 <c>ShellDescriptorWatcher</c> 依次调用，
/// 把共享存储（<c>plugin_packages</c>）里有、本节点没有的包装上。插件在前、主题在后。
/// 插件安装器（<see cref="Plugins.IPluginInstaller"/>）本身就是一个；主题安装器以 <see cref="IPackageSynchronizer"/> 身份另外登记在宿主容器里。
/// </summary>
public interface IPackageSynchronizer
{
    /// <summary>同步一次。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本次装上（或换成存储里最新版本）的包（<c>id@version</c>）。</returns>
    Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default);
}

/// <summary>支持在已持有 <see cref="SiteMutationLock"/> 时执行定向或带状态包同步的同步器。</summary>
public interface ILockedPackageSynchronizer : IPackageSynchronizer
{
    /// <summary>在调用方持有的 <see cref="SiteMutationLease"/> 保护下定向（或全量）同步包并返回详细状态。</summary>
    /// <param name="lease">宿主签发的活动写锁凭据。</param>
    /// <param name="packageIds">待核实与同步的包 ID 集合；传入 <see langword="null"/> 表示全量同步。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步状态。</returns>
    Task<PackageSyncResult> SyncLockedAsync(SiteMutationLease lease, IReadOnlyCollection<string>? packageIds = null, CancellationToken cancellationToken = default);

    /// <summary>自主获取写锁执行全量同步并返回详细状态。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步状态。</returns>
    Task<PackageSyncResult> SyncWithStatusAsync(CancellationToken cancellationToken = default);
}
