using Microsoft.Extensions.Logging;

namespace NetPress.Media;

/// <summary>媒体子系统的日志。</summary>
internal static partial class MediaLog
{
    [LoggerMessage(EventId = 500, Level = LogLevel.Information, Message = "媒体 {Id} 已上传：{Path}（{MimeType}，{Size} 字节）")]
    public static partial void Uploaded(ILogger logger, long id, string path, string mimeType, long size);

    [LoggerMessage(EventId = 501, Level = LogLevel.Debug, Message = "上传被拒绝：{FileName}——{Reason}")]
    public static partial void Rejected(ILogger logger, string fileName, string reason);

    [LoggerMessage(EventId = 502, Level = LogLevel.Information, Message = "媒体 {Id} 已删除：{Path}")]
    public static partial void Deleted(ILogger logger, long id, string path);

    [LoggerMessage(EventId = 503, Level = LogLevel.Warning, Message = "删除媒体文件 {Path} 失败，已跳过")]
    public static partial void DeleteFileFailed(ILogger logger, Exception exception, string path);
}
