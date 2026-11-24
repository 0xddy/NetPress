using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Jobs;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Plugins.TotalCache;

internal sealed record ObjectCacheConfiguration
{
    public bool Enabled { get; set; }
    public int LifetimeSeconds { get; set; } = 180;
    public string[] NonPersistentGroups { get; set; } = [];
    public Guid Generation { get; set; }
    public ObjectPurgeSchedule PurgeSchedule { get; set; } = new();
    public Guid PlanId { get; set; }
}

internal sealed record ObjectCacheEdit
{
    public bool? Enabled { get; set; }
    public int? LifetimeSeconds { get; set; }
    public string[]? NonPersistentGroups { get; set; }
    public ObjectPurgeSchedule? PurgeSchedule { get; set; }
}

internal sealed record ObjectCacheView(bool Enabled, int LifetimeSeconds, string[] NonPersistentGroups, string[] Groups,
    string? Provider, string BackendStatus, bool CanConfigure, bool CanPurge, ObjectPurgeSchedule PurgeSchedule, string TimeZone, DateTimeOffset? NextPurgeAt);

/// <summary>复用请求组读取已提交的设置。作用域之间独立，设置变更后新请求使用新分区。</summary>
internal sealed class SiteObjectCachePolicy(IServiceProvider services) : ISharedObjectCachePolicy
{
    internal static readonly ObjectCacheGroup<ObjectCacheConfiguration> SettingsGroup =
        new(TotalCachePlugin.Id, "object-settings", ObjectCacheScope.Request, TimeSpan.FromHours(1));

    public async ValueTask<SharedObjectCacheRule?> EvaluateAsync(string groupId, CancellationToken cancellationToken)
    {
        var cache = services.GetRequiredService<IGroupedObjectCache>();
        var config = await cache.GetOrCreateAsync(SettingsGroup, "site", cancellationToken);
        var shared = config.Enabled && !config.NonPersistentGroups.Contains(groupId, StringComparer.Ordinal);
        return new SharedObjectCacheRule(shared ? TimeSpan.FromSeconds(config.LifetimeSeconds) : TimeSpan.Zero,
            config.Generation == Guid.Empty ? "" : config.Generation.ToString("N"));
    }
}

internal sealed partial class ObjectCacheSettingsStore(ISettingStore settings, IDistributedLock writeLock, IGroupedObjectCache cache,
    ISharedObjectCacheControl control, IEnumerable<IObjectCacheGroup> groups, ISettingBatch batch, IJobQueue queue, ISiteInfo site, TimeProvider clock, IServiceProvider services, ILogger<ObjectCacheSettingsStore> logger) : IObjectCacheLoader<ObjectCacheConfiguration>
{
    internal const string SettingsKey = TotalCachePlugin.Id + ".object-cache";

    public string? Provider => control.Provider;

    private IEnumerable<IObjectCacheGroup> SharedGroups => groups.Where(static group => group.Scope == ObjectCacheScope.SiteShared);

    public string[] GroupIds() => SharedGroups.Select(static group => group.Id).Order(StringComparer.Ordinal).ToArray();

    private Task<ObjectCacheConfiguration?> StoredAsync(CancellationToken cancellationToken) =>
        settings.GetAsync(SettingsKey, TotalCacheJson.Default.ObjectCacheConfiguration, cancellationToken);

    public async Task<ObjectCacheConfiguration> ReadAsync(CancellationToken cancellationToken) =>
        await StoredAsync(cancellationToken) ?? new ObjectCacheConfiguration { Enabled = cache.SharedEnabled };

    public ValueTask<ObjectCacheConfiguration> LoadAsync(string key, CancellationToken cancellationToken) => new(ReadAsync(cancellationToken));

    private TimeZoneInfo Zone => ResolveZone();

    internal TimeZoneInfo ResolveZone()
    {
        var id = site.Current.TimeZone;
        if (string.IsNullOrWhiteSpace(id))
            return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    public string TimeZone => TimeZoneInfo.TryConvertWindowsIdToIanaId(site.Current.TimeZone, out var iana) ? iana : site.Current.TimeZone;

    public async Task<DateTimeOffset?> NextPurgeAtAsync(ObjectCacheConfiguration config, CancellationToken token)
    {
        if (config.PlanId == Guid.Empty)
            return null;
        var jobs = await queue.QueryAsync(new JobQuery { Type = ObjectCachePurgeJob.Type, Statuses = [JobStatus.Pending] }, token);
        var prefix = $"{ObjectCachePurgeJob.Type}:{config.PlanId:N}:";
        return jobs.Items.Where(job => job.UniqueKey?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .Min(static job => (DateTimeOffset?)job.RunAt);
    }

    public async Task<ObjectCacheConfiguration> SaveAsync(bool enabled, int? lifetime, string[]? excluded, ObjectPurgeSchedule? schedule, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(SettingsKey, cancellationToken);
        var stored = await StoredAsync(cancellationToken);
        var before = stored ?? new ObjectCacheConfiguration { Enabled = cache.SharedEnabled };
        var next = before with
        {
            Enabled = enabled,
            LifetimeSeconds = lifetime ?? before.LifetimeSeconds,
            NonPersistentGroups = excluded ?? before.NonPersistentGroups,
            PurgeSchedule = schedule ?? before.PurgeSchedule,
        };
        var policyChanged = before.Enabled != next.Enabled || before.LifetimeSeconds != next.LifetimeSeconds
            || !before.NonPersistentGroups.SequenceEqual(next.NonPersistentGroups, StringComparer.Ordinal);
        var scheduleChanged = before.PurgeSchedule != next.PurgeSchedule;
        if (stored is not null && !policyChanged && !scheduleChanged)
            return before;
        if (policyChanged)
            next.Generation = Guid.NewGuid();
        var active = next.Enabled && next.PurgeSchedule.Enabled;
        var reschedule = active ? before.PlanId == Guid.Empty || scheduleChanged : before.PlanId != Guid.Empty;
        if (reschedule)
            next.PlanId = active ? Guid.NewGuid() : Guid.Empty;

        await batch.ExecuteAsync(async token =>
        {
            await settings.SaveAsync(SettingsKey, JsonSerializer.SerializeToElement(next, TotalCacheJson.Default.ObjectCacheConfiguration),
                TotalCachePlugin.Id, token);
            if (reschedule)
            {
                await CancelPendingAsync(token);
                if (active)
                    await ObjectCachePurgeJob.EnqueueAsync(queue, next.PlanId, next.PurgeSchedule.FirstAfter(clock.GetUtcNow(), Zone), token);
            }
        }, cancellationToken);
        await cache.SetAsync(SiteObjectCachePolicy.SettingsGroup, "site", next, cancellationToken: cancellationToken);
        return next;
    }

    private async Task CancelPendingAsync(CancellationToken token)
    {
        var query = new JobQuery { Type = ObjectCachePurgeJob.Type, Statuses = [JobStatus.Pending, JobStatus.Failed], PageSize = JobQuery.MaxPageSize };
        JobPage page;
        do
        {
            page = await queue.QueryAsync(query, token);
            foreach (var job in page.Items)
                await queue.DeleteAsync(job.Id, token);
        }
        while (page.Items.Count == query.PageSize);
    }

    public async Task<string> BackendStatusAsync(CancellationToken cancellationToken)
    {
        if (Provider is not { } provider || services.GetKeyedService<IDistributedCache>(provider) is not { } storage)
            return "unconfigured";
        try
        {
            await storage.GetAsync("netpress:objects:health", cancellationToken);
            return "available";
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            BackendFailed(logger, error);
            return "unavailable";
        }
    }

    public async Task<bool> PurgeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await control.InvalidateAsync(cancellationToken);
            return true;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            BackendFailed(logger, error);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "共享对象缓存后端操作失败。")]
    private static partial void BackendFailed(ILogger logger, Exception error);
}
