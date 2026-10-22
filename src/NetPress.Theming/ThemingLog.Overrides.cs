using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>模板覆盖与标签的日志。</summary>
internal static partial class ThemingLog
{
    [LoggerMessage(EventId = 480, Level = LogLevel.Information, Message = "主题 {Theme} 的模板覆盖 {Path} 已保存，模板缓存已失效")]
    public static partial void TemplateOverrideSaved(ILogger logger, string theme, string path);

    [LoggerMessage(EventId = 481, Level = LogLevel.Information, Message = "主题 {Theme} 的模板覆盖 {Path} 已删除")]
    public static partial void TemplateOverrideDeleted(ILogger logger, string theme, string path);

    [LoggerMessage(EventId = 482, Level = LogLevel.Warning, Message = "模板里的 {Tag} 标签出错：{Reason}")]
    public static partial void TagFailed(ILogger logger, string tag, string reason);
}
