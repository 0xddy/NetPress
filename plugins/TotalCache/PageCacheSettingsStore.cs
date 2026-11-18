using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using NetPress.Caching;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal sealed record PageCacheConfiguration
{
    public bool Enabled { get; init; }
    public int LifetimeSeconds { get; init; } = 3600;
    public Guid Generation { get; init; }

    public string Tag => TotalCachePlugin.Id + ":" + Generation.ToString("N");
}

/// <summary>配置与清理共用同一把站点锁，先提交新代，再清除旧代的输出。</summary>
internal sealed class PageCacheSettingsStore(ISettingStore settings, IDistributedLock writeLock, IOutputCacheStore output)
{
    private const string Key = TotalCachePlugin.Id + ".page-cache";

    public async Task<PageCacheConfiguration> ReadAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(Key, TotalCacheJson.Default.PageCacheConfiguration, cancellationToken) ?? new PageCacheConfiguration();

    public async Task<PageCacheConfiguration> UpdateAsync(PageCacheEdit? edit, CancellationToken cancellationToken)
    {
        // 清理只更换世代，保留同时提交的启停状态与寿命。
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await ReadAsync(cancellationToken);
        if (edit is not null && edit.Enabled == previous.Enabled && edit.LifetimeSeconds == previous.LifetimeSeconds)
            return previous;
        var next = previous with
        {
            Enabled = edit?.Enabled ?? previous.Enabled,
            LifetimeSeconds = edit?.LifetimeSeconds ?? previous.LifetimeSeconds,
            Generation = Guid.NewGuid(),
        };
        await settings.SaveAsync(Key, JsonSerializer.SerializeToElement(next, TotalCacheJson.Default.PageCacheConfiguration),
            TotalCachePlugin.Id, cancellationToken);
        if (previous.Generation != Guid.Empty)
            await output.EvictByTagAsync(previous.Tag, cancellationToken);
        return next;
    }
}

internal sealed class SitePagePolicy(PageCacheSettingsStore settings) : IPublicPageCachePolicy
{
    public async ValueTask<PublicPageCacheRule?> EvaluateAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || config.Generation == Guid.Empty || config.LifetimeSeconds is < 1 or > 86400)
            return null;
        http.Items[typeof(SitePagePolicy)] = config.Tag;
        return new PublicPageCacheRule(TimeSpan.FromSeconds(config.LifetimeSeconds), config.Tag);
    }
}

internal sealed record PageCacheEdit(bool? Enabled, int? LifetimeSeconds);
internal sealed record PageCacheView(bool Enabled, int LifetimeSeconds, bool CanConfigure, bool CanPurge);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(PageCacheConfiguration))]
[JsonSerializable(typeof(PageCacheEdit))]
[JsonSerializable(typeof(PageCacheView))]
internal sealed partial class TotalCacheJson : JsonSerializerContext;
