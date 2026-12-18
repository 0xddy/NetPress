namespace NetPress.Identity;

/// <summary>统一账户锁定时间计算、跨库整秒对齐与永久锁定安全上界。</summary>
internal static class UserLockout
{
    /// <summary>跨库安全的永久锁定 UTC 上界（兼容 MySQL 无小数秒 <c>datetime</c> 最大值 <c>9999-12-31 23:59:59</c>）。</summary>
    internal static readonly DateTimeOffset PermanentEnd = new(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);

    /// <summary>判断截止时间相对给定 UTC 时刻是否仍处于有效锁定状态（严格 <c>end &gt; now</c>）。</summary>
    internal static bool IsActive(DateTimeOffset? end, DateTimeOffset now) =>
        end is { } value && value > now;

    /// <summary>返回仍然有效的 UTC 锁定截止时间；未锁定或已到期为 <see langword="null"/>。</summary>
    internal static DateTimeOffset? ActiveEnd(DateTimeOffset? end, DateTimeOffset now) =>
        end is { } value && value > now ? value.ToUniversalTime() : null;

    /// <summary>
    /// 归一化目标锁定截止时间：<see langword="null"/> 取永久锁定上界；非空先转 UTC 并校验严格晚于 <paramref name="now"/>，
    /// 超过永久上界则钳制至 <see cref="PermanentEnd"/>，否则对亚秒部分按整秒向上取整。
    /// </summary>
    internal static DateTimeOffset NormalizeUntil(DateTimeOffset? until, DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        if (until is null)
        {
            if (nowUtc >= PermanentEnd)
            {
                throw new ArgumentOutOfRangeException(nameof(until), "当前时间已达到或超过最大可持久化的永久锁定时间。");
            }

            return PermanentEnd;
        }

        var utc = until.Value.ToUniversalTime();
        if (utc <= nowUtc || nowUtc >= PermanentEnd)
        {
            throw new ArgumentOutOfRangeException(nameof(until), "锁定截止时间必须晚于当前时间。");
        }

        if (utc >= PermanentEnd)
        {
            return PermanentEnd;
        }

        var remainder = utc.Ticks % TimeSpan.TicksPerSecond;
        return remainder == 0
            ? utc
            : utc.AddTicks(TimeSpan.TicksPerSecond - remainder);
    }
}
