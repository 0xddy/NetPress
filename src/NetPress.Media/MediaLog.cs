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

    [LoggerMessage(EventId = 504, Level = LogLevel.Debug, Message = "媒体 {Path} 生成了 {Count} 档派生尺寸")]
    public static partial void Derived(ILogger logger, string path, int count);

    [LoggerMessage(EventId = 505, Level = LogLevel.Warning, Message = "生成 {Path} 的派生尺寸失败，只留原图")]
    public static partial void DeriveFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 506, Level = LogLevel.Warning, Message = "重做派生尺寸：媒体 {Id} 的原件 {Path} 不在存储里")]
    public static partial void OriginalMissing(ILogger logger, long id, string path);

    [LoggerMessage(EventId = 507, Level = LogLevel.Warning, Message = "解码 {MimeType} 失败，不生成派生尺寸")]
    public static partial void DecodeFailed(ILogger logger, string mimeType);

    [LoggerMessage(EventId = 508, Level = LogLevel.Warning, Message = "编码 {Size} 档（{MimeType}）失败，跳过这一档")]
    public static partial void EncodeFailed(ILogger logger, string size, string mimeType);

    [LoggerMessage(EventId = 509, Level = LogLevel.Information, Message = "媒体 {Id} 已编辑：{Path}（{Target}）")]
    public static partial void Edited(ILogger logger, long id, string path, ImageEditTarget target);

    [LoggerMessage(EventId = 510, Level = LogLevel.Information, Message = "媒体 {Id} 已还原原始图片：{Path}")]
    public static partial void Restored(ILogger logger, long id, string path);

    [LoggerMessage(EventId = 511, Level = LogLevel.Debug, Message = "媒体 {Id} 的「上传至」改为 {ContentId}")]
    public static partial void Attached(ILogger logger, long id, long? contentId);

    [LoggerMessage(EventId = 512, Level = LogLevel.Warning, Message = "编辑 {MimeType} 失败：{Reason}")]
    public static partial void TransformFailed(ILogger logger, string mimeType, string reason);

    [LoggerMessage(EventId = 513, Level = LogLevel.Warning, Message = "提取音频 {Name} 的封面失败，保留音频原件")]
    public static partial void ArtworkFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(EventId = 514, Level = LogLevel.Warning, Message = "生成 {Path} 的动画伴生文件失败，保留原 GIF")]
    public static partial void AnimationFailed(ILogger logger, Exception exception, string path);
}
