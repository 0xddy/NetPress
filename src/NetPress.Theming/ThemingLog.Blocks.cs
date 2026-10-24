using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>区块模板渲染的日志。</summary>
internal static partial class ThemingLog
{
    [LoggerMessage(EventId = 520, Level = LogLevel.Warning, Message = "区块 {Block} 的 Liquid 模板找不到（主题的 blocks/{Path} 与定义里的模板都没有），这一块不输出")]
    public static partial void BlockTemplateMissing(ILogger logger, string block, string path);

    [LoggerMessage(EventId = 521, Level = LogLevel.Error, Message = "区块 {Block} 的 Liquid 模板 {Path} 无法解析：{Message}")]
    public static partial void BlockTemplateUnparsable(ILogger logger, string block, string path, string message);

    [LoggerMessage(EventId = 522, Level = LogLevel.Error, Message = "渲染区块 {Block} 的 Liquid 模板 {Path} 时出错，这一块不输出")]
    public static partial void BlockTemplateFailed(ILogger logger, string block, string path, Exception exception);
}
