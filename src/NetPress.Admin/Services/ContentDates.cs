using System.Globalization;

namespace NetPress.Admin.Services;

/// <summary>编辑页与修订页里照 WordPress 简体中文写的几种时间（站点时区）。</summary>
public static class ContentDates
{
    /// <summary>「最后编辑于」那种（WordPress 的 F j, Y + g:i a → 「Y年n月j日」「ag:i」）：<c>2026年10月25日 下午5:20</c>。</summary>
    /// <param name="local">站点时区的时刻。</param>
    /// <returns>文字。</returns>
    public static string LastEdited(DateTimeOffset local) =>
        local.ToString("yyyy年M月d日 ", CultureInfo.InvariantCulture) + (local.Hour < 12 ? "上午" : "下午") + Hour12(local).ToString(CultureInfo.InvariantCulture) + local.ToString(":mm", CultureInfo.InvariantCulture);

    /// <summary>修订的日期（WordPress 的 revision date format「Y年n月j日 H:i:s」）：<c>2026年10月25日 17:20:36</c>。</summary>
    /// <param name="local">站点时区的时刻。</param>
    /// <returns>文字。</returns>
    public static string Revision(DateTimeOffset local) => local.ToString("yyyy年M月d日 HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// 多久以前（WordPress human_time_diff：不到 1 分钟按秒，然后分、小时、天、周、月、年，中文是「4 分」「3 小时」）；
    /// 调用方再接「前」。
    /// </summary>
    /// <param name="from">较早的时刻。</param>
    /// <param name="to">现在。</param>
    /// <returns>文字。</returns>
    public static string Diff(DateTimeOffset from, DateTimeOffset to)
    {
        var seconds = Math.Abs((to - from).TotalSeconds);
        static string Of(double value, string unit) => Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + " " + unit;
        return seconds switch
        {
            < 60 => Of(seconds, "秒"),
            < 3600 => Of(seconds / 60, "分"),
            < 86400 => Of(seconds / 3600, "小时"),
            < 604800 => Of(seconds / 86400, "天"),
            < 2592000 => Of(seconds / 604800, "周"),
            < 31536000 => Of(seconds / 2592000, "月"),
            _ => Of(seconds / 31536000, "年"),
        };
    }

    private static int Hour12(DateTimeOffset local) => local.Hour % 12 == 0 ? 12 : local.Hour % 12;
}
