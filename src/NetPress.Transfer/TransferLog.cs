using Microsoft.Extensions.Logging;

namespace NetPress.Transfer;

/// <summary>导入导出子系统的日志。</summary>
internal static partial class TransferLog
{
    [LoggerMessage(EventId = 900, Level = LogLevel.Information, Message = "WXR 导出完成：{Count} 条内容（范围 {Content}）")]
    public static partial void Exported(ILogger logger, int count, string content);

    [LoggerMessage(EventId = 901, Level = LogLevel.Information, Message = "WXR 导入完成：内容 {Contents}、媒体 {Media}、评论 {Comments}、术语 {Terms}、用户 {Users}；跳过 {Skipped}，问题 {Problems} 条")]
    public static partial void Imported(ILogger logger, int contents, int media, int comments, int terms, int users, int skipped, int problems);

    [LoggerMessage(EventId = 902, Level = LogLevel.Warning, Message = "WXR 导入：{Problem}")]
    public static partial void Problem(ILogger logger, string problem);

    [LoggerMessage(EventId = 903, Level = LogLevel.Warning, Message = "下载附件 {Url} 失败")]
    public static partial void FetchFailed(ILogger logger, Exception exception, Uri url);

    [LoggerMessage(EventId = 904, Level = LogLevel.Debug, Message = "附件 {Url} 已下载并存为媒体 {Id}")]
    public static partial void Fetched(ILogger logger, Uri url, long id);

    [LoggerMessage(EventId = 905, Level = LogLevel.Warning, Message = "正文转区块树失败，整段按经典 HTML 保留：{Title}")]
    public static partial void ConvertFailed(ILogger logger, Exception exception, string title);
}
