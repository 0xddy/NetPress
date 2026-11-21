using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Jobs;

namespace NetPress.Plugins.SeoTools;

internal sealed class SeoLinkCounts
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? Outgoing { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? Incoming { get; set; }
}

/// <summary>在同一事务中替换正文边、来源摘要和受地址变化影响的反向索引。</summary>
internal sealed class SeoLinkGraph(SeoLinkDbContext db, SeoLinkTargets targets, IContentStore contents, SeoStore settings,
    IDistributedLock locks)
{
    internal const string LockName = SeoToolsPlugin.Id + ":text-links";
    internal static readonly ContentNumericOrder OutgoingOrder = new($"""
        SELECT id AS content_id, version AS content_version, outgoing AS sort_value
        FROM netpress_seo_tools_link_sources
        """, Descending: true, PublicOnly: true);
    internal static readonly ContentNumericOrder IncomingOrder = new($"""
        SELECT source.id AS content_id, source.version AS content_version, 0 AS sort_value
        FROM netpress_seo_tools_link_sources source
        WHERE NOT EXISTS (SELECT 1 FROM netpress_seo_tools_link_edges edge WHERE edge.target_id = source.id)
        UNION ALL
        SELECT edge.target_id AS content_id, NULL AS content_version, SUM(edge.count) AS sort_value
        FROM netpress_seo_tools_link_edges edge
        WHERE edge.target_id IS NOT NULL
        GROUP BY edge.target_id
        """, Descending: true, PublicOnly: true);
    private readonly Dictionary<(long Id, int Version), SeoLinkCounts> _read = [];

    public async Task<SeoLinkCounts> ReadAsync(Content content, CancellationToken cancellationToken)
    {
        if (!IsPublic(content) || !(await settings.GetAsync(cancellationToken)).Features.TextLinkCounter)
            return new SeoLinkCounts();
        var key = (content.Id, content.Version);
        if (_read.TryGetValue(key, out var cached))
            return cached;

        var outgoing = await db.Sources.AsNoTracking().Where(row => row.Id == content.Id && row.Version == content.Version)
            .Select(static row => (int?)row.Outgoing).SingleOrDefaultAsync(cancellationToken);
        var incoming = await db.Edges.Where(row => row.TargetId == content.Id)
            .SumAsync(static row => (long)row.Count, cancellationToken);
        return _read[key] = new SeoLinkCounts { Outgoing = outgoing, Incoming = outgoing is null && incoming == 0 ? null : incoming };
    }

    public async Task RefreshAsync(long id, bool force, CancellationToken cancellationToken)
    {
        if (!(await settings.GetAsync(cancellationToken)).Features.TextLinkCounter)
            return;

        await using var lease = await locks.AcquireAsync(LockName, cancellationToken);
        var latest = await contents.GetAsync(id, cancellationToken);
        var source = latest is not null && IsPublic(latest) ? latest : null;
        var stored = await db.Sources.SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        IReadOnlyList<string> addresses = source is null ? [] : await targets.AddressesAsync(source, cancellationToken);
        var addressList = string.Join('\n', addresses.Order(StringComparer.Ordinal));
        if (!force && source is not null && stored?.Version == source.Version && stored.Addresses == addressList)
            return;

        var scan = source is null ? null : await targets.ScanAsync(source, cancellationToken);
        var affected = stored?.Addresses != addressList || source is null
            ? await ReassignAsync(id, addresses, cancellationToken)
            : [];
        // 排队和即时路径都读最新版本。等待渲染时若已有新提交，下一条事务作业处理。
        if ((await contents.GetAsync(id, cancellationToken))?.Version != latest?.Version)
            return;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Edges.Where(row => row.SourceId == id).ExecuteDeleteAsync(cancellationToken);
        foreach (var (edge, target) in affected)
            edge.TargetId = target;
        if (scan is not null && source is not null)
        {
            if (stored is null)
            {
                stored = new SeoLinkSource { Id = id };
                db.Sources.Add(stored);
            }
            stored.Version = source.Version;
            stored.Outgoing = scan.Outgoing;
            stored.Addresses = addressList;
            foreach (var anchor in scan.Anchors)
            {
                db.Edges.Add(new SeoLinkEdge
                {
                    SourceId = id,
                    AddressKey = Key(anchor.Address),
                    Address = anchor.Address,
                    TargetId = anchor.TargetId,
                    Count = anchor.Count,
                });
            }
        }
        else if (stored is not null)
        {
            db.Sources.Remove(stored);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        _read.Clear();
    }

    private async Task<List<(SeoLinkEdge Edge, long? Target)>> ReassignAsync(long id, IReadOnlyList<string> addresses,
        CancellationToken cancellationToken)
    {
        var keys = addresses.Select(Key).ToArray();
        var affected = await db.Edges.Where(row => row.SourceId != id && (row.TargetId == id || keys.Contains(row.AddressKey)))
            .ToListAsync(cancellationToken);
        var resolved = new Dictionary<string, long?>(StringComparer.Ordinal);
        var changed = new List<(SeoLinkEdge Edge, long? Target)>();
        foreach (var edge in affected)
        {
            if (!resolved.TryGetValue(edge.Address, out var target))
                resolved[edge.Address] = target = await targets.ResolveAsync(edge.Address, cancellationToken);
            if (edge.TargetId != target)
                changed.Add((edge, target));
        }
        return changed;
    }

    private static string Key(string path) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    internal static bool IsPublic(Content content) => content.IsPublished && !content.IsProtected;

    internal async Task RemoveUnavailableAsync(CancellationToken cancellationToken)
    {
        long after = 0;
        while (true)
        {
            var ids = await db.Sources.AsNoTracking().Where(row => row.Id > after)
                .OrderBy(static row => row.Id).Select(static row => row.Id).Take(100).ToArrayAsync(cancellationToken);
            if (ids.Length == 0)
                return;
            foreach (var id in ids)
            {
                if (await contents.GetAsync(id, cancellationToken) is not { IsPublished: true, IsProtected: false })
                    await RefreshAsync(id, force: false, cancellationToken);
            }
            after = ids[^1];
        }
    }
}

/// <summary>与内容事务一同记录重建线索。提交后即时更新，作业负责重试。</summary>
internal sealed partial class SeoLinkCommit(IContentTypeRegistry types, SeoStore settings, IJobQueue jobs, IServiceProvider services,
    ILogger<SeoLinkCommit> logger)
    : IContentCommitParticipant, IJobHandler<long>
{
    internal const string JobType = "seo-tools.text-link-change";

    public ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken) =>
        SeoLinkGraph.IsPublic(change.Content) || change.Before is { } before && SeoLinkGraph.IsPublic(before)
            ? QueueAsync(change.Content.Ref, change.Content.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken)
            : ValueTask.CompletedTask;

    public ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken) => QueueAsync(content, "delete", cancellationToken);

    private async ValueTask QueueAsync(ContentRef content, string version, CancellationToken cancellationToken)
    {
        if (Supports(content.Type) && (await settings.GetAsync(cancellationToken)).Features.TextLinkCounter)
            _ = await jobs.EnqueueAsync(JobType, content.Id, new JobEnqueueOptions { UniqueKey = $"seo-links:{content.Id}:{version}" }, cancellationToken);
    }

    public Task HandleAsync(long payload, JobContext context) =>
        services.GetRequiredService<SeoLinkGraph>().RefreshAsync(payload, force: false, context.CancellationToken);

    public async ValueTask RefreshAsync(ContentRef content, CancellationToken cancellationToken)
    {
        if (!Supports(content.Type))
            return;
        try
        {
            await services.GetRequiredService<SeoLinkGraph>().RefreshAsync(content.Id, force: false, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RefreshFailed(logger, content.Id, exception);
        }
    }

    private bool Supports(string type) => types.Find(type) is { } definition && SeoToolsPlugin.IsManagedType(definition);

    [LoggerMessage(1, LogLevel.Warning, "内容 {ContentId} 的内链未能即时更新，交给作业重试。")]
    private static partial void RefreshFailed(ILogger logger, long contentId, Exception exception);
}

/// <summary>首次安装、历史索引和固定链接设置变化按已发布内容分页重建。</summary>
internal sealed class SeoLinkBackfill(IContentStore contents, IContentTypeRegistry types, SeoLinkGraph graph, SeoStore settings) : IJobHandler<bool>
{
    internal const string JobType = "seo-tools.text-links-backfill";

    public async Task HandleAsync(bool force, JobContext context)
    {
        var cancellationToken = context.CancellationToken;
        var names = types.All.Where(SeoToolsPlugin.IsManagedType).Select(static type => type.Name).ToArray();
        if (names.Length == 0 || !(await settings.GetAsync(cancellationToken)).Features.TextLinkCounter)
            return;
        await graph.RemoveUnavailableAsync(cancellationToken);
        var query = new ContentQuery { Types = names, Statuses = [ContentStatus.Published], NoCache = true, Order = ContentOrder.PublishedAscending, PageSize = 50 };
        while (true)
        {
            var page = await contents.QueryAsync(query, cancellationToken);
            if (page.Items.Count == 0)
                break;
            foreach (var content in page.Items)
                await graph.RefreshAsync(content.Id, force, cancellationToken);
            var last = page.Items[^1];
            query = query with { PublishedAfterCursor = new ContentCursor(last.PublishedAt ?? last.CreatedAt, last.Id) };
        }
    }

    internal static Task<Job> QueueAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<IJobQueue>().EnqueueAsync(JobType, true, cancellationToken: cancellationToken);
}
