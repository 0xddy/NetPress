using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>主题程序集与预览的日志。</summary>
internal static partial class ThemingLog
{
    [LoggerMessage(EventId = 510, Level = LogLevel.Information, Message = "主题 {Theme} 的程序集已加载：{Path}，入口 {Entry}")]
    public static partial void ThemeAssemblyLoaded(ILogger logger, string theme, string path, string entry);

    [LoggerMessage(EventId = 511, Level = LogLevel.Information, Message = "主题 {Theme} 已配置（{Entry}）")]
    public static partial void ThemeConfigured(ILogger logger, string theme, string entry);

    [LoggerMessage(EventId = 512, Level = LogLevel.Information, Message = "用户 {UserId} 开始预览主题 {Theme}")]
    public static partial void PreviewStarted(ILogger logger, string theme, long userId);

    [LoggerMessage(EventId = 513, Level = LogLevel.Debug, Message = "预览 cookie 被忽略并删除：{Reason}")]
    public static partial void PreviewRejected(ILogger logger, string reason);

    [LoggerMessage(EventId = 514, Level = LogLevel.Warning, Message = "主题 {Theme} 的预览 Shell 构建失败：{Message}")]
    public static partial void PreviewBuildFailed(ILogger logger, string theme, string message);
}
