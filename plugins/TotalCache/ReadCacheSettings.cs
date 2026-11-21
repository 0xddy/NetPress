using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api;
using NetPress.Caching;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

internal sealed record ReadCacheConfiguration
{
    public bool DatabaseEnabled { get; set; }
    public bool RestEnabled { get; set; }
    public bool FragmentEnabled { get; set; }
    public int LifetimeSeconds { get; set; } = 180;
    public string Storage { get; set; } = "memory";
    public RequestCacheGroup[] Groups { get; set; } = [];
    public string[]? ExcludedQueryPaths { get; set; }
    public Guid Generation { get; set; }
}

internal sealed record ReadCacheView(bool DatabaseEnabled, bool RestEnabled, bool FragmentEnabled, int LifetimeSeconds, string Storage,
    RequestCacheGroup[] Groups, string[] ExcludedQueryPaths, string[] AvailableStorage, bool CanConfigure, bool CanPurge);

internal sealed class ReadCacheSettingsStore(ISettingStore settings, IDistributedLock writeLock)
{
    private const string Key = TotalCachePlugin.Id + ".read-cache";
    private ReadCacheConfiguration? _snapshot;

    public async ValueTask<ReadCacheConfiguration> ReadAsync(CancellationToken cancellationToken) =>
        _snapshot ??= await settings.GetAsync(Key, TotalCacheJson.Default.ReadCacheConfiguration, cancellationToken) ?? new ReadCacheConfiguration();

    public async Task<ReadCacheConfiguration> SaveAsync(ReadCacheConfiguration? change, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var existing = await settings.GetAsync(Key, TotalCacheJson.Default.ReadCacheConfiguration, cancellationToken) ?? new ReadCacheConfiguration();
        var next = (change ?? existing) with
        {
            Generation = existing.Generation,
            ExcludedQueryPaths = change?.ExcludedQueryPaths ?? existing.ExcludedQueryPaths,
        };
        if (change is not null && JsonElement.DeepEquals(JsonSerializer.SerializeToElement(next, TotalCacheJson.Default.ReadCacheConfiguration),
            JsonSerializer.SerializeToElement(existing, TotalCacheJson.Default.ReadCacheConfiguration)))
        {
            return _snapshot = existing;
        }

        next.Generation = Guid.NewGuid();
        await settings.SaveAsync(Key, JsonSerializer.SerializeToElement(next, TotalCacheJson.Default.ReadCacheConfiguration), TotalCachePlugin.Id, cancellationToken);
        return _snapshot = next;
    }
}

internal sealed class SiteReadPolicy(ReadCacheSettingsStore settings) : IPublicReadCachePolicy
{
    internal static string[] Vary(HttpContext http, RequestCacheGroup[] groups)
    {
        var headers = groups.Where(static group => group.Enabled).Select(static group => group.Source switch
        {
            "user-agent" => "User-Agent",
            "referer" => "Referer",
            _ => "Cookie",
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (headers.Length != 0 && !http.Response.HasStarted)
        {
            var existing = http.Response.Headers.GetCommaSeparatedValues("Vary");
            var missing = headers.Except(existing, StringComparer.OrdinalIgnoreCase).ToArray();
            if (missing.Length != 0)
                http.Response.Headers.AppendCommaSeparatedValues("Vary", missing);
        }
        return headers;
    }

    public async ValueTask<PublicPageCacheRule?> EvaluateAsync(string area, HttpContext http, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        var enabled = area switch
        {
            PublicReadAreas.Query => config.DatabaseEnabled,
            PublicReadAreas.Rest => config.RestEnabled,
            PublicReadAreas.Fragment => config.FragmentEnabled,
            _ => false,
        };
        if (!enabled)
            return null;
        if (http.Request.Query.ContainsKey("preview") || http.Request.Query.ContainsKey("password") || http.Request.Query["context"] == "edit"
            || area == PublicReadAreas.Query && config.ExcludedQueryPaths is { Length: > 0 } paths && CachePathRules.IsExcluded(http.Request.Path.Value ?? "/", paths))
        {
            return new PublicPageCacheRule(TimeSpan.Zero);
        }

        var variant = RequestCacheGroups.Select(http, config.Groups);
        var vary = Vary(http, config.Groups);
        if (variant.Bypass)
            return new PublicPageCacheRule(TimeSpan.Zero);
        return new PublicPageCacheRule(TimeSpan.FromSeconds(config.LifetimeSeconds), $"{config.Generation:N}:{variant.Partition}")
        {
            StoreKey = config.Storage == "memory" ? null : config.Storage,
            PublicCookies = variant.Cookies,
            VaryByHeaders = vary,
        };
    }
}

internal static class ReadCacheApi
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/read-cache", static async (HttpContext http, ReadCacheSettingsStore settings, PageCacheSettingsStore pages, ICapabilityChecker capabilities) =>
            await ViewAsync(await settings.ReadAsync(http.RequestAborted), pages, http, capabilities)).RequireCapability(TotalCachePlugin.Manage);
        group.MapPut("/read-cache", SaveAsync).RequireCapability(TotalCachePlugin.Manage);
        group.MapPost("/read-cache/fragments/{group}/purge", PurgeGroupAsync).RequireCapability(TotalCachePlugin.Purge);
        group.MapPost("/read-cache/purge", static async (ReadCacheSettingsStore settings, CancellationToken token) =>
        {
            await settings.SaveAsync(null, token);
            return Results.NoContent();
        }).RequireCapability(TotalCachePlugin.Purge);
    }

    private static async Task<IResult> PurgeGroupAsync(string group, IPublicReadCache cache, ReadCacheSettingsStore settings, CancellationToken cancellationToken)
    {
        if (group.Length is < 1 or > 64 || group is "." or ".." || !group.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'))
            return Results.BadRequest();
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.FragmentEnabled)
            return Results.Conflict();
        try
        {
            await cache.InvalidateGroupAsync(PublicReadAreas.Fragment, group, config.Storage == "memory" ? null : config.Storage, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> SaveAsync(HttpContext http, ReadCacheSettingsStore settings, PageCacheSettingsStore pages, ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        ReadCacheConfiguration? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(TotalCacheJson.Default.ReadCacheConfiguration, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (edit is null || edit.LifetimeSeconds is < 1 or > 86400 || pages.Output(edit.Storage) is null
            || edit.Groups is null || !RequestCacheGroups.Valid(edit.Groups)
            || edit.ExcludedQueryPaths is { } paths && (paths.Length > 64 || paths.Any(static path => !CachePathRules.IsExclusion(path))))
        {
            return Results.BadRequest();
        }

        return await ViewAsync(await settings.SaveAsync(edit, http.RequestAborted), pages, http, capabilities);
    }

    private static async Task<IResult> ViewAsync(ReadCacheConfiguration config, PageCacheSettingsStore pages, HttpContext http, ICapabilityChecker capabilities) =>
        Results.Json(new ReadCacheView(config.DatabaseEnabled, config.RestEnabled, config.FragmentEnabled, config.LifetimeSeconds, config.Storage,
            config.Groups, config.ExcludedQueryPaths ?? [], pages.AvailableStorage(), true,
            await capabilities.HasAsync(http.User, TotalCachePlugin.Purge, http.RequestAborted)), TotalCacheJson.Default.ReadCacheView);
}
