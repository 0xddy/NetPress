using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Settings;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;

namespace NetPress.Identity;

/// <summary>每日定期清理历史删用户残留孤儿记录，并通过 OpenIddict 官方 <c>PruneAsync</c> 回收超出保留窗口的过期令牌与废弃授权。</summary>
internal sealed class PruneOAuthJob(
    IOpenIddictTokenManager tokens,
    IOpenIddictAuthorizationManager authorizations,
    NetPressDbContext db,
    ISettingStore settings,
    NetPressIdentityOptions options,
    TimeProvider time,
    ILogger<PruneOAuthJob> logger) : IJob
{
    /// <summary>内部定时任务标识。</summary>
    internal const string JobType = "oauth.prune";

    /// <summary>每日 UTC 03:20 执行（紧随 jobs.prune 之后）。</summary>
    internal const string Schedule = "20 3 * * *";

    /// <summary>孤儿轮询持久化游标键，确保大表在单次预算受限的前提下跨运行完整覆盖整表。</summary>
    internal const string CursorSettingKey = "identity.oauth.prune_cursor";

    internal int OrphanBatchSize { get; set; } = 500;
    internal int MaxOrphanBatches { get; set; } = 20;

    /// <inheritdoc />
    public async Task RunAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;
        var (orphanTokens, orphanAuthorizations) = await PruneOrphanSubjectsAsync(cancellationToken);

        var refreshDays = (int)Math.Ceiling(Math.Max(0, options.OAuthRefreshTokenLifetime.TotalDays));
        var retentionDays = Math.Max(14, refreshDays);
        var threshold = time.GetUtcNow() - TimeSpan.FromDays(retentionDays);
        var prunedTokens = await tokens.PruneAsync(threshold, cancellationToken);
        var prunedAuthorizations = await authorizations.PruneAsync(threshold, cancellationToken);

        if (orphanTokens + orphanAuthorizations + prunedTokens + prunedAuthorizations > 0)
        {
            IdentityLog.OAuthPruned(logger, prunedTokens + orphanTokens, prunedAuthorizations + orphanAuthorizations);
        }
    }

    /// <summary>按持久化轮转游标分批扫描并清理历史删用户遗留的无主授权与令牌（先删令牌再删授权，满足外键约束）。</summary>
    private async Task<(long Tokens, long Authorizations)> PruneOrphanSubjectsAsync(CancellationToken cancellationToken)
    {
        var cursor = await settings.GetAsync(CursorSettingKey, OAuthJsonContext.Default.OAuthPruneCursor, cancellationToken)
            ?? new OAuthPruneCursor();

        var (authRemovedTokens, removedAuthorizations, nextAuthorizationId) =
            await ScanAuthorizationOrphansAsync(cursor.AuthorizationId, cancellationToken);
        var (directRemovedTokens, nextTokenId) =
            await ScanTokenOrphansAsync(cursor.TokenId, cancellationToken);

        if (nextAuthorizationId != cursor.AuthorizationId || nextTokenId != cursor.TokenId)
        {
            var nextCursor = new OAuthPruneCursor
            {
                AuthorizationId = nextAuthorizationId,
                TokenId = nextTokenId,
            };
            var payload = JsonSerializer.SerializeToElement(nextCursor, OAuthJsonContext.Default.OAuthPruneCursor);
            await settings.SaveAsync(CursorSettingKey, payload, owner: "netpress.identity", cancellationToken);
        }

        return (authRemovedTokens + directRemovedTokens, removedAuthorizations);
    }

    private async Task<(long RemovedTokens, long RemovedAuthorizations, long NextCursor)> ScanAuthorizationOrphansAsync(
        long startCursor,
        CancellationToken cancellationToken)
    {
        long removedTokens = 0;
        long removedAuthorizations = 0;
        var batchSize = Math.Max(1, OrphanBatchSize);
        var maxBatches = Math.Max(1, MaxOrphanBatches);

        var lastAuthorizationId = Math.Max(0, startCursor);
        var wrappedFromTail = false;
        for (var batch = 0; batch < maxBatches; batch++)
        {
            var rows = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().AsNoTracking()
                .Where(a => a.Id > lastAuthorizationId && a.Subject != null)
                .OrderBy(static a => a.Id)
                .Take(batchSize)
                .Select(static a => new { a.Id, a.Subject })
                .ToListAsync(cancellationToken);
            if (rows.Count == 0)
            {
                if (batch == 0 && startCursor > 0 && !wrappedFromTail)
                {
                    // 尾部已空，当次直接回绕至表头继续利用剩余预算。
                    lastAuthorizationId = 0;
                    wrappedFromTail = true;
                    continue;
                }

                lastAuthorizationId = 0;
                break;
            }

            lastAuthorizationId = rows[^1].Id;
            var orphanAuthIds = await FindOrphanRowIdsAsync(rows.Select(static r => (r.Id, r.Subject)), cancellationToken);
            if (orphanAuthIds.Count > 0)
            {
                // 直接按外键列删除，避免导航属性连接在 MySQL 8.x 触发 ExecuteDelete 自引用子查询限制（Error 1093）。
                var orphanAuthorizationKeys = orphanAuthIds.Select(static id => (long?)id).ToList();
                removedTokens += await db.Set<OpenIddictEntityFrameworkCoreToken<long>>()
                    .Where(t => orphanAuthorizationKeys.Contains(EF.Property<long?>(t, "AuthorizationId")))
                    .ExecuteDeleteAsync(cancellationToken);
                removedAuthorizations += await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>()
                    .Where(a => orphanAuthIds.Contains(a.Id))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            if (rows.Count < batchSize)
            {
                // 本轮已扫描至表尾，游标归零供下一周期从头轮询。
                lastAuthorizationId = 0;
                break;
            }
        }

        return (removedTokens, removedAuthorizations, lastAuthorizationId);
    }

    private async Task<(long RemovedTokens, long NextCursor)> ScanTokenOrphansAsync(
        long startCursor,
        CancellationToken cancellationToken)
    {
        long removedTokens = 0;
        var batchSize = Math.Max(1, OrphanBatchSize);
        var maxBatches = Math.Max(1, MaxOrphanBatches);

        var lastTokenId = Math.Max(0, startCursor);
        var wrappedFromTail = false;
        for (var batch = 0; batch < maxBatches; batch++)
        {
            var rows = await db.Set<OpenIddictEntityFrameworkCoreToken<long>>().AsNoTracking()
                .Where(t => t.Id > lastTokenId && t.Subject != null)
                .OrderBy(static t => t.Id)
                .Take(batchSize)
                .Select(static t => new { t.Id, t.Subject })
                .ToListAsync(cancellationToken);
            if (rows.Count == 0)
            {
                if (batch == 0 && startCursor > 0 && !wrappedFromTail)
                {
                    lastTokenId = 0;
                    wrappedFromTail = true;
                    continue;
                }

                lastTokenId = 0;
                break;
            }

            lastTokenId = rows[^1].Id;
            var orphanTokenIds = await FindOrphanRowIdsAsync(rows.Select(static r => (r.Id, r.Subject)), cancellationToken);
            if (orphanTokenIds.Count > 0)
            {
                removedTokens += await db.Set<OpenIddictEntityFrameworkCoreToken<long>>()
                    .Where(t => orphanTokenIds.Contains(t.Id))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            if (rows.Count < batchSize)
            {
                lastTokenId = 0;
                break;
            }
        }

        return (removedTokens, lastTokenId);
    }

    private async Task<List<long>> FindOrphanRowIdsAsync(IEnumerable<(long RowId, string? Subject)> rows, CancellationToken cancellationToken)
    {
        var parsed = new List<(long RowId, long UserId)>();
        var candidateUserIds = new HashSet<long>();
        foreach (var (rowId, subject) in rows)
        {
            if (long.TryParse(subject, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) && userId > 0)
            {
                parsed.Add((rowId, userId));
                candidateUserIds.Add(userId);
            }
        }

        if (candidateUserIds.Count == 0)
        {
            return [];
        }

        var existingUserIds = (await db.Users.AsNoTracking()
            .Where(u => candidateUserIds.Contains(u.Id))
            .Select(static u => u.Id)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        var orphans = new List<long>();
        foreach (var (rowId, userId) in parsed)
        {
            if (!existingUserIds.Contains(userId))
            {
                orphans.Add(rowId);
            }
        }

        return orphans;
    }
}

/// <summary>OAuth 孤儿清理轮转游标。</summary>
internal sealed class OAuthPruneCursor
{
    public long AuthorizationId { get; set; }
    public long TokenId { get; set; }
}
