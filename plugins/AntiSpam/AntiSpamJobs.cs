using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Plugins.AntiSpam.Data;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Plugins.AntiSpam;

/// <summary>
/// 延迟 30 秒执行的人工反馈与信誉学习任务：
/// 执行前核对评论最新状态与版本号（自动跳过被管理员「撤销」的操作），仅在方向相反或漏网垃圾时回传 Akismet。
/// </summary>
internal sealed class AntiSpamFeedbackJob(
    ICommentStore comments,
    IContentStore contents,
    AntiSpamDbContext db,
    AntiSpamReputationStore reputationStore,
    AntiSpamSettingsStore settingsStore,
    AkismetClient akismet,
    ISiteInfo siteInfo,
    IPermalinkRouter permalinks,
    TimeProvider clock) : IJobHandler<AntiSpamFeedbackPayload>
{
    public async Task HandleAsync(AntiSpamFeedbackPayload payload, JobContext context)
    {
        var ct = context.CancellationToken;
        var comment = await comments.GetAsync(payload.CommentId, ct);
        if (comment is null
            || comment.Version != payload.ExpectedVersion
            || !string.Equals(comment.Status, payload.ExpectedStatus, StringComparison.Ordinal))
        {
            // 管理员已在 30 秒内撤销或修改状态，自动跳过。
            return;
        }

        var markAsSpam = payload.TargetLabel == AntiSpamIds.FeedbackStatuses.MarkedSpam;
        var evt = await db.Events
            .Where(e => e.CommentId == comment.Id)
            .OrderByDescending(static e => e.Id)
            .FirstOrDefaultAsync(ct);

        if (evt is not null
            && evt.FeedbackVersion == comment.Version
            && string.Equals(evt.FeedbackStatus, payload.TargetLabel, StringComparison.Ordinal))
        {
            return;
        }

        var publicSite = siteInfo.Current.ForPublic();
        var snapshot = evt is not null
            ? DeserializeSnapshot(evt.RequestSnapshotJson)
            : await BuildFallbackSnapshotAsync(comment, publicSite, ct);

        var targets = snapshot.ReputationTargets.Length > 0
            ? AntiSpamReputationStore.ParseTargets(snapshot.ReputationTargets)
            : BuildFallbackTargets(comment, publicSite);

        if (evt is null)
        {
            var canonical = AntiSpamCanonicalizer.Analyze(comment.Body, comment.AuthorName, comment.AuthorUrl, null, bodyAlreadySanitized: true);
            var normalizedIp = AntiSpamLexicon.NormalizeIp(comment.AuthorIp);
            var salt = publicSite.Uid.ToString("N");
            snapshot.ReputationTargets = [.. targets.Select(static t => AntiSpamReputationStore.EncodeTarget(t.Kind, t.KeyHash, t.DisplayKey))];
            evt = new AntiSpamEventRow
            {
                OperationKey = $"manual:{comment.Id.ToString(CultureInfo.InvariantCulture)}:{comment.Version.ToString(CultureInfo.InvariantCulture)}",
                CommentId = comment.Id,
                CommentVersion = comment.Version,
                ContentId = comment.ContentId,
                OccurredAt = clock.GetUtcNow().UtcDateTime,
                Source = AntiSpamIds.Sources.Live,
                Engine = AntiSpamIds.Engines.Local,
                SuggestedVerdict = AntiSpamIds.Verdicts.Ham,
                FinalStatus = comment.Status,
                Score = 0,
                DimensionsHit = 0,
                SignalsJson = "[]",
                BodyHash = canonical.BodyHash,
                IpHash = normalizedIp.Length > 0 ? AntiSpamLexicon.SaltedHash(salt, AntiSpamIds.ReputationKinds.Ip, normalizedIp) : "",
                AuthorKeyHash = "",
                IpDisplay = AntiSpamReputationStore.MaskIp(normalizedIp),
                EmailDomain = AntiSpamLexicon.ExtractEmailDomain(comment.AuthorEmail),
                UrlDomain = canonical.ExternalDomains.FirstOrDefault() ?? "",
                AuthorName = comment.AuthorName.Length > 200 ? comment.AuthorName[..200] : comment.AuthorName,
                BodyExcerpt = canonical.Excerpt,
                RequestSnapshotJson = JsonSerializer.Serialize(snapshot, AntiSpamJson.Default.AntiSpamRequestSnapshot),
                AkismetGuid = "",
                FeedbackStatus = AntiSpamIds.FeedbackStatuses.None,
            };
            db.Events.Add(evt);
        }

        // 若本地信誉尚未按本次目标方向更新，先应用本地人工信誉（防云重试导致信誉重复加权）。
        var alreadyAppliedLocal = evt.FeedbackVersion == comment.Version && evt.FeedbackStatus == payload.TargetLabel;
        if (!alreadyAppliedLocal)
        {
            var (appliedWeight, appliedAt) = await reputationStore.ApplyHumanFeedbackAsync(
                targets,
                markAsSpam,
                snapshot.ReputationSpamApplied,
                snapshot.ReputationAppliedAt,
                ct);
            snapshot.ReputationSpamApplied = appliedWeight;
            snapshot.ReputationAppliedAt = appliedAt;
            evt.FeedbackStatus = payload.TargetLabel;
            evt.FeedbackVersion = comment.Version;
            evt.FinalStatus = comment.Status;
            evt.RequestSnapshotJson = JsonSerializer.Serialize(snapshot, AntiSpamJson.Default.AntiSpamRequestSnapshot);
            await db.SaveChangesAsync(ct);
        }

        // 决定是否需要向 Akismet 回传样本：仅在云端曾判错或人工标记漏网垃圾且已配 Key 时发送。
        var settings = await settingsStore.ReadAsync(ct);
        var apiKey = settingsStore.ResolveApiKey(settings);
        if (string.IsNullOrEmpty(apiKey) || string.IsNullOrWhiteSpace(snapshot.UserIp))
        {
            return;
        }

        var shouldSendCloud = markAsSpam
            ? (!snapshot.AkismetEvaluated || snapshot.AkismetIsSpam == false)
            : (snapshot.AkismetEvaluated && snapshot.AkismetIsSpam == true);

        if (!shouldSendCloud)
        {
            return;
        }

        try
        {
            await akismet.SubmitFeedbackAsync(apiKey, snapshot, markAsSpam, settings.AkismetTestMode, ct);
        }
        catch (AkismetTransientException ex)
        {
            throw new JobRetryException(ex.Message, ex);
        }
    }

    private async Task<AntiSpamRequestSnapshot> BuildFallbackSnapshotAsync(Comment comment, SiteInfo publicSite, CancellationToken ct)
    {
        var content = await contents.GetAsync(comment.ContentId, ct);
        var path = content is not null ? permalinks.PermalinkFor(content) : null;
        return new AntiSpamRequestSnapshot
        {
            Blog = publicSite.PublicUrl,
            Permalink = path is not null ? publicSite.PublicAbsolute(path) : null,
            CommentType = comment.ParentId is null ? "comment" : "reply",
            UserIp = AntiSpamLexicon.NormalizeIp(comment.AuthorIp),
            UserAgent = comment.AuthorUserAgent,
            AuthorName = comment.AuthorName,
            AuthorEmail = comment.AuthorEmail,
            AuthorUrl = comment.AuthorUrl,
            Content = comment.Body,
            CommentDateUtc = comment.CreatedAt,
            PostModifiedUtc = content?.UpdatedAt,
            BlogLang = content?.Locale ?? publicSite.Locale,
        };
    }

    private static List<(string Kind, string KeyHash, string DisplayKey)> BuildFallbackTargets(Comment comment, SiteInfo publicSite)
    {
        var canonical = AntiSpamCanonicalizer.Analyze(comment.Body, comment.AuthorName, comment.AuthorUrl, null, bodyAlreadySanitized: true);
        return AntiSpamReputationStore.BuildReputationTargets(
            publicSite.Uid.ToString("N"),
            AntiSpamLexicon.NormalizeIp(comment.AuthorIp),
            AntiSpamLexicon.ExtractEmailDomain(comment.AuthorEmail),
            canonical.ExternalDomains);
    }

    internal static AntiSpamRequestSnapshot DeserializeSnapshot(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AntiSpamRequestSnapshot();
        }

        try
        {
            return JsonSerializer.Deserialize(json, AntiSpamJson.Default.AntiSpamRequestSnapshot) ?? new AntiSpamRequestSnapshot();
        }
        catch (JsonException)
        {
            return new AntiSpamRequestSnapshot();
        }
    }
}

/// <summary>处理 Akismet <c>X-akismet-recheck-after</c> 延时复查请求。</summary>
internal sealed class AntiSpamRecheckJob(
    ICommentStore comments,
    IVersionedCommentStore versionedComments,
    AntiSpamDbContext db,
    AntiSpamSettingsStore settingsStore,
    AkismetClient akismet,
    AntiSpamPipeline pipeline,
    TimeProvider clock) : IJobHandler<AntiSpamRecheckPayload>
{
    public async Task HandleAsync(AntiSpamRecheckPayload payload, JobContext context)
    {
        var ct = context.CancellationToken;
        var comment = await comments.GetAsync(payload.CommentId, ct);
        if (comment is null
            || comment.Version != payload.ExpectedVersion
            || comment.Status is not (CommentStatus.Approved or CommentStatus.Pending))
        {
            return;
        }

        var settings = await settingsStore.ReadAsync(ct);
        var apiKey = settingsStore.ResolveApiKey(settings);
        if (string.IsNullOrEmpty(apiKey))
        {
            return;
        }

        var original = await db.Events.AsNoTracking()
            .SingleOrDefaultAsync(e => e.OperationKey == payload.OperationKey, ct);
        if (original is null)
        {
            return;
        }

        var snapshot = AntiSpamFeedbackJob.DeserializeSnapshot(original.RequestSnapshotJson);
        if (string.IsNullOrWhiteSpace(snapshot.UserIp))
        {
            return;
        }

        var result = await akismet.CheckCommentAsync(apiKey, snapshot, settings.AkismetTestMode, recheckReason: "recheck", ct);
        if (!result.Succeeded)
        {
            if (result.TransientFailure)
            {
                throw new JobRetryException(result.Error ?? "Akismet recheck transient error.", new InvalidOperationException(result.Error));
            }

            return;
        }

        if (!result.IsSpam)
        {
            return;
        }

        try
        {
            var updated = await versionedComments.SetStatusVersionAsync(
                comment.Id,
                comment.Version,
                CommentStatus.Spam,
                expectedStatus: comment.Status,
                origin: CommentChangeOrigin.Automation,
                cancellationToken: ct);

            snapshot.AkismetEvaluated = true;
            snapshot.AkismetIsSpam = true;
            var decision = new AntiSpamDecision
            {
                Verdict = AntiSpamIds.Verdicts.Spam,
                Engine = AntiSpamIds.Engines.Akismet,
                Score = 85,
                PositiveDimensionsHit = 2,
                AkismetEvaluated = true,
                AkismetIsSpam = true,
                AkismetGuid = result.Guid,
                BodyHash = original.BodyHash,
                IpHash = original.IpHash,
                AuthorKeyHash = original.AuthorKeyHash,
                EmailDomain = original.EmailDomain,
                PrimaryUrlDomain = original.UrlDomain,
                Signals =
                [
                    new AntiSpamSignal { Code = "akismet_recheck_spam", Dimension = AntiSpamIds.Dimensions.Behavior, Delta = 0, Detail = "Akismet recheck flagged spam" },
                ],
                Snapshot = snapshot,
            };

            await pipeline.RecordEventIdempotentAsync(
                $"recheck:{updated.Id.ToString(CultureInfo.InvariantCulture)}:{updated.Version.ToString(CultureInfo.InvariantCulture)}",
                updated.Id,
                updated.Version,
                updated.ContentId,
                AntiSpamIds.Sources.Recheck,
                AntiSpamIds.Verdicts.Spam,
                updated.Status,
                decision,
                updated.AuthorName,
                updated.Body,
                clock.GetUtcNow(),
                ct);
        }
        catch (ContentConflictException)
        {
            // 评论已被管理员修改，直接放弃。
        }
    }
}

/// <summary>
/// 存量待审队列游标分批扫描任务：
/// 严格按 <c>AfterId</c> 游标推进（不漏行）、每条开独立 <see cref="IServiceScope"/>、使用乐观版本改态且自动跳过已人工纠偏评论。
/// </summary>
internal sealed class AntiSpamScanJob(
    IServiceScopeFactory scopeFactory,
    AntiSpamSettingsStore settingsStore,
    IJobQueue jobs,
    IDistributedLock locks,
    TimeProvider clock,
    ILogger<AntiSpamScanJob> logger) : IJobHandler<AntiSpamScanPayload>
{
    private const int BatchSize = 40;

    public async Task HandleAsync(AntiSpamScanPayload payload, JobContext context)
    {
        var ct = context.CancellationToken;
        await using var lease = await locks.AcquireAsync(AntiSpamIds.ScanLock, ct);
        var settings = await settingsStore.ReadAsync(ct);

        IReadOnlyList<Comment> batch;
        await using (var queryScope = scopeFactory.CreateAsyncScope())
        {
            var commentStore = queryScope.ServiceProvider.GetRequiredService<ICommentStore>();
            var page = await commentStore.QueryAsync(
                new CommentQuery
                {
                    Statuses = [CommentStatus.Pending],
                    AfterId = payload.AfterId,
                    IncludeTotal = false,
                    PageSize = BatchSize,
                },
                ct);
            batch = page.Items;
        }

        var checkedCount = 0;
        var markedSpam = 0;
        var skippedCount = 0;
        var lastId = payload.AfterId;

        foreach (var item in batch)
        {
            ct.ThrowIfCancellationRequested();
            lastId = item.Id;
            checkedCount++;

            // 每条独立开作用域，彻底隔离 EF ChangeTracker，避免并发冲突实体污染后续记录。
            await using var itemScope = scopeFactory.CreateAsyncScope();
            var db = itemScope.ServiceProvider.GetRequiredService<AntiSpamDbContext>();
            var alreadyHumanHam = await db.Events.AsNoTracking()
                .AnyAsync(e => e.CommentId == item.Id
                    && e.FeedbackStatus == AntiSpamIds.FeedbackStatuses.MarkedHam
                    && e.FeedbackVersion == item.Version, ct);
            if (alreadyHumanHam)
            {
                skippedCount++;
                continue;
            }

            var contentStore = itemScope.ServiceProvider.GetRequiredService<IContentStore>();
            var content = await contentStore.GetAsync(item.ContentId, ct);
            var evaluator = itemScope.ServiceProvider.GetRequiredService<AntiSpamEvaluator>();
            var decision = await evaluator.EvaluateExistingAsync(item, content, settings, ct);
            if (decision.Verdict != AntiSpamIds.Verdicts.Spam)
            {
                continue;
            }

            var versioned = itemScope.ServiceProvider.GetRequiredService<IVersionedCommentStore>();
            try
            {
                var updated = await versioned.SetStatusVersionAsync(
                    item.Id,
                    item.Version,
                    CommentStatus.Spam,
                    expectedStatus: CommentStatus.Pending,
                    origin: CommentChangeOrigin.Automation,
                    cancellationToken: ct);
                markedSpam++;

                var pipeline = itemScope.ServiceProvider.GetRequiredService<AntiSpamPipeline>();
                await pipeline.RecordEventIdempotentAsync(
                    $"scan:{payload.BatchId}:{updated.Id.ToString(CultureInfo.InvariantCulture)}:{updated.Version.ToString(CultureInfo.InvariantCulture)}",
                    updated.Id,
                    updated.Version,
                    updated.ContentId,
                    AntiSpamIds.Sources.Scan,
                    AntiSpamIds.Verdicts.Spam,
                    updated.Status,
                    decision,
                    updated.AuthorName,
                    updated.Body,
                    clock.GetUtcNow(),
                    ct);
            }
            catch (ContentConflictException)
            {
                skippedCount++;
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug("Skipped pending comment {CommentId} during scan due to concurrent moderation.", item.Id);
                }
            }
        }

        var hasMore = batch.Count == BatchSize;
        await settingsStore.MutateAsync(s =>
        {
            s.Scan.LastCursorId = lastId;
            s.Scan.Checked += checkedCount;
            s.Scan.MarkedSpam += markedSpam;
            s.Scan.Skipped += skippedCount;
            if (!hasMore)
            {
                s.Scan.Status = "completed";
                s.Scan.CompletedAt = clock.GetUtcNow();
            }
        }, ct);

        if (hasMore)
        {
            var next = new AntiSpamScanPayload { AfterId = lastId, BatchId = payload.BatchId };
            await jobs.EnqueueAsync(
                AntiSpamIds.ScanJob,
                next,
                new JobEnqueueOptions
                {
                    UniqueKey = $"netpress.antispam:scan:{payload.BatchId}:{lastId.ToString(CultureInfo.InvariantCulture)}",
                },
                ct);
        }
    }
}

/// <summary>
/// 每日 UTC 定时维护任务：
/// 清理过期日志与低权重信誉行，并按「进入 Spam 的时间」仅安全删除无子回复叶节点垃圾评论。
/// </summary>
internal sealed class AntiSpamCleanupJob(
    AntiSpamDbContext db,
    AntiSpamSettingsStore settingsStore,
    ICommentStore comments,
    IVersionedCommentStore versionedComments,
    IDistributedLock locks,
    TimeProvider clock,
    ILogger<AntiSpamCleanupJob> logger) : IJob
{
    private const int MaxSpamDeletesPerRun = 500;

    public async Task RunAsync(JobContext context)
    {
        var ct = context.CancellationToken;
        await using var lease = await locks.AcquireAsync(AntiSpamIds.CleanupLock, ct);
        var settings = await settingsStore.ReadAsync(ct);
        var now = clock.GetUtcNow();

        // 1. 清理超过保留期的旧判定日志（应用层计算 UTC 截止，兼容三库）。
        var logCutoff = now.AddDays(-settings.LogRetentionDays).UtcDateTime;
        await db.Events.Where(e => e.OccurredAt < logCutoff).ExecuteDeleteAsync(ct);

        // 2. 清理 180 天无活动且有效权重近零的过期信誉行。
        var repCutoff = now.AddDays(-180).UtcDateTime;
        var staleReps = await db.Reputations
            .Where(r => r.UpdatedAt < repCutoff)
            .Take(500)
            .ToListAsync(ct);
        var staleIds = staleReps
            .Where(r =>
            {
                var (spam, ham) = AntiSpamReputationStore.ComputeEffectiveWeights(r, now);
                return spam < 0.05 && ham < 0.05;
            })
            .Select(static r => r.Id)
            .ToArray();
        if (staleIds.Length > 0)
        {
            await db.Reputations.Where(r => staleIds.Contains(r.Id)).ExecuteDeleteAsync(ct);
        }

        // 3. 可选清理过期垃圾评论：严格按进入 Spam 时间（事件时间与 UpdatedAt 较晚值）且仅删叶节点。
        if (settings.SpamRetentionDays <= 0)
        {
            return;
        }

        var spamCutoff = now.AddDays(-settings.SpamRetentionDays);
        long afterId = 0;
        var deletedTotal = 0;

        while (deletedTotal < MaxSpamDeletesPerRun)
        {
            ct.ThrowIfCancellationRequested();
            var page = await comments.QueryAsync(
                new CommentQuery
                {
                    Statuses = [CommentStatus.Spam],
                    AfterId = afterId,
                    IncludeTotal = false,
                    PageSize = 50,
                },
                ct);
            if (page.Items.Count == 0)
            {
                break;
            }

            var ids = page.Items.Select(static c => c.Id).ToArray();
            var spamEventTimes = await db.Events.AsNoTracking()
                .Where(e => e.CommentId != null && ids.Contains(e.CommentId.Value) && e.FinalStatus == CommentStatus.Spam)
                .GroupBy(static e => e.CommentId!.Value)
                .Select(static g => new { CommentId = g.Key, Latest = g.Max(static x => x.OccurredAt) })
                .ToDictionaryAsync(static x => x.CommentId, static x => new DateTimeOffset(DateTime.SpecifyKind(x.Latest, DateTimeKind.Utc)), ct);

            foreach (var item in page.Items)
            {
                afterId = item.Id;
                var enteredSpamAt = spamEventTimes.TryGetValue(item.Id, out var evtAt) && evtAt > item.UpdatedAt
                    ? evtAt
                    : item.UpdatedAt;
                if (enteredSpamAt > spamCutoff)
                {
                    continue;
                }

                try
                {
                    if (await versionedComments.DeleteVersionAsync(
                            item.Id,
                            item.Version,
                            expectedStatus: CommentStatus.Spam,
                            leafOnly: true,
                            cancellationToken: ct))
                    {
                        deletedTotal++;
                    }
                }
                catch (ContentConflictException)
                {
                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.LogDebug("Skipped spam cleanup for comment {CommentId} due to concurrent update.", item.Id);
                    }
                }

                if (deletedTotal >= MaxSpamDeletesPerRun)
                {
                    break;
                }
            }

            if (page.Items.Count < 50)
            {
                break;
            }
        }
    }
}
