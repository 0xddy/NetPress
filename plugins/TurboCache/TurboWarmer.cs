using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Routing;

namespace NetPress.Plugins.TurboCache;

internal sealed record TurboWarmBatchPayload
{
    public Guid Generation { get; set; }
    public string[] Paths { get; set; } = [];
}

/// <summary>基于进程内 <see cref="IPublicPageWarmer"/> 的零配置页面预热引擎。</summary>
internal sealed partial class TurboWarmer(
    TurboSettingsStore settings,
    IPublicPageWarmer warmer,
    IContentStore contents,
    IContentTypeRegistry types,
    IPermalinkRouter router,
    IJobQueue jobs,
    ILogger<TurboWarmer> logger)
{
    public const string ScheduledJob = "turbo-cache.scheduled-warm";
    public const string BatchJob = "turbo-cache.warm-batch";
    private const int MaximumUrls = 500;

    public async Task<TurboWarmResultView> WarmSiteAsync(CancellationToken cancellationToken) =>
        (await TryWarmSiteAsync(cancellationToken)).Result;

    /// <summary>执行一次整站预热并返回结果及是否实际执行（未启用缓存时直接返回未执行，供响应头区分真实长操作与快返回）。</summary>
    public async Task<(TurboWarmResultView Result, bool Executed)> TryWarmSiteAsync(CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled)
            return (new TurboWarmResultView(0, 0, 0, []), false);

        var watch = Stopwatch.StartNew();
        var urls = await CollectPublicPathsAsync(config.ExcludedPaths, cancellationToken);
        var warmed = 0;
        var failed = 0;
        foreach (var url in urls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var status = await warmer.WarmAsync(url, cancellationToken);
                if (status == StatusCodes.Status200OK)
                    warmed++;
                else
                    failed++;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
                WarmPathFailed(logger, url, error);
            }
        }

        return (new TurboWarmResultView(warmed, failed, watch.ElapsedMilliseconds, [.. urls]), true);
    }

    public async Task EnqueueContentWarmAsync(Content content, CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || !config.AutoWarmOnSave || !content.IsPublished)
            return;

        var urls = new HashSet<string>(StringComparer.Ordinal) { "/" };
        if (router.PermalinkFor(content) is { Length: > 0 } permalink
            && TurboPathRules.IsSitePath(permalink)
            && !TurboPathRules.IsExcluded(permalink, config.ExcludedPaths))
        {
            urls.Add(permalink);
        }

        await jobs.EnqueueAsync(BatchJob, new TurboWarmBatchPayload
        {
            Generation = config.Generation,
            Paths = [.. urls],
        }, new JobEnqueueOptions
        {
            UniqueKey = $"{BatchJob}:content:{content.Id}:{config.Generation:N}",
        }, cancellationToken);
    }

    public async Task HandleBatchAsync(TurboWarmBatchPayload payload, CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || config.Generation != payload.Generation)
            return;

        foreach (var path in payload.Paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TurboPathRules.IsSitePath(path) || TurboPathRules.IsExcluded(path, config.ExcludedPaths))
                continue;
            try
            {
                await warmer.WarmAsync(path, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                WarmPathFailed(logger, path, error);
            }
        }
    }

    private async Task<List<string>> CollectPublicPathsAsync(string[] exclusions, CancellationToken cancellationToken)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!TurboPathRules.IsExcluded("/", exclusions) && seen.Add("/"))
            result.Add("/");

        var publicTypes = types.All.Where(static t => t.IsPublic && t.Permalink is not null).Select(static t => t.Name).ToArray();
        if (publicTypes.Length == 0)
            return result;

        var page = 1;
        while (result.Count < MaximumUrls)
        {
            var batch = await contents.QueryAsync(new ContentQuery
            {
                Types = publicTypes,
                Statuses = [ContentStatus.Published],
                Page = page,
                PageSize = 50,
                NoCache = true,
            }, cancellationToken);

            foreach (var item in batch.Items)
            {
                if (result.Count >= MaximumUrls)
                    break;
                if (router.PermalinkFor(item) is { Length: > 0 } url
                    && TurboPathRules.IsSitePath(url)
                    && !TurboPathRules.IsExcluded(url, exclusions)
                    && seen.Add(url))
                {
                    result.Add(url);
                }
            }

            if (!batch.HasNext)
                break;
            page++;
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "TurboCache 预热路径 {Path} 时返回非预期异常。")]
    private static partial void WarmPathFailed(ILogger logger, string path, Exception error);
}

internal sealed class TurboScheduledWarmJob(TurboSettingsStore settings, TurboWarmer warmer) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var config = await settings.ReadAsync(context.CancellationToken);
        if (config.Enabled && config.ScheduledWarmEnabled)
            await warmer.WarmSiteAsync(context.CancellationToken);
    }
}

internal sealed class TurboWarmBatchJob(TurboWarmer warmer) : IJobHandler<TurboWarmBatchPayload>
{
    public Task HandleAsync(TurboWarmBatchPayload payload, JobContext context) =>
        warmer.HandleBatchAsync(payload, context.CancellationToken);
}
