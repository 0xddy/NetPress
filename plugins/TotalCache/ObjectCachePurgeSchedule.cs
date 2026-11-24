using System.Globalization;
using System.Text.Json.Serialization;
using NetPress.Caching;
using NetPress.Jobs;

namespace NetPress.Plugins.TotalCache;

internal sealed record ObjectPurgeSchedule
{
    [JsonRequired] public bool Enabled { get; set; }
    [JsonRequired] public string Time { get; set; } = "00:00";
    [JsonRequired] public string Interval { get; set; } = "daily";

    internal TimeSpan Period => Interval switch
    {
        "hourly" => TimeSpan.FromHours(1),
        "twicedaily" => TimeSpan.FromHours(12),
        "daily" => TimeSpan.FromDays(1),
        "weekly" => TimeSpan.FromDays(7),
        _ => TimeSpan.Zero,
    };

    internal bool IsValid() => Period > TimeSpan.Zero &&
        TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && at.Minute is 0 or 30;

    internal DateTimeOffset FirstAfter(DateTimeOffset now, TimeZoneInfo zone)
    {
        var at = TimeOnly.ParseExact(Time, "HH:mm", CultureInfo.InvariantCulture);
        var local = TimeZoneInfo.ConvertTime(now, zone).Date + at.ToTimeSpan();
        var first = ResolveLocalToUtc(local, zone);
        return first > now ? first : ResolveLocalToUtc(local.AddDays(1), zone);
    }

    internal DateTimeOffset NextAfter(DateTimeOffset due, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (Interval is "daily" or "weekly")
        {
            var days = Interval == "weekly" ? 7 : 1;
            var at = TimeOnly.ParseExact(Time, "HH:mm", CultureInfo.InvariantCulture);
            var nextLocal = TimeZoneInfo.ConvertTime(due, zone).Date.AddDays(days) + at.ToTimeSpan();
            var nextUtc = ResolveLocalToUtc(nextLocal, zone);
            while (nextUtc <= now)
            {
                nextLocal = nextLocal.AddDays(days);
                nextUtc = ResolveLocalToUtc(nextLocal, zone);
            }
            return nextUtc;
        }

        return due.AddTicks((Math.Max(0, (now - due).Ticks) / Period.Ticks + 1) * Period.Ticks);
    }

    private static DateTimeOffset ResolveLocalToUtc(DateTime local, TimeZoneInfo zone)
    {
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}

internal sealed record ObjectPurgeOccurrence
{
    public Guid PlanId { get; set; }
    public DateTimeOffset DueAt { get; set; }
}

/// <summary>每个计划由一个延迟作业续排。对象失效和作业状态分别写入共享缓存与队列。</summary>
internal sealed class ObjectCachePurgeJob(ObjectCacheSettingsStore settings, ISharedObjectCacheControl cache,
    IDistributedLock writeLock, IJobQueue queue, TimeProvider clock) : IJobHandler<ObjectPurgeOccurrence>
{
    public const string Type = "total-cache.object-purge";

    internal static Task<Job> EnqueueAsync(IJobQueue queue, Guid planId, DateTimeOffset due, CancellationToken token) =>
        queue.EnqueueAsync(Type, new ObjectPurgeOccurrence { PlanId = planId, DueAt = due },
            new JobEnqueueOptions { RunAt = due, UniqueKey = string.Create(CultureInfo.InvariantCulture, $"{Type}:{planId:N}:{due.ToUnixTimeSeconds()}") }, token);

    public async Task HandleAsync(ObjectPurgeOccurrence payload, JobContext context)
    {
        var token = context.CancellationToken;
        await using var lease = await writeLock.AcquireAsync(ObjectCacheSettingsStore.SettingsKey, token);
        var config = await settings.ReadAsync(token);
        if (!config.Enabled || !config.PurgeSchedule.Enabled || payload.PlanId != config.PlanId || payload.PlanId == Guid.Empty)
            return;
        var now = clock.GetUtcNow();
        if (payload.DueAt > now)
            return;

        // 先续排。后端故障时当前轮仍按队列退避，下一轮也能独立执行。
        await EnqueueAsync(queue, payload.PlanId, config.PurgeSchedule.NextAfter(payload.DueAt, now, settings.ResolveZone()), token);
        if (cache.Provider is null)
            throw new InvalidOperationException("当前节点未配置本站的共享对象缓存。");
        await cache.InvalidateIfOlderAsync(payload.DueAt, token);
    }
}
