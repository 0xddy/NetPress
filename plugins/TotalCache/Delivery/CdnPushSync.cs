using System.Globalization;
using NetPress.Assets;
using NetPress.Jobs;
using NetPress.Media;

namespace NetPress.Plugins.TotalCache;

internal sealed class CdnSyncRequest
{
    public string Scope { get; set; } = "all";
    public string[]? Paths { get; set; }
}

internal sealed class CdnSyncBatch
{
    public Guid Generation { get; set; }
    public string Scope { get; set; } = "all";
    public string[] Paths { get; set; } = [];
    public DateTimeOffset? DueAt { get; set; }
    public int IntervalMinutes { get; set; }
    public bool Force { get; set; }
}

internal sealed class CdnPushSync(CdnDeployment deployment, CdnAdapterRegistry adapters, IJobQueue queue, TimeProvider clock)
{
    internal const string JobType = "total-cache.cdn-sync";

    internal bool CanSync(ResourceDeliverySettings config) => Connection(config) is { } connection && SourceOrigin(connection) is not null;

    internal CdnConnection? Connection(ResourceDeliverySettings config) => config.CdnEnabled && adapters.Objects(config.CdnProvider) is not null
        ? deployment.Resolve(config.CdnProvider, config.CdnOrigin) : null;

    internal static Uri? SourceOrigin(CdnConnection connection) =>
        DeliveryAddress.TryOrigin(connection.Options["SourceOrigin"], out var origin, allowHttp: true) ? origin : null;

    internal Task<Job> EnqueueAsync(ResourceDeliverySettings config, string scope, string[] paths, bool force, CancellationToken token) =>
        queue.EnqueueAsync(JobType, new CdnSyncBatch { Generation = config.CdnGeneration, Scope = scope, Paths = paths, Force = force },
            cancellationToken: token);

    internal async Task ScheduleAsync(ResourceDeliverySettings config, DateTimeOffset? previousDueAt, CancellationToken token)
    {
        if (!CanSync(config) || config.CdnSyncIntervalMinutes == 0)
            return;
        var now = clock.GetUtcNow();
        var period = TimeSpan.FromMinutes(config.CdnSyncIntervalMinutes);
        var last = previousDueAt ?? DateTimeOffset.UnixEpoch;
        var due = last.AddTicks((Math.Max(0, (now - last).Ticks) / period.Ticks + 1) * period.Ticks);
        var batch = new CdnSyncBatch { Generation = config.CdnGeneration, Scope = "static", DueAt = due, IntervalMinutes = config.CdnSyncIntervalMinutes };
        await queue.EnqueueAsync(JobType, batch, new JobEnqueueOptions
        {
            RunAt = due,
            UniqueKey = string.Create(CultureInfo.InvariantCulture, $"{JobType}:{batch.Generation:N}:{batch.IntervalMinutes}:{due.ToUnixTimeSeconds()}"),
        }, token);
    }
}

internal sealed class CdnSyncJob(ResourceDeliverySettingsStore settings, CdnPublication publication, CdnPushSync sync,
    CdnAdapterRegistry adapters, CdnSourceClient files, CdnAssetInventory inventory, DeliveryAddress address,
    IDistributedLock writeLock, PageCacheSettingsStore pages, IJobQueue jobs) : IJobHandler<CdnSyncBatch>
{
    public async Task HandleAsync(CdnSyncBatch payload, JobContext context)
    {
        var token = context.CancellationToken;
        await using var lease = await writeLock.AcquireAsync(CdnPublication.Key, token);
        var config = await settings.ReadAsync(token);
        if (config.CdnGeneration != payload.Generation || !config.CdnEnabled || (payload.DueAt.HasValue && config.CdnSyncIntervalMinutes != payload.IntervalMinutes))
            return;
        if (sync.Connection(config) is not { } connection || CdnPushSync.SourceOrigin(connection) is not { } source ||
            adapters.Objects(config.CdnProvider) is not { } provider)
        {
            throw new JobRetryException("CDN 发布连接暂不可用。", new CdnProviderException("部署未配置本站发布连接。"));
        }
        if (payload.DueAt.HasValue)
            await sync.ScheduleAsync(config, payload.DueAt, token);

        var index = await publication.ReadAsync(config, token);
        var changes = new HashSet<string>(StringComparer.Ordinal);
        var visited = new Dictionary<string, bool>(StringComparer.Ordinal);
        var paths = payload.Paths.Length != 0 ? payload.Paths : await inventory.ListAsync(payload.Scope, config, token);
        try
        {
            foreach (var raw in paths)
            {
                if (address.PurgePath(raw) is { } path && address.CanDistribute(path, config))
                    await PublishAsync(path);
            }
        }
        catch (Exception error) when (CdnFailures.IsRemote(error))
        {
            token.ThrowIfCancellationRequested();
            // 供应商响应可能含临时签名和访问凭据。作业只记录本站可用的失败原因。
            throw new JobRetryException("CDN 发布未完成，作业将重试。", new CdnProviderException("远端文件操作失败。"));
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                var invalidated = changes.Concat(payload.Force ? paths : []).Distinct(StringComparer.Ordinal).ToArray();
                if (invalidated.Length > 0 && adapters.Edge(config.CdnProvider) is not null)
                {
                    await jobs.EnqueueAsync(CdnMediaInvalidation.JobType, new CdnPurgeBatch
                    {
                        Origin = config.CdnOrigin,
                        Provider = config.CdnProvider,
                        Paths = invalidated,
                    }, cancellationToken: token);
                }
                if (changes.Count > 0)
                {
                    await publication.SaveAsync(index, token);
                    await pages.UpdateAsync(null, token);
                }
            }
        }

        async Task<bool> PublishAsync(string path)
        {
            if (visited.TryGetValue(path, out var already))
                return already;
            visited[path] = true; // CSS 可循环引用，当前节点由外层发布。

            var key = CdnObjectKeys.For(connection, path);
            await using var file = await files.ReadAsync(source, path, token);
            if (file is null)
            {
                if (index.Files.ContainsKey(path))
                {
                    await provider.DeleteAsync(connection, key, token);
                    index.Files.Remove(path);
                    changes.Add(path);
                }
                return visited[path] = false;
            }

            var dependencies = await CdnSourceClient.PrepareStylesheetAsync(file, source, connection.PublicBase, path, token);
            var valid = dependencies is not null;
            foreach (var dependency in dependencies ?? [])
            {
                if (address.PurgePath(dependency) is not { } filePath || !address.CanDistribute(filePath, config) || !await PublishAsync(filePath))
                    valid = false;
            }
            if (!valid)
            {
                if (index.Files.ContainsKey(path))
                {
                    await provider.DeleteAsync(connection, key, token);
                    index.Files.Remove(path);
                    changes.Add(path);
                }
                return visited[path] = false;
            }
            if (payload.Force || !index.Files.TryGetValue(path, out var version) || file.Version != version)
            {
                await provider.UploadAsync(connection, new CdnObject(key, file.Content, file.ContentType, file.Content.Length, file.CacheControl), token);
                index.Files[path] = file.Version;
                changes.Add(path);
            }
            return true;
        }
    }
}

internal sealed class CdnAssetInventory(IAssetRegistry assets, IMediaLibrary media, DeliveryAddress address)
{
    internal async Task<string[]> ListAsync(string scope, ResourceDeliverySettings config, CancellationToken token)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        if (scope != "media")
        {
            var category = scope switch { "theme" => AssetCategory.Theme, "plugin" => AssetCategory.Plugin, _ => AssetCategory.Other };
            foreach (var asset in assets.All.Where(static asset => asset.Kind != AssetKind.Module && !asset.Attributes.ContainsKey("integrity")))
            {
                if (address.PurgePath(asset.Url) is { } path && address.CanDistribute(path, config) &&
                    (category == AssetCategory.Other || address.Category(Microsoft.AspNetCore.Http.PathString.FromUriComponent(path)) == category))
                {
                    files.Add(path);
                }
            }
        }
        if ((scope is "all" or "media") && config.CdnMedia)
        {
            for (var page = 1; ; page++)
            {
                var result = await media.QueryAsync(new MediaQuery().Paged(page, MediaQuery.MaxPageSize), token);
                files.UnionWith(Paths(result.Items));
                if (page >= result.TotalPages)
                    break;
            }
        }
        return [.. files.Order(StringComparer.Ordinal)];
    }

    internal string[] Paths(IEnumerable<MediaItem> items) => items.SelectMany(Addresses)
        .Select(address.PurgePath).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private IEnumerable<string> Addresses(MediaItem item)
    {
        yield return item.Url;
        foreach (var size in item.Variants.Keys)
            yield return media.UrlFor(item, size);
        if (item.Storage == "local" && item.OriginalPath is { } original)
            yield return address.LocalMediaAddress(original);
        if (item.AnimatedVideoUrl is { } video)
            yield return video;
        if (item.AnimatedVideoPosterUrl is { } poster)
            yield return poster;
    }
}
