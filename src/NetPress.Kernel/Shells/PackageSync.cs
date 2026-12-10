using Microsoft.Extensions.Logging;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;

namespace NetPress.Kernel.Shells;

/// <summary>启动与描述轮询共用：依次跑一遍包同步器——插件安装器在前，其余（主题）在后，同一个实例只跑一次；单个失败只记日志。</summary>
internal static class PackageSync
{
    /// <summary>跑一遍。</summary>
    /// <param name="installer">插件安装器（旧的构造参数位）。</param>
    /// <param name="synchronizers">宿主容器里登记的全部同步器（可能也含插件安装器）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>各同步器本次实际拉取或清理的条目。</returns>
    public static async Task<IReadOnlyList<string>> RunAsync(IPluginInstaller? installer, IEnumerable<IPackageSynchronizer>? synchronizers, ILogger logger, CancellationToken cancellationToken)
        => (await RunDetailedAsync(installer, synchronizers, logger, cancellationToken)).Changed;

    /// <summary>跑一遍同步器并汇报是否全部可信成功（无共享读库故障或单项失败）。</summary>
    public static async Task<(IReadOnlyList<string> Changed, bool Succeeded)> RunDetailedAsync(IPluginInstaller? installer, IEnumerable<IPackageSynchronizer>? synchronizers, ILogger logger, CancellationToken cancellationToken)
    {
        var ordered = new List<IPackageSynchronizer>();
        if (installer is not null)
        {
            ordered.Add(installer);
        }

        // 插件安装器可能从两处都给进来：按引用去重，插件始终在前
        foreach (var synchronizer in (synchronizers ?? []).OrderBy(static s => s is IPluginInstaller ? 0 : 1))
        {
            if (!ordered.Any(s => ReferenceEquals(s, synchronizer)))
            {
                ordered.Add(synchronizer);
            }
        }

        var changed = new List<string>();
        var succeeded = true;
        foreach (var synchronizer in ordered)
        {
            try
            {
                if (synchronizer is ILockedPackageSynchronizer detailed)
                {
                    var result = await detailed.SyncWithStatusAsync(cancellationToken);
                    changed.AddRange(result.Changed);
                    if (!result.Succeeded)
                    {
                        succeeded = false;
                    }
                }
                else
                {
                    changed.AddRange(await synchronizer.SyncAsync(cancellationToken));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                succeeded = false;
                ShellLog.PackageSyncFailed(logger, synchronizer.GetType().Name, ex.Message);
            }
        }

        return (changed, succeeded);
    }
}
