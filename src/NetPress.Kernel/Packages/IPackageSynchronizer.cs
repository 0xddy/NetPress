namespace NetPress.Kernel.Packages;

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
