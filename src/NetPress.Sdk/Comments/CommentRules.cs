using NetPress.Contents;
using NetPress.Settings;

namespace NetPress.Comments;

/// <summary>评论提交、主题呈现与动态块共用的期限规则。</summary>
public static class CommentRules
{
    /// <summary>评论提交、视图与区块共用的有效显示层数，关闭嵌套时为 1。</summary>
    public static int ThreadDepth(DiscussionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Threaded ? Math.Clamp(settings.ThreadDepth, 1, 10) : 1;
    }

    /// <summary>发布时间已超过自动关闭天数；恰好到期仍开放，0 或负数表示不按期限关闭。</summary>
    /// <param name="content">当前内容。</param>
    /// <param name="autoCloseDays">自动关闭的天数。</param>
    /// <param name="timeProvider">提供本次判断时间的时钟。</param>
    /// <returns>是否已按期限关闭。</returns>
    public static bool IsAutoClosed(Content content, int autoCloseDays, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return autoCloseDays > 0 && content.PublishedAt is { } published &&
            (decimal)(timeProvider.GetUtcNow() - published).Ticks > (decimal)autoCloseDays * TimeSpan.TicksPerDay;
    }
}
