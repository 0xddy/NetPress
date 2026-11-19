using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Contents;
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
        services.AddScoped<PageRegeneration>();
        services.AddScoped<AssetDeliverySettingsStore>();
        services.AddScoped<TotalCacheAssetPolicy>();
        services.AddScoped<IPublicAssetTransformPolicy>(static resolver => resolver.GetRequiredService<TotalCacheAssetPolicy>());
        services.AddScoped<IPublicDocumentTransform>(static resolver => resolver.GetRequiredService<TotalCacheAssetPolicy>());
        services.AddScoped<IPublicResponsePolicy>(static resolver => resolver.GetRequiredService<TotalCacheAssetPolicy>());
        services.AddScoped<IPublicPageCachePolicy, SitePagePolicy>();
        services.AddScoped<ReadCacheSettingsStore>();
        services.AddScoped<IPublicReadCachePolicy, SiteReadPolicy>();
        services.AddScoped<ObjectCacheSettingsStore>();
        services.AddObjectCacheGroup<ObjectCacheConfiguration, ObjectCacheSettingsStore>(SiteObjectCachePolicy.SettingsGroup);
        services.AddScoped<ISharedObjectCachePolicy, SiteObjectCachePolicy>();
        SitemapPreload.ConfigureServices(services);
        ResourceDeliveryFeature.ConfigureServices(services);
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(Manage, "Manage performance settings", CoreRoles.Administrator);
        shell.Capabilities.Add(Purge, "Purge site caches", CoreRoles.Administrator);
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
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/object-cache",
            Title = "Object Cache",
            Capabilities = [Manage, Purge],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Menu.AddChild(Id, Id + ":objects", "Object Cache", AdminPath + "/object-cache", order: 20, capability: [Manage, Purge]);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/regeneration",
            Title = "Page regeneration",
            Capabilities = [Manage],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Menu.AddChild(Id, Id + ":regeneration", "Page regeneration", AdminPath + "/regeneration", order: 30, capability: Manage);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/minify",
            Title = "Minify",
            Capabilities = [Manage, Purge],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Menu.AddChild(Id, Id + ":minify", "Minify", AdminPath + "/minify", order: 40, capability: [Manage, Purge]);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/browser-cache",
            Title = "Browser cache",
            Capabilities = [Manage],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Menu.AddChild(Id, Id + ":browser", "Browser cache", AdminPath + "/browser-cache", order: 50, capability: Manage);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/media-delivery",
            Title = "Media delivery",
            Capabilities = [Manage, Purge],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Menu.AddChild(Id, Id + ":media-delivery", "Media delivery", AdminPath + "/media-delivery", order: 60, capability: [Manage, Purge]);
        shell.Admin.Pages.Module(new AdminModulePage
        {
            Url = AdminPath + "/cdn",
            Title = "CDN",
            Capabilities = [Manage, Purge],
            Module = "admin/total-cache.js",
            Style = "admin/total-cache.css",
        });
        shell.Admin.Menu.AddChild(Id, Id + ":cdn", "CDN", AdminPath + "/cdn", order: 70, capability: [Manage, Purge]);
        shell.Api.Map("v1", TotalCacheApi.Map);
        ResourceDeliveryFeature.Register(shell);
        SitemapPreload.Register(shell.Jobs);
        shell.Jobs.Add<PageRegenerationJob, RegenerationJobPayload>(PageRegeneration.Type);
        shell.Jobs.Add<ObjectCachePurgeJob, ObjectPurgeOccurrence>(ObjectCachePurgeJob.Type);
        shell.Hooks.On(RequestHooks.Resolved, static (resolved, context) =>
        {
            var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (http?.Items[typeof(SitePagePolicy)] is PageCacheConfiguration config && http.Features.Get<IPageCacheFeature>() is { } page)
            {
                var kind = resolved.Request.Route.Kind;
                if (kind is RouteKind.FrontPage or RouteKind.Singular
                    || (config.CacheArchives && kind is RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive or RouteKind.DateArchive))
                {
                    page.AddTag(config.Tag);
                }
                else
                {
                    page.Exclude();
                }
            }
            return ValueTask.CompletedTask;
        }, id: "public-pages");
        shell.Hooks.On(ContentHooks.Saved, static (saved, context) =>
            context.Services.GetRequiredService<PageRegeneration>().SavedAsync(saved, context.CancellationToken), id: "regenerate-content");
        shell.Hooks.On(RequestHooks.Completed, static (completed, context) =>
        {
            var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (completed.StatusCode == StatusCodes.Status200OK && http is not null
                && http.Items[typeof(SitePagePolicy)] is PageCacheConfiguration config && PageRegeneration.IsEnabled(config)
                && SitemapPreloadHttp.IsEditorialStale(http.Response.Headers["Cache-Status"]))
            {
                return context.Services.GetRequiredService<PageRegeneration>().StaleAsync(config, http.Request.Path, context.CancellationToken);
            }

            return ValueTask.CompletedTask;
        }, id: "regenerate-stale");
    }
}
