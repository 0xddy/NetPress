using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace NetPress.Kernel.Shells;

/// <summary>预览 Shell 的日志。</summary>
internal static partial class ShellLog
{
    [LoggerMessage(EventId = 230, Level = LogLevel.Information, Message = "主题 {Theme} 的预览 Shell 已构建（站点描述版本 {Version}，{Milliseconds:F0} ms）")]
    public static partial void PreviewBuilt(ILogger logger, string theme, long version, double milliseconds);

    [LoggerMessage(EventId = 231, Level = LogLevel.Information, Message = "丢弃 {Count} 个预览 Shell")]
    public static partial void PreviewsDropped(ILogger logger, int count);

    [LoggerMessage(EventId = 240, Level = LogLevel.Information, Message = "插件 {Plugin} {Version} 已启用（首次：{First}）")]
    public static partial void PluginActivated(ILogger logger, string plugin, SemanticVersion version, bool first);

    [LoggerMessage(EventId = 241, Level = LogLevel.Information, Message = "插件 {Plugin} 从 {From} 升级到 {To}")]
    public static partial void PluginUpgraded(ILogger logger, string plugin, SemanticVersion from, SemanticVersion to);

    [LoggerMessage(EventId = 245, Level = LogLevel.Warning, Message = "插件 {Plugin} 从 {From} 回滚到 {To}（不回调）")]
    public static partial void PluginRolledBack(ILogger logger, string plugin, SemanticVersion from, SemanticVersion to);

    [LoggerMessage(EventId = 246, Level = LogLevel.Warning, Message = "同步包失败（{Synchronizer}）：{Message}")]
    public static partial void PackageSyncFailed(ILogger logger, string synchronizer, string message);

    [LoggerMessage(EventId = 232, Level = LogLevel.Information, Message = "丢弃主题 {Theme} 的 {Count} 个预览 Shell")]
    public static partial void ThemePreviewsDropped(ILogger logger, string theme, int count);

    [LoggerMessage(EventId = 233, Level = LogLevel.Warning, Message = "保存站点描述 {Version} 时版本冲突，本节点换回存储里的描述 {Stored}：{Message}")]
    public static partial void DescriptorConflict(ILogger logger, long version, long stored, string message);

    [LoggerMessage(EventId = 242, Level = LogLevel.Information, Message = "插件 {Plugin} 已停用")]
    public static partial void PluginDeactivated(ILogger logger, string plugin);

    [LoggerMessage(EventId = 243, Level = LogLevel.Information, Message = "插件 {Plugin} 的迁移已执行")]
    public static partial void PluginMigrated(ILogger logger, string plugin);

    [LoggerMessage(EventId = 244, Level = LogLevel.Warning, Message = "读写插件激活状态失败，这次不回调生命周期")]
    public static partial void LifecycleStateUnavailable(ILogger logger, Exception exception);
}
