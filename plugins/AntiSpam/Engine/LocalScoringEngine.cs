using System.Globalization;

namespace NetPress.Plugins.AntiSpam.Engine;

/// <summary>本地评分引擎单次输入上下文。</summary>
internal sealed class LocalEvaluationInput
{
    public long ContentId { get; init; }
    public long? CommentId { get; init; }
    public string? SiteHost { get; init; }
    public string SiteSalt { get; init; } = "default";
    public string? ContentLocale { get; init; }
    public string AuthorName { get; init; } = "";
    public string? AuthorEmail { get; init; }
    public string? AuthorUrl { get; init; }
    public string Body { get; init; } = "";
    public string? IpAddress { get; init; }
    public string? UserAgent { get; init; }
    public long? UserId { get; init; }
    public bool HasApprovedUserHistory { get; init; }
    public bool BodyAlreadySanitized { get; init; }
    public bool IncludeBurstSignals { get; init; } = true;
    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>
/// 五维封顶本地评分引擎：
/// Links(25) + Obfuscation(35) + Semantics(35) + Metadata(18) + Behavior(45) - Trust(18)，
/// 搭配「双独立维度证据门槛」，兼顾中英文高检出率与极低误杀率。
/// </summary>
internal sealed class LocalScoringEngine(AntiSpamReputationStore reputationStore)
{
    private const int CapLinks = 30;
    private const int CapObfuscation = 35;
    private const int CapSemantics = 40;
    private const int CapMetadata = 22;
    private const int CapBehavior = 45;
    private const int CapTrust = 18;

    /// <summary>执行本地评分（含动态重复、突发与人工信誉查询）。</summary>
    public async Task<AntiSpamDecision> EvaluateAsync(
        LocalEvaluationInput input,
        AntiSpamSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(settings);

        var normalizedIp = AntiSpamLexicon.NormalizeIp(input.IpAddress);
        var emailDomain = AntiSpamLexicon.ExtractEmailDomain(input.AuthorEmail);
        var canonical = AntiSpamCanonicalizer.Analyze(
            input.Body,
            input.AuthorName,
            input.AuthorUrl,
            input.SiteHost,
            input.BodyAlreadySanitized);

        var ipHash = normalizedIp.Length > 0
            ? AntiSpamLexicon.SaltedHash(input.SiteSalt, AntiSpamIds.ReputationKinds.Ip, normalizedIp)
            : "";
        var authorKeyHash = BuildAuthorKeyHash(input.SiteSalt, input.UserId, input.AuthorEmail, normalizedIp);
        var primaryUrlDomain = canonical.ExternalDomains.FirstOrDefault() ?? canonical.AuthorUrlHost;

        var repTargets = AntiSpamReputationStore.BuildReputationTargets(
            input.SiteSalt,
            normalizedIp,
            emailDomain,
            canonical.ExternalDomains);
        var encodedTargets = repTargets
            .Select(static t => AntiSpamReputationStore.EncodeTarget(t.Kind, t.KeyHash, t.DisplayKey))
            .ToArray();

        // 1. 手动白名单优先于黑名单（只跳过反垃圾，保留核心讨论审核规则）。
        if (AntiSpamLexicon.MatchesIpList(normalizedIp, settings.AllowIps)
            || AntiSpamLexicon.MatchesEmailList(input.AuthorEmail, settings.AllowEmails))
        {
            return BuildShortCircuitDecision(
                AntiSpamIds.Verdicts.Ham,
                AntiSpamIds.Engines.Allowlist,
                0,
                new AntiSpamSignal { Code = "manual_allowlist", Dimension = AntiSpamIds.Dimensions.Trust, Delta = 0, Detail = "Matched manual allowlist" },
                canonical,
                ipHash,
                authorKeyHash,
                emailDomain,
                primaryUrlDomain,
                encodedTargets);
        }

        // 2. 手动黑名单短路：直接判 Spam，省去云调用。
        var allDomains = canonical.ExternalDomains
            .Concat(emailDomain.Length > 0 ? [emailDomain] : [])
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (AntiSpamLexicon.MatchesIpList(normalizedIp, settings.BlockIps)
            || AntiSpamLexicon.MatchesEmailList(input.AuthorEmail, settings.BlockEmails)
            || AntiSpamLexicon.MatchesDomainList(allDomains, settings.BlockDomains))
        {
            return BuildShortCircuitDecision(
                AntiSpamIds.Verdicts.Spam,
                AntiSpamIds.Engines.Blocklist,
                100,
                new AntiSpamSignal { Code = "manual_blocklist", Dimension = AntiSpamIds.Dimensions.Behavior, Delta = 100, Detail = "Matched manual blocklist" },
                canonical,
                ipHash,
                authorKeyHash,
                emailDomain,
                primaryUrlDomain,
                encodedTargets,
                strongMultiEvidence: true);
        }

        var signals = new List<AntiSpamSignal>();

        // 维度 A：链接与外链结构（封顶 25）
        var rawLinks = 0;
        if (settings.EnableLinks)
        {
            var externalLinks = canonical.Links.Where(static l => !l.IsInternal).ToList();
            var distinctExternalDomains = externalLinks.Select(static l => l.Host).Distinct(StringComparer.Ordinal).Count();

            if (distinctExternalDomains >= 5)
            {
                rawLinks += Add(signals, "links_many_domains", AntiSpamIds.Dimensions.Links, 25, $"{distinctExternalDomains} external domains");
            }
            else if (distinctExternalDomains >= 3)
            {
                rawLinks += Add(signals, "links_multiple_domains", AntiSpamIds.Dimensions.Links, 16, $"{distinctExternalDomains} external domains");
            }
            else if (distinctExternalDomains == 2)
            {
                rawLinks += Add(signals, "links_two_domains", AntiSpamIds.Dimensions.Links, 8, "2 external domains");
            }

            if (externalLinks.Count > 0 && canonical.NonLinkEffectiveUnits < 4 && canonical.LinkCharRatio >= 0.45)
            {
                rawLinks += Add(signals, "link_only_body", AntiSpamIds.Dimensions.Links, 12, "Almost pure external link");
            }

            if (externalLinks.Any(static l => l.IsShortener))
            {
                rawLinks += Add(signals, "url_shortener", AntiSpamIds.Dimensions.Links, 10, "Contains URL shortener");
            }

            if (externalLinks.Any(static l => l.IsIpHost || l.IsHighRiskTld))
            {
                rawLinks += Add(signals, "high_risk_tld_or_ip", AntiSpamIds.Dimensions.Links, 12, "High-risk TLD or raw IP URL");
            }

            if (externalLinks.Any(static l => l.HasAnchorMismatch))
            {
                rawLinks += Add(signals, "anchor_domain_mismatch", AntiSpamIds.Dimensions.Links, 20, "Anchor URL domain differs from href");
            }

            if (canonical.AuthorNameHasUrl || canonical.AuthorUrlIsPromo)
            {
                rawLinks += Add(signals, "author_url_promo", AntiSpamIds.Dimensions.Links, 12, "Author name/URL contains promotional link");
            }
        }

        // 维度 B：反混淆与群发机指纹（封顶 35）
        var rawObfuscation = 0;
        if (settings.EnableObfuscation)
        {
            if (canonical.HasBbCode)
            {
                rawObfuscation += Add(signals, "bbcode_markup", AntiSpamIds.Dimensions.Obfuscation, 28, "BBCode link markup outside code block");
            }

            if (canonical.HasHiddenOrDangerousHtml)
            {
                rawObfuscation += Add(signals, "hidden_or_dangerous_html", AntiSpamIds.Dimensions.Obfuscation, 25, "Hidden style or dangerous HTML tag");
            }

            if (canonical.SuspiciousZeroWidthCount >= 3 || canonical.HasHomoglyphMix || canonical.FullwidthAsciiCount >= 6)
            {
                rawObfuscation += Add(signals, "unicode_obfuscation", AntiSpamIds.Dimensions.Obfuscation, 22, "Suspicious invisible, fullwidth ASCII, or homoglyph obfuscation");
            }

            if (canonical.HasExcessiveRepetition || canonical.HasAllCapsShouting)
            {
                rawObfuscation += Add(signals, "repetition_or_shouting", AntiSpamIds.Dimensions.Obfuscation, 14, "Excessive repetition or all-caps shouting");
            }
        }

        // 维度 C：语义与招揽组合（封顶 40）
        var rawSemantics = 0;
        if (settings.EnableSemantics)
        {
            var matchedStrong = FindStrongPhrase(canonical.NormalizedLower, settings.CustomSpamPhrases);
            if (matchedStrong is not null)
            {
                rawSemantics += Add(signals, "spam_phrase_strong", AntiSpamIds.Dimensions.Semantics, 32, $"Matched phrase: {matchedStrong}");
            }
            else
            {
                var matchedWeak = FindWeakPhrase(canonical.NormalizedLower);
                if (matchedWeak is not null)
                {
                    rawSemantics += Add(signals, "spam_phrase_weak", AntiSpamIds.Dimensions.Semantics, 14, $"Matched promotional phrase: {matchedWeak}");
                }
            }

            var (hasContact, hasSolicitationPair) = AntiSpamLexicon.AnalyzeContactSolicitation(canonical.NormalizedLower);
            if (hasSolicitationPair)
            {
                rawSemantics += Add(signals, "contact_solicitation_pair", AntiSpamIds.Dimensions.Semantics, 26, "Solicitation intent paired with contact handle");
            }
            else if (hasContact && canonical.NonLinkEffectiveUnits < 10)
            {
                rawSemantics += Add(signals, "contact_short_body", AntiSpamIds.Dimensions.Semantics, 5, "Isolated contact handle in very short comment");
            }

            // script_mismatch 默认关闭（0 分），仅当站长显式开启且评论同时带外链时给轻权重。
            if (settings.EnableScriptMismatch
                && canonical.ExternalDomains.Length > 0
                && !string.IsNullOrEmpty(input.ContentLocale)
                && input.ContentLocale.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                && canonical.CjkCharCount == 0
                && canonical.LatinWordCount >= 4)
            {
                rawSemantics += Add(signals, "script_mismatch", AntiSpamIds.Dimensions.Semantics, 10, "Non-CJK comment with external link on Chinese post");
            }
        }

        // 维度 D：来源身份与元数据（封顶 22）
        var rawMetadata = 0;
        if (settings.EnableMetadata)
        {
            var isDisposable = emailDomain.Length > 0 && (
                AntiSpamLexicon.DisposableEmailDomains.Contains(emailDomain)
                || AntiSpamLexicon.MatchesDomainList([emailDomain], settings.CustomDisposableDomains));
            if (isDisposable)
            {
                rawMetadata += Add(signals, "disposable_email", AntiSpamIds.Dimensions.Metadata, 18, $"Disposable email domain: {emailDomain}");
            }

            if (input.UserId is null)
            {
                var ua = input.UserAgent?.Trim() ?? "";
                if (ua.Length == 0)
                {
                    rawMetadata += Add(signals, "missing_user_agent", AntiSpamIds.Dimensions.Metadata, 6, "Missing User-Agent");
                }
                else if (AntiSpamLexicon.BotUserAgentTokens.Any(token => ua.Contains(token, StringComparison.OrdinalIgnoreCase)))
                {
                    rawMetadata += Add(signals, "scripted_user_agent", AntiSpamIds.Dimensions.Metadata, 14, "Automated HTTP client User-Agent");
                }
            }

            var trimmedName = input.AuthorName.Trim();
            if (trimmedName.Length > 40
                || trimmedName.Any(char.IsControl)
                || (trimmedName.Length >= 8 && string.Equals(trimmedName, canonical.PlainText, StringComparison.OrdinalIgnoreCase)))
            {
                rawMetadata += Add(signals, "suspicious_author_name", AntiSpamIds.Dimensions.Metadata, 8, "Suspicious author display name");
            }
        }

        // 维度 E：跨评论动态行为与人工确认信誉（封顶 45）
        var rawBehavior = 0;
        var hasHighConfidenceBehavior = false;
        if (settings.EnableBehavior)
        {
            var dynamicSignals = await reputationStore.QueryDynamicSignalsAsync(
                canonical.BodyHash,
                ipHash,
                authorKeyHash,
                input.ContentId,
                encodedTargets,
                input.IncludeBurstSignals,
                input.CommentId,
                input.OccurredAt,
                cancellationToken);

            if (dynamicSignals.CrossPostCampaignBurst)
            {
                rawBehavior += Add(signals, "cross_post_duplicate", AntiSpamIds.Dimensions.Behavior, 40, $"Repeated identical text across {dynamicSignals.DistinctCampaignPosts} posts");
                hasHighConfidenceBehavior = true;
            }
            else if (dynamicSignals.SameAuthorDuplicate)
            {
                rawBehavior += Add(signals, "same_author_duplicate", AntiSpamIds.Dimensions.Behavior, 22, "Repeated identical comment within 24 hours");
            }

            if (dynamicSignals.RecentIpSuspiciousCount >= 4)
            {
                rawBehavior += Add(signals, "ip_burst_high", AntiSpamIds.Dimensions.Behavior, 18, $"{dynamicSignals.RecentIpSuspiciousCount} suspicious submissions in 10 min");
            }
            else if (dynamicSignals.RecentIpSuspiciousCount >= 2)
            {
                rawBehavior += Add(signals, "ip_burst_moderate", AntiSpamIds.Dimensions.Behavior, 10, $"{dynamicSignals.RecentIpSuspiciousCount} suspicious submissions in 10 min");
            }

            if (dynamicSignals.ReputationPenaltyScore >= 1.0)
            {
                var repPoints = (int)Math.Round(dynamicSignals.ReputationPenaltyScore, MidpointRounding.AwayFromZero);
                rawBehavior += Add(signals, "human_reputation", AntiSpamIds.Dimensions.Behavior, repPoints, $"Human-confirmed spam reputation ({dynamicSignals.StrongestReputationReason})");
                if (repPoints >= 24)
                {
                    hasHighConfidenceBehavior = true;
                }
            }
        }

        // 维度 F：信任抵扣（仅限已登录认证用户，合计封顶 -18）
        var rawTrust = 0;
        if (input.UserId is > 0)
        {
            rawTrust += 6;
            signals.Add(new AntiSpamSignal { Code = "authenticated_user", Dimension = AntiSpamIds.Dimensions.Trust, Delta = -6, Detail = "Authenticated site user" });

            if (input.HasApprovedUserHistory)
            {
                rawTrust += 12;
                signals.Add(new AntiSpamSignal { Code = "approved_user_history", Dimension = AntiSpamIds.Dimensions.Trust, Delta = -12, Detail = "User has previously approved comments" });
            }
        }

        var capLinks = Math.Min(rawLinks, CapLinks);
        var capObf = Math.Min(rawObfuscation, CapObfuscation);
        var capSem = Math.Min(rawSemantics, CapSemantics);
        var capMeta = Math.Min(rawMetadata, CapMetadata);
        var capBeh = Math.Min(rawBehavior, CapBehavior);
        var capTrust = Math.Min(rawTrust, CapTrust);

        var positiveDimensionsHit =
            (capLinks > 0 ? 1 : 0)
            + (capObf > 0 ? 1 : 0)
            + (capSem > 0 ? 1 : 0)
            + (capMeta > 0 ? 1 : 0)
            + (capBeh > 0 ? 1 : 0);

        var finalScore = Math.Clamp(capLinks + capObf + capSem + capMeta + capBeh - capTrust, 0, 100);
        var strongMultiEvidence = positiveDimensionsHit >= 2 || hasHighConfidenceBehavior;

        var verdict = AntiSpamIds.Verdicts.Ham;
        var discardRecommended = false;

        if (finalScore >= settings.SpamThreshold && strongMultiEvidence)
        {
            verdict = AntiSpamIds.Verdicts.Spam;
            discardRecommended = settings.DiscardHighConfidence && finalScore >= settings.DiscardThreshold && positiveDimensionsHit >= 2;
        }
        else if (finalScore >= settings.SuspectThreshold)
        {
            // 单一维度虽达 Spam 线仍自动降级为 Suspect（Pending），防止误杀正常评论。
            verdict = AntiSpamIds.Verdicts.Suspect;
        }

        return new AntiSpamDecision
        {
            Verdict = verdict,
            Engine = AntiSpamIds.Engines.Local,
            Score = finalScore,
            PositiveDimensionsHit = positiveDimensionsHit,
            StrongMultiEvidence = strongMultiEvidence,
            DiscardRecommended = discardRecommended,
            Signals = signals,
            Dimensions =
            [
                new AntiSpamDimensionScore { Dimension = AntiSpamIds.Dimensions.Links, Raw = rawLinks, Capped = capLinks, Cap = CapLinks },
                new AntiSpamDimensionScore { Dimension = AntiSpamIds.Dimensions.Obfuscation, Raw = rawObfuscation, Capped = capObf, Cap = CapObfuscation },
                new AntiSpamDimensionScore { Dimension = AntiSpamIds.Dimensions.Semantics, Raw = rawSemantics, Capped = capSem, Cap = CapSemantics },
                new AntiSpamDimensionScore { Dimension = AntiSpamIds.Dimensions.Metadata, Raw = rawMetadata, Capped = capMeta, Cap = CapMetadata },
                new AntiSpamDimensionScore { Dimension = AntiSpamIds.Dimensions.Behavior, Raw = rawBehavior, Capped = capBeh, Cap = CapBehavior },
                new AntiSpamDimensionScore { Dimension = AntiSpamIds.Dimensions.Trust, Raw = -rawTrust, Capped = -capTrust, Cap = CapTrust },
            ],
            BodyHash = canonical.BodyHash,
            IpHash = ipHash,
            AuthorKeyHash = authorKeyHash,
            EmailDomain = emailDomain,
            PrimaryUrlDomain = primaryUrlDomain,
            ExternalDomains = canonical.ExternalDomains,
            Snapshot = new AntiSpamRequestSnapshot
            {
                ReputationTargets = encodedTargets,
            },
        };
    }

    private static AntiSpamDecision BuildShortCircuitDecision(
        string verdict,
        string engine,
        int score,
        AntiSpamSignal signal,
        CanonicalComment canonical,
        string ipHash,
        string authorKeyHash,
        string emailDomain,
        string primaryUrlDomain,
        string[] encodedTargets,
        bool strongMultiEvidence = false) => new()
        {
            Verdict = verdict,
            Engine = engine,
            Score = score,
            PositiveDimensionsHit = score > 0 ? 2 : 0,
            StrongMultiEvidence = strongMultiEvidence,
            DiscardRecommended = false,
            Signals = [signal],
            Dimensions = [],
            BodyHash = canonical.BodyHash,
            IpHash = ipHash,
            AuthorKeyHash = authorKeyHash,
            EmailDomain = emailDomain,
            PrimaryUrlDomain = primaryUrlDomain,
            ExternalDomains = canonical.ExternalDomains,
            Snapshot = new AntiSpamRequestSnapshot
            {
                ReputationTargets = encodedTargets,
            },
        };

    private static int Add(List<AntiSpamSignal> signals, string code, string dimension, int delta, string detail)
    {
        signals.Add(new AntiSpamSignal { Code = code, Dimension = dimension, Delta = delta, Detail = detail });
        return delta;
    }

    private static string BuildAuthorKeyHash(string salt, long? userId, string? email, string normalizedIp)
    {
        if (userId is { } uid)
        {
            return AntiSpamLexicon.SaltedHash(salt, "user", uid.ToString(CultureInfo.InvariantCulture));
        }

        var normalizedEmail = email?.Trim().ToLowerInvariant() ?? "";
        if (normalizedEmail.Length > 0)
        {
            return AntiSpamLexicon.SaltedHash(salt, "email", normalizedEmail);
        }

        return normalizedIp.Length > 0
            ? AntiSpamLexicon.SaltedHash(salt, "ip_author", normalizedIp)
            : "";
    }

    private static string? FindStrongPhrase(string normalizedLower, IReadOnlyList<string> customPhrases)
    {
        foreach (var phrase in customPhrases)
        {
            var trimmed = phrase.Trim().ToLowerInvariant();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (IsAsciiOnly(trimmed))
            {
                if (AntiSpamLexicon.ContainsEnglishPhrase(normalizedLower, trimmed))
                {
                    return phrase;
                }
            }
            else if (normalizedLower.Contains(trimmed, StringComparison.Ordinal))
            {
                return phrase;
            }
        }

        foreach (var phrase in AntiSpamLexicon.StrongChinesePhrases)
        {
            if (normalizedLower.Contains(phrase, StringComparison.Ordinal))
            {
                return phrase;
            }
        }

        foreach (var phrase in AntiSpamLexicon.StrongEnglishPhrases)
        {
            if (AntiSpamLexicon.ContainsEnglishPhrase(normalizedLower, phrase))
            {
                return phrase;
            }
        }

        return null;
    }

    private static string? FindWeakPhrase(string normalizedLower)
    {
        foreach (var phrase in AntiSpamLexicon.WeakChinesePhrases)
        {
            if (normalizedLower.Contains(phrase, StringComparison.Ordinal))
            {
                return phrase;
            }
        }

        foreach (var phrase in AntiSpamLexicon.WeakEnglishPhrases)
        {
            if (AntiSpamLexicon.ContainsEnglishPhrase(normalizedLower, phrase))
            {
                return phrase;
            }
        }

        return null;
    }

    private static bool IsAsciiOnly(string value) => value.All(static c => c <= 127);
}
