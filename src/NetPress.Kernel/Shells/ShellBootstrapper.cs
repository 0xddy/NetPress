using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 进程启动时构建第一个 Shell：读站点描述（读不到或没有就用默认描述——站点尚未安装时也能启动），
/// 构建失败退回安全模式；停机时让当前 Shell 下线。注册在 Kestrel 之前，所以开始接受请求时 Shell 已就绪。
/// 构建之前先跑一遍包同步器（插件在前、主题在后），多实例下别的节点装的包先落到本地。
/// </summary>
public sealed class ShellBootstrapper(ShellHost shellHost, ILogger<ShellBootstrapper> logger, IShellDescriptorStore? store = null, Plugins.IPluginInstaller? installer = null, IEnumerable<Packages.IPackageSynchronizer>? synchronizers = null) : IHostedService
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

        // 多实例：启动时把共享存储里有、本地没有的包同步下来
        await PackageSync.RunAsync(installer, synchronizers, logger, cancellationToken);

        var descriptor = stored ?? await shellHost.CreateDefaultDescriptorAsync(cancellationToken: cancellationToken);
        await shellHost.BootAsync(descriptor, cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => shellHost.ShutdownAsync(cancellationToken);
}
