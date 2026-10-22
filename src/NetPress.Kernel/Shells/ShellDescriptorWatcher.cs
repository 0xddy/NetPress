using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 轮询站点描述的版本号：命令行（<c>netpress plugin enable</c>）或其他实例改了描述后，本进程发现版本号变大就重建 Shell。
/// 多实例部署的最小同步手段；Redis 发布订阅等推送方式以后补充。
/// </summary>
public sealed class ShellDescriptorWatcher(ShellHost shellHost, IOptions<ShellOptions> options, ILogger<ShellDescriptorWatcher> logger, TimeProvider timeProvider, IShellDescriptorStore? store = null, Plugins.IPluginInstaller? installer = null) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.DescriptorPollInterval;
        if (store is null || interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await CheckAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>检查一次：版本号变大就读取并重建。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否触发了重建。</returns>
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (store is null || !shellHost.IsReady)
        {
            return false;
        }

        try
        {
            var version = await store.GetVersionAsync(cancellationToken);
            if (version is not { } latest || latest <= shellHost.Current.Descriptor.Version)
            {
                return false;
            }

            var descriptor = await store.LoadAsync(cancellationToken);
            if (descriptor is null)
            {
                return false;
            }

            ShellLog.DescriptorChanged(logger, shellHost.Current.Descriptor.Version, descriptor.Version);
            if (installer is not null)
            {
                // 多实例：别的节点可能装了新包，先把缺的同步下来再重建
                try
                {
                    await installer.SyncAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ShellLog.PackageSyncFailed(logger, ex.Message);
                }
            }

            await shellHost.ReloadAsync(descriptor, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShellLog.DescriptorPollFailed(logger, ex.Message);
            return false;
        }
    }
}
