using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using NetPress.Api;
using NetPress.Contents;
using NetPress.Plugins.Redirection.Data;
using NetPress.Plugins.Redirection.Transfer;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.Redirection;

/// <summary>管理边界统一权限、JSON 校验与不缓存策略；写入自动继承宿主 Cookie CSRF 过滤器。</summary>
internal static class RedirectionApi
{
    private static readonly string[] AllCapabilities = [RedirectionIds.View, RedirectionIds.Edit, RedirectionIds.Logs, RedirectionIds.DeleteLogs, RedirectionIds.Settings, RedirectionIds.Import, RedirectionIds.Export];
    private static readonly string[] IpHeaders = ["X-Forwarded-For", "X-Real-IP", "CF-Connecting-IP", "True-Client-IP", "Fastly-Client-IP"];
    private static string Version => typeof(RedirectionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("").AddEndpointFilter(static async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        api.MapGet("/bootstrap", BootstrapAsync).AddEndpointFilter<AnyCapability>();
        api.MapGet("/rules", static async (HttpContext http, RedirectionStore store) => Results.Json(await store.RulesAsync(Query(http), http.RequestAborted), RedirectionJson.Default.TablePageRedirectRule)).RequireCapability(RedirectionIds.View);
        api.MapGet("/rules/{id:long}", static async (long id, HttpContext http, RedirectionStore store) => Results.Json(await store.RuleAsync(id, http.RequestAborted), RedirectionJson.Default.RedirectRule)).RequireCapability(RedirectionIds.View);
        api.MapPost("/rules", static (HttpContext http, RedirectionStore store) => SaveRuleAsync(0, http, store)).RequireCapability(RedirectionIds.Edit);
        api.MapPut("/rules/{id:long}", SaveRuleAsync).RequireCapability(RedirectionIds.Edit);
        api.MapPost("/rules/bulk", static async (HttpContext http, RedirectionStore store) => Affected(await store.BulkRulesAsync(await ReadAsync(http, RedirectionJson.Default.BulkRequest), http.RequestAborted))).RequireCapability(RedirectionIds.Edit);
        api.MapGet("/groups", static async (HttpContext http, RedirectionStore store) => Results.Json(await store.GroupsAsync(Query(http), http.RequestAborted), RedirectionJson.Default.TablePageRedirectGroup)).AddEndpointFilter<AnyCapability>();
        api.MapPost("/groups", static (HttpContext http, RedirectionStore store) => SaveGroupAsync(0, http, store)).RequireCapability(RedirectionIds.Edit);
        api.MapPut("/groups/{id:long}", SaveGroupAsync).RequireCapability(RedirectionIds.Edit);
        api.MapPost("/groups/bulk", static async (HttpContext http, RedirectionStore store) => Affected(await store.BulkGroupsAsync(await ReadAsync(http, RedirectionJson.Default.BulkRequest), http.RequestAborted))).RequireCapability(RedirectionIds.Edit);
        api.MapGet("/logs/{kind}", static async (string kind, HttpContext http, RedirectionStore store) => Results.Json(await store.LogsAsync(kind, Query(http), http.RequestAborted), RedirectionJson.Default.TablePageRedirectLog)).RequireCapability(RedirectionIds.Logs);
        api.MapPost("/logs/{kind}/bulk", BulkLogsAsync).RequireCapability(RedirectionIds.Logs);
        api.MapGet("/settings", static async (HttpContext http, RedirectionStore store) => Results.Json(await store.SettingsAsync(http.RequestAborted), RedirectionJson.Default.RedirectionSettings)).RequireCapability(RedirectionIds.Settings);
        api.MapPut("/settings", SaveSettingsAsync).RequireCapability(RedirectionIds.Settings);
        api.MapGet("/rss-link", static (HttpContext http, RedirectionStore store, ISiteInfo site) => RssLinkAsync(http, store, site, false)).RequireCapability(RedirectionIds.Logs);
        api.MapPost("/rss-link", static (HttpContext http, RedirectionStore store, ISiteInfo site) => RssLinkAsync(http, store, site, true)).RequireCapability(RedirectionIds.Settings);
        api.MapPut("/rss-link", SetRssLinkAsync).RequireCapability(RedirectionIds.Settings);
        api.MapGet("/rss", RssAsync);
        api.MapPost("/import/preview", static (HttpContext http, TransferManager manager, ICapabilityChecker checker) => ImportAsync(http, manager, checker, true)).RequireCapability(RedirectionIds.Import);
        api.MapPost("/import", static (HttpContext http, TransferManager manager, ICapabilityChecker checker) => ImportAsync(http, manager, checker, false)).RequireCapability(RedirectionIds.Import);
        api.MapPost("/export/preview", static (HttpContext http, TransferManager manager, ICapabilityChecker checker) => ExportAsync(http, manager, checker, true)).RequireCapability(RedirectionIds.Export);
        api.MapPost("/export", static (HttpContext http, TransferManager manager, ICapabilityChecker checker) => ExportAsync(http, manager, checker, false)).RequireCapability(RedirectionIds.Export);
        api.MapGet("/diagnostics", DiagnosticsAsync).RequireCapability(RedirectionIds.View);
        api.MapPost("/diagnostics/ping", static () => Results.Json(new JsonObject { ["ok"] = true })).RequireCapability(RedirectionIds.View);
        api.MapPost("/check", CheckAsync).RequireCapability(RedirectionIds.View);
        api.MapPost("/maintenance", static async (HttpContext http, UrlMonitor monitor) =>
        {
            await monitor.QueueMaintenanceAsync(http.RequestAborted);
            return Results.Json(new JsonObject { ["queued"] = true });
        }).RequireCapability(RedirectionIds.Settings);
        api.MapGet("/suggest", SuggestAsync).RequireCapability(RedirectionIds.View);
    }

    private static async Task<IResult> BootstrapAsync(HttpContext http, RedirectionStore store, RedirectionDbContext db, IContentTypeRegistry types, IStringLocalizerFactory translators, ICapabilityChecker checker)
    {
        var settings = await store.SettingsAsync(http.RequestAborted);
        if (!await checker.HasAsync(http.User, RedirectionIds.Settings, http.RequestAborted))
        {
            settings = new RedirectionSettings
            {
                Version = settings.Version,
                SetupComplete = settings.SetupComplete,
                DefaultRegex = settings.DefaultRegex,
                DefaultIgnoreCase = settings.DefaultIgnoreCase,
                DefaultIgnoreSlash = settings.DefaultIgnoreSlash,
                DefaultQuery = settings.DefaultQuery,
                AutoTarget = settings.AutoTarget,
            };
        }
        var groups = await db.Groups.AsNoTracking().OrderBy(static group => group.Position).ThenBy(static group => group.Id).ToListAsync(http.RequestAborted);
        var array = new JsonArray();
        foreach (var group in groups)
            array.Add(JsonSerializer.SerializeToNode(new RedirectGroup { Id = group.Id, Version = group.Version, Name = group.Name, Module = group.Module, Enabled = group.Enabled, Position = group.Position }, RedirectionJson.Default.RedirectGroup));
        return Results.Json(new JsonObject
        {
            ["settings"] = JsonSerializer.SerializeToNode(settings, RedirectionJson.Default.RedirectionSettings),
            ["groups"] = array,
            ["contentTypes"] = new JsonArray([.. types.All.Where(static type => type.IsPublic && type.Permalink is not null).Select(type => (JsonNode)new JsonObject
            { ["name"] = type.Name, ["label"] = translators.Create(type.PluginId, "")[type.Label].Value })]),
            ["version"] = Version,
            ["schemaVersion"] = 2,
        });
    }

    private static async Task<IResult> SaveRuleAsync(long id, HttpContext http, RedirectionStore store)
    {
        var saved = await store.SaveRuleAsync(await ReadAsync(http, RedirectionJson.Default.RedirectRule), id, http.RequestAborted, sourceHost: http.Request.Host.Host);
        return Results.Json(saved, RedirectionJson.Default.RedirectRule, statusCode: id == 0 ? 201 : 200);
    }

    private static async Task<IResult> SaveGroupAsync(long id, HttpContext http, RedirectionStore store) =>
        Results.Json(await store.SaveGroupAsync(await ReadAsync(http, RedirectionJson.Default.RedirectGroup), id, http.RequestAborted), RedirectionJson.Default.RedirectGroup, statusCode: id == 0 ? 201 : 200);

    private static async Task<IResult> BulkLogsAsync(string kind, HttpContext http, RedirectionStore store, ICapabilityChecker checker)
    {
        var request = await ReadAsync(http, RedirectionJson.Default.BulkRequest);
        if ((request.Action == "delete" || request.DeleteLogs) && !await checker.HasAsync(http.User, RedirectionIds.DeleteLogs, http.RequestAborted))
            return CapabilityEndpointExtensions.Forbidden([RedirectionIds.DeleteLogs]);
        if (request.Action != "delete" && !await checker.HasAsync(http.User, RedirectionIds.Edit, http.RequestAborted))
            return CapabilityEndpointExtensions.Forbidden([RedirectionIds.Edit]);
        return Affected(await store.BulkLogsAsync(kind, request, http.RequestAborted));
    }

    private static async Task<IResult> SaveSettingsAsync(HttpContext http, RedirectionStore store, UrlMonitor monitor)
    {
        var settings = await store.SaveSettingsAsync(await ReadAsync(http, RedirectionJson.Default.RedirectionSettings), http.RequestAborted);
        await monitor.QueueMaintenanceAsync(http.RequestAborted);
        return Results.Json(settings, RedirectionJson.Default.RedirectionSettings);
    }

    private static async Task<IResult> ImportAsync(HttpContext http, TransferManager manager, ICapabilityChecker checker, bool preview)
    {
        var request = await ReadAsync(http, RedirectionJson.Default.ImportRequest);
        var sections = TransferManager.Sections(request.Sections);
        if (sections.Contains("settings") && !await checker.HasAsync(http.User, RedirectionIds.Settings, http.RequestAborted))
            return CapabilityEndpointExtensions.Forbidden([RedirectionIds.Settings]);
        return Results.Json(await manager.ImportAsync(request, preview, http.RequestAborted), RedirectionJson.Default.ImportReport);
    }

    private static async Task<IResult> ExportAsync(HttpContext http, TransferManager manager, ICapabilityChecker checker, bool preview)
    {
        var request = await ReadAsync(http, RedirectionJson.Default.ExportRequest);
        var sections = TransferManager.Sections(request.Sections);
        if ((sections.Contains("logs") || sections.Contains("errors_404")) && !await checker.HasAsync(http.User, RedirectionIds.Logs, http.RequestAborted))
            return CapabilityEndpointExtensions.Forbidden([RedirectionIds.Logs]);
        if (sections.Contains("settings") && !await checker.HasAsync(http.User, RedirectionIds.Settings, http.RequestAborted))
            return CapabilityEndpointExtensions.Forbidden([RedirectionIds.Settings]);
        var file = await manager.ExportAsync(request, http.RequestAborted);
        return preview ? Results.Json(file, RedirectionJson.Default.ExportFile) : Results.File(Encoding.UTF8.GetBytes(file.Content), file.ContentType, file.FileName);
    }

    private static async Task<IResult> RssLinkAsync(HttpContext http, RedirectionStore store, ISiteInfo site, bool rotate)
    {
        var token = await store.RssTokenAsync(rotate, http.RequestAborted);
        return Results.Json(new JsonObject { ["url"] = site.Current.Absolute(RedirectionIds.Api + "/rss?token=" + token), ["token"] = token });
    }

    private static async Task<IResult> SetRssLinkAsync(HttpContext http, RedirectionStore store, ISiteInfo site)
    {
        var request = await ReadAsync(http, RedirectionJson.Default.RssTokenRequest);
        var token = await store.SetRssTokenAsync(request.Token ?? "", http.RequestAborted);
        return Results.Json(new JsonObject { ["url"] = site.Current.Absolute(RedirectionIds.Api + "/rss?token=" + token), ["token"] = token });
    }

    private static async Task<IResult> RssAsync(HttpContext http, RedirectionDbContext db, RedirectionStore store, ISiteInfo site)
    {
        var supplied = http.Request.Query["token"].ToString();
        var token = await db.Configuration.AsNoTracking().Select(static row => row.RssToken).SingleAsync(http.RequestAborted);
        if (token.Length is < 16 or > 64 || supplied.Length != token.Length || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(supplied)))
            return Results.Unauthorized();
        var kind = http.Request.Query["kind"].ToString();
        var channel = new XElement("channel", new XElement("title", RedirectionRuntime.XmlSafe(site.Current.Name) + " — Redirection"), new XElement("link", site.Current.Url), new XElement("description", kind is "404" or "redirect" ? "Request logs" : "Redirect activity"));
        if (kind is "404" or "redirect")
        {
            var logs = await store.LogsAsync(kind, new TableQuery { PageSize = 100 }, http.RequestAborted);
            foreach (var log in logs.Items)
            {
                var safeUrl = RedirectionRuntime.XmlSafe(log.Url);
                channel.Add(new XElement("item", new XElement("title", safeUrl), new XElement("link", site.Current.Absolute(RuleValidation.SafeTarget(safeUrl) ? safeUrl : "/")),
                    new XElement("guid", new XAttribute("isPermaLink", "false"), "redirection:log:" + log.Id.ToString(CultureInfo.InvariantCulture)),
                    new XElement("pubDate", log.CreatedAt.ToString("R", CultureInfo.InvariantCulture)), new XElement("description", log.Code.ToString(CultureInfo.InvariantCulture) + " " + RedirectionRuntime.XmlSafe(log.Target))));
            }
        }
        else
        {
            var active = db.Groups.Where(static group => group.Enabled && group.Module == 1).Select(static group => group.Id);
            var rules = await db.Rules.AsNoTracking().Where(rule => rule.Enabled && active.Contains(rule.GroupId)).OrderByDescending(static rule => rule.LastAccess).ThenByDescending(static rule => rule.Id).Take(100).ToListAsync(http.RequestAborted);
            foreach (var row in rules)
            {
                var rule = RedirectionStore.ToRule(row);
                var safeUrl = RedirectionRuntime.XmlSafe(rule.Url);
                var safeTitle = RedirectionRuntime.XmlSafe(rule.Title);
                channel.Add(new XElement("item", new XElement("title", safeTitle.Length > 0 ? safeTitle : safeUrl),
                    new XElement("link", site.Current.Absolute(RuleValidation.SafeTarget(safeUrl) ? safeUrl : "/")),
                    new XElement("guid", new XAttribute("isPermaLink", "false"), "redirection:rule:" + rule.Id.ToString(CultureInfo.InvariantCulture)),
                    rule.LastAccess is { } last ? new XElement("pubDate", last.ToString("R", CultureInfo.InvariantCulture)) : null,
                    new XElement("description", rule.Code.ToString(CultureInfo.InvariantCulture) + " " + RedirectionRuntime.XmlSafe(rule.Target) + " (" + rule.Hits.ToString(CultureInfo.InvariantCulture) + ")")));
            }
        }
        http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        return Results.Text(new XDocument(new XElement("rss", new XAttribute("version", "2.0"), channel)).ToString(), "application/rss+xml; charset=utf-8");
    }

    private static async Task<IResult> DiagnosticsAsync(HttpContext http, RedirectionDbContext db, RedirectionStore store)
    {
        try
        { return await ReadDiagnosticsAsync(http, db, store); }
        catch (Exception exception) when (exception is DbException or InvalidOperationException or JsonException)
        {
            return Results.Json(new JsonObject
            {
                ["healthy"] = false,
                ["checks"] = new JsonArray(new JsonObject { ["name"] = "database", ["ok"] = false, ["detail"] = "The plugin database could not be read. Restore a backup or repair migrations through the host before changing plugin data." }),
                ["counts"] = new JsonObject { ["rules"] = null, ["groups"] = null, ["redirectLogs"] = null, ["notFoundLogs"] = null },
                ["database"] = new JsonObject { ["unavailable"] = true, ["appliedMigrations"] = new JsonArray(), ["pendingMigrations"] = new JsonArray() },
                ["version"] = Version,
                ["schemaVersion"] = 2,
            });
        }
    }

    private static async Task<IResult> ReadDiagnosticsAsync(HttpContext http, RedirectionDbContext db, RedirectionStore store)
    {
        var ct = http.RequestAborted;
        var settings = await store.SettingsAsync(ct);
        var ruleCount = await db.Rules.CountAsync(ct);
        var groupCount = await db.Groups.CountAsync(ct);
        var monitor = settings.MonitorTypes.Count == 0 || await db.Groups.AnyAsync(group => group.Id == settings.MonitorGroupId && group.Module == 1, ct);
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToArray();
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        var orphaned = await db.Rules.CountAsync(rule => !db.Groups.Any(group => group.Id == rule.GroupId), ct);
        var regexCount = await db.Rules.CountAsync(static rule => rule.IsRegex, ct);
        var checks = new JsonArray
        {
            new JsonObject { ["name"] = "api", ["ok"] = true, ["detail"] = "API connection is working." },
            new JsonObject { ["name"] = "database", ["ok"] = pending.Length == 0 && orphaned == 0, ["detail"] = pending.Length == 0 && orphaned == 0 ? "Plugin tables and automatic migrations are available." : "Database migrations or group references need attention." },
            new JsonObject { ["name"] = "groups", ["ok"] = groupCount > 0, ["detail"] = groupCount > 0 ? "Groups are available." : "Create a group before adding rules." },
            new JsonObject { ["name"] = "monitor", ["ok"] = monitor, ["detail"] = monitor ? "URL monitoring configuration is valid." : "Choose an existing native group for URL monitoring." },
        };
        return Results.Json(new JsonObject
        {
            ["healthy"] = groupCount > 0 && monitor && pending.Length == 0 && orphaned == 0,
            ["database"] = new JsonObject { ["appliedMigrations"] = new JsonArray(applied.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray()), ["pendingMigrations"] = new JsonArray(pending.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray()), ["orphanedRules"] = orphaned, ["regexRules"] = regexCount },
            ["checks"] = checks,
            ["ip"] = new JsonObject
            {
                ["source"] = string.Join(", ", settings.IpSources.Count > 0 ? settings.IpSources : [settings.IpSource]),
                ["candidates"] = new JsonObject(IpHeaders.Select(name => new KeyValuePair<string, JsonNode?>(name, JsonValue.Create(http.Request.Headers[name].ToString())))),
                ["logging"] = settings.IpLogging,
                ["peer"] = http.Connection.RemoteIpAddress?.ToString() ?? "",
                ["client"] = RedirectionRuntime.ClientIp(http, settings)?.ToString() ?? "",
            },
            ["version"] = Version,
            ["schemaVersion"] = 2,
            ["counts"] = new JsonObject { ["rules"] = ruleCount, ["groups"] = groupCount, ["redirectLogs"] = await db.Logs.CountAsync(static log => log.Kind == "redirect", ct), ["notFoundLogs"] = await db.Logs.CountAsync(static log => log.Kind == "404", ct) },
        });
    }

    private static async Task<IResult> CheckAsync(HttpContext http, RedirectionRuntime runtime, RedirectProbe probe)
    {
        var request = await ReadAsync(http, RedirectionJson.Default.CheckRequest);
        request.ExpectedTarget ??= "";
        if (!RuleValidation.SafeTarget(request.Url) || request.Method is null || request.Method.Length > 16 || RuleValidation.HasControls(request.Method) || request.Headers is null || request.Headers.Count > 100)
            RuleValidation.Invalid("url", "Enter a valid URL and request method to check.");
        if (request.Mode == "http")
            return Results.Json(await probe.CheckAsync(http, request));
        if (request.Mode != "simulate")
            RuleValidation.Invalid("mode", "Choose a valid redirect check mode.");
        var origin = new Uri(http.Request.Scheme + "://" + http.Request.Host + "/");
        var url = new Uri(origin, request.Url);
        var chain = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        RedirectDecision? first = null;
        var loop = false;
        var truncated = false;
        for (var hop = 0; hop < 8; hop++)
        {
            if (!seen.Add(url.AbsoluteUri))
            {
                loop = true;
                break;
            }
            var simulated = new DefaultHttpContext { User = http.User, RequestServices = http.RequestServices };
            simulated.Request.Scheme = url.Scheme;
            simulated.Request.Host = HostString.FromUriComponent(url);
            simulated.Request.Path = PathString.FromUriComponent(url.AbsolutePath);
            simulated.Request.QueryString = new QueryString(url.Query);
            simulated.Request.Method = request.Method;
            simulated.Connection.RemoteIpAddress = http.Connection.RemoteIpAddress;
            foreach (var header in request.Headers)
            {
                if (header.Key.Length > 200 || header.Value is null || header.Value.Length > 4096 || RuleValidation.HasControls(header.Key) || RuleValidation.HasControls(header.Value))
                    RuleValidation.Invalid("headers", "Enter valid request headers.");
                simulated.Request.Headers[header.Key] = header.Value;
            }
            var decision = await runtime.EvaluateAsync(simulated, null, http.RequestAborted) ?? await runtime.EvaluateAsync(simulated, request.Is404, http.RequestAborted);
            if (decision is null)
                break;
            first ??= decision;
            chain.Add(new JsonObject { ["url"] = url.AbsoluteUri, ["ruleId"] = decision.Rule?.Id, ["action"] = decision.Action, ["code"] = decision.Code, ["target"] = decision.Target });
            if (decision.Code == 508)
                loop = true;
            if (decision.Action is "error" or "nothing" || decision.Target.Length == 0 || decision.Code == 304)
                break;
            var next = new Uri(url, decision.Target);
            if (!next.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase) || next.Port != origin.Port)
                break;
            url = next;
            if (seen.Contains(url.AbsoluteUri))
            { loop = true; break; }
            if (hop == 7)
                truncated = true;
        }
        var result = new JsonObject { ["mode"] = "simulate", ["matched"] = first is not null, ["ruleId"] = first?.Rule?.Id, ["action"] = first?.Action, ["code"] = first?.Code, ["target"] = first?.Target, ["chain"] = chain, ["loop"] = loop, ["truncated"] = truncated };
        RedirectProbe.Expectations(result, request, new Uri(origin, request.Url));
        return Results.Json(result);
    }

    private static async Task<IResult> SuggestAsync(HttpContext http, IContentStore contents, IContentTypeRegistry types, IPermalinkRouter router)
    {
        var search = http.Request.Query["search"].ToString();
        if (search.Length > 200)
            RuleValidation.Invalid("search", "The search text is too long.");
        var found = await contents.QueryAsync(new ContentQuery { Types = types.All.Where(static type => type.IsPublic && type.Permalink is not null).Select(static type => type.Name).ToArray(), Statuses = [ContentStatus.Published], VisitorVisibility = true, Search = search, PageSize = 20 }, http.RequestAborted);
        return Results.Json(new JsonArray([.. found.Items.Where(static item => !item.IsProtected).Select(item => (JsonNode)new JsonObject { ["id"] = item.Id, ["title"] = item.Title, ["url"] = router.PermalinkFor(item) })]));
    }

    private static IResult Affected(int count) => Results.Json(new JsonObject { ["affected"] = count });

    private static async Task<T> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> type) where T : class
    {
        const long max = 34L * 1024 * 1024;
        if (http.Request.ContentLength > max)
            throw new RedirectionException("redirection.too_large", "The request body is too large.", 413);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = limit.MaxRequestBodySize is { } existing ? Math.Min(existing, max) : max;
        if (!http.Request.HasJsonContentType())
            RuleValidation.Invalid("body", "Send a JSON request body.");
        try
        {
            return await JsonSerializer.DeserializeAsync(http.Request.Body, type, http.RequestAborted) ?? throw new RedirectionException("redirection.json", "The JSON request body is empty.");
        }
        catch (JsonException)
        {
            throw new RedirectionException("redirection.json", "The JSON request body is invalid.", field: "body");
        }
    }

    private static TableQuery Query(HttpContext http)
    {
        var query = http.Request.Query;
        return new TableQuery
        {
            Page = int.TryParse(query["page"], CultureInfo.InvariantCulture, out var page) ? page : 1,
            PageSize = int.TryParse(query["pageSize"], CultureInfo.InvariantCulture, out var size) ? size : 25,
            Search = query["search"].ToString(),
            SearchBy = query["searchBy"].ToString(),
            SearchExact = bool.TryParse(query["searchExact"], out var exact) && exact,
            Sort = query["sort"].ToString(),
            Descending = !bool.TryParse(query["descending"], out var desc) || desc,
            GroupId = long.TryParse(query["groupId"], CultureInfo.InvariantCulture, out var group) ? group : null,
            RuleId = long.TryParse(query["ruleId"], CultureInfo.InvariantCulture, out var rule) ? rule : null,
            Enabled = bool.TryParse(query["enabled"], out var enabled) ? enabled : null,
            Regex = bool.TryParse(query["regex"], out var regex) ? regex : null,
            Match = query["match"].ToString(),
            Action = query["action"].ToString(),
            LastAccess = query["lastAccess"].ToString(),
            Module = int.TryParse(query["module"], CultureInfo.InvariantCulture, out var module) ? module : null,
            Method = query["method"].ToString(),
            RedirectBy = query["redirectBy"].ToString(),
            Code = int.TryParse(query["code"], CultureInfo.InvariantCulture, out var code) ? code : null,
            GroupBy = query["groupBy"].ToString(),
            From = DateTime.TryParse(query["from"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var from) ? from : null,
            To = DateTime.TryParse(query["to"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var to) ? to : null,
        };
    }

    private sealed class AnyCapability(ICapabilityChecker checker) : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var http = context.HttpContext;
            if (http.User.Identity?.IsAuthenticated != true && !http.User.IsSystem())
                return CapabilityEndpointExtensions.Unauthenticated();
            var owned = await checker.CapabilitiesAsync(http.User, http.RequestAborted);
            return AllCapabilities.Any(owned.Contains) ? await next(context) : CapabilityEndpointExtensions.Forbidden([RedirectionIds.View]);
        }
    }
}
