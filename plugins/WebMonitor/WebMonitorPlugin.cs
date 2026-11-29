using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Rendering;
using NetPress.Users;

namespace NetPress.Plugins.WebMonitor;

/// <summary>
/// NetPress 开发期浏览器端实时监控插件（Web Monitor）：
/// 仅对拥有 <c>web-monitor:use</c> 能力的已登录管理员按环境门禁注入后台与前台监控脚本，
/// 实时预警交互卡顿、裸原生控件、布局溢出、图片失真、JS 报错与异常接口。
/// </summary>
public sealed class WebMonitorPlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);

        services.AddScoped<WebMonitorSettingsStore>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        shell.Capabilities.Add(WebMonitorIds.Use, "使用与配置 Web Monitor 前端实时监控", CoreRoles.Administrator);

        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = WebMonitorIds.AdminPath,
            Title = "Web Monitor",
            Module = "admin/web-monitor.js",
            Style = "admin/web-monitor.css",
            Capabilities = [WebMonitorIds.Use],
            IsPluginSettings = true,
        });

        shell.Admin.Menu.AddChild(
            AdminMenuIds.Tools,
            "web-monitor",
            "Web Monitor",
            WebMonitorIds.AdminPath,
            order: 49,
            capability: [WebMonitorIds.Use]);

        shell.Admin.Commands.Add(
            WebMonitorIds.Plugin + ":settings",
            "Web Monitor",
            WebMonitorIds.AdminPath,
            icon: "tools",
            group: "Tools",
            WebMonitorIds.Use);

        shell.Assets.Style(WebMonitorIds.StyleHandle, "wwwroot/monitor.css");
        shell.Assets.Module(WebMonitorIds.ModuleHandle, "wwwroot/monitor.js");

        shell.Api.Map("v1", MapApi);

        // 后台门禁：仅在已登录用户具备 web-monitor:use 时才读取持久化设置（单请求缓存，多实例实时一致）。
        shell.Hooks.FilterAsync(
            AdminHooks.Assets,
            static async (assets, args, context) =>
            {
                if (!args.Capabilities.Contains(WebMonitorIds.Use))
                {
                    return assets;
                }

                var store = context.Services.GetRequiredService<WebMonitorSettingsStore>();
                var settings = await store.ReadAsync(context.CancellationToken);
                if (!settings.EnableAdmin || !store.IsActive(settings))
                {
                    return assets;
                }

                assets.Add(new AdminAsset
                {
                    Kind = AssetKind.Style,
                    Source = "monitor.css",
                    PluginId = WebMonitorIds.Plugin,
                });
                assets.Add(new AdminAsset
                {
                    Kind = AssetKind.Module,
                    Source = "monitor.js",
                    PluginId = WebMonitorIds.Plugin,
                    DataAttributes = WebMonitorSettings.BuildDataAttributes("admin", settings),
                });
                return assets;
            },
            id: "admin-assets");

        // 前台门禁放在实际页面渲染的 AssetHooks.Enqueue：避免 /media、静态资源或 API 请求承担能力查询，且与 IPageCacheFeature 生命周期对齐。
        shell.Hooks.On(
            AssetHooks.Enqueue,
            static async (args, context) =>
            {
                var http = context.Services.GetService<IHttpContextAccessor>()?.HttpContext;
                if (http is null
                    || http.User.Identity?.IsAuthenticated != true
                    || http.Request.Headers.ContainsKey("Authorization")
                    || http.User.HasClaim(static c => c.Type == NetPressClaims.TokenScopes))
                {
                    return;
                }

                var checker = context.Services.GetService<ICapabilityChecker>();
                if (checker is null || !await checker.HasAsync(http.User, WebMonitorIds.Use, context.CancellationToken))
                {
                    return;
                }

                var store = context.Services.GetRequiredService<WebMonitorSettingsStore>();
                var settings = await store.ReadAsync(context.CancellationToken);
                if (!settings.EnableFrontend || !store.IsActive(settings))
                {
                    return;
                }

                http.Features.Set(new FrontendMonitorFeature(settings));
                http.Features.Get<IPageCacheFeature>()?.Exclude();
                NoStore(http);
                args.Queue.Enqueue(WebMonitorIds.StyleHandle);
                args.Queue.Enqueue(WebMonitorIds.ModuleHandle);
            },
            id: "frontend-assets");

        shell.Hooks.FilterAsync(
            RenderHooks.Footer,
            static (html, _, context) =>
            {
                if (FrontendFeatureOf(context.Services) is not { } feature)
                {
                    return ValueTask.FromResult(html);
                }

                var attrs = WebMonitorSettings.BuildDataAttributes("frontend", feature.Settings);
                var sb = new StringBuilder("<div hidden data-np-wm-ignore");
                foreach (var (key, value) in attrs)
                {
                    sb.Append(' ').Append(key).Append("=\"").Append(value).Append('"');
                }

                sb.Append("></div>");
                return ValueTask.FromResult(new Html(html.Value + sb));
            },
            id: "frontend-marker");
    }

    private static FrontendMonitorFeature? FrontendFeatureOf(IServiceProvider services) =>
        services.GetService<IHttpContextAccessor>()?.HttpContext?.Features.Get<FrontendMonitorFeature>();

    // 使用原生 RequestDelegate（Task (HttpContext)），完全绕过 ASP.NET Core ParameterBindingMethodCache，确保动态插件 ALC 可安全卸载回收。
    private static void MapApi(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/settings", GetSettingsAsync).RequireCapability(WebMonitorIds.Use);
        endpoints.MapPut("/settings", UpdateSettingsAsync).RequireCapability(WebMonitorIds.Use);
    }

    private static async Task GetSettingsAsync(HttpContext http)
    {
        NoStore(http);
        var store = http.RequestServices.GetRequiredService<WebMonitorSettingsStore>();
        var settings = await store.ReadAsync(http.RequestAborted);
        await Results.Json(store.ToResponse(settings), WebMonitorJsonContext.Default.WebMonitorSettingsResponse).ExecuteAsync(http);
    }

    private static async Task UpdateSettingsAsync(HttpContext http)
    {
        NoStore(http);
        WebMonitorSettingsUpdateRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync(
                http.Request.Body,
                WebMonitorJsonContext.Default.WebMonitorSettingsUpdateRequest,
                http.RequestAborted);
        }
        catch (JsonException)
        {
            await Results.Problem(
                title: Localize(http, "Invalid Web Monitor settings payload."),
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(http);
            return;
        }

        if (request is null)
        {
            await Results.Problem(
                title: Localize(http, "Invalid Web Monitor settings payload."),
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(http);
            return;
        }

        var store = http.RequestServices.GetRequiredService<WebMonitorSettingsStore>();
        var updated = await store.SaveAsync(request, http.RequestAborted);
        if (updated is null)
        {
            await Results.Problem(
                title: Localize(http, "Settings were updated by another session. Please refresh and try again."),
                statusCode: StatusCodes.Status409Conflict).ExecuteAsync(http);
            return;
        }

        await Results.Json(store.ToResponse(updated), WebMonitorJsonContext.Default.WebMonitorSettingsResponse).ExecuteAsync(http);
    }

    private static string Localize(HttpContext http, string key)
    {
        var localizer = http.RequestServices.GetService<IStringLocalizerFactory>()?.Create(WebMonitorIds.Plugin, string.Empty);
        return localizer is not null ? localizer[key].Value : key;
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "private, no-store";

    private sealed record FrontendMonitorFeature(WebMonitorSettings Settings);
}
