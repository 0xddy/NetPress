using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Caching;
using NetPress.Diagnostics;
using NetPress.Sites;

namespace NetPress.Plugins.RedisCache;

/// <summary>向宿主健康检查、后台诊断与显式缓存清理提供非阻塞状态快照及按需探测。</summary>
internal sealed class RedisHealthContributor(
    RedisBackend backend,
    ISiteInfo site,
    IStringLocalizerFactory localizers) : ISiteHealthContributor, ICacheStoreHealthProbe
{
    private static readonly string[] Stores = ["redis", "core.redis"];

    public IReadOnlyCollection<string> StoreNames => Stores;

    public SiteHealthContribution? GetSnapshot()
    {
        var snapshot = backend.GetHealthSnapshot();
        if (snapshot.Status is RedisRuntimeStatus.Disabled or RedisRuntimeStatus.Unknown)
        {
            return null;
        }

        var localizer = localizers.Create(RedisCachePlugin.Id, "");
        if (snapshot.Status == RedisRuntimeStatus.Healthy)
        {
            return new SiteHealthContribution(
                RedisCachePlugin.Id,
                SiteHealthStatus.Healthy,
                localizer["Redis cache is healthy"].Value,
                localizer["Connected to {0}:{1}.", snapshot.Host, snapshot.Port].Value)
            {
                Category = "performance",
                ActionLabel = localizer["Open Redis settings"].Value,
                ActionUrl = RedisCachePlugin.AdminPath,
                RequiredCapability = RedisCachePlugin.Manage,
            };
        }

        var since = snapshot.DegradedSince ?? snapshot.LastFailedAt;
        var sinceText = since is { } dt ? FormatSiteTime(dt, site) : "—";
        var errorText = snapshot.LastErrorMessageKey is { } msgKey
            ? localizer[msgKey].Value
            : localizer["Unable to reach the Redis server."].Value;
        var endpoint = string.IsNullOrWhiteSpace(snapshot.Host) ? "Redis" : $"{snapshot.Host}:{snapshot.Port}";

        return new SiteHealthContribution(
            RedisCachePlugin.Id,
            SiteHealthStatus.Degraded,
            localizer["Redis cache is unreachable ({0})", endpoint].Value,
            localizer["Degraded since {0} ({1} consecutive failures): {2}", sinceText, snapshot.ConsecutiveFailures, errorText].Value)
        {
            Category = "performance",
            ErrorCode = snapshot.LastErrorCode,
            LastFailedAt = snapshot.LastFailedAt,
            DegradedSince = snapshot.DegradedSince,
            ConsecutiveFailures = snapshot.ConsecutiveFailures,
            ActionLabel = localizer["Open Redis settings"].Value,
            ActionUrl = RedisCachePlugin.AdminPath,
            RequiredCapability = RedisCachePlugin.Manage,
        };
    }

    public async Task<CacheStoreProbeResult> ProbeAsync(CancellationToken cancellationToken = default)
    {
        var (healthy, errorCode, messageKey) = await backend.ProbeNowAsync(cancellationToken);
        if (healthy)
        {
            return new CacheStoreProbeResult(true);
        }

        var localizer = localizers.Create(RedisCachePlugin.Id, "");
        var message = messageKey is null ? null : localizer[messageKey].Value;
        return new CacheStoreProbeResult(false, errorCode, message);
    }

    internal static string FormatSiteTime(DateTimeOffset utcTime, ISiteInfo site)
    {
        TimeZoneInfo tz;
        try
        {
            tz = string.IsNullOrWhiteSpace(site.Current.TimeZone)
                ? TimeZoneInfo.Utc
                : TimeZoneInfo.FindSystemTimeZoneById(site.Current.TimeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            tz = TimeZoneInfo.Utc;
        }

        return TimeZoneInfo.ConvertTime(utcTime, tz).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
