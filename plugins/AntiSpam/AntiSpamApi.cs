using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Plugins.AntiSpam.Data;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.AntiSpam;

/// <summary>反垃圾插件后台 REST API（所有端点禁用缓存并逐一校验权限）。</summary>
internal static class AntiSpamApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });

        api.MapGet("/overview", OverviewAsync).RequireCapability();
        api.MapGet("/logs", LogsAsync).RequireCapability();
        api.MapDelete("/logs", ClearLogsAsync).RequireCapability(AntiSpamIds.Manage);
        api.MapGet("/reputation", ReputationAsync).RequireCapability();
        api.MapDelete("/reputation/{id:long}", DeleteReputationAsync).RequireCapability(AntiSpamIds.Manage);
        api.MapGet("/settings", GetSettingsAsync).RequireCapability();
        api.MapPut("/settings", SaveSettingsAsync).RequireCapability(AntiSpamIds.Manage);
        api.MapPost("/lists", AddListEntryAsync).RequireCapability(AntiSpamIds.Manage);
        api.MapPost("/akismet/verify", VerifyAkismetAsync).RequireCapability(AntiSpamIds.Manage);
        api.MapPost("/scan", StartScanAsync).RequireCapability(AntiSpamIds.Manage);
        api.MapPost("/sandbox", RunSandboxAsync).RequireCapability();
        api.MapPost("/comments/{id:long}/status", ChangeCommentStatusAsync).RequireCapability(AntiSpamIds.Manage);
    }

    private static async Task<IResult> OverviewAsync(
        HttpContext http,
        AntiSpamSettingsStore settingsStore,
        AntiSpamDbContext db,
        ICommentStore comments,
        ICapabilityChecker capabilities,
        TimeProvider clock)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([AntiSpamIds.View, AntiSpamIds.Manage]);
        }

        var ct = http.RequestAborted;
        var settings = await settingsStore.ReadAsync(ct);
        var now = clock.GetUtcNow();
        var cutoff30 = now.AddDays(-30).UtcDateTime;
        var cutoff7 = now.AddDays(-7).UtcDateTime;
        var todayStart = new DateTime(now.UtcDateTime.Year, now.UtcDateTime.Month, now.UtcDateTime.Day, 0, 0, 0, DateTimeKind.Utc);

        var recent = await db.Events.AsNoTracking()
            .Where(e => e.OccurredAt >= cutoff30)
            .Select(static e => new { e.OccurredAt, e.SuggestedVerdict, e.FinalStatus, e.Engine, e.FeedbackStatus })
            .ToListAsync(ct);

        var total7 = 0;
        var blocked7 = 0;
        var blocked30 = 0;
        var suspect30 = 0;
        var discarded30 = 0;
        var blockedToday = 0;
        var falsePositives = 0;
        var missedSpam = 0;
        var byEngine = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var e in recent)
        {
            var isBlocked = e.SuggestedVerdict is AntiSpamIds.Verdicts.Spam or AntiSpamIds.Verdicts.Discarded
                || e.FinalStatus is CommentStatus.Spam or AntiSpamIds.Verdicts.Discarded;
            if (isBlocked)
            {
                blocked30++;
                if (e.OccurredAt >= todayStart)
                {
                    blockedToday++;
                }

                byEngine[e.Engine] = byEngine.GetValueOrDefault(e.Engine) + 1;
            }

            if (e.SuggestedVerdict == AntiSpamIds.Verdicts.Suspect)
            {
                suspect30++;
            }

            if (e.FinalStatus == AntiSpamIds.Verdicts.Discarded || e.SuggestedVerdict == AntiSpamIds.Verdicts.Discarded)
            {
                discarded30++;
            }

            if (e.OccurredAt >= cutoff7)
            {
                total7++;
                if (isBlocked)
                {
                    blocked7++;
                }
            }

            if (e.FeedbackStatus == AntiSpamIds.FeedbackStatuses.MarkedHam)
            {
                falsePositives++;
            }
            else if (e.FeedbackStatus == AntiSpamIds.FeedbackStatuses.MarkedSpam)
            {
                missedSpam++;
            }
        }

        var pendingTotal = (await comments.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Pending], PageSize = 1 }, ct)).Total;
        var spamTotal = (await comments.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Spam], PageSize = 1 }, ct)).Total;

        var overview = new AntiSpamOverviewResponse
        {
            Mode = settings.Mode,
            Preset = settings.Preset,
            HasAkismetKey = !string.IsNullOrEmpty(settingsStore.ResolveApiKey(settings)),
            AkismetKeyStatus = settings.AkismetKeyStatus,
            AkismetVerifiedAt = settings.AkismetVerifiedAt,
            TotalLast7Days = total7,
            BlockedLast7Days = blocked7,
            TotalLast30Days = recent.Count,
            BlockedLast30Days = blocked30,
            SuspectLast30Days = suspect30,
            DiscardedLast30Days = discarded30,
            BlockedToday = blockedToday,
            FalsePositivesLast30Days = falsePositives,
            MissedSpamLast30Days = missedSpam,
            PendingCommentsCount = pendingTotal,
            SpamCommentsCount = spamTotal,
            ByEngine30Days = byEngine,
            Scan = settings.Scan,
        };

        return Results.Json(overview, AntiSpamJson.Default.AntiSpamOverviewResponse);
    }

    private static async Task<IResult> LogsAsync(
        HttpContext http,
        AntiSpamDbContext db,
        ICapabilityChecker capabilities)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([AntiSpamIds.View, AntiSpamIds.Manage]);
        }

        var ct = http.RequestAborted;
        var q = http.Request.Query;
        var verdict = q["verdict"].ToString().Trim();
        var engine = q["engine"].ToString().Trim();
        var source = q["source"].ToString().Trim();
        var search = q["search"].ToString().Trim();
        var page = int.TryParse(q["page"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : 1;
        var pageSize = int.TryParse(q["pageSize"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ps) ? Math.Clamp(ps, 1, 100) : 25;

        var query = db.Events.AsNoTracking().AsQueryable();
        if (verdict.Length > 0)
        {
            query = query.Where(e => e.SuggestedVerdict == verdict || e.FinalStatus == verdict);
        }

        if (engine.Length > 0)
        {
            query = query.Where(e => e.Engine == engine);
        }

        if (source.Length > 0)
        {
            query = query.Where(e => e.Source == source);
        }

        if (search.Length > 0)
        {
            var term = search;
            query = query.Where(e =>
                e.AuthorName.Contains(term)
                || e.BodyExcerpt.Contains(term)
                || e.EmailDomain.Contains(term)
                || e.UrlDomain.Contains(term)
                || e.IpDisplay.Contains(term));
        }

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(static e => e.OccurredAt)
            .ThenByDescending(static e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var items = rows.Select(static r => new AntiSpamEventItem
        {
            Id = r.Id,
            CommentId = r.CommentId,
            ContentId = r.ContentId,
            OccurredAt = new DateTimeOffset(DateTime.SpecifyKind(r.OccurredAt, DateTimeKind.Utc)),
            Source = r.Source,
            Engine = r.Engine,
            SuggestedVerdict = r.SuggestedVerdict,
            FinalStatus = r.FinalStatus,
            Score = r.Score,
            DimensionsHit = r.DimensionsHit,
            Signals = DeserializeSignals(r.SignalsJson),
            IpDisplay = r.IpDisplay,
            EmailDomain = r.EmailDomain,
            UrlDomain = r.UrlDomain,
            AuthorName = r.AuthorName,
            BodyExcerpt = r.BodyExcerpt,
            FeedbackStatus = r.FeedbackStatus,
        }).ToList();

        return Results.Json(
            new AntiSpamEventPageResponse { Items = items, Page = page, PageSize = pageSize, Total = total },
            AntiSpamJson.Default.AntiSpamEventPageResponse);
    }

    private static async Task<IResult> ClearLogsAsync(HttpContext http, AntiSpamDbContext db)
    {
        await db.Events.ExecuteDeleteAsync(http.RequestAborted);
        return Results.Json(new AntiSpamStatusMessage { Ok = true, Message = "Cleared" }, AntiSpamJson.Default.AntiSpamStatusMessage);
    }

    private static async Task<IResult> ReputationAsync(
        HttpContext http,
        AntiSpamDbContext db,
        ICapabilityChecker capabilities,
        TimeProvider clock)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([AntiSpamIds.View, AntiSpamIds.Manage]);
        }

        var ct = http.RequestAborted;
        var now = clock.GetUtcNow();
        var rows = await db.Reputations.AsNoTracking()
            .OrderByDescending(static r => r.UpdatedAt)
            .Take(200)
            .ToListAsync(ct);

        var items = rows.Select(r =>
        {
            var (effSpam, effHam) = AntiSpamReputationStore.ComputeEffectiveWeights(r, now);
            return new AntiSpamReputationItem
            {
                Id = r.Id,
                Kind = r.Kind,
                DisplayKey = r.DisplayKey,
                EffectiveSpamWeight = Math.Round(effSpam, 2),
                EffectiveHamWeight = Math.Round(effHam, 2),
                SpamEvents = r.SpamEvents,
                HamEvents = r.HamEvents,
                UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(r.UpdatedAt, DateTimeKind.Utc)),
            };
        })
        .OrderByDescending(static x => x.EffectiveSpamWeight - x.EffectiveHamWeight)
        .ThenByDescending(static x => x.UpdatedAt)
        .Take(100)
        .ToList();

        return Results.Json(
            new AntiSpamReputationListResponse { Items = items, Total = items.Count },
            AntiSpamJson.Default.AntiSpamReputationListResponse);
    }

    private static async Task<IResult> DeleteReputationAsync(long id, HttpContext http, AntiSpamDbContext db)
    {
        var deleted = await db.Reputations.Where(r => r.Id == id).ExecuteDeleteAsync(http.RequestAborted);
        return deleted > 0
            ? Results.Json(new AntiSpamStatusMessage { Ok = true, Message = "Removed" }, AntiSpamJson.Default.AntiSpamStatusMessage)
            : Results.NotFound();
    }

    private static async Task<IResult> GetSettingsAsync(
        HttpContext http,
        AntiSpamSettingsStore settingsStore,
        ICapabilityChecker capabilities)
    {
        var canManage = await capabilities.HasAsync(http.User, AntiSpamIds.Manage, http.RequestAborted);
        var canView = canManage || await capabilities.HasAsync(http.User, AntiSpamIds.View, http.RequestAborted);
        if (!canView)
        {
            return CapabilityEndpointExtensions.Forbidden([AntiSpamIds.View, AntiSpamIds.Manage]);
        }

        var canModerate = await capabilities.HasAsync(http.User, Capabilities.CommentsModerate, http.RequestAborted);
        var settings = await settingsStore.ReadAsync(http.RequestAborted);
        return Results.Json(settingsStore.ToView(settings, canManage, canModerate), AntiSpamJson.Default.AntiSpamSettingsView);
    }

    private static async Task<IResult> SaveSettingsAsync(
        HttpContext http,
        AntiSpamSettingsStore settingsStore,
        ICapabilityChecker capabilities)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        AntiSpamSettingsUpdateRequest? edit;
        var localizer = http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(AntiSpamIds.Plugin, "");
        try
        {
            edit = await http.Request.ReadFromJsonAsync(AntiSpamJson.Default.AntiSpamSettingsUpdateRequest, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.Problem(detail: L(localizer, "Invalid JSON payload."), statusCode: StatusCodes.Status400BadRequest);
        }

        if (edit is null)
        {
            return Results.Problem(detail: L(localizer, "Empty request body."), statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var updated = await settingsStore.UpdateAsync(edit, http.RequestAborted);
            if (updated is null)
            {
                return Results.Problem(detail: L(localizer, "Settings were updated by another user. Refresh and try again."), statusCode: StatusCodes.Status409Conflict);
            }

            var canModerate = await capabilities.HasAsync(http.User, Capabilities.CommentsModerate, http.RequestAborted);
            return Results.Json(settingsStore.ToView(updated, canManage: true, canModerate), AntiSpamJson.Default.AntiSpamSettingsView);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> AddListEntryAsync(HttpContext http, AntiSpamSettingsStore settingsStore)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        QuickListEntryRequest? req;
        try
        {
            req = await http.Request.ReadFromJsonAsync(AntiSpamJson.Default.QuickListEntryRequest, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (req is null)
        {
            return Results.BadRequest();
        }

        try
        {
            var localizer = http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(AntiSpamIds.Plugin, "");
            await settingsStore.AddListEntryAsync(req.ListType, req.Value, http.RequestAborted);
            return Results.Json(new AntiSpamStatusMessage { Ok = true, Message = L(localizer, "Added") }, AntiSpamJson.Default.AntiSpamStatusMessage);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> VerifyAkismetAsync(
        HttpContext http,
        AntiSpamSettingsStore settingsStore,
        AkismetClient akismet,
        ISiteInfo siteInfo,
        TimeProvider clock)
    {
        var ct = http.RequestAborted;
        AkismetVerifyRequest? req = null;
        if (http.Request.HasJsonContentType())
        {
            try
            {
                req = await http.Request.ReadFromJsonAsync(AntiSpamJson.Default.AkismetVerifyRequest, ct);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
        }

        var settings = await settingsStore.ReadAsync(ct);
        var candidateKey = !string.IsNullOrWhiteSpace(req?.ApiKey)
            ? req.ApiKey!.Trim()
            : settingsStore.ResolveApiKey(settings);
        if (string.IsNullOrEmpty(candidateKey))
        {
            var localizer = http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(AntiSpamIds.Plugin, "");
            http.Response.Headers["X-NetPress-Long-Op"] = "0";
            return Results.Json(
                new AkismetVerifyResponse { Valid = false, Status = "unconfigured", Message = L(localizer, "No Akismet API key configured.") },
                AntiSpamJson.Default.AkismetVerifyResponse);
        }

        var blogUrl = siteInfo.Current.ForPublic().PublicUrl;
        var check = await akismet.VerifyKeyAsync(candidateKey, blogUrl, ct);

        // 若验证的是当前已配置密钥，同步持久化其状态和验证时间。
        if (string.IsNullOrWhiteSpace(req?.ApiKey))
        {
            await settingsStore.MutateAsync(s =>
            {
                s.AkismetKeyStatus = check.Status;
                s.AkismetVerifiedAt = clock.GetUtcNow();
            }, ct);
        }

        http.Response.Headers["X-NetPress-Long-Op"] = "1";
        return Results.Json(
            new AkismetVerifyResponse { Valid = check.Valid, Status = check.Status, Message = check.Message },
            AntiSpamJson.Default.AkismetVerifyResponse);
    }

    private static async Task<IResult> StartScanAsync(
        HttpContext http,
        AntiSpamSettingsStore settingsStore,
        IJobQueue jobs,
        ICapabilityChecker capabilities,
        TimeProvider clock)
    {
        var ct = http.RequestAborted;
        if (!await capabilities.HasAsync(http.User, Capabilities.CommentsModerate, ct))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.CommentsModerate]);
        }

        var batchId = Guid.CreateVersion7().ToString("N")[..12];
        await settingsStore.MutateAsync(s =>
        {
            s.Scan = new AntiSpamScanState
            {
                Status = "running",
                LastCursorId = 0,
                Checked = 0,
                MarkedSpam = 0,
                Skipped = 0,
                StartedAt = clock.GetUtcNow(),
                CompletedAt = null,
                LastError = null,
            };
        }, ct);

        var payload = new AntiSpamScanPayload { AfterId = 0, BatchId = batchId };
        await jobs.EnqueueAsync(
            AntiSpamIds.ScanJob,
            payload,
            new JobEnqueueOptions
            {
                UniqueKey = $"netpress.antispam:scan:start:{batchId}",
            },
            ct);

        return Results.Json(new AntiSpamStatusMessage { Ok = true, Message = batchId }, AntiSpamJson.Default.AntiSpamStatusMessage);
    }

    private static async Task<IResult> RunSandboxAsync(
        HttpContext http,
        AntiSpamSettingsStore settingsStore,
        AntiSpamEvaluator evaluator,
        ICapabilityChecker capabilities)
    {
        if (!await CanViewAsync(http, capabilities))
        {
            return CapabilityEndpointExtensions.Forbidden([AntiSpamIds.View, AntiSpamIds.Manage]);
        }

        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        AntiSpamSandboxRequest? req;
        try
        {
            req = await http.Request.ReadFromJsonAsync(AntiSpamJson.Default.AntiSpamSandboxRequest, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (req is null)
        {
            return Results.BadRequest();
        }

        var settings = await settingsStore.ReadAsync(http.RequestAborted);
        var result = await evaluator.EvaluateSandboxAsync(req, settings, http.RequestAborted);
        return Results.Json(result, AntiSpamJson.Default.AntiSpamSandboxResponse);
    }

    private static async Task<IResult> ChangeCommentStatusAsync(
        long id,
        HttpContext http,
        ICommentStore comments,
        ICapabilityChecker capabilities)
    {
        var ct = http.RequestAborted;
        if (!await capabilities.HasAsync(http.User, Capabilities.CommentsModerate, ct))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.CommentsModerate]);
        }

        var target = http.Request.Query["status"].ToString().Trim();
        if (target is not (CommentStatus.Approved or CommentStatus.Pending or CommentStatus.Spam))
        {
            return Results.BadRequest();
        }

        try
        {
            var updated = await comments.SetStatusWithOriginAsync(id, target, CommentChangeOrigin.Manual, ct);
            return Results.Json(new AntiSpamStatusMessage { Ok = true, Message = updated.Status }, AntiSpamJson.Default.AntiSpamStatusMessage);
        }
        catch (ContentNotFoundException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<bool> CanViewAsync(HttpContext http, ICapabilityChecker capabilities) =>
        await capabilities.HasAsync(http.User, AntiSpamIds.Manage, http.RequestAborted)
        || await capabilities.HasAsync(http.User, AntiSpamIds.View, http.RequestAborted);

    private static List<AntiSpamSignal> DeserializeSignals(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize(json, AntiSpamJson.Default.ListAntiSpamSignal) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string L(IStringLocalizer? localizer, string key) =>
        localizer is not null && localizer[key] is { ResourceNotFound: false } found ? found.Value : key;
}
