using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Plugins.AntiSpam.Data;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Users;

namespace NetPress.Plugins.AntiSpam;

/// <summary>
/// 评论生命周期反垃圾管线：
/// 以单次保存的 <c>OperationId</c> 精确关联 Normalize → Saving → Saved，支持并发/嵌套保存、静默丢弃与延迟人工反馈入队。
/// </summary>
internal sealed class AntiSpamPipeline(
    AntiSpamSettingsStore settingsStore,
    AntiSpamEvaluator evaluator,
    AntiSpamDbContext db,
    IPluginDatabase database,
    IJobQueue jobs,
    ICurrentUser currentUser,
    ICapabilityChecker capabilities,
    TimeProvider clock,
    ILogger<AntiSpamPipeline> logger)
{
    private readonly Dictionary<Guid, PendingEvaluation> _pending = [];

    /// <summary><c>CommentHooks.Normalize</c>（排在 <c>netpress.comments.moderation</c> 之后）：评估新评论并按「只收紧、不放宽」调整状态。</summary>
    public async ValueTask<CommentDraft> NormalizeAsync(
        CommentDraft draft,
        CommentNormalizing args,
        CancellationToken cancellationToken = default)
    {
        // 编辑已有评论、导入评论、调用方显式指定状态、已被核心禁词移入回收站均跳过。
        if (args.Before is not null
            || draft.Imported
            || args.HasExplicitStatus
            || string.Equals(draft.Status, CommentStatus.Trashed, StringComparison.Ordinal))
        {
            return draft;
        }

        // 严格防双空值：仅当已登录用户 ID 非空且与文章作者一致，或具备评论审核权限时豁免。
        if ((draft.UserId is { } uid && uid == args.Content.AuthorId)
            || await capabilities.HasAsync(currentUser.Principal, Capabilities.CommentsModerate, cancellationToken))
        {
            return draft;
        }

        var settings = await settingsStore.ReadAsync(cancellationToken);
        if (settings.Mode == AntiSpamIds.Modes.Disabled)
        {
            return draft;
        }

        var decision = await evaluator.EvaluateLiveAsync(draft, args.Content, settings, cancellationToken);
        var opId = args.OperationId == Guid.Empty ? Guid.CreateVersion7() : args.OperationId;
        _pending[opId] = new PendingEvaluation(decision, settings.DiscardHighConfidence, args.Content.Id, draft.AuthorName, draft.Body, clock.GetUtcNow());

        // 严格只收紧、不放宽核心讨论规则判定的状态。
        var nextStatus = draft.Status;
        if (decision.Verdict == AntiSpamIds.Verdicts.Spam)
        {
            nextStatus = CommentStatus.Spam;
        }
        else if (decision.Verdict == AntiSpamIds.Verdicts.Suspect
            && (nextStatus is null || string.Equals(nextStatus, CommentStatus.Approved, StringComparison.Ordinal)))
        {
            nextStatus = CommentStatus.Pending;
        }

        return string.Equals(nextStatus, draft.Status, StringComparison.Ordinal)
            ? draft
            : draft with { Status = nextStatus };
    }

    /// <summary><c>CommentHooks.Saving</c>（最晚阶段）：仅在未被其他插件 Veto 且开启高置信静默丢弃时执行 Discard 并记录丢弃事件。</summary>
    public async ValueTask SavingAsync(CommentSaving saving, CancellationToken cancellationToken = default)
    {
        if (saving.Before is not null || saving.OperationId == Guid.Empty)
        {
            return;
        }

        if (!_pending.TryGetValue(saving.OperationId, out var pending))
        {
            return;
        }

        // 普通 Veto 优先于静默丢弃，避免把嵌套过深等普通校验失败记成垃圾丢弃。
        if (saving.IsVetoed)
        {
            _pending.Remove(saving.OperationId);
            return;
        }

        if (!pending.AllowDiscard || !pending.Decision.DiscardRecommended)
        {
            return;
        }

        saving.Discard();
        _pending.Remove(saving.OperationId);

        var opKey = "discard:" + saving.OperationId.ToString("N");
        await RecordEventIdempotentAsync(
            opKey,
            commentId: null,
            commentVersion: null,
            pending.ContentId,
            AntiSpamIds.Sources.Live,
            AntiSpamIds.Verdicts.Discarded,
            AntiSpamIds.Verdicts.Discarded,
            pending.Decision,
            pending.AuthorName,
            pending.RawBody,
            pending.EvaluatedAt,
            cancellationToken);
    }

    /// <summary><c>CommentHooks.Saved</c>：新评论成功入库后写入判定日志事件并按需安排 Akismet 延时复查。</summary>
    public async ValueTask SavedAsync(CommentSaved saved, CancellationToken cancellationToken = default)
    {
        if (!saved.IsNew || saved.OperationId == Guid.Empty || !_pending.Remove(saved.OperationId, out var pending))
        {
            return;
        }

        var comment = saved.Comment;
        var opKey = $"live:{comment.Id.ToString(CultureInfo.InvariantCulture)}:{comment.Version.ToString(CultureInfo.InvariantCulture)}";
        await RecordEventIdempotentAsync(
            opKey,
            comment.Id,
            comment.Version,
            comment.ContentId,
            AntiSpamIds.Sources.Live,
            pending.Decision.Verdict,
            comment.Status,
            pending.Decision,
            comment.AuthorName,
            comment.Body,
            pending.EvaluatedAt,
            cancellationToken);

        if (pending.Decision.RecheckAfterSeconds is { } seconds and > 0
            && comment.Status is CommentStatus.Approved or CommentStatus.Pending)
        {
            var payload = new AntiSpamRecheckPayload
            {
                CommentId = comment.Id,
                ExpectedVersion = comment.Version,
                OperationKey = opKey,
            };
            await jobs.EnqueueAsync(
                AntiSpamIds.RecheckJob,
                payload,
                new JobEnqueueOptions
                {
                    RunAt = clock.GetUtcNow().AddSeconds(seconds),
                    UniqueKey = $"netpress.antispam:recheck:{comment.Id.ToString(CultureInfo.InvariantCulture)}",
                },
                cancellationToken);
        }
    }

    /// <summary><c>CommentHooks.StatusChanged</c>：人工在垃圾与正常/待审间切换时延迟 30 秒入队纠偏学习与 Akismet 反馈。</summary>
    public async ValueTask StatusChangedAsync(CommentStatusChanged changed, CancellationToken cancellationToken = default)
    {
        // 忽略新建与本插件自身自动化扫描改态。
        if (changed.From is null || changed.Origin == CommentChangeOrigin.Automation)
        {
            return;
        }

        string? targetLabel = null;
        if (changed.From != CommentStatus.Spam && changed.To == CommentStatus.Spam)
        {
            targetLabel = AntiSpamIds.FeedbackStatuses.MarkedSpam;
        }
        else if (changed.From == CommentStatus.Spam && changed.To is CommentStatus.Approved or CommentStatus.Pending)
        {
            targetLabel = AntiSpamIds.FeedbackStatuses.MarkedHam;
        }

        if (targetLabel is null)
        {
            return;
        }

        var payload = new AntiSpamFeedbackPayload
        {
            CommentId = changed.Comment.Id,
            ExpectedVersion = changed.Comment.Version,
            ExpectedStatus = changed.To,
            TargetLabel = targetLabel,
        };
        await jobs.EnqueueAsync(
            AntiSpamIds.FeedbackJob,
            payload,
            new JobEnqueueOptions
            {
                RunAt = clock.GetUtcNow().AddSeconds(30),
                UniqueKey = $"netpress.antispam:feedback:{changed.Comment.Id.ToString(CultureInfo.InvariantCulture)}:{changed.Comment.Version.ToString(CultureInfo.InvariantCulture)}",
            },
            cancellationToken);
    }

    /// <summary>幂等写入判定事件记录（重复 OperationKey 自动忽略）。</summary>
    public async Task RecordEventIdempotentAsync(
        string operationKey,
        long? commentId,
        int? commentVersion,
        long contentId,
        string source,
        string suggestedVerdict,
        string finalStatus,
        AntiSpamDecision decision,
        string authorName,
        string rawBody,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var ipDisplay = AntiSpamReputationStore.MaskIp(decision.Snapshot.UserIp ?? "");
        var excerpt = BuildSafeExcerpt(rawBody, 240);
        var row = new AntiSpamEventRow
        {
            OperationKey = operationKey.Length > 80 ? operationKey[..80] : operationKey,
            CommentId = commentId,
            CommentVersion = commentVersion,
            ContentId = contentId,
            OccurredAt = occurredAt.UtcDateTime,
            Source = source,
            Engine = decision.Engine,
            SuggestedVerdict = suggestedVerdict,
            FinalStatus = finalStatus,
            Score = decision.Score,
            DimensionsHit = decision.PositiveDimensionsHit,
            SignalsJson = JsonSerializer.Serialize(decision.Signals, AntiSpamJson.Default.ListAntiSpamSignal),
            BodyHash = decision.BodyHash,
            IpHash = decision.IpHash,
            AuthorKeyHash = decision.AuthorKeyHash,
            IpDisplay = ipDisplay.Length > 64 ? ipDisplay[..64] : ipDisplay,
            EmailDomain = decision.EmailDomain.Length > 128 ? decision.EmailDomain[..128] : decision.EmailDomain,
            UrlDomain = decision.PrimaryUrlDomain.Length > 128 ? decision.PrimaryUrlDomain[..128] : decision.PrimaryUrlDomain,
            AuthorName = authorName.Length > 200 ? authorName[..200] : authorName,
            BodyExcerpt = excerpt,
            RequestSnapshotJson = JsonSerializer.Serialize(decision.Snapshot, AntiSpamJson.Default.AntiSpamRequestSnapshot),
            AkismetGuid = (decision.AkismetGuid ?? "").Length > 64 ? decision.AkismetGuid![..64] : (decision.AkismetGuid ?? ""),
            FeedbackStatus = AntiSpamIds.FeedbackStatuses.None,
        };

        db.Events.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (database.IsUniqueViolation(ex))
        {
            db.Entry(row).State = EntityState.Detached;
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(ex, "Skipped duplicate or conflicting anti-spam event {OperationKey}.", operationKey);
            }
        }
    }

    private static string BuildSafeExcerpt(string text, int maxLength)
    {
        var compact = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        var cut = char.IsHighSurrogate(compact[maxLength - 1]) ? maxLength - 1 : maxLength;
        return compact[..cut];
    }

    private sealed record PendingEvaluation(
        AntiSpamDecision Decision,
        bool AllowDiscard,
        long ContentId,
        string AuthorName,
        string RawBody,
        DateTimeOffset EvaluatedAt);
}
