using NodaTime;
using NodaTime.TimeZones;

namespace NetPress.Data;

/// <summary>站点日期统一使用随应用发布的 IANA 规则，避免宿主操作系统改变历史日期。</summary>
public static class SiteTime
{
    private static readonly Instant Minimum = Instant.FromDateTimeUtc(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc));
    private static readonly Instant Maximum = Instant.FromDateTimeUtc(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc));

    /// <summary>当前应用的时区数据版本，可用于缓存隔离。</summary>
    public static string Version => DateTimeZoneProviders.Tzdb.VersionId;

    /// <summary>将 IANA 或 Windows 时区名统一为 IANA 名称；未知值回退 UTC。</summary>
    /// <param name="id">站点设置的时区名。</param>
    /// <returns>有效 IANA 名称。</returns>
    public static string ZoneId(string? id) => Resolve(id).Id;

    /// <summary>取得站点本地钟面时间；越过 .NET 日期范围时钳制到范围端点。</summary>
    /// <param name="at">绝对时刻。</param>
    /// <param name="id">时区名。</param>
    /// <returns>Kind 为 Unspecified 的本地钟面时间。</returns>
    public static DateTime LocalClock(DateTimeOffset at, string? id)
    {
        var offset = Resolve(id).GetUtcOffset(Instant.FromDateTimeOffset(at)).ToTimeSpan();
        return new DateTime(Math.Clamp(at.UtcTicks + offset.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified);
    }

    /// <summary>取得精确偏移，保留历史上以秒表示的偏移。</summary>
    /// <param name="at">绝对时刻。</param>
    /// <param name="id">时区名。</param>
    /// <returns>UTC 偏移。</returns>
    public static TimeSpan UtcOffset(DateTimeOffset at, string? id) => Resolve(id).GetUtcOffset(Instant.FromDateTimeOffset(at)).ToTimeSpan();

    /// <summary>取得 IANA 时段缩写。</summary>
    /// <param name="at">绝对时刻。</param>
    /// <param name="id">时区名。</param>
    /// <returns>例如 CST、EDT 或 LMT。</returns>
    public static string Abbreviation(DateTimeOffset at, string? id) => Resolve(id).GetZoneInterval(Instant.FromDateTimeOffset(at)).Name;

    /// <summary>判断指定时刻是否使用夏令时。</summary>
    /// <param name="at">绝对时刻。</param>
    /// <param name="id">时区名。</param>
    /// <returns>存在非零夏令时调整时为 true。</returns>
    public static bool IsDaylightSaving(DateTimeOffset at, string? id) => Resolve(id).GetZoneInterval(Instant.FromDateTimeOffset(at)).Savings != Offset.Zero;

    /// <summary>适配 .NET 显示接口，保留本地钟面；偏移按分钟和正负十四小时范围归一，时刻计算应使用原始输入。</summary>
    /// <param name="at">绝对时刻。</param>
    /// <param name="id">时区名。</param>
    /// <returns>用于显示的带偏移日期。</returns>
    public static DateTimeOffset DisplayTime(DateTimeOffset at, string? id)
    {
        var offset = UtcOffset(at, id);
        var minutes = TimeSpan.FromMinutes(Math.Clamp((long)offset.TotalMinutes, -840, 840));
        return new DateTimeOffset(LocalClock(at, id), minutes);
    }

    /// <summary>取得本地日期第一个有效时刻；重复午夜取较早时刻，整天跳过则取下一有效日期。</summary>
    /// <param name="date">本地日期。</param>
    /// <param name="id">时区名。</param>
    /// <returns>钳制到 .NET 范围的 UTC 日期时间。</returns>
    public static DateTime StartUtc(DateOnly date, string? id)
    {
        var zone = Resolve(id);
        var local = new LocalDate(date.Year, date.Month, date.Day);
        while (true)
        {
            try
            {
                var instant = zone.AtStartOfDay(local).ToInstant();
                return instant < Minimum ? Minimum.ToDateTimeUtc() : instant > Maximum ? Maximum.ToDateTimeUtc() : instant.ToDateTimeUtc();
            }
            catch (SkippedTimeException)
            {
                local = local.PlusDays(1);
            }
        }
    }

    private static DateTimeZone Resolve(string? id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            if (DateTimeZoneProviders.Tzdb.GetZoneOrNull(id) is { } zone)
                return zone;
            if (TzdbDateTimeZoneSource.Default.WindowsMapping.PrimaryMapping.TryGetValue(id, out var mapped))
                return DateTimeZoneProviders.Tzdb[mapped];
        }
        return DateTimeZone.Utc;
    }
}
