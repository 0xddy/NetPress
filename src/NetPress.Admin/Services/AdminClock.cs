using System.Globalization;
using NetPress.Sites;

namespace NetPress.Admin.Services;

/// <summary>后台显示时间：一律换算到站点时区；列表里用「今天 17:01 / 昨天 16:05 / 10-21 22:40 / 2025-03-01」的短写法，悬停给完整时间与偏移。请求作用域。</summary>
public sealed class AdminClock(TimeProvider time, ISiteInfo site)
{
    private TimeZoneInfo? _zone;

    /// <summary>站点时区。</summary>
    public TimeZoneInfo Zone => _zone ??= Resolve(site.Current.TimeZone);

    /// <summary>
    /// 表单里站点时区的本地时间写法：原生 <c>datetime-local</c> 交上来的 <c>yyyy-MM-ddTHH:mm</c>，
    /// 与 npui 日期选择器显示并提交的 <c>yyyy-MM-dd HH:mm</c>（各自可带秒）。
    /// </summary>
    public static readonly string[] LocalFormats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"];

    /// <summary>站点时区现在相对 UTC 的偏移（分钟）：后台页面放在 <c>&lt;meta name="np-utc-offset"&gt;</c> 里给日期选择器算「现在」。</summary>
    public int OffsetMinutes => (int)Zone.GetUtcOffset(time.GetUtcNow()).TotalMinutes;

    /// <summary>站点时区里的现在。</summary>
    public DateTimeOffset Now => TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone);

    /// <summary>换算到站点时区。</summary>
    /// <param name="value">任意偏移的时间。</param>
    /// <returns>站点时区的时间。</returns>
    public DateTimeOffset Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, Zone);

    /// <summary>短写法：今天 / 昨天只写时刻，今年写月-日 时刻，更早写完整日期。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Brief(DateTimeOffset value)
    {
        var local = Local(value);
        var now = Now;
        var days = (now.Date - local.Date).Days;
        return days switch
        {
            0 => "今天 " + local.ToString("HH:mm", CultureInfo.InvariantCulture),
            1 => "昨天 " + local.ToString("HH:mm", CultureInfo.InvariantCulture),
            _ when local.Year == now.Year => local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
            _ => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>列表里的写法（WordPress 中文的「Y-m-d ag:i」）：<c>2026-10-25 下午1:57</c>。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Listed(DateTimeOffset value)
    {
        var local = Local(value);
        var hour = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        return local.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture) + (local.Hour < 12 ? "上午" : "下午") + hour.ToString(CultureInfo.InvariantCulture) + local.ToString(":mm", CultureInfo.InvariantCulture);
    }

    /// <summary>完整写法（悬停提示）：<c>2026-10-23 17:01 (UTC+08:00)</c>。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string Full(DateTimeOffset value)
    {
        var local = Local(value);
        var offset = local.Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + $" (UTC{sign}{offset:hh\\:mm})";
    }

    private static TimeZoneInfo Resolve(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
