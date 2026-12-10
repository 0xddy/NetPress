using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>插件目录与加载的日志。</summary>
internal static partial class PluginLog
{
    [LoggerMessage(EventId = 153, Level = LogLevel.Error, Message = "插件 {Plugin} 的熔断部分完成：{Message}")]
    public static partial void SuspensionIncomplete(ILogger logger, string plugin, string message);

    [LoggerMessage(EventId = 100, Level = LogLevel.Debug, Message = "插件目录已刷新：{Count} 个插件，{Problems} 个问题")]
    public static partial void CatalogRefreshed(ILogger logger, int count, int problems);

    [LoggerMessage(EventId = 101, Level = LogLevel.Warning, Message = "开发目录 {Path} 不存在")]
    public static partial void DevPathMissing(ILogger logger, string path);

    [LoggerMessage(EventId = 102, Level = LogLevel.Warning, Message = "跳过 {Path}：{Message}")]
    public static partial void DiscoveryProblem(ILogger logger, string path, string message);

    [LoggerMessage(EventId = 103, Level = LogLevel.Information, Message = "插件 {PluginId} 在开发目录 {Directory} 里有副本，优先于内置模块")]
    public static partial void DevCopyShadowsBuiltIn(ILogger logger, string pluginId, string directory);

    [LoggerMessage(EventId = 110, Level = LogLevel.Information, Message = "已加载插件 {Plugin}（上下文 {Context}，{Directory}）")]
    public static partial void Loaded(ILogger logger, string plugin, string context, string directory);

    [LoggerMessage(EventId = 111, Level = LogLevel.Warning, Message = "插件 {Plugin} 的目录里带了共享程序集 {Assembly} 的私有副本，已忽略（由宿主提供）")]
    public static partial void SharedCopyIgnored(ILogger logger, string plugin, string assembly);

    [LoggerMessage(EventId = 112, Level = LogLevel.Information, Message = "已卸载插件上下文 {Context}；能否真正回收要在 {Delay} 后看诊断")]
    public static partial void Unloaded(ILogger logger, string context, TimeSpan delay);

    [LoggerMessage(EventId = 113, Level = LogLevel.Debug, Message = "清理影子目录 {Directory} 失败：{Message}")]
    public static partial void ShadowCleanupFailed(ILogger logger, string directory, string message);

    [LoggerMessage(EventId = 120, Level = LogLevel.Information, Message = "开发目录 {Path} 有变化，重建 Shell")]
    public static partial void DevPathChanged(ILogger logger, string path);

    [LoggerMessage(EventId = 121, Level = LogLevel.Error, Message = "监视开发目录 {Path} 出错")]
    public static partial void DevWatchError(ILogger logger, string path, Exception exception);

    [LoggerMessage(EventId = 130, Level = LogLevel.Information, Message = "已安装插件 {Plugin} {Version}（来源 {Source}，{Warnings} 条警告）")]
    public static partial void PluginInstalled(ILogger logger, string plugin, string version, string source, int warnings);

    [LoggerMessage(EventId = 131, Level = LogLevel.Information, Message = "已删除插件包 {Plugin} {Version}")]
    public static partial void PluginUninstalled(ILogger logger, string plugin, string version);

    [LoggerMessage(EventId = 132, Level = LogLevel.Warning, Message = "已安装目录 {Path} 无法使用：{Message}")]
    public static partial void InstalledPluginInvalid(ILogger logger, string path, string message);

    [LoggerMessage(EventId = 133, Level = LogLevel.Warning, Message = "插件源 {Source} 不可用：{Message}")]
    public static partial void PluginSourceFailed(ILogger logger, string source, string message);

    [LoggerMessage(EventId = 134, Level = LogLevel.Warning, Message = "插件 {Plugin} 的卸载回调失败，照常删包")]
    public static partial void UninstallCallbackFailed(ILogger logger, string plugin, Exception exception);

    [LoggerMessage(EventId = 135, Level = LogLevel.Information, Message = "插件 {Plugin} 有新版本：{Current} → {Latest}（源 {Source}）")]
    public static partial void UpdateAvailable(ILogger logger, string plugin, SemanticVersion current, SemanticVersion latest, string source);

    [LoggerMessage(EventId = 136, Level = LogLevel.Information, Message = "插件 {Plugin} 已从 {From} 更新到 {To}")]
    public static partial void PluginUpdated(ILogger logger, string plugin, SemanticVersion from, SemanticVersion to);

    [LoggerMessage(EventId = 137, Level = LogLevel.Warning, Message = "插件 {Plugin} 已从 {From} 回滚到 {To}")]
    public static partial void PluginRolledBack(ILogger logger, string plugin, SemanticVersion from, SemanticVersion to);

    [LoggerMessage(EventId = 138, Level = LogLevel.Warning, Message = "插件 {Plugin} 自动更新失败：{Message}")]
    public static partial void AutoUpdateFailed(ILogger logger, string plugin, string message);

    [LoggerMessage(EventId = 139, Level = LogLevel.Warning, Message = "检查插件更新失败")]
    public static partial void UpdateCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 152, Level = LogLevel.Warning, Message = "检查主题更新失败")]
    public static partial void ThemeUpdateCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 140, Level = LogLevel.Warning, Message = "插件 {Plugin} 上报错误")]
    public static partial void PluginFaultReported(ILogger logger, string plugin, Exception exception);

    [LoggerMessage(EventId = 141, Level = LogLevel.Error, Message = "熔断插件 {Plugin} 时出错")]
    public static partial void SuspendFailed(ILogger logger, string plugin, Exception exception);

    [LoggerMessage(EventId = 142, Level = LogLevel.Critical, Message = "内置模块 {Plugin} 达到故障阈值（{Reason}），内置模块不自动停用，请检查日志")]
    public static partial void BuiltInFaulted(ILogger logger, string plugin, string reason);

    [LoggerMessage(EventId = 143, Level = LogLevel.Warning, Message = "插件 {Plugin} 达到故障阈值（{Reason}），自动暂停已关闭（Plugins:AutoSuspend=false）")]
    public static partial void AutoSuspendDisabled(ILogger logger, string plugin, string reason);

    [LoggerMessage(EventId = 144, Level = LogLevel.Warning, Message = "插件 {Plugin} 更新到 {To} 后在观察期内熔断（{Reason}），回滚到 {From}")]
    public static partial void RollingBackAfterFault(ILogger logger, string plugin, SemanticVersion to, SemanticVersion from, string reason);

    [LoggerMessage(EventId = 145, Level = LogLevel.Error, Message = "插件 {Plugin} 回滚失败：{Message}；改为停用")]
    public static partial void RollbackFailed(ILogger logger, string plugin, string message);

    [LoggerMessage(EventId = 146, Level = LogLevel.Error, Message = "停用插件 {Plugin} 后 Shell 构建失败（步骤 {Step}）：{Message}；站点描述未改")]
    public static partial void SuspendBuildFailed(ILogger logger, string plugin, string step, string message);

    [LoggerMessage(EventId = 147, Level = LogLevel.Warning, Message = "插件 {Plugin} 已被熔断停用（{Reason}），连带停用 {Dependents} 个依赖它的插件")]
    public static partial void PluginSuspended(ILogger logger, string plugin, string reason, int dependents);

    [LoggerMessage(EventId = 148, Level = LogLevel.Information, Message = "插件 {Plugin} 已恢复")]
    public static partial void PluginResumed(ILogger logger, string plugin);

    [LoggerMessage(EventId = 149, Level = LogLevel.Information, Message = "从共享存储同步了 {Count} 个插件包")]
    public static partial void PackagesSynced(ILogger logger, int count);

    [LoggerMessage(EventId = 150, Level = LogLevel.Warning, Message = "同步插件包 {Plugin} {Version} 失败：{Message}")]
    public static partial void PackageSyncFailed(ILogger logger, string plugin, string version, string message);

    [LoggerMessage(EventId = 151, Level = LogLevel.Warning, Message = "插件包共享存储读写失败（{Plugin}）：{Message}")]
    public static partial void PackageStoreFailed(ILogger logger, string plugin, string message);

    [LoggerMessage(EventId = 154, Level = LogLevel.Error, Message = "插件 {Plugin} 卸载清理回调失败，已中止卸载并保留插件包")]
    public static partial void UninstallCleanupFailed(ILogger logger, string plugin, Exception exception);

    [LoggerMessage(EventId = 155, Level = LogLevel.Error, Message = "插件 {Plugin} 宿主数据擦除失败，已中止卸载并保留插件包")]
    public static partial void UninstallEraseFailed(ILogger logger, string plugin, Exception exception);

    [LoggerMessage(EventId = 156, Level = LogLevel.Error, Message = "插件 {Plugin} 本地包目录 {Directory} 删除失败：{Message}")]
    public static partial void UninstallDirectoryDeleteFailed(ILogger logger, string plugin, string directory, string message);
}
