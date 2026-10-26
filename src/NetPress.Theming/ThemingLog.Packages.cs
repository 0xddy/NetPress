using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>主题包安装、删除、同步与程序集上下文回收的日志。</summary>
internal static partial class ThemingLog
{
    [LoggerMessage(EventId = 515, Level = LogLevel.Information, Message = "主题 {Theme} 的程序集上下文已卸载：{Path}")]
    public static partial void ThemeAssemblyReleased(ILogger logger, string theme, string path);

    [LoggerMessage(EventId = 516, Level = LogLevel.Debug, Message = "清理主题影子副本 {Directory} 失败（程序集还没回收，下次再清）：{Message}")]
    public static partial void ThemeShadowCleanupFailed(ILogger logger, string directory, string message);

    [LoggerMessage(EventId = 530, Level = LogLevel.Information, Message = "主题 {Theme} {Version} 已安装（{Outcome}，来源 {Source}，{Warnings} 条警告）")]
    public static partial void ThemeInstalled(ILogger logger, string theme, string version, NetPress.Kernel.Themes.ThemeInstallOutcome outcome, string source, int warnings);

    [LoggerMessage(EventId = 531, Level = LogLevel.Warning, Message = "主题 {Theme} {Version} 换上后 Shell 没能重建，已换回原来的版本：{Message}")]
    public static partial void ThemeInstallRolledBack(ILogger logger, string theme, string version, string message);

    [LoggerMessage(EventId = 532, Level = LogLevel.Information, Message = "主题 {Theme} 已删除（删除数据：{DeleteData}）")]
    public static partial void ThemeDeleted(ILogger logger, string theme, bool deleteData);

    [LoggerMessage(EventId = 533, Level = LogLevel.Warning, Message = "主题包 {Theme} 存不进共享存储：{Message}")]
    public static partial void ThemePackageStoreFailed(ILogger logger, string theme, string message);

    [LoggerMessage(EventId = 534, Level = LogLevel.Warning, Message = "主题包 {Theme} {Version} 同步失败：{Message}")]
    public static partial void ThemePackageSyncFailed(ILogger logger, string theme, string version, string message);

    [LoggerMessage(EventId = 535, Level = LogLevel.Information, Message = "从共享存储同步了 {Count} 个主题包，删掉了 {Deleted} 个存储里已没有的主题")]
    public static partial void ThemePackagesSynced(ILogger logger, int count, int deleted);

    [LoggerMessage(EventId = 536, Level = LogLevel.Debug, Message = "主题 {Theme} 的旧版本目录 {Directory} 留着（{Reason}），启动时再清")]
    public static partial void ThemeCleanupDeferred(ILogger logger, string theme, string directory, string reason);

    [LoggerMessage(EventId = 537, Level = LogLevel.Information, Message = "主题 {Theme} 有新版本 {Latest}（当前 {Current}，来源 {Source}）")]
    public static partial void ThemeUpdateAvailable(ILogger logger, string theme, NuGet.Versioning.SemanticVersion current, NuGet.Versioning.SemanticVersion latest, string source);

    [LoggerMessage(EventId = 538, Level = LogLevel.Warning, Message = "删除主题 {Theme} 的数据失败：{Message}")]
    public static partial void ThemeEraseFailed(ILogger logger, string theme, string message);

    [LoggerMessage(EventId = 539, Level = LogLevel.Error, Message = "主题 {Theme} 的 current 指针换不回 {Previous}（{Message}）：仍指着构建失败的新版本，共享存储已换回旧包，同步或手工改指针后才恢复")]
    public static partial void ThemePointerRestoreFailed(ILogger logger, string theme, string previous, string message);

    [LoggerMessage(EventId = 540, Level = LogLevel.Debug, Message = "写主题 {Theme} 的共享存储标记失败（同步不会按「存储里没有」删它）：{Message}")]
    public static partial void ThemeStoredMarkerFailed(ILogger logger, string theme, string message);
}
