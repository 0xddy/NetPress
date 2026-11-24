using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Audit;
using NetPress.Data.Entities;
using NetPress.Kernel.Http;

namespace NetPress.Data;

/// <summary>
/// <see cref="IAuditLog"/> 的 EF 实现（表 <c>audit_log</c>，只追加）。Shell 级单例，每次调用开一个作用域取
/// <see cref="NetPressDbContext"/>：写入发生在钩子处理器里，不能和业务自己那条 <see cref="NetPressDbContext"/>
/// 共用变更跟踪器，否则一次审计写入会把业务还没提交的改动一起提交。
/// </summary>
public sealed class AuditLog(IServiceScopeFactory scopes, TimeProvider time) : IAuditLog
{
    /// <inheritdoc />
    public async Task AppendAsync(AuditEntryDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Action);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.ObjectType);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        db.AuditLog.Add(new AuditRecord
        {
            At = (draft.At ?? time.GetUtcNow()).UtcDateTime,
            UserId = draft.UserId,
            UserName = Trim(draft.UserName, 256) ?? "",
            Action = draft.Action,
            ObjectType = draft.ObjectType,
            ObjectId = Trim(draft.ObjectId, 200),
            ObjectTitle = Trim(draft.ObjectTitle, 500),
            Summary = Trim(draft.Summary, 1000) ?? "",
            Details = draft.Details is { } details and not { ValueKind: JsonValueKind.Undefined } ? details.GetRawText() : null,
            // 写入方各取各的（审计模块只能引 SDK，拿到的是原样的 RemoteIpAddress）：落库前统一归一，IPv4 映射地址写回 IPv4
            Ip = Trim(ClientAddresses.Normalize(draft.Ip), 64),
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var rows = Filter(db.AuditLog.AsNoTracking(), query);
        var total = await rows.CountAsync(cancellationToken);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, AuditQuery.MaxPageSize);
        var items = await rows
            .OrderByDescending(static a => a.At).ThenByDescending(static a => a.Id)
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(cancellationToken);
        return new AuditPage([.. items.Select(ToEntry)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditActor>> ActorsAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var groups = await db.AuditLog.AsNoTracking()
            .GroupBy(static a => new { a.UserId, a.UserName })
            .Select(static g => new { g.Key.UserId, g.Key.UserName, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return
        [
            .. groups
                .OrderByDescending(static g => g.Count)
                .ThenBy(static g => g.UserName, StringComparer.Ordinal)
                .Select(static g => new AuditActor(g.UserId, g.UserName, g.Count)),
        ];
    }

    private static IQueryable<AuditRecord> Filter(IQueryable<AuditRecord> rows, AuditQuery query)
    {
        if (query.From is { } from)
        {
            var since = from.UtcDateTime;
            rows = rows.Where(a => a.At >= since);
        }

        if (query.To is { } to)
        {
            var until = to.UtcDateTime;
            rows = rows.Where(a => a.At <= until);
        }

        if (query.UserId is { } userId)
        {
            rows = userId == 0 ? rows.Where(static a => a.UserId == null) : rows.Where(a => a.UserId == userId);
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var action = query.Action.Trim();
            rows = rows.Where(a => a.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(query.ObjectType))
        {
            // 写前缀（content）时包含它的全部子类型（content:post…）；写全名（content:post）时精确匹配
            var objectType = query.ObjectType.Trim();
            var prefix = DatabaseDialect.EscapeLike(objectType) + ":%";
            rows = rows.Where(a => a.ObjectType == objectType || EF.Functions.Like(a.ObjectType, prefix, DatabaseDialect.LikeEscape));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            rows = rows.Where(a =>
                EF.Functions.Like(ContentSearchFunctions.Fold(a.Summary)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(a.UserName)!, pattern, DatabaseDialect.LikeEscape)
                || (a.ObjectTitle != null && EF.Functions.Like(ContentSearchFunctions.Fold(a.ObjectTitle)!, pattern, DatabaseDialect.LikeEscape)));
        }

        return rows;
    }

    private static string? Trim(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];

    private static AuditEntry ToEntry(AuditRecord row) => new()
    {
        Id = row.Id,
        At = new DateTimeOffset(row.At, TimeSpan.Zero),
        UserId = row.UserId,
        UserName = row.UserName,
        Action = row.Action,
        ObjectType = row.ObjectType,
        ObjectId = row.ObjectId,
        ObjectTitle = row.ObjectTitle,
        Summary = row.Summary,
        Details = Parse(row.Details),
        Ip = row.Ip,
    };

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
