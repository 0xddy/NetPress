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
