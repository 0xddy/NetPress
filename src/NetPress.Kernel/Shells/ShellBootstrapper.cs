using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 进程启动时构建第一个 Shell：读站点描述（读不到或没有就用默认描述——站点尚未安装时也能启动），
/// 构建失败退回安全模式；停机时让当前 Shell 下线。注册在 Kestrel 之前，所以开始接受请求时 Shell 已就绪。
/// </summary>
public sealed class ShellBootstrapper(ShellHost shellHost, ILogger<ShellBootstrapper> logger, IShellDescriptorStore? store = null, Plugins.IPluginInstaller? installer = null) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ShellDescriptor? stored = null;
        if (store is not null)
        {
            try
            {
                stored = await store.LoadAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShellLog.DescriptorUnavailable(logger, ex.Message);
            }
        }

        if (stored is null)
        {
            ShellLog.UsingDefaultDescriptor(logger);
        }

        if (installer is not null)
        {
            // 多实例：启动时把共享存储里有、本地没有的包同步下来
            try
            {
                await installer.SyncAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShellLog.PackageSyncFailed(logger, ex.Message);
            }
        }

        var descriptor = stored ?? await shellHost.CreateDefaultDescriptorAsync(cancellationToken: cancellationToken);
        await shellHost.BootAsync(descriptor, cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => shellHost.ShutdownAsync(cancellationToken);
}
