namespace NetPress.Data.Entities;

/// <summary>应用时区库的不可变偏移区间；MySQL 原生时区转换不能覆盖历史与 .NET 日期全范围。</summary>
public sealed class TimeZoneIntervalRecord
{
    /// <summary>时区库版本与规范时区名称的散列。</summary>
    public required string ZoneKey { get; set; }

    /// <summary>包含的 UTC 起点。</summary>
    public DateTime Start { get; set; }

    /// <summary>不包含的 UTC 终点；空表示直到可表示范围末尾。</summary>
    public DateTime? End { get; set; }

    /// <summary>本地时钟相对 UTC 的秒数，保留历史秒级偏移。</summary>
    public int OffsetSeconds { get; set; }
}
