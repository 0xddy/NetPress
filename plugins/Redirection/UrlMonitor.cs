using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Plugins.Redirection.Data;
using NetPress.Routing;

namespace NetPress.Plugins.Redirection;

/// <summary>与内容事务一起持久化的 URL 变更线索；处理时仍读取当前内容，避免重试把快照回退。</summary>
public sealed class UrlChangeJob
{
    public long ContentId { get; set; }
    public string Type { get; set; } = "";
    public string OldUrl { get; set; } = "";
}

/// <summary>保存后立即应用，并由事务内排队的任务兜底；重复处理不会覆盖用户创建的规则。</summary>
internal sealed class UrlMonitor(RedirectionStore store, RedirectionDbContext db, IServiceProvider services,
    IPermalinkRouter router, IContentTypeRegistry types, IJobQueue jobs, IDistributedLock locks, TimeProvider clock) : IContentCommitParticipant, IJobHandler<UrlChangeJob>
{
    public const string ChangeJob = "redirection.url-change";
    public const string MaintenanceJob = "redirection.maintenance";
    // 内容存储构造时创建事务参与者；只在保存完成/后台校准时反向取得内容存储，避免构造环。
    private IContentStore Contents => services.GetRequiredService<IContentStore>();

    public async ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken)
    {
        if (!PublicType(change.Content.Type))
            return;
        await jobs.EnqueueAsync(ChangeJob, Payload(change), new JobEnqueueOptions { UniqueKey = $"redirection:content:{change.Content.Id}:{change.Content.Version}" }, cancellationToken);
        if (change.Before is { } before && (before.Slug != change.Content.Slug || before.ParentId != change.Content.ParentId))
            await QueueMaintenanceAsync(cancellationToken);
    }

    public async ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken)
    {
        if (PublicType(content.Type))
            await jobs.EnqueueAsync(ChangeJob, new UrlChangeJob { ContentId = content.Id, Type = content.Type }, new JobEnqueueOptions { UniqueKey = $"redirection:delete:{content.Id}" }, cancellationToken);
    }

    public ValueTask SavedAsync(ContentSaved change, CancellationToken ct) => PublicType(change.Content.Type) ? new ValueTask(ApplyAsync(Payload(change), ct)) : ValueTask.CompletedTask;
    public ValueTask DeletedAsync(ContentRef content, CancellationToken ct) => PublicType(content.Type) ? new ValueTask(ApplyAsync(new UrlChangeJob { ContentId = content.Id, Type = content.Type }, ct)) : ValueTask.CompletedTask;
    public Task HandleAsync(UrlChangeJob payload, JobContext context) => ApplyAsync(payload, context.CancellationToken);

    public async ValueTask QueueMaintenanceAsync(CancellationToken ct) =>
        _ = await jobs.EnqueueAsync(MaintenanceJob, new JobEnqueueOptions { UniqueKey = MaintenanceJob }, ct);

    public async Task ReconcileAsync(CancellationToken ct)
    {
        var names = types.All.Where(static type => type.IsPublic && type.Permalink is not null).Select(static type => type.Name).ToArray();
        if (names.Length == 0)
            return;
        var query = new ContentQuery { Types = names, Statuses = ContentStatus.All, PageSize = ContentQuery.MaxPageSize, NoCache = true };
        while (true)
        {
            var page = await Contents.QueryAsync(query, ct);
            foreach (var content in page.Items)
                await ApplyAsync(new UrlChangeJob { ContentId = content.Id, Type = content.Type }, ct);
            if (!page.HasNext)
                break;
            query = query with { Page = query.Page + 1 };
        }
        // 删除事件错过或停用期间被删除的内容，也在校准时收口。
        var last = 0L;
        while (true)
        {
            var snapshots = await db.ContentUrls.AsNoTracking().Where(x => x.ContentId > last).OrderBy(static x => x.ContentId).Take(200).ToListAsync(ct);
            if (snapshots.Count == 0)
                break;
            foreach (var snapshot in snapshots)
            {
                if (await Contents.GetAsync(snapshot.ContentId, ct) is null)
                    await ApplyAsync(new UrlChangeJob { ContentId = snapshot.ContentId, Type = snapshot.Type }, ct);
            }
            last = snapshots[^1].ContentId;
        }
    }

    private async Task ApplyAsync(UrlChangeJob change, CancellationToken ct)
    {
        // 即时事件与持久任务可同时到达；拿宿主跨实例锁后再读最新内容，旧任务不能回退快照。
        await using var lease = await locks.AcquireAsync("netpress.redirection:url-monitor", ct);
        var settings = await store.SettingsAsync(ct);
        var candidates = await Contents.QueryAsync(new ContentQuery { Ids = [change.ContentId], Statuses = ContentStatus.All, PageSize = 1, NoCache = true }, ct);
        var current = candidates.Items.Count == 0 ? null : candidates.Items[0];
        var target = current is { IsPublished: true } ? router.PermalinkFor(current) : null;
        var removed = current is null || current.Status == ContentStatus.Trashed;
        var monitor = settings.MonitorTypes.Contains(change.Type, StringComparer.Ordinal) &&
            await db.Groups.AnyAsync(group => group.Id == settings.MonitorGroupId && group.Module == 1, ct);
        if (target is not null && change.OldUrl.Length == 0)
        {
            var currentSnapshot = await db.ContentUrls.AsNoTracking().SingleOrDefaultAsync(x => x.ContentId == change.ContentId, ct);
            if (currentSnapshot?.Url == target)
                return;
        }
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var snapshot = await db.ContentUrls.SingleOrDefaultAsync(x => x.ContentId == change.ContentId, ct);
        var oldUrls = new[] { snapshot?.Url ?? "", change.OldUrl }.Where(url => url.Length > 0 && url != target).Distinct(StringComparer.Ordinal).ToArray();
        if (target is not null && snapshot?.Url == target && oldUrls.Length == 0)
        {
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return;
        }
        if (monitor && (target is not null || (removed && settings.MonitorTrash)))
        {
            var owned = await db.Rules.Where(x => x.ManagedContentId == change.ContentId).ToListAsync(ct);
            foreach (var row in owned)
            {
                if (target is not null && (row.Url == Append(target, row.ManagedSuffix) || (row.IsRegex && row.Url == AssociatedSource(target))))
                {
                    db.Rules.Remove(row);
                    continue;
                }
                var rule = RedirectionStore.ToRule(row);
                var destination = target is null ? "/" : row.IsRegex ? target.TrimEnd('/') + "$1" : Append(target, row.ManagedSuffix);
                var enabled = target is not null;
                if (rule.Target == destination && rule.Action == "url" && rule.Enabled == enabled && rule.Code == 301)
                    continue;
                rule.Target = destination;
                rule.Action = "url";
                rule.Enabled = enabled;
                rule.Code = 301;
                await store.SaveRuleAsync(rule, row.Id, ct, change.ContentId, row.ManagedSuffix);
            }
            await store.SaveAsync(ct);
            foreach (var oldUrl in oldUrls)
            {
                if (!RuleValidation.SafeTarget(oldUrl) || !oldUrl.StartsWith('/') || oldUrl == "/")
                    continue;
                if (!await db.Rules.AnyAsync(row => !row.IsRegex && row.Url == oldUrl, ct))
                    await CreateAsync(oldUrl, target, regex: false, change.ContentId, settings, ct);
                if (settings.AssociatedRedirects)
                {
                    var suffix = settings.AssociatedPath.Length == 0 ? "" : "/" + settings.AssociatedPath;
                    var source = suffix.Length == 0 ? AssociatedSource(oldUrl) : Append(oldUrl, suffix);
                    if (!await db.Rules.AnyAsync(row => row.Url == source, ct))
                        await CreateAsync(source, target, regex: suffix.Length == 0, change.ContentId, settings, ct, suffix);
                }
            }
        }
        if (target is not null && snapshot?.Url != target)
        {
            if (snapshot is null)
            {
                snapshot = new ContentUrlRow { ContentId = change.ContentId, Type = change.Type };
                db.ContentUrls.Add(snapshot);
            }
            snapshot.Url = target;
            snapshot.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        }
        else if (removed && snapshot is not null)
        {
            db.ContentUrls.Remove(snapshot);
        }
        await store.SaveAsync(ct);
        await transaction.CommitAsync(ct);
        store.Invalidate();
        // 校准可能覆盖整站；不把所有规则和快照留在作用域的跟踪器里。
        db.ChangeTracker.Clear();
    }

    private async Task CreateAsync(string source, string? target, bool regex, long contentId, RedirectionSettings settings, CancellationToken ct, string suffix = "")
    {
        await store.SaveRuleAsync(new RedirectRule
        {
            Url = source,
            Target = target is null ? "/" : regex ? target.TrimEnd('/') + "$1" : Append(target, suffix),
            Regex = regex,
            IgnoreCase = settings.DefaultIgnoreCase,
            IgnoreSlash = settings.DefaultIgnoreSlash,
            Query = "pass",
            Action = "url",
            Enabled = target is not null,
            Code = 301,
            GroupId = settings.MonitorGroupId,
        }, 0, ct, contentId, suffix);
    }

    private static string AssociatedSource(string url) => "^" + Regex.Escape(url.TrimEnd('/')) + "(/[^?]*)(?:\\?.*)?$";
    private static string Append(string url, string suffix) => suffix.Length == 0 ? url : url.TrimEnd('/') + suffix;
    private bool PublicType(string type) => types.Find(type) is { IsPublic: true, Permalink: not null };
    private UrlChangeJob Payload(ContentSaved change) => new()
    {
        ContentId = change.Content.Id,
        Type = change.Content.Type,
        OldUrl = change.Before is { IsPublished: true } before ? router.PermalinkFor(before) ?? "" : "",
    };
}

/// <summary>按小时执行日志清理和 URL 校准，也可由管理页或原生 job 命令显式排队。</summary>
internal sealed class RedirectionMaintenance(RedirectionStore store, UrlMonitor monitor) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        await store.CleanupAsync(context.CancellationToken);
        await monitor.ReconcileAsync(context.CancellationToken);
    }
}
