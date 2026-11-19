using System.Text.Json;
using System.Text.Json.Serialization;
using NetPress.Assets;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal sealed record AssetBrowserSettings
{
    public const int MaximumAgeSeconds = 31_536_000;

    public int MaxAgeSeconds { get; set; } = MaximumAgeSeconds;
    public bool Expires { get; set; } = true;
    [JsonPropertyName("eTag")]
    public bool ETag { get; set; } = true;
    public bool LastModified { get; set; } = true;
    public bool Gzip { get; set; }
    public bool Brotli { get; set; }
}

internal sealed record AssetDeliverySettings
{
    public bool MinifyEnabled { get; set; }
    public string MinifyMode { get; set; } = "auto";
    public bool MinifyCss { get; set; } = true;
    public bool MinifyJavaScript { get; set; } = true;
    public bool MinifyHtml { get; set; }
    public bool MinifyInlineCss { get; set; }
    public bool MinifyInlineJavaScript { get; set; }
    public string[] IncludedHandles { get; set; } = [];
    public string[] ExcludedHandles { get; set; } = [];
    public string Storage { get; set; } = "disk";
    public bool BrowserEnabled { get; set; }
    public AssetBrowserSettings Assets { get; set; } = new();
    public AssetBrowserSettings Documents { get; set; } = new() { MaxAgeSeconds = 3600, Expires = false };
    public AssetBrowserSettings Media { get; set; } = new();
    public Guid Generation { get; set; }
}

internal sealed record AssetBrowserEdit
{
    public int? MaxAgeSeconds { get; set; }
    public bool? Expires { get; set; }
    [JsonPropertyName("eTag")]
    public bool? ETag { get; set; }
    public bool? LastModified { get; set; }
    public bool? Gzip { get; set; }
    public bool? Brotli { get; set; }

    public AssetBrowserSettings Apply(AssetBrowserSettings previous) => previous with
    {
        MaxAgeSeconds = MaxAgeSeconds ?? previous.MaxAgeSeconds,
        Expires = Expires ?? previous.Expires,
        ETag = ETag ?? previous.ETag,
        LastModified = LastModified ?? previous.LastModified,
        Gzip = Gzip ?? previous.Gzip,
        Brotli = Brotli ?? previous.Brotli,
    };
}

internal sealed record AssetDeliveryEdit
{
    public bool? MinifyEnabled { get; set; }
    public string? MinifyMode { get; set; }
    public bool? MinifyCss { get; set; }
    public bool? MinifyJavaScript { get; set; }
    public bool? MinifyHtml { get; set; }
    public bool? MinifyInlineCss { get; set; }
    public bool? MinifyInlineJavaScript { get; set; }
    public string[]? IncludedHandles { get; set; }
    public string[]? ExcludedHandles { get; set; }
    public string? Storage { get; set; }
    public bool? BrowserEnabled { get; set; }
    public AssetBrowserEdit? Assets { get; set; }
    public AssetBrowserEdit? Documents { get; set; }
    public AssetBrowserEdit? Media { get; set; }
}

internal sealed record AssetDeliveryView(bool MinifyEnabled, string MinifyMode, bool MinifyCss, bool MinifyJavaScript, bool MinifyHtml,
    bool MinifyInlineCss, bool MinifyInlineJavaScript, string[] IncludedHandles, string[] ExcludedHandles, string Storage,
    bool BrowserEnabled, AssetBrowserSettings Assets, AssetBrowserSettings Documents, AssetBrowserSettings Media,
    string[] AvailableStorage, string[] RegisteredHandles, bool CanConfigure, bool CanPurge);

/// <summary>资产交付配置共用一个站点写锁。刷新世代使此前生成的派生资源失效。</summary>
internal sealed class AssetDeliverySettingsStore(ISettingStore settings, IDistributedLock writeLock)
{
    private const string Key = TotalCachePlugin.Id + ".assets";
    private AssetDeliverySettings? _snapshot;

    public async Task<AssetDeliverySettings> ReadAsync(CancellationToken cancellationToken) =>
        _snapshot ??= await ReadStoredAsync(cancellationToken);

    public async Task<AssetDeliverySettings?> SaveAsync(AssetDeliveryEdit edit, IAssetRegistry assets, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await ReadStoredAsync(cancellationToken);
        if (!ValidHandles(edit.IncludedHandles, previous.IncludedHandles, assets)
            || !ValidHandles(edit.ExcludedHandles, previous.ExcludedHandles, assets))
        {
            return null;
        }

        var next = previous with
        {
            MinifyEnabled = edit.MinifyEnabled ?? previous.MinifyEnabled,
            MinifyMode = edit.MinifyMode ?? previous.MinifyMode,
            MinifyCss = edit.MinifyCss ?? previous.MinifyCss,
            MinifyJavaScript = edit.MinifyJavaScript ?? previous.MinifyJavaScript,
            MinifyHtml = edit.MinifyHtml ?? previous.MinifyHtml,
            MinifyInlineCss = edit.MinifyInlineCss ?? previous.MinifyInlineCss,
            MinifyInlineJavaScript = edit.MinifyInlineJavaScript ?? previous.MinifyInlineJavaScript,
            IncludedHandles = Handles(edit.IncludedHandles, previous.IncludedHandles),
            ExcludedHandles = Handles(edit.ExcludedHandles, previous.ExcludedHandles),
            Storage = edit.Storage ?? previous.Storage,
            BrowserEnabled = edit.BrowserEnabled ?? previous.BrowserEnabled,
            Assets = edit.Assets?.Apply(previous.Assets) ?? previous.Assets,
            Documents = edit.Documents?.Apply(previous.Documents) ?? previous.Documents,
            Media = edit.Media?.Apply(previous.Media) ?? previous.Media,
        };
        if (JsonElement.DeepEquals(Serialize(previous), Serialize(next)))
        {
            return _snapshot = previous;
        }

        return await SaveNewGenerationAsync(next, cancellationToken);
    }

    public async Task PurgeAsync(CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var previous = await ReadStoredAsync(cancellationToken);
        await SaveNewGenerationAsync(previous, cancellationToken);
    }

    private async Task<AssetDeliverySettings> ReadStoredAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(Key, TotalCacheJson.Default.AssetDeliverySettings, cancellationToken) ?? new AssetDeliverySettings();

    private async Task<AssetDeliverySettings> SaveNewGenerationAsync(AssetDeliverySettings next, CancellationToken cancellationToken)
    {
        next.Generation = Guid.NewGuid();
        await settings.SaveAsync(Key, Serialize(next), TotalCachePlugin.Id, cancellationToken);
        return _snapshot = next;
    }

    private static JsonElement Serialize(AssetDeliverySettings config) => JsonSerializer.SerializeToElement(config, TotalCacheJson.Default.AssetDeliverySettings);

    private static bool ValidHandles(string[]? change, string[] previous, IAssetRegistry assets) => change is null
        || change.All(handle => !string.IsNullOrEmpty(handle) && (assets.Find(handle) is not null || previous.Contains(handle, StringComparer.Ordinal)));

    private static string[] Handles(string[]? change, string[] previous) => change is null ? previous :
        change.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
}
