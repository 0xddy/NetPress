using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.Plugins;

/// <summary>插件目录与加载的日志。</summary>
internal static partial class PluginLog
{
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
}
