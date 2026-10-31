using System.Globalization;
using NetPress.Localization;

namespace NetPress.Admin.Services;

/// <summary>编辑页与修订页里照 WordPress 写的几种时间（站点时区）：格式串与单位都走翻译，换语言时译者给出该语言的写法。</summary>
public static class ContentDates
{
    /// <summary>「最后编辑于」那种（WordPress 的 F j, Y + g:i a → 「Y年n月j日」「ag:i」）：<c>2026年10月25日 下午5:20</c>。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="local">站点时区的时刻。</param>
    /// <returns>文字。</returns>
    public static string LastEdited(ITranslator translator, DateTimeOffset local)
    {
        ArgumentNullException.ThrowIfNull(translator);
        return local.ToString(translator["yyyy年M月d日 "], CultureInfo.InvariantCulture)
            + (local.Hour < 12 ? translator["上午"] : translator["下午"])
            + Hour12(local).ToString(CultureInfo.InvariantCulture)
            + local.ToString(":mm", CultureInfo.InvariantCulture);
    }

    /// <summary>修订的日期（WordPress 的 revision date format「Y年n月j日 H:i:s」）：<c>2026年10月25日 17:20:36</c>。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="local">站点时区的时刻。</param>
    /// <returns>文字。</returns>
    public static string Revision(ITranslator translator, DateTimeOffset local)
    {
        ArgumentNullException.ThrowIfNull(translator);
        return local.ToString(translator["yyyy年M月d日 HH:mm:ss"], CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 多久以前（WordPress human_time_diff：不到 1 分钟按秒，然后分、小时、天、周、月、年，中文是「4 分」「3 小时」）；
    /// 调用方再接「前」。
    /// </summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="from">较早的时刻。</param>
    /// <param name="to">现在。</param>
    /// <returns>文字。</returns>
    public static string Diff(ITranslator translator, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(translator);
        var seconds = Math.Abs((to - from).TotalSeconds);
        return seconds switch
        {
            < 60 => Of(seconds, translator.TranslatePlural("{0} 秒", "{0} 秒", Count(seconds))),
            < 3600 => Of(seconds / 60, translator.TranslatePlural("{0} 分", "{0} 分", Count(seconds / 60))),
            < 86400 => Of(seconds / 3600, translator.TranslatePlural("{0} 小时", "{0} 小时", Count(seconds / 3600))),
            < 604800 => Of(seconds / 86400, translator.TranslatePlural("{0} 天", "{0} 天", Count(seconds / 86400))),
            < 2592000 => Of(seconds / 604800, translator.TranslatePlural("{0} 周", "{0} 周", Count(seconds / 604800))),
            < 31536000 => Of(seconds / 2592000, translator.TranslatePlural("{0} 月", "{0} 月", Count(seconds / 2592000))),
            _ => Of(seconds / 31536000, translator.TranslatePlural("{0} 年", "{0} 年", Count(seconds / 31536000))),
        };
    }

    private static int Count(double value) => Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero));

    private static string Of(double value, string format) => string.Format(CultureInfo.InvariantCulture, format, Count(value));

    private static int Hour12(DateTimeOffset local) => local.Hour % 12 == 0 ? 12 : local.Hour % 12;
}
