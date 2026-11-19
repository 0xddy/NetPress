using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Jobs;

namespace NetPress.Plugins.TotalCache;

/// <summary>登记定期预热、站点地图发现与页面批处理。</summary>
internal static class SitemapPreload
{
    public const string DiscoverJob = "total-cache.preload";
    public const string BatchJob = "total-cache.preload-batch";

    public static Task<Job> EnqueueAsync(IJobQueue queue, PageCacheConfiguration config, CancellationToken cancellationToken) =>
        queue.EnqueueAsync(DiscoverJob, new SitemapPreloadDiscoveryPayload { Generation = config.Generation },
            new JobEnqueueOptions { UniqueKey = $"{DiscoverJob}:{config.Generation:N}" }, cancellationToken);

    public static void ConfigureServices(IServiceCollection services) => services.AddSingleton<SitemapPreloadHttp>();

    public static void Register(IJobRegistry jobs)
    {
        jobs.AddRecurring<SitemapPreloadSchedule>("total-cache.preload-schedule", "0 * * * *");
        jobs.Add<SitemapPreloadDiscovery, SitemapPreloadDiscoveryPayload>(DiscoverJob);
        jobs.Add<SitemapPreloadBatch, SitemapPreloadBatchPayload>(BatchJob);
    }

    public static bool IsCurrent(PageCacheConfiguration config, Guid generation) =>
        config.Enabled && generation != Guid.Empty && config.Generation == generation && config.PreloadBatchSize is >= 1 and <= 50;
}

internal sealed class SitemapPreloadDiscoveryPayload
{
    public Guid Generation { get; set; }
}

internal sealed class SitemapPreloadBatchPayload
{
    public Guid Generation { get; set; }
    public string[] Paths { get; set; } = [];
}

/// <summary>自动开关只控制定时触发，手动入队与定时使用同一个发现任务。</summary>
internal sealed class SitemapPreloadSchedule(PageCacheSettingsStore settings, IJobQueue queue) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var config = await settings.ReadAsync(context.CancellationToken);
        if (config.PreloadEnabled && SitemapPreload.IsCurrent(config, config.Generation)
            && SitemapPreloadAddress.Resolve(context.Services) is not null)
        {
            await SitemapPreload.EnqueueAsync(queue, config, context.CancellationToken);
        }
    }
}

/// <summary>读取站点地图索引和子图，把批准的路径分批交给作业队列。</summary>
internal sealed partial class SitemapPreloadDiscovery(PageCacheSettingsStore settings, IJobQueue queue, SitemapPreloadHttp http,
    ILogger<SitemapPreloadDiscovery> logger) : IJobHandler<SitemapPreloadDiscoveryPayload>
{
    private const int MaximumSitemaps = 64;
    private const int MaximumDepth = 4;
    private const int MaximumPages = 5000;
    private static readonly XNamespace SitemapNamespace = "http://www.sitemaps.org/schemas/sitemap/0.9";

    public async Task HandleAsync(SitemapPreloadDiscoveryPayload payload, JobContext context)
    {
        var token = context.CancellationToken;
        var config = await settings.ReadAsync(token);
        if (!SitemapPreload.IsCurrent(config, payload.Generation)
            || SitemapPreloadAddress.Resolve(context.Services) is not { } address)
        {
            return;
        }
        if (SitemapPreloadAddress.ValidatePath(config.SitemapPath) is not { } sitemap)
            throw new InvalidDataException("预热站点地图路径无效。");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(90));
        var paths = await DiscoverAsync(address, sitemap, config.ExcludedPaths, budget.Token);
        if (!SitemapPreload.IsCurrent(await settings.ReadAsync(token), payload.Generation))
            return;

        var count = 0;
        foreach (var batch in paths.Chunk(config.PreloadBatchSize))
        {
            var options = new JobEnqueueOptions
            {
                UniqueKey = FormattableString.Invariant($"{SitemapPreload.BatchJob}:{payload.Generation:N}:{context.Job.Id}:{count}"),
            };
            await queue.EnqueueAsync(SitemapPreload.BatchJob,
                new SitemapPreloadBatchPayload { Generation = payload.Generation, Paths = batch }, options, token);
            count++;
        }
        Discovered(logger, context.Job.Id, paths.Count, count);
    }

    private async Task<List<string>> DiscoverAsync(SitemapPreloadAddress address, string sitemap, string[] exclusions, CancellationToken token)
    {
        sitemap = address.RequestUri(sitemap).AbsolutePath;
        var pending = new Queue<(string Path, int Depth)>();
        var knownSitemaps = new HashSet<string>(StringComparer.Ordinal) { sitemap };
        var knownPages = new HashSet<string>(StringComparer.Ordinal) { "/" };
        var pages = new List<string> { "/" };
        pending.Enqueue((sitemap, 0));
        while (pending.TryDequeue(out var entry))
        {
            var document = await http.ReadSitemapAsync(address.RequestUri(entry.Path), token);
            var root = document.Root;
            if (root is null || (root.Name.Namespace != SitemapNamespace && root.Name.Namespace != XNamespace.None)
                || root.Name.LocalName is not ("sitemapindex" or "urlset"))
            {
                throw new InvalidDataException("无法识别预热站点地图的根元素。");
            }

            var ns = root.Name.Namespace;
            var isIndex = root.Name.LocalName == "sitemapindex";
            foreach (var item in root.Elements(ns + (isIndex ? "sitemap" : "url")))
            {
                token.ThrowIfCancellationRequested();
                if (item.Element(ns + "loc") is not { } location
                    || address.SitemapLocation(location.Value.Trim()) is not { } path)
                {
                    continue;
                }
                path = address.RequestUri(path).AbsolutePath;
                if (isIndex)
                {
                    if (!knownSitemaps.Add(path))
                        continue;
                    if (entry.Depth >= MaximumDepth || knownSitemaps.Count > MaximumSitemaps)
                        throw new InvalidDataException("预热站点地图索引超过节点或深度上限。");
                    pending.Enqueue((path, entry.Depth + 1));
                }
                else if (SitemapPreloadAddress.ValidatePath(path, exclusions) is not null && knownPages.Add(path))
                {
                    if (knownPages.Count > MaximumPages)
                        throw new InvalidDataException("预热站点地图超过页面数量上限。");
                    pages.Add(path);
                }
            }
        }

        return pages;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "站点地图预热任务 {JobId} 找到 {Pages} 个页面，已将 {Batches} 批交给队列。")]
    private static partial void Discovered(ILogger logger, long jobId, int pages, int batches);
}

/// <summary>通过匿名访问回填页面，并用缓存状态确认命中。</summary>
internal sealed partial class SitemapPreloadBatch(PageCacheSettingsStore settings, SitemapPreloadHttp http, TimeProvider time,
    ILogger<SitemapPreloadBatch> logger) : IJobHandler<SitemapPreloadBatchPayload>
{
    public async Task HandleAsync(SitemapPreloadBatchPayload payload, JobContext context)
    {
        var token = context.CancellationToken;
        var config = await settings.ReadAsync(token);
        if (!SitemapPreload.IsCurrent(config, payload.Generation) || payload.Paths is not { Length: >= 1 and <= 50 }
            || payload.Paths.Length > config.PreloadBatchSize || SitemapPreloadAddress.Resolve(context.Services) is not { } address)
        {
            return;
        }

        var hits = 0;
        var skipped = 0;
        foreach (var path in payload.Paths.Distinct(StringComparer.Ordinal))
        {
            if (SitemapPreloadAddress.ValidatePath(path, config.ExcludedPaths) is { } safePath
                && await http.WarmAsync(address.RequestUri(safePath), time, token))
            {
                hits++;
            }
            else
            {
                skipped++;
            }

            config = await settings.ReadAsync(token);
            if (!SitemapPreload.IsCurrent(config, payload.Generation))
                break;
        }

        Completed(logger, context.Job.Id, hits, skipped);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "站点地图预热批次 {JobId} 确认命中 {Hits} 个页面，跳过 {Skipped} 个页面。")]
    private static partial void Completed(ILogger logger, long jobId, int hits, int skipped);
}
