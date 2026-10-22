using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.Shells;

/// <summary>预览 Shell 的日志。</summary>
internal static partial class ShellLog
{
    [LoggerMessage(EventId = 230, Level = LogLevel.Information, Message = "主题 {Theme} 的预览 Shell 已构建（站点描述版本 {Version}，{Milliseconds:F0} ms）")]
    public static partial void PreviewBuilt(ILogger logger, string theme, long version, double milliseconds);

    [LoggerMessage(EventId = 231, Level = LogLevel.Information, Message = "丢弃 {Count} 个预览 Shell")]
    public static partial void PreviewsDropped(ILogger logger, int count);
}
