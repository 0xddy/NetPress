using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api;
using NetPress.Mail;
using NetPress.Plugins.Mailer.Data;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.Mailer;

/// <summary>邮件插件后台管理 REST API（所有响应禁用缓存、严格权限与乐观并发控制、SQL 投影避免拉取大正文）。</summary>
internal static class MailerApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });

        api.MapGet("/overview", OverviewAsync).RequireCapability();
        api.MapGet("/settings", GetSettingsAsync).RequireCapability();
        api.MapPut("/settings", SaveSettingsAsync).RequireCapability(MailerIds.Manage);
        api.MapPost("/connections", CreateConnectionAsync).RequireCapability(MailerIds.Manage);
        api.MapPut("/connections/{id}", UpdateConnectionAsync).RequireCapability(MailerIds.Manage);
        api.MapDelete("/connections/{id}", DeleteConnectionAsync).RequireCapability(MailerIds.Manage);
        api.MapPost("/connections/{id}/primary", SetPrimaryAsync).RequireCapability(MailerIds.Manage);
        api.MapPost("/connections/{id}/fallback", SetFallbackAsync).RequireCapability(MailerIds.Manage);
        api.MapGet("/logs", ListLogsAsync).RequireCapability();
        api.MapGet("/logs/{id:long}", GetLogDetailAsync).RequireCapability();
        api.MapPost("/logs/{id:long}/resend", ResendLogAsync).RequireCapability(MailerIds.Manage);
        api.MapDelete("/logs", ClearLogsAsync).RequireCapability(MailerIds.Manage);
        api.MapPost("/test", SendTestAsync).RequireCapability(MailerIds.Manage);
    }

    private static IStringLocalizer? LocalizerOf(HttpContext http) =>
        http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(MailerIds.Plugin, "");

    private static string L(IStringLocalizer? localizer, string key) =>
        localizer is not null ? localizer[key].Value : key;

    private static async Task<bool> CanViewAsync(HttpContext http, ICapabilityChecker capabilities) =>
        await capabilities.HasAsync(http.User, MailerIds.View, http.RequestAborted)
        || await capabilities.HasAsync(http.User, MailerIds.Manage, http.RequestAborted);

    private static async Task<IResult> OverviewAsync(
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        MailerDbContext db,
        ICapabilityChecker capabilities,
        TimeProvider clock)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([MailerIds.View, MailerIds.Manage]);
        }

        var ct = http.RequestAborted;
        var settings = await settingsStore.ReadAsync(ct);
        var now = clock.GetUtcNow();
        var cutoff30 = now.AddDays(-30).UtcDateTime;
        var cutoff7 = now.AddDays(-7).UtcDateTime;
        var startToday = new DateTime(now.UtcDateTime.Year, now.UtcDateTime.Month, now.UtcDateTime.Day, 0, 0, 0, DateTimeKind.Utc);

        // 数据库层按状态/服务商分组聚合，避免将近 30 天全量日志加载到应用内存。
        var stats30 = await db.Logs.AsNoTracking()
            .Where(r => r.OccurredAt >= cutoff30)
            .GroupBy(static r => new { r.Status, r.Provider, r.FallbackUsed })
            .Select(static g => new { g.Key.Status, g.Key.Provider, g.Key.FallbackUsed, Count = g.Count() })
            .ToListAsync(ct);

        int sent30 = 0, failed30 = 0, fallback30 = 0, queued = 0;
        var byProvider = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in stats30)
        {
            if (g.Status is MailerIds.LogStatuses.Sent or MailerIds.LogStatuses.TestSent)
            {
                sent30 += g.Count;
                if (g.FallbackUsed)
                {
                    fallback30 += g.Count;
                }

                var key = string.IsNullOrWhiteSpace(g.Provider) ? MailerIds.Providers.Host : g.Provider;
                byProvider[key] = byProvider.GetValueOrDefault(key) + g.Count;
            }
            else if (g.Status is MailerIds.LogStatuses.Failed or MailerIds.LogStatuses.TestFailed)
            {
                failed30 += g.Count;
            }
            else if (g.Status is MailerIds.LogStatuses.Queued or MailerIds.LogStatuses.Retrying)
            {
                queued += g.Count;
            }
        }

        var sent7 = await db.Logs.AsNoTracking()
            .CountAsync(
                r => r.OccurredAt >= cutoff7 && (r.Status == MailerIds.LogStatuses.Sent || r.Status == MailerIds.LogStatuses.TestSent),
                ct);
        var sentToday = await db.Logs.AsNoTracking()
            .CountAsync(
                r => r.OccurredAt >= startToday && (r.Status == MailerIds.LogStatuses.Sent || r.Status == MailerIds.LogStatuses.TestSent),
                ct);

        // 最近失败摘要直接在 SQL 中投影，不读取大体积正文列。
        var failures = await ProjectLogSummaries(
            db.Logs.AsNoTracking()
                .Where(r => r.Status == MailerIds.LogStatuses.Failed || r.Status == MailerIds.LogStatuses.TestFailed)
                .OrderByDescending(static r => r.OccurredAt)
                .ThenByDescending(static r => r.Id)
                .Take(5),
            ct);

        var primary = MailerTransport.ResolvePrimaryConnection(settings);
        var fallback = primary is null ? null : MailerTransport.ResolveFallbackConnection(settings, primary.Id);

        var overview = new MailerOverviewResponse
        {
            IsConfigured = transport.IsConfigured,
            ActiveTransportName = transport.Name,
            PrimaryConnectionName = primary?.Name ?? "",
            PrimaryProvider = primary?.Provider ?? "",
            FallbackConnectionName = fallback?.Name ?? "",
            FallbackProvider = fallback?.Provider ?? "",
            ConnectionsCount = settings.Connections.Count,
            SentLast30Days = sent30,
            FailedLast30Days = failed30,
            SentLast7Days = sent7,
            SentToday = sentToday,
            FallbackDeliveries30Days = fallback30,
            QueuedCount = queued,
            ByProvider30Days = byProvider,
            RecentFailures = failures,
        };

        return Results.Json(overview, MailerJson.Default.MailerOverviewResponse);
    }

    private static async Task<IResult> GetSettingsAsync(
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        ICapabilityChecker capabilities,
        IHostMailTransport? hostTransport = null)
    {
        var canManage = await capabilities.HasAsync(http.User, MailerIds.Manage, http.RequestAborted);
        var canView = canManage || await capabilities.HasAsync(http.User, MailerIds.View, http.RequestAborted);
        if (!canView)
        {
            return CapabilityEndpointExtensions.Forbidden([MailerIds.View, MailerIds.Manage]);
        }

        var settings = await settingsStore.ReadAsync(http.RequestAborted);
        var view = settingsStore.ToView(settings, canManage, hostTransport?.IsConfigured == true, hostTransport?.Name ?? "none", transport.Name);
        return Results.Json(view, MailerJson.Default.MailerSettingsView);
    }

    private static async Task<IResult> SaveSettingsAsync(
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport = null)
    {
        var loc = LocalizerOf(http);
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        MailerSettingsUpdateRequest? edit;
        try
        {
            edit = await http.Request.ReadFromJsonAsync(MailerJson.Default.MailerSettingsUpdateRequest, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.Problem(detail: L(loc, "Invalid JSON request body."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (edit is null)
        {
            return Results.Problem(detail: L(loc, "Request body is empty."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (edit.Version <= 0)
        {
            return Results.Problem(detail: L(loc, "Settings were modified by another session. Please refresh and try again."), statusCode: StatusCodes.Status409Conflict);
        }

        try
        {
            var updated = await settingsStore.UpdateGlobalAsync(edit, loc, http.RequestAborted);
            if (updated is null)
            {
                return Results.Problem(detail: L(loc, "Settings were modified by another session. Please refresh and try again."), statusCode: StatusCodes.Status409Conflict);
            }

            var view = settingsStore.ToView(updated, canManage: true, hostTransport?.IsConfigured == true, hostTransport?.Name ?? "none", transport.Name);
            return Results.Json(view, MailerJson.Default.MailerSettingsView);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static Task<IResult> CreateConnectionAsync(
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport = null) =>
        UpsertConnectionCoreAsync(null, http, settingsStore, transport, hostTransport);

    private static Task<IResult> UpdateConnectionAsync(
        string id,
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport = null) =>
        UpsertConnectionCoreAsync(id, http, settingsStore, transport, hostTransport);

    private static async Task<IResult> UpsertConnectionCoreAsync(
        string? id,
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport)
    {
        var loc = LocalizerOf(http);
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        MailerConnectionUpsertRequest? req;
        try
        {
            req = await http.Request.ReadFromJsonAsync(MailerJson.Default.MailerConnectionUpsertRequest, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.Problem(detail: L(loc, "Invalid JSON request body."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (req is null)
        {
            return Results.Problem(detail: L(loc, "Request body is empty."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (!string.IsNullOrWhiteSpace(id) && req.ExpectedVersion is null or <= 0)
        {
            return Results.Problem(detail: L(loc, "Settings were modified by another session. Please refresh and try again."), statusCode: StatusCodes.Status409Conflict);
        }

        try
        {
            var (updated, _) = await settingsStore.UpsertConnectionAsync(id, req, loc, http.RequestAborted);
            var view = settingsStore.ToView(updated, canManage: true, hostTransport?.IsConfigured == true, hostTransport?.Name ?? "none", transport.Name);
            return Results.Json(view, MailerJson.Default.MailerSettingsView);
        }
        catch (MailerConflictException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> DeleteConnectionAsync(
        string id,
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport = null)
    {
        var loc = LocalizerOf(http);
        try
        {
            var updated = await settingsStore.DeleteConnectionAsync(id, loc, http.RequestAborted);
            var view = settingsStore.ToView(updated, canManage: true, hostTransport?.IsConfigured == true, hostTransport?.Name ?? "none", transport.Name);
            return Results.Json(view, MailerJson.Default.MailerSettingsView);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    private static async Task<IResult> SetPrimaryAsync(
        string id,
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport = null)
    {
        var loc = LocalizerOf(http);
        try
        {
            var updated = await settingsStore.SetRoleAsync(id, asPrimary: true, clear: false, loc, http.RequestAborted);
            var view = settingsStore.ToView(updated, canManage: true, hostTransport?.IsConfigured == true, hostTransport?.Name ?? "none", transport.Name);
            return Results.Json(view, MailerJson.Default.MailerSettingsView);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> SetFallbackAsync(
        string id,
        HttpContext http,
        MailerSettingsStore settingsStore,
        MailerTransport transport,
        IHostMailTransport? hostTransport = null)
    {
        var loc = LocalizerOf(http);
        var clear = string.Equals(http.Request.Query["clear"], "true", StringComparison.OrdinalIgnoreCase);
        try
        {
            var updated = await settingsStore.SetRoleAsync(id, asPrimary: false, clear: clear, loc, http.RequestAborted);
            var view = settingsStore.ToView(updated, canManage: true, hostTransport?.IsConfigured == true, hostTransport?.Name ?? "none", transport.Name);
            return Results.Json(view, MailerJson.Default.MailerSettingsView);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> ListLogsAsync(
        HttpContext http,
        MailerDbContext db,
        ICapabilityChecker capabilities)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([MailerIds.View, MailerIds.Manage]);
        }

        var ct = http.RequestAborted;
        var q = http.Request.Query;
        var status = q["status"].ToString().Trim();
        var provider = q["provider"].ToString().Trim();
        var search = q["search"].ToString().Trim();
        var page = int.TryParse(q["page"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : 1;
        var pageSize = int.TryParse(q["pageSize"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ps) ? Math.Clamp(ps, 1, 100) : 20;

        var query = db.Logs.AsNoTracking().AsQueryable();
        if (status.Length > 0)
        {
            query = status switch
            {
                "sent" => query.Where(r => r.Status == MailerIds.LogStatuses.Sent || r.Status == MailerIds.LogStatuses.TestSent),
                "failed" => query.Where(r => r.Status == MailerIds.LogStatuses.Failed || r.Status == MailerIds.LogStatuses.TestFailed),
                "queued" => query.Where(r => r.Status == MailerIds.LogStatuses.Queued || r.Status == MailerIds.LogStatuses.Retrying),
                _ => query.Where(r => r.Status == status),
            };
        }

        if (provider.Length > 0)
        {
            query = query.Where(r => r.Provider == provider);
        }

        if (search.Length > 0)
        {
            var term = search;
            query = query.Where(r =>
                r.ToSummary.Contains(term)
                || r.Subject.Contains(term)
                || r.FromAddress.Contains(term)
                || r.ConnectionName.Contains(term)
                || r.ErrorMessage.Contains(term));
        }

        var total = await query.CountAsync(ct);
        var items = await ProjectLogSummaries(
            query
                .OrderByDescending(static r => r.OccurredAt)
                .ThenByDescending(static r => r.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize),
            ct);

        var resp = new MailerLogPageResponse
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            Total = total,
        };
        return Results.Json(resp, MailerJson.Default.MailerLogPageResponse);
    }

    private static async Task<IResult> GetLogDetailAsync(
        long id,
        HttpContext http,
        MailerDbContext db,
        ICapabilityChecker capabilities)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([MailerIds.View, MailerIds.Manage]);
        }

        var loc = LocalizerOf(http);
        var row = await db.Logs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, http.RequestAborted);
        if (row is null)
        {
            return Results.Problem(detail: L(loc, "Mail log entry not found."), statusCode: StatusCodes.Status404NotFound);
        }

        var sensitive = MailerLogService.IsSensitiveKind(row.Kind);
        var detail = new MailerLogDetailResponse
        {
            Meta = MailerLogService.ToListItem(row),
            ReplyToAddress = row.ReplyToAddress,
            Recipients = MailerLogService.ParseRecipients(row.RecipientsJson),
            TextBody = sensitive ? null : row.TextBody,
            HtmlBody = sensitive ? null : row.HtmlBody,
        };
        return Results.Json(detail, MailerJson.Default.MailerLogDetailResponse);
    }

    private static async Task<IResult> ResendLogAsync(
        long id,
        HttpContext http,
        MailerDbContext db,
        IMailer mailer)
    {
        var loc = LocalizerOf(http);
        var row = await db.Logs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, http.RequestAborted);
        if (row is null)
        {
            return Results.Problem(detail: L(loc, "Mail log entry not found."), statusCode: StatusCodes.Status404NotFound);
        }

        if (MailerLogService.IsSensitiveKind(row.Kind))
        {
            return Results.Problem(detail: L(loc, "Account security emails cannot be resent from logs."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (row.Status is MailerIds.LogStatuses.Queued or MailerIds.LogStatuses.Retrying)
        {
            return Results.Problem(detail: L(loc, "This email is still queued or retrying delivery."), statusCode: StatusCodes.Status409Conflict);
        }

        var restored = MailerLogService.RestoreMessage(row);
        if (restored is null)
        {
            return Results.Problem(detail: L(loc, "This log entry does not have a complete saved body or recipient list and cannot be resent."), statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await mailer.SendAsync(restored, http.RequestAborted);
        if (!result.Queued)
        {
            return Results.Problem(detail: result.Reason ?? L(loc, "Email could not be queued for delivery."), statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.Json(
            new MailerStatusMessage { Ok = true, Message = L(loc, "Email queued for resend."), JobId = result.JobId },
            MailerJson.Default.MailerStatusMessage);
    }

    private static async Task<IResult> ClearLogsAsync(HttpContext http, MailerDbContext db)
    {
        var loc = LocalizerOf(http);
        await db.Logs.ExecuteDeleteAsync(http.RequestAborted);
        return Results.Json(new MailerStatusMessage { Ok = true, Message = L(loc, "Logs cleared.") }, MailerJson.Default.MailerStatusMessage);
    }

    private static async Task<IResult> SendTestAsync(
        HttpContext http,
        MailerTransport transport,
        ISiteInfo siteInfo,
        MailerSettingsStore settingsStore,
        MailerLogService logService)
    {
        var loc = LocalizerOf(http);
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        MailerTestRequest? req;
        try
        {
            req = await http.Request.ReadFromJsonAsync(MailerJson.Default.MailerTestRequest, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.Problem(detail: L(loc, "Invalid JSON request body."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (req is null)
        {
            return Results.Problem(detail: L(loc, "Request body is empty."), statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var (resp, contacted) = await transport.SendDirectTestWithOutcomeAsync(req, siteInfo, settingsStore, logService, loc, http.RequestAborted);
            http.Response.Headers["X-NetPress-Long-Op"] = contacted ? "1" : "0";
            return Results.Json(resp, MailerJson.Default.MailerTestResponse);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>在 SQL 查询层直接投影日志摘要，避免读取大体积的 <c>text_body</c> 与 <c>html_body</c> 列。</summary>
    internal static async Task<List<MailerLogListItem>> ProjectLogSummaries(IQueryable<MailerLogRow> query, CancellationToken cancellationToken)
    {
        var projected = await query
            .Select(static r => new
            {
                r.Id,
                r.JobId,
                r.OccurredAt,
                r.SentAt,
                r.Status,
                r.Kind,
                r.Provider,
                r.ConnectionName,
                r.FromAddress,
                r.FromName,
                r.ToSummary,
                r.Subject,
                r.Attempts,
                r.FallbackUsed,
                HasStoredBody = r.TextBody != null || r.HtmlBody != null,
                r.RecipientsJson,
                r.ProviderMessageId,
                r.ErrorMessage,
            })
            .ToListAsync(cancellationToken);

        return projected.Select(static r =>
        {
            var sensitive = MailerLogService.IsSensitiveKind(r.Kind);
            var hasBody = !sensitive && r.HasStoredBody;
            var snapshot = MailerLogService.ParseRecipients(r.RecipientsJson);
            return new MailerLogListItem
            {
                Id = r.Id,
                JobId = r.JobId,
                OccurredAt = new DateTimeOffset(DateTime.SpecifyKind(r.OccurredAt, DateTimeKind.Utc)),
                SentAt = r.SentAt is { } s ? new DateTimeOffset(DateTime.SpecifyKind(s, DateTimeKind.Utc)) : null,
                Status = r.Status,
                Kind = r.Kind,
                Provider = r.Provider,
                ConnectionName = r.ConnectionName,
                FromAddress = r.FromAddress,
                FromName = r.FromName,
                ToSummary = r.ToSummary,
                Subject = r.Subject,
                Attempts = r.Attempts,
                FallbackUsed = r.FallbackUsed,
                HasBody = hasBody,
                CanResend = MailerLogService.CanResendRow(r.Kind, r.Status, hasBody, snapshot.Truncated),
                ProviderMessageId = r.ProviderMessageId,
                ErrorMessage = r.ErrorMessage,
            };
        }).ToList();
    }
}
