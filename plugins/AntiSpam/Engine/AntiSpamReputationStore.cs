using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Plugins.AntiSpam.Data;

namespace NetPress.Plugins.AntiSpam.Engine;

/// <summary>动态行为与人工信誉查询结果。</summary>
internal sealed class DynamicSignalQueryResult
{
    public bool SameAuthorDuplicate { get; init; }
    public bool CrossPostCampaignBurst { get; init; }
    public int DistinctCampaignPosts { get; init; }
    public int RecentIpSuspiciousCount { get; init; }
    public double ReputationPenaltyScore { get; init; }
    public string? StrongestReputationReason { get; init; }
}

/// <summary>
/// 动态行为查询与人工确认信誉存储：
/// 使用指数半衰期衰减（IP 7 天、域名 30 天），应用层以 <see cref="TimeProvider"/> 统一计算，兼容三库。
/// 长期信誉仅吸收人工确认，绝不把自动判定写回信誉造成雪球误杀。
/// </summary>
internal sealed class AntiSpamReputationStore(AntiSpamDbContext db, IPluginDatabase database, TimeProvider clock)
{
    private const double IpHalfLifeDays = 7.0;
    private const double DomainHalfLifeDays = 30.0;
    private const double DefaultHumanFeedbackWeight = 1.0;

    /// <summary>查询 24h 跨文章重复指纹、10 分钟同 IP 突发以及人工确认来源信誉。</summary>
    public async Task<DynamicSignalQueryResult> QueryDynamicSignalsAsync(
        string bodyHash,
        string ipHash,
        string authorKeyHash,
        long contentId,
        IReadOnlyList<string> reputationLookupTargets,
        bool includeBurst,
        long? excludeCommentId,
        DateTimeOffset referenceTime,
        CancellationToken cancellationToken = default)
    {
        var refUtc = referenceTime.UtcDateTime;
        var sameAuthorDup = false;
        var crossPostBurst = false;
        var distinctPosts = 0;

        if (bodyHash.Length > 0)
        {
            var dupCutoff = refUtc.AddHours(-24);
            var retryCutoff = refUtc.AddMinutes(-5);
            var matches = await db.Events.AsNoTracking()
                .Where(e => e.BodyHash == bodyHash && e.OccurredAt >= dupCutoff && e.OccurredAt <= refUtc)
                .Select(static e => new { e.CommentId, e.ContentId, e.IpHash, e.AuthorKeyHash, e.OccurredAt })
                .Take(32)
                .ToListAsync(cancellationToken);

            var filtered = matches.Where(m => !excludeCommentId.HasValue || m.CommentId != excludeCommentId.Value).ToList();
            if (filtered.Count > 0)
            {
                // 同来源同文章 5 分钟内重提视为浏览器防连点重试，不重复加重罚分。
                var nonRetry = filtered.Where(m => !(m.ContentId == contentId
                    && ((authorKeyHash.Length > 0 && m.AuthorKeyHash == authorKeyHash)
                        || (ipHash.Length > 0 && m.IpHash == ipHash))
                    && m.OccurredAt >= retryCutoff)).ToList();

                var postSet = nonRetry.Select(static m => m.ContentId).ToHashSet();
                postSet.Add(contentId);
                distinctPosts = postSet.Count;

                if (distinctPosts >= 2 && nonRetry.Count >= 1)
                {
                    crossPostBurst = true;
                }
                else if (nonRetry.Any(m =>
                    (authorKeyHash.Length > 0 && m.AuthorKeyHash == authorKeyHash)
                    || (ipHash.Length > 0 && m.IpHash == ipHash)))
                {
                    sameAuthorDup = true;
                }
            }
        }

        var recentBurst = 0;
        if (includeBurst && ipHash.Length > 0)
        {
            var burstCutoff = refUtc.AddMinutes(-10);
            recentBurst = await db.Events.AsNoTracking()
                .Where(e => e.IpHash == ipHash
                    && e.Source == AntiSpamIds.Sources.Live
                    && e.OccurredAt >= burstCutoff
                    && e.OccurredAt <= refUtc
                    && (e.SuggestedVerdict == AntiSpamIds.Verdicts.Suspect
                        || e.SuggestedVerdict == AntiSpamIds.Verdicts.Spam
                        || e.SuggestedVerdict == AntiSpamIds.Verdicts.Discarded))
                .CountAsync(cancellationToken);
        }

        var bestPenalty = 0.0;
        string? bestReason = null;
        if (reputationLookupTargets.Count > 0)
        {
            var parsed = ParseTargets(reputationLookupTargets);
            var hashes = parsed.Select(static t => t.KeyHash).Distinct(StringComparer.Ordinal).Take(8).ToArray();
            if (hashes.Length > 0)
            {
                var rows = await db.Reputations.AsNoTracking()
                    .Where(r => hashes.Contains(r.KeyHash))
                    .ToListAsync(cancellationToken);

                foreach (var row in rows)
                {
                    if (!parsed.Any(t => t.Kind == row.Kind && t.KeyHash == row.KeyHash))
                    {
                        continue;
                    }

                    if (row.SpamEvents <= 0)
                    {
                        continue;
                    }

                    var (effSpam, effHam) = ComputeEffectiveWeights(row, referenceTime);
                    var net = effSpam - effHam * 1.25;
                    if (net <= 0.2)
                    {
                        continue;
                    }

                    // 对数平缓增长 + 封顶 35，小样本不暴走：1 次人工确认 ~16，2 次 ~25，4+ 次封顶 35。
                    var score = Math.Min(35.0, 16.0 * Math.Log2(1.0 + net));
                    if (score > bestPenalty)
                    {
                        bestPenalty = score;
                        bestReason = $"{row.Kind}:{row.DisplayKey}";
                    }
                }
            }
        }

        return new DynamicSignalQueryResult
        {
            SameAuthorDuplicate = sameAuthorDup,
            CrossPostCampaignBurst = crossPostBurst,
            DistinctCampaignPosts = distinctPosts,
            RecentIpSuspiciousCount = recentBurst,
            ReputationPenaltyScore = bestPenalty,
            StrongestReputationReason = bestReason,
        };
    }

    /// <summary>
    /// 写入人工确认反馈到来源信誉：
    /// 若同一事件此前曾贡献过反向权重，先精确撤销该事件当时的当前衰减残值（不刷新整行时间、不重复奖惩），再应用新方向。
    /// </summary>
    public async Task<(double AppliedSpamWeight, DateTimeOffset AppliedAt)> ApplyHumanFeedbackAsync(
        IReadOnlyList<(string Kind, string KeyHash, string DisplayKey)> targets,
        bool markAsSpam,
        double previousAppliedSpamWeight,
        DateTimeOffset? previousAppliedAt,
        CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        if (targets.Count == 0)
        {
            return (0, now);
        }

        var distinctTargets = targets
            .GroupBy(static t => (t.Kind, t.KeyHash))
            .Select(static g => g.First())
            .Take(8)
            .ToList();

        foreach (var (kind, keyHash, displayKey) in distinctTargets)
        {
            var halfLife = HalfLifeDaysFor(kind);
            var deltaSpam = markAsSpam ? DefaultHumanFeedbackWeight : 0.0;
            var deltaHam = markAsSpam ? 0.0 : DefaultHumanFeedbackWeight;
            var revertOldSpam = 0.0;

            if (!markAsSpam && previousAppliedSpamWeight > 0 && previousAppliedAt is { } prevAt)
            {
                revertOldSpam = Decay(previousAppliedSpamWeight, prevAt, now, halfLife);
                // 仅撤销此前由本事件贡献的衰减残值，不额外再叠加一整份 Ham 奖励以免过度抵消其他独立垃圾事件。
                deltaHam = 0.25;
            }

            await UpsertReputationAtomicAsync(
                kind,
                keyHash,
                displayKey,
                deltaSpam,
                revertOldSpam,
                deltaHam,
                markAsSpam ? 1 : 0,
                markAsSpam ? 0 : 1,
                now,
                cancellationToken);
        }

        return (markAsSpam ? DefaultHumanFeedbackWeight : 0.0, now);
    }

    /// <summary>计算一条信誉行在指定时刻的有效衰减权重。</summary>
    public static (double EffectiveSpam, double EffectiveHam) ComputeEffectiveWeights(AntiSpamReputationRow row, DateTimeOffset now)
    {
        var halfLife = HalfLifeDaysFor(row.Kind);
        var from = new DateTimeOffset(DateTime.SpecifyKind(row.DecayedAt, DateTimeKind.Utc));
        return (Decay(row.SpamWeight, from, now, halfLife), Decay(row.HamWeight, from, now, halfLife));
    }

    /// <summary>生成编码目标键列表（供事件快照序列化与批量查询）。</summary>
    public static List<(string Kind, string KeyHash, string DisplayKey)> BuildReputationTargets(
        string salt,
        string normalizedIp,
        string emailDomain,
        IEnumerable<string> externalDomains)
    {
        var list = new List<(string Kind, string KeyHash, string DisplayKey)>();
        if (normalizedIp.Length > 0)
        {
            list.Add((AntiSpamIds.ReputationKinds.Ip, AntiSpamLexicon.SaltedHash(salt, AntiSpamIds.ReputationKinds.Ip, normalizedIp), MaskIp(normalizedIp)));
        }

        if (emailDomain.Length > 0 && !AntiSpamLexicon.IsProtectedSharedDomain(emailDomain, isEmail: true))
        {
            list.Add((AntiSpamIds.ReputationKinds.EmailDomain, AntiSpamLexicon.SaltedHash(salt, AntiSpamIds.ReputationKinds.EmailDomain, emailDomain), emailDomain));
        }

        var count = 0;
        foreach (var domain in externalDomains)
        {
            if (count >= 5)
            {
                break;
            }

            if (domain.Length > 0 && !AntiSpamLexicon.IsProtectedSharedDomain(domain, isEmail: false))
            {
                list.Add((AntiSpamIds.ReputationKinds.UrlDomain, AntiSpamLexicon.SaltedHash(salt, AntiSpamIds.ReputationKinds.UrlDomain, domain), domain));
                count++;
            }
        }

        return list;
    }

    /// <summary>脱敏展示 IP（保留审计可辨识度）。</summary>
    public static string MaskIp(string normalizedIp)
    {
        if (string.IsNullOrEmpty(normalizedIp))
        {
            return "";
        }

        var dots = normalizedIp.Split('.');
        if (dots.Length == 4)
        {
            return $"{dots[0]}.{dots[1]}.{dots[2]}.*";
        }

        var colons = normalizedIp.Split(':');
        return colons.Length >= 3 ? $"{colons[0]}:{colons[1]}:{colons[2]}:*" : normalizedIp;
    }

    public static string EncodeTarget(string kind, string keyHash, string displayKey) =>
        $"{kind}|{keyHash}|{displayKey}";

    public static List<(string Kind, string KeyHash, string DisplayKey)> ParseTargets(IEnumerable<string> encoded)
    {
        var list = new List<(string, string, string)>();
        foreach (var item in encoded)
        {
            var parts = item.Split('|', 3);
            if (parts.Length == 3 && parts[0].Length > 0 && parts[1].Length > 0)
            {
                list.Add((parts[0], parts[1], parts[2]));
            }
        }

        return list;
    }

    private async Task UpsertReputationAtomicAsync(
        string kind,
        string keyHash,
        string displayKey,
        double addSpam,
        double revertSpam,
        double addHam,
        int addSpamEvents,
        int addHamEvents,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var nowUtc = now.UtcDateTime;
        var halfLife = HalfLifeDaysFor(kind);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var existing = await db.Reputations.SingleOrDefaultAsync(r => r.Kind == kind && r.KeyHash == keyHash, cancellationToken);
            if (existing is null)
            {
                var created = new AntiSpamReputationRow
                {
                    Version = 1,
                    Kind = kind,
                    KeyHash = keyHash,
                    DisplayKey = displayKey.Length > 128 ? displayKey[..128] : displayKey,
                    SpamWeight = Math.Max(0, addSpam - revertSpam),
                    HamWeight = Math.Max(0, addHam),
                    SpamEvents = addSpamEvents,
                    HamEvents = addHamEvents,
                    DecayedAt = nowUtc,
                    UpdatedAt = nowUtc,
                };
                db.Reputations.Add(created);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    return;
                }
                catch (DbUpdateException ex) when (database.IsUniqueViolation(ex))
                {
                    // 并发首次插入唯一冲突：分离待插实体并重读更新。
                    db.Entry(created).State = EntityState.Detached;
                    continue;
                }
            }

            var prevDecayedAt = new DateTimeOffset(DateTime.SpecifyKind(existing.DecayedAt, DateTimeKind.Utc));
            var decayedSpam = Decay(existing.SpamWeight, prevDecayedAt, now, halfLife);
            var decayedHam = Decay(existing.HamWeight, prevDecayedAt, now, halfLife);

            existing.SpamWeight = Math.Max(0.0, decayedSpam - revertSpam + addSpam);
            existing.HamWeight = Math.Max(0.0, decayedHam + addHam);
            existing.SpamEvents = Math.Max(0, existing.SpamEvents + addSpamEvents - (revertSpam > 0 ? 1 : 0));
            existing.HamEvents = Math.Max(0, existing.HamEvents + addHamEvents);
            existing.DecayedAt = nowUtc;
            existing.UpdatedAt = nowUtc;
            existing.Version++;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(existing).State = EntityState.Detached;
            }
        }
    }

    private static double HalfLifeDaysFor(string kind) =>
        kind == AntiSpamIds.ReputationKinds.Ip ? IpHalfLifeDays : DomainHalfLifeDays;

    private static double Decay(double value, DateTimeOffset from, DateTimeOffset to, double halfLifeDays)
    {
        if (value <= 0)
        {
            return 0;
        }

        var elapsedDays = (to - from).TotalDays;
        if (elapsedDays <= 0)
        {
            return value;
        }

        return value * Math.Pow(2.0, -elapsedDays / halfLifeDays);
    }
}
