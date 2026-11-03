using System.Globalization;
using System.Text;

namespace NetPress.Blocks;

/// <summary>按 WordPress 的 PHP 日期格式字符逐字格式化，避免与 .NET 日期格式混淆。</summary>
internal static class WordPressDateFormat
{
    /// <summary>将指定时刻转换到站点时区，再应用 WordPress 日期格式及区域性。</summary>
    internal static string Format(DateTimeOffset at, TimeZoneInfo zone, CultureInfo culture, string format)
    {
        var date = TimeZoneInfo.ConvertTime(at, zone);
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
                'W' => Number(ISOWeek.GetWeekOfYear(date.DateTime), "00"),
                // WordPress 简体中文语言包的完整、缩写月份均使用「数字 空格 月」。
                'F' => chinese ? Number(date.Month) + " " + culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month)[^1] : culture.DateTimeFormat.GetMonthName(date.Month),
                'm' => Number(date.Month, "00"),
                'M' => chinese ? Number(date.Month) + " " + culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month)[^1] : culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month),
                'n' => Number(date.Month),
                't' => Number(DateTime.DaysInMonth(date.Year, date.Month)),
                'L' => DateTime.IsLeapYear(date.Year) ? "1" : "0",
                'o' => Number(ISOWeek.GetYear(date.DateTime), "0000"),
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
                'e' => ZoneIdentifier(zone),
                'I' => zone.IsDaylightSavingTime(date) ? "1" : "0",
                'O' => Offset(date.Offset, false),
                'P' => Offset(date.Offset, true),
                'p' => date.Offset == TimeSpan.Zero ? "Z" : Offset(date.Offset, true),
                'T' => ZoneAbbreviation(zone, date),
                'Z' => Number((int)date.Offset.TotalSeconds),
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

    private static string ZoneIdentifier(TimeZoneInfo zone) =>
        zone.Id == "UTC" ? "UTC" : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;

    private static string ZoneAbbreviation(TimeZoneInfo zone, DateTimeOffset date)
    {
        var identifier = ZoneIdentifier(zone);
        var daylight = zone.IsDaylightSavingTime(date);
        // TimeZoneInfo 不提供 IANA 缩写；常见区域显式映射，其他区域使用明确的 GMT 偏移。
        return identifier switch
        {
            "UTC" or "Etc/UTC" => "UTC",
            "GMT" or "Etc/GMT" => "GMT",
            "Asia/Shanghai" or "Asia/Chongqing" or "Asia/Chungking" or "Asia/Harbin" or "PRC" or "Asia/Taipei" => daylight ? "CDT" : "CST",
            "Asia/Hong_Kong" or "Hongkong" => daylight ? "HKST" : "HKT",
            "Asia/Tokyo" or "Japan" => "JST",
            "Asia/Seoul" or "ROK" => "KST",
            "Asia/Kolkata" or "Asia/Calcutta" => "IST",
            "Asia/Jerusalem" => daylight ? "IDT" : "IST",
            "Europe/London" or "Europe/Belfast" or "GB" or "GB-Eire" => daylight ? "BST" : "GMT",
            "Europe/Dublin" => date.Offset == TimeSpan.Zero ? "GMT" : "IST",
            "Europe/Paris" or "Europe/Berlin" or "Europe/Rome" or "Europe/Madrid" or "Europe/Warsaw" or "Europe/Prague" or "Europe/Amsterdam" or "Europe/Brussels" or "Europe/Budapest" or "Europe/Zurich" => daylight ? "CEST" : "CET",
            "Europe/Athens" or "Europe/Helsinki" or "Europe/Bucharest" or "Europe/Kyiv" or "Europe/Kiev" or "Europe/Sofia" => daylight ? "EEST" : "EET",
            "Europe/Lisbon" => daylight ? "WEST" : "WET",
            "Europe/Moscow" => "MSK",
            "America/New_York" or "America/Toronto" or "US/Eastern" => daylight ? "EDT" : "EST",
            "America/Chicago" or "America/Winnipeg" or "US/Central" => daylight ? "CDT" : "CST",
            "America/Denver" or "America/Edmonton" or "US/Mountain" => daylight ? "MDT" : "MST",
            "America/Phoenix" or "US/Arizona" => "MST",
            "America/Los_Angeles" or "America/Vancouver" or "US/Pacific" => daylight ? "PDT" : "PST",
            "America/Anchorage" or "US/Alaska" => daylight ? "AKDT" : "AKST",
            "America/Halifax" => daylight ? "ADT" : "AST",
            "America/St_Johns" => daylight ? "NDT" : "NST",
            "Pacific/Honolulu" or "US/Hawaii" => "HST",
            "Pacific/Auckland" or "NZ" => daylight ? "NZDT" : "NZST",
            "Australia/Sydney" or "Australia/Melbourne" or "Australia/Hobart" => daylight ? "AEDT" : "AEST",
            "Australia/Brisbane" => "AEST",
            "Australia/Adelaide" => daylight ? "ACDT" : "ACST",
            "Australia/Darwin" => "ACST",
            "Australia/Perth" => "AWST",
            _ => "GMT" + Offset(date.Offset, false)
        };
    }
}
