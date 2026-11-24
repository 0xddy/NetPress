using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Routing;

namespace NetPress.Plugins.TotalCache;

internal sealed record RegenerationJobPayload(Guid Generation, Guid GroupsGeneration, string Path);

/// <summary>公开页面的匿名再生与活动任务去重共用站点的后台队列。</summary>
internal sealed class PageRegeneration(PageCacheSettingsStore settings, ReadCacheSettingsStore reads, IJobQueue queue,
    IPermalinkRouter router, TimeProvider clock, IServiceProvider services)
{
    public const string Type = "total-cache.regenerate";

    public static bool IsEnabled(PageCacheConfiguration config) => config.Enabled && config.RegenerationEnabled
        && config.Generation != Guid.Empty && config.RegenerationDelaySeconds is >= 1 and <= 3600;

    public static bool IsCurrent(PageCacheConfiguration config, Guid groups, RegenerationJobPayload payload) =>
        IsEnabled(config) && config.Generation == payload.Generation && groups == payload.GroupsGeneration;

    public async ValueTask SavedAsync(ContentSaved change, CancellationToken token)
    {
        if (change.Before is not { Status: ContentStatus.Published, IsProtected: false } before
            || change.Content is not { Status: ContentStatus.Published, IsProtected: false } current
            || SitemapPreloadAddress.Resolve(services) is null)
        {
            return;
        }

        var config = await settings.ReadAsync(token);
        if (!IsEnabled(config) || router.PermalinkFor(current) is not { } path
            || !string.Equals(path, router.PermalinkFor(before), StringComparison.Ordinal))
        {
            return;
        }

        var groups = (await reads.ReadAsync(token)).Generation;
        var archive = config.CacheArchives ? router.ArchiveFor(current.Type) : null;
        foreach (var candidate in new[] { path, router.FrontPage(), archive }.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            await EnqueueAsync(config, groups, candidate, token);
        }
    }

    public async ValueTask StaleAsync(PageCacheConfiguration config, PathString path, CancellationToken token)
    {
        var groups = (await reads.ReadAsync(token)).Generation;
        await EnqueueAsync(config, groups, path.ToUriComponent(), token);
    }

    private async Task EnqueueAsync(PageCacheConfiguration config, Guid groups, string path, CancellationToken token)
    {
        if (SitemapPreloadAddress.ValidatePath(path, config.ExcludedPaths) is not { } safePath)
        {
            return;
        }

        safePath = PathString.FromUriComponent(safePath).ToUriComponent();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(safePath)));
        var payload = new RegenerationJobPayload(config.Generation, groups, safePath);
        await queue.EnqueueAsync(Type, payload, new JobEnqueueOptions
        {
            UniqueKey = $"{Type}:{config.Generation:N}:{groups:N}:{hash}",
            RunAt = clock.GetUtcNow().AddSeconds(config.RegenerationDelaySeconds),
        }, token);
    }
}

internal sealed class PageRegenerationJob(PageCacheSettingsStore settings, ReadCacheSettingsStore reads,
    IDistributedLock writeLock, SitemapPreloadHttp http, TimeProvider clock) : IJobHandler<RegenerationJobPayload>
{
    public async Task HandleAsync(RegenerationJobPayload payload, JobContext context)
    {
        var token = context.CancellationToken;
        // 配置更新与正在访问来源的任务串行，过期配置永远不能启动一次新的再生请求。
        await using var lease = await writeLock.AcquireAsync(PageCacheSettingsStore.Key, token);
        var config = await settings.ReadAsync(token);
        var groups = (await reads.ReadAsync(token)).Generation;
        if (!PageRegeneration.IsCurrent(config, groups, payload)
            || SitemapPreloadAddress.ValidatePath(payload.Path, config.ExcludedPaths) is not { } path
            || SitemapPreloadAddress.Resolve(context.Services) is not { } address)
        {
            return;
        }

        try
        {
            await http.RegenerateAsync(address.RequestUri(path), clock, token);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new JobRetryException("无法从已配置的站点源刷新页面缓存。", error);
        }
    }
}
