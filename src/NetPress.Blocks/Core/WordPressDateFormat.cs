using System.Globalization;
using System.Text;
using NetPress.Data;

namespace NetPress.Blocks;

/// <summary>按 WordPress 的 PHP 日期格式字符逐字格式化，避免与 .NET 日期格式混淆。</summary>
internal static class WordPressDateFormat
{
    /// <summary>将指定时刻转换到站点时区，再应用 WordPress 日期格式及区域性。</summary>
    internal static string Format(DateTimeOffset at, string zone, CultureInfo culture, string format)
    {
        var date = SiteTime.LocalClock(at, zone);
        var offset = SiteTime.UtcOffset(at, zone);
        var chinese = culture.Name is "zh" or "zh-CN" or "zh-SG" or "zh-Hans";
        var result = new StringBuilder(format.Length);
        for (var index = 0; index < format.Length; index++)
        {
            var token = format[index];
            if (token == '\\')
            {
                // 转义只作用于下一个字符；末尾反斜杠保留为普通文字。
                result.Append(index + 1 < format.Length ? format[++index] : '\\');
                continue;
            }

            result.Append(token switch
            {
                'd' => Number(date.Day, "00"),
                'D' => culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek),
                'j' => Number(date.Day),
                'l' => culture.DateTimeFormat.GetDayName(date.DayOfWeek),
                'N' => Number(date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek),
                'S' => OrdinalSuffix(date.Day),
                'w' => Number((int)date.DayOfWeek),
                'z' => Number(date.DayOfYear - 1),
                'W' => Number(ISOWeek.GetWeekOfYear(date), "00"),
                // WordPress 简体中文语言包的完整、缩写月份均使用「数字 空格 月」。
                'F' => chinese ? Number(date.Month) + " " + culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month)[^1] : culture.DateTimeFormat.GetMonthName(date.Month),
                'm' => Number(date.Month, "00"),
                'M' => chinese ? Number(date.Month) + " " + culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month)[^1] : culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month),
                'n' => Number(date.Month),
                't' => Number(DateTime.DaysInMonth(date.Year, date.Month)),
                'L' => DateTime.IsLeapYear(date.Year) ? "1" : "0",
                'o' => Number(ISOWeek.GetYear(date), "0000"),
                'X' => "+" + Number(date.Year, "0000"),
                'x' or 'Y' => Number(date.Year, "0000"),
                'y' => Number(date.Year % 100, "00"),
                'a' => Meridiem(date.Hour, culture).ToLower(culture),
                'A' => Meridiem(date.Hour, culture).ToUpper(culture),
                'B' => Number((int)(((at.ToUnixTimeSeconds() % 86400 + 90000) % 86400) / 86.4), "000"),
                'g' => Number(date.Hour % 12 == 0 ? 12 : date.Hour % 12),
                'G' => Number(date.Hour),
                'h' => Number(date.Hour % 12 == 0 ? 12 : date.Hour % 12, "00"),
                'H' => Number(date.Hour, "00"),
                'i' => Number(date.Minute, "00"),
                's' => Number(date.Second, "00"),
                // wp_date 接受整数 Unix 秒，与 PHP date 一样不携带亚秒精度。
                'u' => "000000",
                'v' => "000",
                'e' => SiteTime.ZoneId(zone),
                'I' => SiteTime.IsDaylightSaving(at, zone) ? "1" : "0",
                'O' => Offset(offset, false),
                'P' => Offset(offset, true),
                'p' => offset == TimeSpan.Zero ? "Z" : Offset(offset, true),
                'T' => SiteTime.Abbreviation(at, zone),
                'Z' => Number((int)offset.TotalSeconds),
                'c' => Format(at, zone, CultureInfo.InvariantCulture, "Y-m-d\\TH:i:sP"),
                // wp_date 展开 r 后再翻译其中的星期、月份，与 PHP 的英文 RFC 格式不同。
                'r' => Format(at, zone, culture, "D, d M Y H:i:s O"),
                'U' => at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                _ => token.ToString()
            });
        }

        return result.ToString();
    }

    private static string Number(int value, string format = "0") => value.ToString(format, CultureInfo.InvariantCulture);

    private static string OrdinalSuffix(int day) => day % 100 is >= 11 and <= 13 ? "th" : (day % 10) switch
    {
        1 => "st",
        2 => "nd",
        3 => "rd",
        _ => "th"
    };

    private static string Meridiem(int hour, CultureInfo culture)
    {
        var value = hour < 12 ? culture.DateTimeFormat.AMDesignator : culture.DateTimeFormat.PMDesignator;
        return value.Length > 0 ? value : hour < 12 ? "AM" : "PM";
    }

    private static string Offset(TimeSpan offset, bool colon)
    {
        var absolute = offset.Duration();
        return (offset < TimeSpan.Zero ? "-" : "+") + Number(absolute.Hours, "00")
            + (colon ? ":" : "") + Number(absolute.Minutes, "00");
    }

}
