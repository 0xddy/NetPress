namespace NetPress.Routing;

/// <summary>日期归档的范围：某年、某年某月或某年某月某日（按站点时区；相当于 WordPress 的 <c>is_year()</c> / <c>is_month()</c> / <c>is_day()</c>）。</summary>
/// <param name="Year">年。</param>
/// <param name="Month">月，1–12；只按年时为 <see langword="null"/>。</param>
/// <param name="Day">日，1–31；只按年或月时为 <see langword="null"/>。</param>
public readonly record struct DateArchive(int Year, int? Month = null, int? Day = null)
{
    /// <summary>是不是某一年的归档。</summary>
    public bool IsYear => Month is null;

    /// <summary>是不是某一月的归档。</summary>
    public bool IsMonth => Month is not null && Day is null;

    /// <summary>是不是某一天的归档。</summary>
    public bool IsDay => Day is not null;

    /// <summary>范围的第一天（本地日期）。</summary>
    public DateOnly Start => new(Year, Month ?? 1, Day ?? 1);

    /// <summary>范围之后的第一天（本地日期，不含）。</summary>
    public DateOnly End => Day is not null ? Start.AddDays(1) : Month is not null ? Start.AddMonths(1) : Start.AddYears(1);

    /// <summary>按 WordPress 的 MySQL 周号规则计算周号；使用日历年，结果为 0–53，不是 ISO 周年。</summary>
    /// <param name="date">本地日期。</param>
    /// <param name="weekStart">站点的一周起始日。</param>
    /// <returns>原生归档所用周号；平移越过数据库最小日期时为 null。</returns>
    public static int? WeekNumberFor(DateOnly date, DayOfWeek weekStart)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)weekStart, 6U);
        var day = date.DayNumber;
        if (weekStart == DayOfWeek.Monday)
        {
            var january4 = new DateOnly(date.Year, 1, 4);
            var first = january4.DayNumber - ((int)january4.DayOfWeek + 6) % 7;
            return day < first ? 0 : (day - first) / 7 + 1;
        }
        // 周二到周六按原生 DATE_SUB(date, INTERVAL start DAY) 再取 Sunday 模式。
        day -= (int)weekStart;
        if (day < DateOnly.MinValue.DayNumber)
            return null;
        var year = date.Year;
        if (day < new DateOnly(year, 1, 1).DayNumber)
            year--;
        var january1 = new DateOnly(year, 1, 1).DayNumber;
        var weekday = ((january1 + 1) % 7 + 7) % 7;
        var firstSunday = january1 + (7 - weekday) % 7;
        return day < firstSunday ? 0 : (day - firstSunday) / 7 + 1;
    }

    /// <summary>返回日历年内匹配原生周号的全部日期；平移跨年时可能有两段，不能当成 ISO 连续周。</summary>
    /// <param name="year">日历年，1–9999。</param>
    /// <param name="week">原生周号，0–53。</param>
    /// <param name="weekStart">站点的一周起始日。</param>
    /// <returns>日期升序列表；该年没有这一周号时为空。</returns>
    public static IReadOnlyList<DateOnly> WeekDays(int year, int week, DayOfWeek weekStart)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(year, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, 9999);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)week, 53U);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)weekStart, 6U);
        var start = new DateOnly(year, 1, 1);
        var result = new List<DateOnly>();
        for (var i = 0; i < (DateTime.IsLeapYear(year) ? 366 : 365); i++)
        {
            var date = start.AddDays(i);
            if (WeekNumberFor(date, weekStart) == week)
                result.Add(date);
        }
        return result;
    }

    /// <summary>年月日是不是一个真实存在的日期（2 月 30 日、13 月之类不算）。</summary>
    /// <param name="year">年。</param>
    /// <param name="month">月。</param>
    /// <param name="day">日。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValid(int year, int? month, int? day)
    {
        if (year is < 1 or > 9999 || (month is null && day is not null))
        {
            return false;
        }

        if (month is { } m && (m is < 1 or > 12))
        {
            return false;
        }

        return day is not { } d || (d >= 1 && d <= DateTime.DaysInMonth(year, month!.Value));
    }
}
