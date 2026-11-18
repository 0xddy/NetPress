using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Caching;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Plugins.TotalCache;

/// <summary>把页面缓存策略、后台与管理 API 装入当前 Shell。</summary>
public sealed class TotalCachePlugin : Plugin
{
    internal const string Id = "netpress.total-cache";
    internal const string Manage = "total-cache:manage";
    internal const string Purge = "total-cache:purge";
    internal const string AdminPath = "/admin/total-cache";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<PageCacheSettingsStore>();
        services.AddScoped<IPublicPageCachePolicy, SitePagePolicy>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(Manage, "Manage performance settings", CoreRoles.Administrator);
        shell.Capabilities.Add(Purge, "Purge page cache", CoreRoles.Administrator);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath,
            Title = "Performance dashboard",
            Capabilities = [Manage, Purge],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/settings",
            Title = "General settings",
            Capabilities = [Manage],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
            IsPluginSettings = true,
        });
        shell.Admin.Menu.Add(Id, "Performance", AdminPath, icon: "chart", order: 80, capability: [Manage, Purge]);
        shell.Admin.Menu.AddChild(Id, Id + ":dashboard", "Performance dashboard", AdminPath, order: 0, capability: [Manage, Purge]);
        shell.Admin.Menu.AddChild(Id, Id + ":settings", "General settings", AdminPath + "/settings", order: 10, capability: Manage);
        shell.Api.Map("v1", TotalCacheApi.Map);
        shell.Hooks.On(RequestHooks.Resolved, static (resolved, context) =>
        {
            var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (http?.Items[typeof(SitePagePolicy)] is string tag && http.Features.Get<IPageCacheFeature>() is { } page)
            {
                if (resolved.Request.Route.Kind is RouteKind.FrontPage or RouteKind.Singular)
                    page.AddTag(tag);
                else
                    page.Exclude();
            }
            return ValueTask.CompletedTask;
        }, id: "public-pages");
    }
}
