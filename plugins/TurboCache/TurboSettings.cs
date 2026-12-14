using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Settings;

namespace NetPress.Plugins.TurboCache;

/// <summary>TurboCache 全站统一性能配置模型，启用插件即按 Balanced 预设开箱满血。</summary>
internal sealed record TurboConfiguration
{
    internal static readonly Guid DefaultGeneration = new("01900000-0000-7000-8000-000000000001");

    public bool Enabled { get; set; } = true;
    public string Preset { get; set; } = "balanced";
    public int LifetimeSeconds { get; set; } = 3600;
    public int SwrGraceSeconds { get; set; } = 600;
    public int MaxMemoryMb { get; set; } = 64;
    public string Storage { get; set; } = "memory";
    public bool CacheArchives { get; set; } = true;
    public string[] ExcludedPaths { get; set; } = [];
    public bool AutoWarmOnSave { get; set; } = true;
    public bool ScheduledWarmEnabled { get; set; }

    public bool PrecompressBrotli { get; set; } = true;
    public bool PrecompressGzip { get; set; } = true;
    public int BrowserMaxAgeSeconds { get; set; } = 600;
    public int AssetMaxAgeSeconds { get; set; } = 31536000;

    public bool AutoLcpBoost { get; set; } = true;
    public bool EarlyHints { get; set; } = true;
    public bool LazyImages { get; set; } = true;
    public int LazyEagerCount { get; set; } = 2;
    public bool LazyBackgrounds { get; set; }
    public string[] LazyExclusions { get; set; } = [];
    public string SpeculationMode { get; set; } = "prefetch";

    public bool MinifyCss { get; set; } = true;
    public bool MinifyJs { get; set; } = true;
    public bool MinifyHtml { get; set; }
    public bool MinifyInlineCss { get; set; }
    public bool MinifyInlineJs { get; set; }

    public bool WebpEnabled { get; set; } = true;
    public bool AvifEnabled { get; set; } = true;
    public int ImageQuality { get; set; } = 80;

    public bool QueryCacheEnabled { get; set; }
    public bool RestCacheEnabled { get; set; }
    public bool FragmentCacheEnabled { get; set; }
    public int ReadLifetimeSeconds { get; set; } = 180;
    public RequestCacheGroup[] RequestGroups { get; set; } = [];
    public string[] ExcludedQueryPaths { get; set; } = [];

    public bool ObjectCacheEnabled { get; set; } = true;
    public int ObjectLifetimeSeconds { get; set; } = 180;
    public string[] NonPersistentObjectGroups { get; set; } = [];

    public bool CdnEnabled { get; set; }
    public string CdnOrigin { get; set; } = "";
    public bool CdnIncludeThemes { get; set; } = true;
    public bool CdnIncludePlugins { get; set; } = true;
    public bool CdnIncludeMedia { get; set; } = true;
    public string CdnProvider { get; set; } = "none";
    public string CdnResourceId { get; set; } = "";
    public string CdnWebhookUrl { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProtectedCdnApiToken { get; set; }
    public bool CdnAutoPurgeOnClear { get; set; }
    public string CloudflareZoneId { get; set; } = "";

    public Guid Generation { get; set; } = DefaultGeneration;

    public string Tag => TurboCachePlugin.Id + ":" + Generation.ToString("N");
}

internal static class TurboPresets
{
    public static TurboConfiguration Create(string preset, TurboConfiguration? baseline = null)
    {
        var baseConfig = (baseline ?? new TurboConfiguration()) with { Generation = baseline?.Generation ?? TurboConfiguration.DefaultGeneration };
        return preset.ToLowerInvariant() switch
        {
            "safe" => baseConfig with
            {
                Preset = "safe",
                Enabled = true,
                SwrGraceSeconds = 300,
                CacheArchives = true,
                PrecompressBrotli = true,
                PrecompressGzip = true,
                BrowserMaxAgeSeconds = 300,
                AutoLcpBoost = true,
                EarlyHints = true,
                LazyImages = true,
                LazyEagerCount = 2,
                LazyBackgrounds = false,
                SpeculationMode = "off",
                MinifyCss = false,
                MinifyJs = false,
                MinifyHtml = false,
                MinifyInlineCss = false,
                MinifyInlineJs = false,
                WebpEnabled = true,
                AvifEnabled = false,
                ImageQuality = 82,
            },
            "extreme" => baseConfig with
            {
                Preset = "extreme",
                Enabled = true,
                SwrGraceSeconds = 1800,
                CacheArchives = true,
                PrecompressBrotli = true,
                PrecompressGzip = true,
                BrowserMaxAgeSeconds = 1800,
                AutoLcpBoost = true,
                EarlyHints = true,
                LazyImages = true,
                LazyEagerCount = 1,
                LazyBackgrounds = true,
                SpeculationMode = "prerender",
                MinifyCss = true,
                MinifyJs = true,
                MinifyHtml = true,
                MinifyInlineCss = true,
                MinifyInlineJs = true,
                WebpEnabled = true,
                AvifEnabled = true,
                ImageQuality = 78,
            },
            _ => baseConfig with
            {
                Preset = "balanced",
                Enabled = true,
                SwrGraceSeconds = 600,
                CacheArchives = true,
                PrecompressBrotli = true,
                PrecompressGzip = true,
                BrowserMaxAgeSeconds = 600,
                AutoLcpBoost = true,
                EarlyHints = true,
                LazyImages = true,
                LazyEagerCount = 2,
                LazyBackgrounds = false,
                SpeculationMode = "prefetch",
                MinifyCss = true,
                MinifyJs = true,
                MinifyHtml = false,
                MinifyInlineCss = false,
                MinifyInlineJs = false,
                WebpEnabled = true,
                AvifEnabled = true,
                ImageQuality = 80,
            },
        };
    }

    public static string BuildPartition(TurboConfiguration config, string groupPartition) =>
        string.IsNullOrEmpty(groupPartition)
            ? config.Tag
            : config.Tag + ":" + groupPartition;
}

internal sealed record TurboSettingsEdit
{
    public bool? Enabled { get; set; }
    public string? Preset { get; set; }
    public int? LifetimeSeconds { get; set; }
    public int? SwrGraceSeconds { get; set; }
    public int? MaxMemoryMb { get; set; }
    public string? Storage { get; set; }
    public bool? CacheArchives { get; set; }
    public string[]? ExcludedPaths { get; set; }
    public bool? AutoWarmOnSave { get; set; }
    public bool? ScheduledWarmEnabled { get; set; }

    public bool? PrecompressBrotli { get; set; }
    public bool? PrecompressGzip { get; set; }
    public int? BrowserMaxAgeSeconds { get; set; }
    public int? AssetMaxAgeSeconds { get; set; }

    public bool? AutoLcpBoost { get; set; }
    public bool? EarlyHints { get; set; }
    public bool? LazyImages { get; set; }
    public int? LazyEagerCount { get; set; }
    public bool? LazyBackgrounds { get; set; }
    public string[]? LazyExclusions { get; set; }
    public string? SpeculationMode { get; set; }

    public bool? MinifyCss { get; set; }
    public bool? MinifyJs { get; set; }
    public bool? MinifyHtml { get; set; }
    public bool? MinifyInlineCss { get; set; }
    public bool? MinifyInlineJs { get; set; }

    public bool? WebpEnabled { get; set; }
    public bool? AvifEnabled { get; set; }
    public int? ImageQuality { get; set; }

    public bool? QueryCacheEnabled { get; set; }
    public bool? RestCacheEnabled { get; set; }
    public bool? FragmentCacheEnabled { get; set; }
    public int? ReadLifetimeSeconds { get; set; }
    public RequestCacheGroup[]? RequestGroups { get; set; }
    public string[]? ExcludedQueryPaths { get; set; }

    public bool? ObjectCacheEnabled { get; set; }
    public int? ObjectLifetimeSeconds { get; set; }
    public string[]? NonPersistentObjectGroups { get; set; }

    public bool? CdnEnabled { get; set; }
    public string? CdnOrigin { get; set; }
    public bool? CdnIncludeThemes { get; set; }
    public bool? CdnIncludePlugins { get; set; }
    public bool? CdnIncludeMedia { get; set; }
    public string? CdnProvider { get; set; }
    public string? CdnResourceId { get; set; }
    public string? CdnWebhookUrl { get; set; }
    public string? CdnApiToken { get; set; }
    public bool? ClearCdnApiToken { get; set; }
    public bool? CdnAutoPurgeOnClear { get; set; }
    public string? CloudflareZoneId { get; set; }
}

internal sealed record TurboSettingsView
{
    public required TurboConfiguration Settings { get; init; }
    public required string[] AvailableStorage { get; init; }
    public string? ObjectProvider { get; init; }
    public required string[] ObjectGroups { get; init; }
    public required bool CdnTokenSaved { get; init; }
    public required bool CdnTokenFromConfig { get; init; }
    public required bool CdnTokenConfigured { get; init; }
    public required bool CloudflareTokenConfigured { get; init; }
    public required bool CanConfigure { get; init; }
    public required bool CanPurge { get; init; }
}

/// <summary>Shell 级无锁配置快照，供入口极速缓存引擎在创建 DI 作用域前直读。</summary>
internal sealed class TurboSettingsSnapshot
{
    private TurboConfiguration _current = TurboPresets.Create("balanced");
    private int _initialized;

    public bool IsInitialized => Volatile.Read(ref _initialized) == 1;

    public TurboConfiguration Current
    {
        get => Volatile.Read(ref _current);
        set
        {
            Volatile.Write(ref _current, value);
            Volatile.Write(ref _initialized, 1);
        }
    }
}

/// <summary>手动清空缓存时因外部存储不可达或失效失败而触发的明确故障异常。</summary>
internal sealed class TurboPurgeFailedException(string message, string? errorCode = null, Exception? inner = null)
    : Exception(message, inner)
{
    public string? ErrorCode { get; } = errorCode;
}

/// <summary>读写并同步站点 TurboCache 配置，配置变更或手动清理会推进世代并协同清空入口缓存。</summary>
internal sealed partial class TurboSettingsStore(
    ISettingStore settings,
    IDistributedLock writeLock,
    IServiceProvider services,
    IDataProtectionProvider protection,
    TurboSettingsSnapshot snapshot,
    TurboEdgeEngine edge,
    ILogger<TurboSettingsStore> logger,
    IEnumerable<CacheStoreRegistration<IOutputCacheStore>> stores)
{
    internal const string Key = TurboCachePlugin.Id + ".settings";
    internal const string CdnTokenPurpose = TurboCachePlugin.Id + ".cdn-token.v1";

    internal static string NormalizeCdnProvider(string? provider) =>
        string.IsNullOrWhiteSpace(provider) ? "none" : provider.Trim().ToLowerInvariant();

    public async ValueTask<TurboConfiguration> ReadAsync(CancellationToken cancellationToken)
    {
        var current = await settings.GetAsync(Key, TurboCacheJson.Default.TurboConfiguration, cancellationToken)
            ?? TurboPresets.Create("balanced");
        snapshot.Current = current;
        return current;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var current = await ReadAsync(cancellationToken);
        edge.Configure(current);
    }

    public string[] AvailableStorage() => stores.Where(static store => store.IsConfigured).Select(static store => store.Name)
        .Prepend("memory").Distinct(StringComparer.Ordinal).Where(name => Output(name) is not null).ToArray();

    public IOutputCacheStore? Output(string storage)
    {
        if (storage == "memory")
            return services.GetService<IOutputCacheStore>();
        return stores.Any(store => store.Name == storage && store.IsConfigured)
            ? services.GetKeyedService<IOutputCacheStore>(storage) : null;
    }

    public async Task<TurboConfiguration> UpdateAsync(TurboSettingsEdit edit, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await settings.GetAsync(Key, TurboCacheJson.Default.TurboConfiguration, cancellationToken)
            ?? TurboPresets.Create("balanced");

        var prevProvider = NormalizeCdnProvider(previous.CdnProvider);
        var nextProvider = edit.CdnProvider is null ? prevProvider : NormalizeCdnProvider(edit.CdnProvider);
        var providerChanged = !string.Equals(nextProvider, prevProvider, StringComparison.Ordinal);

        var nextResourceId = edit.CdnResourceId is { } rid
            ? rid.Trim()
            : (nextProvider == "cloudflare" && edit.CloudflareZoneId is { } cfz ? cfz.Trim() : previous.CdnResourceId);
        var nextWebhookUrl = edit.CdnWebhookUrl is { } wh ? wh.Trim() : previous.CdnWebhookUrl;
        var prevWebhookEndpoint = NormalizeWebhookEndpoint(previous.CdnWebhookUrl);
        var nextWebhookEndpoint = NormalizeWebhookEndpoint(nextWebhookUrl);
        var webhookEndpointChanged = nextProvider == "webhook"
            && !string.IsNullOrWhiteSpace(previous.CdnWebhookUrl)
            && !string.Equals(prevWebhookEndpoint, nextWebhookEndpoint, StringComparison.Ordinal);

        var nextProtectedToken = previous.ProtectedCdnApiToken;
        if (!string.IsNullOrWhiteSpace(edit.CdnApiToken))
        {
            nextProtectedToken = protection.CreateProtector(CdnTokenPurpose).Protect(edit.CdnApiToken.Trim());
        }
        else if (edit.ClearCdnApiToken == true || providerChanged || webhookEndpointChanged)
        {
            nextProtectedToken = null;
        }

        var nextCloudflareZoneId = nextProvider == "cloudflare"
            ? nextResourceId
            : (edit.CloudflareZoneId?.Trim() ?? previous.CloudflareZoneId);

        var next = previous with
        {
            Enabled = edit.Enabled ?? previous.Enabled,
            Preset = edit.Preset ?? "custom",
            LifetimeSeconds = edit.LifetimeSeconds ?? previous.LifetimeSeconds,
            SwrGraceSeconds = edit.SwrGraceSeconds ?? previous.SwrGraceSeconds,
            MaxMemoryMb = edit.MaxMemoryMb ?? previous.MaxMemoryMb,
            Storage = edit.Storage ?? previous.Storage,
            CacheArchives = edit.CacheArchives ?? previous.CacheArchives,
            ExcludedPaths = edit.ExcludedPaths ?? previous.ExcludedPaths,
            AutoWarmOnSave = edit.AutoWarmOnSave ?? previous.AutoWarmOnSave,
            ScheduledWarmEnabled = edit.ScheduledWarmEnabled ?? previous.ScheduledWarmEnabled,
            PrecompressBrotli = edit.PrecompressBrotli ?? previous.PrecompressBrotli,
            PrecompressGzip = edit.PrecompressGzip ?? previous.PrecompressGzip,
            BrowserMaxAgeSeconds = edit.BrowserMaxAgeSeconds ?? previous.BrowserMaxAgeSeconds,
            AssetMaxAgeSeconds = edit.AssetMaxAgeSeconds ?? previous.AssetMaxAgeSeconds,
            AutoLcpBoost = edit.AutoLcpBoost ?? previous.AutoLcpBoost,
            EarlyHints = edit.EarlyHints ?? previous.EarlyHints,
            LazyImages = edit.LazyImages ?? previous.LazyImages,
            LazyEagerCount = edit.LazyEagerCount ?? previous.LazyEagerCount,
            LazyBackgrounds = edit.LazyBackgrounds ?? previous.LazyBackgrounds,
            LazyExclusions = edit.LazyExclusions ?? previous.LazyExclusions,
            SpeculationMode = edit.SpeculationMode ?? previous.SpeculationMode,
            MinifyCss = edit.MinifyCss ?? previous.MinifyCss,
            MinifyJs = edit.MinifyJs ?? previous.MinifyJs,
            MinifyHtml = edit.MinifyHtml ?? previous.MinifyHtml,
            MinifyInlineCss = edit.MinifyInlineCss ?? previous.MinifyInlineCss,
            MinifyInlineJs = edit.MinifyInlineJs ?? previous.MinifyInlineJs,
            WebpEnabled = edit.WebpEnabled ?? previous.WebpEnabled,
            AvifEnabled = edit.AvifEnabled ?? previous.AvifEnabled,
            ImageQuality = edit.ImageQuality ?? previous.ImageQuality,
            QueryCacheEnabled = edit.QueryCacheEnabled ?? previous.QueryCacheEnabled,
            RestCacheEnabled = edit.RestCacheEnabled ?? previous.RestCacheEnabled,
            FragmentCacheEnabled = edit.FragmentCacheEnabled ?? previous.FragmentCacheEnabled,
            ReadLifetimeSeconds = edit.ReadLifetimeSeconds ?? previous.ReadLifetimeSeconds,
            RequestGroups = edit.RequestGroups ?? previous.RequestGroups,
            ExcludedQueryPaths = edit.ExcludedQueryPaths ?? previous.ExcludedQueryPaths,
            ObjectCacheEnabled = edit.ObjectCacheEnabled ?? previous.ObjectCacheEnabled,
            ObjectLifetimeSeconds = edit.ObjectLifetimeSeconds ?? previous.ObjectLifetimeSeconds,
            NonPersistentObjectGroups = edit.NonPersistentObjectGroups ?? previous.NonPersistentObjectGroups,
            CdnEnabled = edit.CdnEnabled ?? previous.CdnEnabled,
            CdnOrigin = edit.CdnOrigin?.Trim() ?? previous.CdnOrigin,
            CdnIncludeThemes = edit.CdnIncludeThemes ?? previous.CdnIncludeThemes,
            CdnIncludePlugins = edit.CdnIncludePlugins ?? previous.CdnIncludePlugins,
            CdnIncludeMedia = edit.CdnIncludeMedia ?? previous.CdnIncludeMedia,
            CdnProvider = nextProvider,
            CdnResourceId = nextResourceId,
            CdnWebhookUrl = nextWebhookUrl,
            ProtectedCdnApiToken = nextProtectedToken,
            CdnAutoPurgeOnClear = edit.CdnAutoPurgeOnClear ?? previous.CdnAutoPurgeOnClear,
            CloudflareZoneId = nextCloudflareZoneId,
            Generation = Guid.NewGuid(),
        };

        return await CommitAsync(previous, next, cancellationToken);
    }

    public async Task<TurboConfiguration> ApplyPresetAsync(string preset, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await settings.GetAsync(Key, TurboCacheJson.Default.TurboConfiguration, cancellationToken)
            ?? TurboPresets.Create("balanced");
        var next = TurboPresets.Create(preset, previous) with { Generation = Guid.NewGuid() };
        return await CommitAsync(previous, next, cancellationToken);
    }

    public async Task<TurboConfiguration> PurgeAllAsync(CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await settings.GetAsync(Key, TurboCacheJson.Default.TurboConfiguration, cancellationToken)
            ?? TurboPresets.Create("balanced");
        await ProbeParticipatingStoresAsync(previous, cancellationToken);
        var next = previous with { Generation = Guid.NewGuid() };
        return await CommitAsync(previous, next, cancellationToken, reason: "manual-purge", strictExternalFailures: true);
    }

    private async Task ProbeParticipatingStoresAsync(TurboConfiguration config, CancellationToken cancellationToken)
    {
        HashSet<string> targets = new(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(config.Storage) && !string.Equals(config.Storage, "memory", StringComparison.Ordinal))
        {
            targets.Add(config.Storage);
        }

        if (config.ObjectCacheEnabled && services.GetService<ISharedObjectCacheControl>()?.Provider is { Length: > 0 } objectProvider)
        {
            targets.Add(objectProvider);
        }

        if (targets.Count == 0)
        {
            return;
        }

        foreach (var probe in services.GetServices<ICacheStoreHealthProbe>())
        {
            if (!probe.StoreNames.Any(targets.Contains))
            {
                continue;
            }

            var result = await probe.ProbeAsync(cancellationToken);
            if (!result.Healthy)
            {
                throw new TurboPurgeFailedException(
                    result.Message ?? "External cache store is unreachable.",
                    result.ErrorCode);
            }
        }
    }

    private async Task<TurboConfiguration> CommitAsync(TurboConfiguration previous, TurboConfiguration next, CancellationToken cancellationToken, string reason = "settings-updated", bool strictExternalFailures = false)
    {
        await settings.SaveAsync(Key, JsonSerializer.SerializeToElement(next, TurboCacheJson.Default.TurboConfiguration),
            TurboCachePlugin.Id, cancellationToken);
        snapshot.Current = next;
        edge.Configure(next);
        await edge.ClearAsync(reason, cancellationToken);

        Exception? purgeFailure = null;
        if (previous.Generation != Guid.Empty && Output(previous.Storage) is { } output)
        {
            try
            {
                await output.EvictByTagAsync(previous.Tag, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
            {
                CleanupFailed(logger, error);
                if (strictExternalFailures)
                    purgeFailure ??= error;
            }
            catch (CacheStoreStrictException error)
            {
                if (strictExternalFailures)
                    purgeFailure ??= error;
                else
                    throw;
            }
        }

        if (next.ObjectCacheEnabled && services.GetService<ISharedObjectCacheControl>() is { Provider: not null } objects)
        {
            try
            {
                await objects.InvalidateAsync(cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not CacheStoreStrictException)
            {
                CleanupFailed(logger, error);
                if (strictExternalFailures)
                    purgeFailure ??= error;
            }
            catch (CacheStoreStrictException error)
            {
                if (strictExternalFailures)
                    purgeFailure ??= error;
                else
                    throw;
            }
        }

        if (purgeFailure is not null)
        {
            var code = purgeFailure is CacheStoreUnavailableException unavailable ? unavailable.ErrorCode
                : purgeFailure is CacheStoreStrictException strict ? strict.ErrorCode
                : null;
            throw new TurboPurgeFailedException("External cache store is unreachable.", code, purgeFailure);
        }

        return next;
    }

    /// <summary>归一化 CDN 清理 Webhook 端点（协议、主机、有效端口大小写归一，保留路径与查询串、忽略片段），供令牌绑定与变更检测使用。</summary>
    internal static string? NormalizeWebhookEndpoint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        if ((uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            || uri.UserInfo.Length > 0)
        {
            return null;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        var host = uri.IdnHost.ToLowerInvariant();
        var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
        return $"{scheme}://{host}{port}{uri.PathAndQuery}";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "TurboCache 更新失效版本后，旧存储条目回收遇到非致命错误。")]
    private static partial void CleanupFailed(ILogger logger, Exception error);
}

internal sealed record TurboInvalidationEvent(DateTimeOffset At, string Tag, int EvictedSlots, string Reason);

internal sealed record TurboUrlInspectView
{
    public required string Path { get; init; }
    public required bool CachedInL0 { get; init; }
    public string? Partition { get; init; }
    public required bool Stale { get; init; }
    public required bool BrotliReady { get; init; }
    public required bool GzipReady { get; init; }
    public int RawBytes { get; init; }
    public int BrotliBytes { get; init; }
    public int GzipBytes { get; init; }
    public long Revision { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? FreshUntil { get; init; }
    public DateTimeOffset? StaleUntil { get; init; }
    public required string[] Tags { get; init; }
    public required string[] EarlyHints { get; init; }
}

internal sealed record TurboOverviewView
{
    public required bool Enabled { get; init; }
    public required string Preset { get; init; }
    public required string Storage { get; init; }
    public required int Slots { get; init; }
    public required long MemoryUsedBytes { get; init; }
    public required long MemoryBudgetBytes { get; init; }
    public required long L0Hits { get; init; }
    public required long NotModified304 { get; init; }
    public required long SwrHits { get; init; }
    public required long CoalescedFlights { get; init; }
    public required long Misses { get; init; }
    public required long Bypasses { get; init; }
    public required double HitRatePercent { get; init; }
    public required long BandwidthSavedBytes { get; init; }
    public required double P50Micros { get; init; }
    public required double P95Micros { get; init; }
    public required double P99Micros { get; init; }
    public required long TotalRequests { get; init; }
    public required TurboInvalidationEvent[] RecentInvalidations { get; init; }
}

internal sealed record TurboWarmResultView(int Warmed, int Failed, long ElapsedMs, string[] Paths);

internal sealed record TurboCdnPurgeRequest(string[]? Paths);

internal sealed record TurboCdnPurgeView(bool Accepted, string Target, string Message);

internal sealed record TurboCloudflarePurgeAll([property: JsonPropertyName("purge_everything")] bool PurgeEverything);

internal sealed record TurboCloudflarePurgeFiles(string[] Files);

internal sealed record TurboWebhookPurgePayload(string Action, string Mode, string SiteUrl, string[] Paths, string[] Urls);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(TurboConfiguration))]
[JsonSerializable(typeof(TurboSettingsEdit))]
[JsonSerializable(typeof(TurboSettingsView))]
[JsonSerializable(typeof(TurboOverviewView))]
[JsonSerializable(typeof(TurboUrlInspectView))]
[JsonSerializable(typeof(TurboWarmResultView))]
[JsonSerializable(typeof(TurboCdnPurgeRequest))]
[JsonSerializable(typeof(TurboCdnPurgeView))]
[JsonSerializable(typeof(TurboCloudflarePurgeAll))]
[JsonSerializable(typeof(TurboCloudflarePurgeFiles))]
[JsonSerializable(typeof(TurboWebhookPurgePayload))]
internal sealed partial class TurboCacheJson : JsonSerializerContext;
