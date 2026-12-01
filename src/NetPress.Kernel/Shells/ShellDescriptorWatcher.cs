using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 轮询站点描述的版本号与共享插件包代次：命令行（<c>netpress plugin enable</c>）或其他实例改了描述或增删覆盖包后，
/// 本进程先同步包再重建 Shell，保证双节点收敛到完全一致的运行来源与版本。
/// </summary>
public sealed class ShellDescriptorWatcher(
    ShellHost shellHost,
    IOptions<ShellOptions> options,
    ILogger<ShellDescriptorWatcher> logger,
    TimeProvider timeProvider,
    IShellDescriptorStore? store = null,
    Plugins.IPluginInstaller? installer = null,
    IEnumerable<Packages.IPackageSynchronizer>? synchronizers = null,
    Plugins.IPluginPackageStore? packages = null) : BackgroundService
{
    private string? _lastPackageToken;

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

    /// <summary>检查一次：站点描述版本号变大或共享插件包代次变化时同步包并按需重建。</summary>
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
            var descriptorChanged = version is { } latest && latest > shellHost.Current.Descriptor.Version;

            string? packageToken = null;
            var packagesChanged = false;
            if (packages is Plugins.IPluginPackageSyncHistory history)
            {
                packageToken = await history.GetPluginGenerationTokenAsync(cancellationToken);
                packagesChanged = packageToken is not null && !string.Equals(packageToken, _lastPackageToken, StringComparison.Ordinal);
            }

            if (!descriptorChanged && !packagesChanged)
            {
                return false;
            }

            // 多实例：别的节点可能装了新包或移除了覆盖包，先把本地目录同步收敛再重建
            var synced = await PackageSync.RunAsync(installer, synchronizers, logger, cancellationToken);
            if (packageToken is not null)
            {
                _lastPackageToken = packageToken;
            }

            if (descriptorChanged)
            {
                var descriptor = await store.LoadAsync(cancellationToken);
                if (descriptor is null)
                {
                    return false;
                }

                ShellLog.DescriptorChanged(logger, shellHost.Current.Descriptor.Version, descriptor.Version);
                var result = await shellHost.RefreshAsync(descriptor, cancellationToken);
                return result.Succeeded;
            }

            // 站点描述版本未变，但活跃插件的本地覆盖包发生拉取/替换/移除（例如同版本覆盖被撤销回随附版）：刷新当前 Shell。
            if (synced.Count > 0)
            {
                var activeIds = shellHost.Current.Descriptor.Plugins.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
                var affectsActive = synced.Any(item =>
                {
                    var trimmed = item.StartsWith('-') ? item[1..] : item;
                    var at = trimmed.IndexOf('@', StringComparison.Ordinal);
                    return at > 0 && activeIds.Contains(trimmed[..at]);
                });
                if (affectsActive)
                {
                    var result = await shellHost.ReloadAsync(shellHost.Current.Descriptor, cancellationToken);
                    return result.Succeeded;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShellLog.DescriptorPollFailed(logger, ex.Message);
            return false;
        }
    }
}
