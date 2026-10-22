using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>主题子系统的日志。</summary>
internal static partial class ThemingLog
{
    [LoggerMessage(EventId = 500, Level = LogLevel.Information, Message = "主题已加载：{Chain}（{Layers} 层模板查找）")]
    public static partial void ThemeLoaded(ILogger logger, string chain, int layers);

    [LoggerMessage(EventId = 501, Level = LogLevel.Error, Message = "主题 {Theme} 不存在或清单不合法，只用核心兜底模板：{Message}")]
    public static partial void ThemeMissing(ILogger logger, string theme, string message);

    [LoggerMessage(EventId = 502, Level = LogLevel.Error, Message = "渲染 {Path} 时模板出错")]
    public static partial void TemplateFailed(ILogger logger, string path, Exception exception);
}
