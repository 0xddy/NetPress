using Microsoft.AspNetCore.Http;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Plugins.AntiSpam;

/// <summary>
/// 四模式反垃圾总控评估器（local_only / akismet_only / hybrid / disabled），
/// 统一处理多域名 URL 快照、已认证用户历史核验、私密内容隐私保护及 Akismet 故障降级。
/// </summary>
internal sealed class AntiSpamEvaluator(
    LocalScoringEngine localEngine,
    AkismetClient akismet,
    AntiSpamSettingsStore settingsStore,
    ICommentStore comments,
    ISiteInfo siteInfo,
    IPermalinkRouter permalinks,
    TimeProvider clock,
    IHttpContextAccessor? httpAccessor = null)
{
    /// <summary>实时评估一条即将保存的新评论。</summary>
    public async Task<AntiSpamDecision> EvaluateLiveAsync(
        CommentDraft draft,
        Content content,
        AntiSpamSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(settings);

        var now = clock.GetUtcNow();
        var publicSite = siteInfo.Current.ForPublic();
        var siteHost = Uri.TryCreate(publicSite.PublicUrl, UriKind.Absolute, out var siteUri) ? siteUri.Host : "";
        var permalinkPath = permalinks.PermalinkFor(content);
        var permalink = permalinkPath is not null ? publicSite.PublicAbsolute(permalinkPath) : null;
        var referrer = httpAccessor?.HttpContext?.Request.Headers.Referer.ToString();
        if (string.IsNullOrWhiteSpace(referrer))
        {
            referrer = null;
        }

        var hasApprovedUserHistory = false;
        if (draft.UserId is { } uid && uid > 0)
        {
            var prior = await comments.QueryAsync(
                new CommentQuery
                {
                    UserId = uid,
                    Statuses = [CommentStatus.Approved],
                    PageSize = 1,
                    IncludeTotal = false,
                },
                cancellationToken);
            hasApprovedUserHistory = prior.Items.Count > 0;
        }

        var input = new LocalEvaluationInput
        {
            ContentId = content.Id,
            CommentId = null,
            SiteHost = siteHost,
            SiteSalt = publicSite.Uid.ToString("N"),
            ContentLocale = content.Locale,
            AuthorName = draft.AuthorName,
            AuthorEmail = draft.AuthorEmail,
            AuthorUrl = draft.AuthorUrl,
            Body = draft.Body,
            IpAddress = draft.IpAddress,
            UserAgent = draft.UserAgent,
            UserId = draft.UserId,
            HasApprovedUserHistory = hasApprovedUserHistory,
            BodyAlreadySanitized = false,
            IncludeBurstSignals = true,
            OccurredAt = now,
        };

        var snapshot = new AntiSpamRequestSnapshot
        {
            Blog = publicSite.PublicUrl,
            Permalink = permalink,
            CommentType = draft.ParentId is null ? "comment" : "reply",
            UserIp = AntiSpamLexicon.NormalizeIp(draft.IpAddress),
            UserAgent = draft.UserAgent,
            Referrer = referrer,
            AuthorName = draft.AuthorName,
            AuthorEmail = draft.AuthorEmail,
            AuthorUrl = draft.AuthorUrl,
            Content = draft.Body,
            CommentDateUtc = now,
            PostModifiedUtc = content.UpdatedAt,
            BlogLang = content.Locale ?? publicSite.Locale,
        };

        var isPrivateContent = content.Status == ContentStatus.Private || content.IsProtected;
        return await EvaluateCoreAsync(input, snapshot, settings, isPrivateContent, recheckReason: null, cancellationToken);
    }

    /// <summary>评估一条历史存量评论（扫描待审队列，按已清洗模式评分、不触发 10 分钟突发）。</summary>
    public async Task<AntiSpamDecision> EvaluateExistingAsync(
        Comment comment,
        Content? content,
        AntiSpamSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(settings);

        var publicSite = siteInfo.Current.ForPublic();
        var siteHost = Uri.TryCreate(publicSite.PublicUrl, UriKind.Absolute, out var siteUri) ? siteUri.Host : "";
        var permalinkPath = content is not null ? permalinks.PermalinkFor(content) : null;
        var permalink = permalinkPath is not null ? publicSite.PublicAbsolute(permalinkPath) : null;

        var hasApprovedUserHistory = false;
        if (comment.UserId is { } uid && uid > 0)
        {
            var prior = await comments.QueryAsync(
                new CommentQuery
                {
                    UserId = uid,
                    Statuses = [CommentStatus.Approved],
                    PageSize = 1,
                    IncludeTotal = false,
                },
                cancellationToken);
            hasApprovedUserHistory = prior.Items.Any(c => c.Id != comment.Id);
        }

        var input = new LocalEvaluationInput
        {
            ContentId = comment.ContentId,
            CommentId = comment.Id,
            SiteHost = siteHost,
            SiteSalt = publicSite.Uid.ToString("N"),
            ContentLocale = content?.Locale,
            AuthorName = comment.AuthorName,
            AuthorEmail = comment.AuthorEmail,
            AuthorUrl = comment.AuthorUrl,
            Body = comment.Body,
            IpAddress = comment.AuthorIp,
            UserAgent = comment.AuthorUserAgent,
            UserId = comment.UserId,
            HasApprovedUserHistory = hasApprovedUserHistory,
            BodyAlreadySanitized = true,
            IncludeBurstSignals = false,
            OccurredAt = comment.CreatedAt,
        };

        var snapshot = new AntiSpamRequestSnapshot
        {
            Blog = publicSite.PublicUrl,
            Permalink = permalink,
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

        var isPrivateContent = content is not null && (content.Status == ContentStatus.Private || content.IsProtected);
        // 即使模式为 disabled，管理员手动发起的存量扫描仍可使用本地引擎（或在已配 Akismet 时按配置）执行评估。
        var effectiveSettings = settings.Mode == AntiSpamIds.Modes.Disabled
            ? CloneWithMode(settings, AntiSpamIds.Modes.LocalOnly)
            : settings;
        return await EvaluateCoreAsync(input, snapshot, effectiveSettings, isPrivateContent, recheckReason: "scan", cancellationToken);
    }

    /// <summary>后台测试沙盒：只跑本地评分，不写库、不发外部请求、不污染信誉。</summary>
    public async Task<AntiSpamSandboxResponse> EvaluateSandboxAsync(
        AntiSpamSandboxRequest request,
        AntiSpamSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);

        var publicSite = siteInfo.Current.ForPublic();
        var siteHost = Uri.TryCreate(publicSite.PublicUrl, UriKind.Absolute, out var siteUri) ? siteUri.Host : "";
        var input = new LocalEvaluationInput
        {
            ContentId = 0,
            CommentId = null,
            SiteHost = siteHost,
            SiteSalt = publicSite.Uid.ToString("N"),
            ContentLocale = publicSite.Locale,
            AuthorName = request.AuthorName,
            AuthorEmail = request.AuthorEmail,
            AuthorUrl = request.AuthorUrl,
            Body = request.Body,
            IpAddress = request.IpAddress,
            UserAgent = request.UserAgent,
            UserId = request.IsAuthenticated ? 1 : null,
            HasApprovedUserHistory = request.IsAuthenticated && request.HasApprovedHistory,
            BodyAlreadySanitized = false,
            IncludeBurstSignals = false,
            OccurredAt = clock.GetUtcNow(),
        };

        var decision = await localEngine.EvaluateAsync(input, settings, cancellationToken);
        return new AntiSpamSandboxResponse
        {
            Verdict = decision.Verdict,
            Engine = decision.Engine,
            Score = decision.Score,
            PositiveDimensionsHit = decision.PositiveDimensionsHit,
            DiscardRecommended = decision.DiscardRecommended,
            Dimensions = decision.Dimensions,
            Signals = decision.Signals,
        };
    }

    private async Task<AntiSpamDecision> EvaluateCoreAsync(
        LocalEvaluationInput input,
        AntiSpamRequestSnapshot snapshot,
        AntiSpamSettings settings,
        bool isPrivateContent,
        string? recheckReason,
        CancellationToken cancellationToken)
    {
        var local = await localEngine.EvaluateAsync(input, settings, cancellationToken);
        snapshot.ReputationTargets = local.Snapshot.ReputationTargets;
        local.Snapshot = snapshot;

        // 手动白名单或手动黑名单在所有模式下优先短路。
        if (local.Engine is AntiSpamIds.Engines.Allowlist or AntiSpamIds.Engines.Blocklist)
        {
            return local;
        }

        if (settings.Mode == AntiSpamIds.Modes.LocalOnly)
        {
            return local;
        }

        // 私密/密码保护文章默认不外发正文到云端，自动退回本地评分。
        if (isPrivateContent && settings.SkipCloudOnPrivateContent)
        {
            local.Signals.Add(new AntiSpamSignal
            {
                Code = "private_content_local_only",
                Dimension = AntiSpamIds.Dimensions.Trust,
                Delta = 0,
                Detail = "Private or password-protected content skipped cloud check",
            });
            return local;
        }

        var apiKey = settingsStore.ResolveApiKey(settings);

        if (settings.Mode == AntiSpamIds.Modes.Hybrid)
        {
            // 本地高置信度多维铁证直接拦截，免消耗云端延迟和配额。
            var highConfidenceCut = Math.Min(100, Math.Max(settings.SpamThreshold + 10, 75));
            if (local.Verdict == AntiSpamIds.Verdicts.Spam && local.StrongMultiEvidence && local.Score >= highConfidenceCut)
            {
                return local;
            }

            if (settings.HybridCheckSuspectOnly && local.Verdict == AntiSpamIds.Verdicts.Ham)
            {
                return local;
            }

            if (string.IsNullOrEmpty(apiKey) || string.IsNullOrWhiteSpace(snapshot.UserIp))
            {
                return ApplyCloudFallback(local, settings, "Akismet skipped (missing key or client IP)", fallbackLocalDefault: true);
            }

            var cloud = await akismet.CheckCommentAsync(apiKey, snapshot, settings.AkismetTestMode, recheckReason, cancellationToken);
            return MergeHybrid(local, cloud, settings);
        }

        if (settings.Mode == AntiSpamIds.Modes.AkismetOnly)
        {
            if (string.IsNullOrEmpty(apiKey) || string.IsNullOrWhiteSpace(snapshot.UserIp))
            {
                return ApplyCloudFallback(local, settings, "Akismet unavailable (missing key or client IP)", fallbackLocalDefault: false);
            }

            var cloud = await akismet.CheckCommentAsync(apiKey, snapshot, settings.AkismetTestMode, recheckReason, cancellationToken);
            return MergeAkismetOnly(local, cloud, settings);
        }

        return local;
    }

    private static AntiSpamDecision MergeHybrid(AntiSpamDecision local, AkismetCheckResult cloud, AntiSpamSettings settings)
    {
        if (!cloud.Succeeded)
        {
            return ApplyCloudFallback(local, settings, cloud.Error ?? "Akismet check failed", fallbackLocalDefault: true);
        }

        local.AkismetEvaluated = true;
        local.AkismetIsSpam = cloud.IsSpam;
        local.AkismetGuid = cloud.Guid;
        local.RecheckAfterSeconds = cloud.RecheckAfterSeconds;
        local.Snapshot.AkismetEvaluated = true;
        local.Snapshot.AkismetIsSpam = cloud.IsSpam;
        local.Engine = AntiSpamIds.Engines.Hybrid;

        if (cloud.IsSpam)
        {
            local.Verdict = AntiSpamIds.Verdicts.Spam;
            local.Score = Math.Max(local.Score, settings.SpamThreshold);
            local.DiscardRecommended = settings.DiscardHighConfidence && (cloud.DiscardRecommended || local.DiscardRecommended);
            local.Signals.Add(new AntiSpamSignal
            {
                Code = cloud.DiscardRecommended ? "akismet_discard" : "akismet_spam",
                Dimension = AntiSpamIds.Dimensions.Behavior,
                Delta = 0,
                Detail = cloud.DiscardRecommended ? "Akismet flagged spam (pro-tip: discard)" : "Akismet flagged spam",
            });
            return local;
        }

        // 云判正常：不覆盖为 Spam；若本地原已达可疑线（Suspect/Spam），保守落为 Suspect（Pending）。
        local.Signals.Add(new AntiSpamSignal
        {
            Code = "akismet_ham",
            Dimension = AntiSpamIds.Dimensions.Trust,
            Delta = 0,
            Detail = "Akismet classified as ham",
        });
        if (local.Verdict == AntiSpamIds.Verdicts.Spam)
        {
            local.Verdict = AntiSpamIds.Verdicts.Suspect;
            local.DiscardRecommended = false;
        }

        return local;
    }

    private static AntiSpamDecision MergeAkismetOnly(AntiSpamDecision local, AkismetCheckResult cloud, AntiSpamSettings settings)
    {
        if (!cloud.Succeeded)
        {
            return ApplyCloudFallback(local, settings, cloud.Error ?? "Akismet check failed", fallbackLocalDefault: false);
        }

        local.Engine = AntiSpamIds.Engines.Akismet;
        local.AkismetEvaluated = true;
        local.AkismetIsSpam = cloud.IsSpam;
        local.AkismetGuid = cloud.Guid;
        local.RecheckAfterSeconds = cloud.RecheckAfterSeconds;
        local.Snapshot.AkismetEvaluated = true;
        local.Snapshot.AkismetIsSpam = cloud.IsSpam;
        local.Dimensions = [];
        local.Signals =
        [
            new AntiSpamSignal
            {
                Code = cloud.IsSpam ? (cloud.DiscardRecommended ? "akismet_discard" : "akismet_spam") : "akismet_ham",
                Dimension = cloud.IsSpam ? AntiSpamIds.Dimensions.Behavior : AntiSpamIds.Dimensions.Trust,
                Delta = 0,
                Detail = cloud.IsSpam ? "Akismet flagged spam" : "Akismet classified as ham",
            },
        ];
        local.Score = cloud.IsSpam ? (cloud.DiscardRecommended ? 100 : 85) : 0;
        local.PositiveDimensionsHit = cloud.IsSpam ? 2 : 0;
        local.StrongMultiEvidence = cloud.IsSpam;
        local.Verdict = cloud.IsSpam ? AntiSpamIds.Verdicts.Spam : AntiSpamIds.Verdicts.Ham;
        local.DiscardRecommended = cloud.IsSpam && cloud.DiscardRecommended && settings.DiscardHighConfidence;
        return local;
    }

    private static AntiSpamDecision ApplyCloudFallback(
        AntiSpamDecision local,
        AntiSpamSettings settings,
        string error,
        bool fallbackLocalDefault)
    {
        local.AkismetFailed = true;
        local.AkismetError = error;
        local.Signals.Add(new AntiSpamSignal
        {
            Code = "akismet_fallback",
            Dimension = AntiSpamIds.Dimensions.Metadata,
            Delta = 0,
            Detail = error,
        });

        var useLocal = settings.AkismetFallback == AntiSpamIds.Fallbacks.FallbackLocal || fallbackLocalDefault;
        if (useLocal)
        {
            local.Engine = AntiSpamIds.Engines.Fallback;
            return local;
        }

        // hold_pending：不阻塞访客，降级待人工审核。
        local.Engine = AntiSpamIds.Engines.Fallback;
        local.Verdict = AntiSpamIds.Verdicts.Suspect;
        local.DiscardRecommended = false;
        return local;
    }

    private static AntiSpamSettings CloneWithMode(AntiSpamSettings source, string mode) => new()
    {
        Version = source.Version,
        Mode = mode,
        Preset = source.Preset,
        SuspectThreshold = source.SuspectThreshold,
        SpamThreshold = source.SpamThreshold,
        DiscardThreshold = source.DiscardThreshold,
        DiscardHighConfidence = source.DiscardHighConfidence,
        EnableLinks = source.EnableLinks,
        EnableObfuscation = source.EnableObfuscation,
        EnableSemantics = source.EnableSemantics,
        EnableMetadata = source.EnableMetadata,
        EnableBehavior = source.EnableBehavior,
        EnableScriptMismatch = source.EnableScriptMismatch,
        HybridCheckSuspectOnly = source.HybridCheckSuspectOnly,
        AkismetFallback = source.AkismetFallback,
        AkismetTestMode = source.AkismetTestMode,
        SkipCloudOnPrivateContent = source.SkipCloudOnPrivateContent,
        ProtectedAkismetApiKey = source.ProtectedAkismetApiKey,
        AllowIps = source.AllowIps,
        AllowEmails = source.AllowEmails,
        BlockIps = source.BlockIps,
        BlockEmails = source.BlockEmails,
        BlockDomains = source.BlockDomains,
        CustomSpamPhrases = source.CustomSpamPhrases,
        CustomDisposableDomains = source.CustomDisposableDomains,
    };
}
