using Microsoft.Extensions.Logging;

namespace NetPress.Jobs;

/// <summary>任务子系统的日志。</summary>
internal static partial class JobLog
{
    [LoggerMessage(EventId = 600, Level = LogLevel.Information, Message = "任务工作者已启动，每 {Interval} 轮询一次")]
    public static partial void WorkerStarted(ILogger logger, TimeSpan interval);

    [LoggerMessage(EventId = 601, Level = LogLevel.Information, Message = "任务工作者已停止")]
    public static partial void WorkerStopped(ILogger logger);

    [LoggerMessage(EventId = 602, Level = LogLevel.Error, Message = "任务工作者本轮出错，下轮继续")]
    public static partial void WorkerTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 610, Level = LogLevel.Debug, Message = "周期任务 {Type} 的 {Due} 时点已入队")]
    public static partial void Scheduled(ILogger logger, string type, DateTime due);

    [LoggerMessage(EventId = 611, Level = LogLevel.Warning, Message = "回收了 {Count} 个租约到期的任务")]
    public static partial void LeasesReclaimed(ILogger logger, int count);

    [LoggerMessage(EventId = 620, Level = LogLevel.Debug, Message = "任务 {Id}（{Type}）开始，第 {Attempt} 次")]
    public static partial void Started(ILogger logger, long id, string type, int attempt);

    [LoggerMessage(EventId = 621, Level = LogLevel.Information, Message = "任务 {Id}（{Type}）成功，用时 {Elapsed:F0} ms")]
    public static partial void Succeeded(ILogger logger, long id, string type, double elapsed);

    [LoggerMessage(EventId = 622, Level = LogLevel.Warning, Message = "任务 {Id}（{Type}）第 {Attempt} 次失败，{RetryAt} 重试")]
    public static partial void Failed(ILogger logger, Exception exception, long id, string type, int attempt, DateTime retryAt);

    [LoggerMessage(EventId = 623, Level = LogLevel.Error, Message = "任务 {Id}（{Type}）{Attempt} 次都失败，进死信")]
    public static partial void Dead(ILogger logger, Exception exception, long id, string type, int attempt);

    [LoggerMessage(EventId = 630, Level = LogLevel.Information, Message = "定时发布了 {Count} 条内容")]
    public static partial void Published(ILogger logger, int count);

    [LoggerMessage(EventId = 631, Level = LogLevel.Warning, Message = "定时发布内容 {Id} 被否决：{Reasons}")]
    public static partial void PublishVetoed(ILogger logger, long id, string reasons);

    [LoggerMessage(EventId = 632, Level = LogLevel.Information, Message = "清理了回收站里的 {Count} 条内容")]
    public static partial void TrashCleaned(ILogger logger, int count);

    [LoggerMessage(EventId = 633, Level = LogLevel.Information, Message = "已回填内容类型 {Type} 的字段索引，共 {Count} 条")]
    public static partial void Reindexed(ILogger logger, string type, int count);

    [LoggerMessage(EventId = 635, Level = LogLevel.Information, Message = "已回填分类法 {Taxonomy} 的术语字段索引，共 {Count} 条")]
    public static partial void TermReindexed(ILogger logger, string taxonomy, int count);

    [LoggerMessage(EventId = 634, Level = LogLevel.Information, Message = "清理了 {Count} 条过期的任务历史记录")]
    public static partial void JobsPruned(ILogger logger, int count);
}
