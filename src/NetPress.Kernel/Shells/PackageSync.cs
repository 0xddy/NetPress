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
    /// <returns>完成。</returns>
    public static async Task RunAsync(IPluginInstaller? installer, IEnumerable<IPackageSynchronizer>? synchronizers, ILogger logger, CancellationToken cancellationToken)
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

        foreach (var synchronizer in ordered)
        {
            try
            {
                await synchronizer.SyncAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShellLog.PackageSyncFailed(logger, synchronizer.GetType().Name, ex.Message);
            }
        }
    }
}
