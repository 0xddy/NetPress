using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Plugins.QueryMonitor;

/// <summary>请求级开发者面板。采集器、调试授权和短期历史均属于启用插件的 Shell。</summary>
public sealed class QueryMonitorPlugin : Plugin
{
    internal const string Id = "netpress.query-monitor";
    internal const string View = "query-monitor:view";
    private const string Page = "/admin/query-monitor";
    private const string Prefix = "/api/netpress.query-monitor/v1";
    private const string Style = "np-query-monitor-style";
    private const string Module = "np-query-monitor-panel";
    private IHttpContextAccessor? _http;
    private IStringLocalizer? _localizer;

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<MonitorCollector>();
        services.AddSingleton<RequestHistory>();
        services.AddSingleton<MonitorSessions>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(View, "查看请求诊断", CoreRoles.Administrator);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = Page,
            Title = "Query Monitor",
            Capabilities = [View],
            Module = "panel.js",
            Style = "panel.css",
        });
        shell.Admin.Menu.AddChild(AdminMenuIds.Tools, "query-monitor", "Query Monitor", Page, order: 48, capability: View);
        shell.Hooks.Filter(AdminHooks.Toolbar, (links, args) =>
        {
            if (Current is not { } trace || !args.Capabilities.Contains(View))
                return links;
            var summary = trace.Summary();
            return [.. links, new AdminMenuItem
            {
                Id = "query-monitor:request",
                Label = FormattableString.Invariant($"Query Monitor · {summary.QueryCount} SQL · {summary.ElapsedMs:F0} ms"),
                Url = Page + "?request=" + trace.Id,
                Capabilities = [View],
                Icon = "chart",
            }];
        }, id: "toolbar");
        shell.Assets.Style(Style, "wwwroot/panel.css");
        shell.Assets.Module(Module, "wwwroot/panel.js");
        shell.Api.Map("v1", Map);
        shell.Hooks.On(ShellHooks.Ready, (_, context) =>
        {
            _http = context.Services.GetService<IHttpContextAccessor>();
            _localizer = context.Services.GetService<IStringLocalizerFactory>()?.Create(Id, "");
            context.Services.GetRequiredService<MonitorCollector>();
            return ValueTask.CompletedTask;
        }, id: "listen");
        shell.Hooks.On(RequestHooks.Authenticated, StartAsync, id: "start");
        shell.Hooks.On(RequestHooks.Resolved, static (resolved, context) =>
        {
            var http = context.Services.GetService<IHttpContextAccessor>()?.HttpContext;
            var trace = http?.Features.Get<RequestTrace>();
            if (trace is null)
                return ValueTask.CompletedTask;
            http!.Features.Get<IPageCacheFeature>()?.Exclude();
            var current = resolved.Request;
            trace.Add("route", current.Route.Kind.ToString(), "NetPress.Routing", "request.resolved", 0,
                detail: FormattableString.Invariant($"page={current.Page} · home={current.IsFrontPage} · singular={current.IsSingular} · archive={current.IsArchive} · search={current.IsSearch} · 404={current.Is404}"));
            return ValueTask.CompletedTask;
        }, id: "route");
        shell.Hooks.Filter(QueryHooks.Building, (query, args) =>
        {
            var queryLabel = args.IsMain ? L("主查询") : L("内容查询");
            Current?.Add("route", queryLabel, "NetPress.Routing", "query.building", 0,
                detail: FormattableString.Invariant($"{string.Join(", ", query.Types)} · page={query.Page} · size={query.PageSize} · {query.Order}"));
            return query;
        }, priority: int.MaxValue, id: "query");
        shell.Hooks.Filter(TemplateHooks.Selected, (selected, args) =>
        {
            Current?.Add("template", selected, "NetPress.Theming", "template.selected", 0, detail: string.Join(" → ", args.Candidates));
            return selected;
        }, priority: int.MaxValue, id: "template");
        shell.Hooks.Filter(RenderHooks.Region, (html, args) =>
        {
            Current?.Add("template", args.Region, "NetPress.Theming", "render.region", 0);
            return html;
        }, priority: int.MaxValue, id: "template-part");
        shell.Hooks.On(AssetHooks.Enqueue, static (args, context) =>
        {
            if (TraceOf(context.Services) is not null)
            {
                args.Queue.Enqueue(Style);
                args.Queue.Enqueue(Module);
            }
            return ValueTask.CompletedTask;
        }, id: "assets");
        shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, context) =>
        {
            var trace = TraceOf(context.Services);
            if (trace is null)
                return ValueTask.FromResult(html);
            var summary = trace.Summary();
            var adminLink = trace.Session is null ? " data-qm-admin" : string.Empty;
            var marker = FormattableString.Invariant($"<div data-query-monitor=\"{trace.Id}\" data-qm-count=\"{summary.QueryCount}\" data-qm-ms=\"{summary.ElapsedMs:F1}\"{adminLink}></div>");
            return ValueTask.FromResult(new Html(html.Value + marker));
        }, id: "panel");
    }

    private RequestTrace? Current => _http?.HttpContext?.Features.Get<RequestTrace>();

    private string L(string key) =>
        _localizer is not null && _localizer[key] is { ResourceNotFound: false } found ? found.Value : key;

    private static RequestTrace? TraceOf(IServiceProvider services) =>
        services.GetService<IHttpContextAccessor>()?.HttpContext?.Features.Get<RequestTrace>();

    private static bool Skip(PathString path) =>
        path.StartsWithSegments(Prefix) || path.StartsWithSegments(Page) || path.StartsWithSegments("/_plugins") ||
        path.StartsWithSegments("/_content") || path.StartsWithSegments("/_framework") || path.StartsWithSegments("/_blazor") ||
        path.StartsWithSegments("/_themes") || path.StartsWithSegments("/uploads") || path.StartsWithSegments("/connect") ||
        path.StartsWithSegments("/account") || path.StartsWithSegments("/api/v1/account");

    private static async ValueTask StartAsync(HttpContext http, HookContext context)
    {
        if (Skip(http.Request.Path) ||
            (http.User.Identity?.IsAuthenticated != true && !http.Request.Cookies.ContainsKey("np.query-monitor")))
        {
            return;
        }

        var services = context.Services;
        if (await services.GetRequiredService<MonitorSessions>().AccessAsync(http) is not { } access)
            return;
        var collector = services.GetRequiredService<MonitorCollector>();
        var trace = new RequestTrace(collector, access.UserId, access.Session,
            http.Request, context.Shell, services.GetRequiredService<TimeProvider>());
        http.Features.Set(trace);
        NoStore(http);
        http.Features.Get<IPageCacheFeature>()?.Exclude();
        collector.Memory.Start(trace);
        var abort = http.RequestAborted.UnsafeRegister(static state =>
        {
            var request = (RequestTrace)state!;
            request.Owner.Memory.Stop(request);
        }, trace);
        var history = services.GetRequiredService<RequestHistory>();
        var queue = services.GetService<IAssetQueue>();
        var registry = services.GetService<IAssetRegistry>();
        http.Response.OnStarting(() =>
        {
            trace.ResponseStarting(http.Response.StatusCode, CultureInfo.CurrentUICulture.Name);
            if (http.GetEndpoint()?.DisplayName is { } endpoint)
                trace.Add("route", endpoint, "ASP.NET Core", "endpoint", 0);
            if (http.Response.StatusCode is >= 300 and < 400 && http.Response.Headers.Location.ToString() is { Length: > 0 } destination)
            {
                var path = destination.Split('?', '#')[0];
                if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
                    path = uri.GetComponents(UriComponents.HostAndPort | UriComponents.Path, UriFormat.UriEscaped);
                trace.Add("route", "Redirect", "ASP.NET Core", "Location", 0, detail: path);
            }
            if (http.Response.ContentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true)
                collector.Memory.Stop(trace);
            if (queue is not null && registry is not null && http.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                RecordAssets(trace, queue, registry);
            var summary = trace.Summary();
            NoStore(http);
            http.Response.Headers["X-QM-Request-Id"] = trace.Id;
            http.Response.Headers["X-QM-Query-Count"] = summary.QueryCount.ToString(CultureInfo.InvariantCulture);
            http.Response.Headers["X-QM-Query-Time-Ms"] = summary.QueryMs.ToString("F2", CultureInfo.InvariantCulture);
            http.Response.Headers["X-QM-Elapsed-Ms"] = summary.ElapsedMs.ToString("F2", CultureInfo.InvariantCulture);
            history.Publish(trace);
            return Task.CompletedTask;
        });
        http.Response.OnCompleted(() =>
        {
            abort.Dispose();
            collector.Memory.Stop(trace);
            trace.Finish();
            return Task.CompletedTask;
        });
    }

    private static void RecordAssets(RequestTrace trace, IAssetQueue queue, IAssetRegistry assets)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets.All.Where(a => queue.IsEnqueued(a.Handle)))
            Record(asset);

        void Record(AssetDefinition asset)
        {
            if (!visited.Add(asset.Handle))
                return;
            trace.Add("asset", asset.Handle, asset.PluginId, asset.Kind.ToString(), 0,
                failed: asset.DependsOn.Any(h => assets.Find(h) is null), detail: string.Join(", ", asset.DependsOn));
            foreach (var handle in asset.DependsOn)
            {
                if (assets.Find(handle) is { } dependency)
                    Record(dependency);
            }
        }
    }

    private static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/requests", (HttpContext http, RequestHistory history) =>
        {
            NoStore(http);
            return Results.Json(history.List(http.User.GetUserId() ?? 0), MonitorJsonContext.Default.RequestSummaryArray);
        }).RequireCapability(View);

        endpoints.MapGet("/requests/{id}", async (string id, HttpContext http, RequestHistory history, MonitorSessions sessions) =>
        {
            NoStore(http);
            var access = await sessions.AccessAsync(http);
            if (access is null)
                return http.User.Identity?.IsAuthenticated == true ? CapabilityEndpointExtensions.Forbidden([View]) : CapabilityEndpointExtensions.Unauthenticated();
            var report = await history.FindAsync(id, access.UserId, access.Session, http.RequestAborted);
            return report is null ? Results.NotFound() : Results.Json(report, MonitorJsonContext.Default.RequestReport);
        });
        endpoints.MapGet("/session", (HttpContext http, MonitorSessions sessions) =>
        {
            NoStore(http);
            return Results.Json(new MonitorSessionStatus(sessions.IsEnabled(http, http.User.GetUserId() ?? 0)), MonitorJsonContext.Default.MonitorSessionStatus);
        }).RequireCapability(View);
        endpoints.MapPost("/session", (HttpContext http, MonitorSessions sessions) => ChangeSession(http, sessions, true)).RequireCapability(View);
        endpoints.MapDelete("/session", (HttpContext http, MonitorSessions sessions) => ChangeSession(http, sessions, false)).RequireCapability(View);
    }

    private static IResult ChangeSession(HttpContext http, MonitorSessions sessions, bool enabled)
    {
        NoStore(http);
        // 只允许由站点登录会话签发。受限访问令牌不能把它的权限延长或转成浏览器调试授权。
        if (http.User.GetUserId() is not { } userId || http.Request.Headers.ContainsKey("Authorization") || http.User.HasClaim(static c => c.Type == NetPressClaims.TokenScopes))
            return CapabilityEndpointExtensions.Forbidden([View]);
        sessions.Change(http, userId, enabled);
        return Results.NoContent();
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "private, no-store";
}
